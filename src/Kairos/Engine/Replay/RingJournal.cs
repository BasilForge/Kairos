using System.Buffers.Binary;
using System.Collections.Concurrent;

namespace Kairos.Engine.Replay;

/// <summary>
/// The main ring's index on the drive, what a recovery after a crash reads (<see cref="RingRecovery"/>): each packet
/// whose bytes are on the drive as a 48-byte record (its logical place, stamps, size and track; little-endian), and a
/// mark where the ring was cleared. Two files take turns: once the one in use spans the replay's length and 10 s more,
/// the other one starts again, so the two always hold the replay's length. Written by the ring's writer thread after
/// each block, handed to Windows each time (a crash of Kairos loses nothing written), at low I/O priority.
/// </summary>
internal sealed class RingJournal : IDisposable
{
    public const int RecordBytes = 48;
    /// <summary>A record's size for "the ring was cleared here".</summary>
    const int Mark = -1;
    /// <summary>A file's first record: its place in the turns (in <see cref="RingEntry.Pos"/>) and the ring's id (in its pts).</summary>
    const int Header = -2;

    /// <summary>The two files beside <paramref name="ring"/>.</summary>
    public static string[] Paths(string ring) => [ring + ".idx0", ring + ".idx1"];

    /// <summary>Where the ring is on the drive itself up to (<see cref="Flushed"/>): what a recovery after a power cut trusts.</summary>
    public static string FlushedPath(string ring) => ring + ".flushed";

    /// <summary>The flushed mark of the ring at <paramref name="ring"/>: 0 when there is none.</summary>
    public static long FlushedEnd(string ring)
    {
        try
        {
            byte[] bytes = File.ReadAllBytes(FlushedPath(ring));
            return bytes.Length >= 8 ? BinaryPrimitives.ReadInt64LittleEndian(bytes) : 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    FileStream? _flushed;
    readonly byte[] _flushedBytes = new byte[8];

    /// <summary>
    /// The writer thread, once the ring's file was flushed: its bytes up to logical <paramref name="end"/> are on the drive,
    /// not only in Windows's memory. The journal is written after each block (a crash of Kairos loses nothing), but a power
    /// cut loses what Windows still held: a recovery after one keeps only what this mark says. Written through, in place.
    /// </summary>
    public void Flushed(long end)
    {
        if (_broken)
            return;
        try
        {
            _flushed ??= new FileStream(FlushedPath(_ring), FileMode.Create, FileAccess.Write, FileShare.Read, 1, FileOptions.WriteThrough);
            BinaryPrimitives.WriteInt64LittleEndian(_flushedBytes, end);
            RandomAccess.Write(_flushed.SafeFileHandle, _flushedBytes, 0);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // the last mark stays: a recovery after a power cut keeps a little less
        }
    }

    readonly string[] _paths;
    readonly long _spanUsec;
    readonly long _id;
    readonly ConcurrentQueue<RingEntry> _pending = new();
    readonly byte[] _record = new byte[RecordBytes];
    int _clears;
    FileStream _file;
    int _current;
    long _turn;
    long? _firstUsec;
    volatile bool _broken;

    /// <param name="id">The ring's id (<see cref="RingCipher.Id"/>): a recovery reads only the files of the key it has.</param>
    readonly string _ring;

    public RingJournal(string ring, double keepSeconds, long id)
    {
        _ring = ring;
        File.Delete(FlushedPath(ring)); // an older ring's mark
        _paths = Paths(ring);
        _spanUsec = (long)((keepSeconds + 10) * 1_000_000);
        _id = id;
        File.Delete(_paths[1]);
        _file = Start(0);
    }

    FileStream Start(int index)
    {
        var file = new FileStream(_paths[index], FileMode.Create, FileAccess.Write, FileShare.Read, 64 * 1024);
        ReplayRing.QuietIo(file.SafeFileHandle);
        _current = index;
        Put(file, new RingEntry(new RingPacket(_id, 0, 0, 0, 0, 0, false), _turn++, Header));
        return file;
    }

    /// <summary>A packet placed in the ring (the encoder thread, under the ring's lock): journaled once its bytes are written.</summary>
    public void Add(in RingEntry entry)
    {
        if (!_broken)
            _pending.Enqueue(entry);
    }

    /// <summary>The ring was cleared (under the ring's lock): what came before is no longer the replay.</summary>
    public void Clear()
    {
        Interlocked.Increment(ref _clears);
        _pending.Enqueue(new RingEntry(default, 0, Mark));
    }

    /// <summary>
    /// The writer thread, after a block: the packets on the drive up to logical <paramref name="writtenEnd"/> go into the
    /// file. A file that cannot be written ends the journal (said once); the replay goes on, only unrecoverable.
    /// </summary>
    public void Written(long writtenEnd)
    {
        if (_broken)
            return;
        try
        {
            bool any = false;
            while (_pending.TryPeek(out var e))
            {
                if (e.Size == Mark)
                {
                    Interlocked.Decrement(ref _clears);
                    _firstUsec = null;
                }
                else if (Volatile.Read(ref _clears) > 0)
                {
                    _pending.TryDequeue(out _); // a mark follows: a recovery would drop it anyway
                    continue;
                }
                else if (e.Pos + e.Size > writtenEnd)
                    break;
                else if (_firstUsec is not { } first)
                    _firstUsec = e.Packet.DtsUsec;
                else if (e.Packet.DtsUsec - first > _spanUsec)
                {
                    _file.Dispose();
                    _file = Start(1 - _current); // the older file starts again: this one keeps the replay's length
                    _firstUsec = e.Packet.DtsUsec;
                }
                _pending.TryDequeue(out _);
                Put(_file, e);
                any = true;
            }
            if (any)
                _file.Flush();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _broken = true;
            _pending.Clear();
            ObsLog.Warn($"replay on the disk: no recovery index from now on: {e.Message}");
        }
    }

    /// <summary>Closing flushes what is still held: on a full drive it fails again, and the ring's thread must not end with it.</summary>
    public void Dispose()
    {
        try
        {
            _file.Dispose();
            _flushed?.Dispose();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    void Put(FileStream file, in RingEntry e)
    {
        var r = _record.AsSpan();
        BinaryPrimitives.WriteInt64LittleEndian(r, e.Pos);
        BinaryPrimitives.WriteInt64LittleEndian(r[8..], e.Packet.Pts);
        BinaryPrimitives.WriteInt64LittleEndian(r[16..], e.Packet.Dts);
        BinaryPrimitives.WriteInt64LittleEndian(r[24..], e.Packet.DtsUsec);
        BinaryPrimitives.WriteInt32LittleEndian(r[32..], e.Size);
        BinaryPrimitives.WriteInt32LittleEndian(r[36..], e.Packet.TbNum);
        BinaryPrimitives.WriteInt32LittleEndian(r[40..], e.Packet.TbDen);
        r[44] = (byte)e.Packet.Track;
        r[45] = e.Packet.Key ? (byte)1 : (byte)0;
        file.Write(r);
    }

    static RingEntry Get(ReadOnlySpan<byte> r) => new(
        new RingPacket(BinaryPrimitives.ReadInt64LittleEndian(r[8..]), BinaryPrimitives.ReadInt64LittleEndian(r[16..]),
            BinaryPrimitives.ReadInt64LittleEndian(r[24..]), BinaryPrimitives.ReadInt32LittleEndian(r[36..]),
            BinaryPrimitives.ReadInt32LittleEndian(r[40..]), r[44], r[45] != 0),
        BinaryPrimitives.ReadInt64LittleEndian(r), BinaryPrimitives.ReadInt32LittleEndian(r[32..]));

    /// <summary>
    /// The packets the journal of the ring <paramref name="id"/> at <paramref name="ring"/> holds since its last mark,
    /// oldest first: its two files in their turn's order, whole records only, up to the first record that cannot be one
    /// (a torn end). A file of another ring (one that took the folder over) is left out.
    /// </summary>
    public static List<RingEntry> Read(string ring, long capacity, long id)
    {
        var files = new List<(long Turn, byte[] Bytes)>();
        foreach (string path in Paths(ring))
            if (File.Exists(path) && File.ReadAllBytes(path) is { Length: >= RecordBytes } bytes && Get(bytes) is { Size: Header } header
                && header.Packet.Pts == id)
                files.Add((header.Pos, bytes));
        var entries = new List<RingEntry>();
        long end = 0;
        foreach (var (_, bytes) in files.OrderBy(f => f.Turn))
            for (int at = RecordBytes; at + RecordBytes <= bytes.Length; at += RecordBytes)
            {
                var e = Get(bytes.AsSpan(at));
                if (e.Size == Mark)
                {
                    entries.Clear();
                    end = 0;
                    continue;
                }
                if (e.Size <= 0 || e.Size > capacity || e.Pos < end || e.Packet.Track > 6 || e.Packet.TbDen <= 0)
                    return entries;
                entries.Add(e);
                end = e.Pos + e.Size;
            }
        return entries;
    }
}
