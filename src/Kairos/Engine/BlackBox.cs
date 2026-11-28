using System.IO.MemoryMappedFiles;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Unicode;

namespace Kairos.Engine;

/// <summary>A black box record: when (UTC ticks), what kind ('l' a log line, 'd' libobs's debug, 's' a step, 't' stats), which thread, what.</summary>
public readonly record struct BoxRecord(long Ticks, char Kind, string Thread, string Text);

/// <summary>
/// The last minutes of everything Kairos and libobs said, in a ring of records in a memory-mapped file (one per engine run):
/// a write is a memory copy on the caller's thread, never a wait on the disk, and Windows writes the pages out itself, so
/// what was said before a kill, a hang, a crash and mostly a power cut is still there for the next start or a report.
/// <para>
/// Layout: a 64-byte header ("KBOX", version, process id, ring size, start ticks, <c>Head</c> the bytes ever written,
/// <c>Tail</c> the oldest whole record, <c>ReadOut</c> how far it was read out; offsets are absolute, a position is the
/// offset modulo the ring's size), then the ring. A record is 8-byte aligned and never split: one that would cross the end
/// follows a wrap marker (length -1) that takes the rest of the ring. A record: i32 length · u32 FNV-1a of what follows ·
/// i64 ticks · u8 kind · u8 thread length · thread · text (UTF-8, cut to 8 KB). The writer moves <c>Tail</c> past what it
/// is about to overwrite, copies, then publishes <c>Head</c>: a reader takes [max(Tail, ReadOut), Head) only, and a record
/// whose checksum fails ends its read.
/// </para>
/// </summary>
public sealed unsafe class BlackBox : IDisposable
{
    const uint Magic = 0x584F424B; // "KBOX"
    const int Version = 1, HeaderBytes = 64, RecordHead = 18, MaxThread = 32, MaxText = 8192;
    const int OffSize = 12, OffStart = 16, OffHead = 24, OffTail = 32, OffReadOut = 40;
    /// <summary>The smallest ring: room for the longest record twice.</summary>
    const int MinRing = 16 << 10;

    readonly object _gate = new();
    readonly MemoryMappedFile _map;
    readonly MemoryMappedViewAccessor _view;
    readonly byte* _base;
    readonly int _size;
    readonly byte[] _scratch = new byte[RecordHead + MaxThread + MaxText + 8];
    bool _closed;

    BlackBox(MemoryMappedFile map, MemoryMappedViewAccessor view, byte* @base, int size)
    {
        _map = map;
        _view = view;
        _base = @base;
        _size = size;
    }

    /// <summary>A new box at <paramref name="path"/> (one there is replaced) with a ring of <paramref name="bytes"/>; null when it cannot be made.</summary>
    public static BlackBox? Open(string path, int bytes = 4 << 20)
    {
        bytes = Math.Max(MinRing, bytes & ~7);
        FileStream? file = null;
        MemoryMappedFile? map = null;
        MemoryMappedViewAccessor? view = null;
        try
        {
            file = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
            file.SetLength(HeaderBytes + bytes);
            map = MemoryMappedFile.CreateFromFile(file, null, HeaderBytes + bytes, MemoryMappedFileAccess.ReadWrite, HandleInheritability.None, leaveOpen: false);
            file = null; // the map owns it now
            view = map.CreateViewAccessor(0, HeaderBytes + bytes, MemoryMappedFileAccess.ReadWrite);
            byte* p = null;
            view.SafeMemoryMappedViewHandle.AcquirePointer(ref p);
            p += view.PointerOffset;
            *(uint*)p = Magic;
            *(int*)(p + 4) = Version;
            *(int*)(p + 8) = Environment.ProcessId;
            *(int*)(p + OffSize) = bytes;
            *(long*)(p + OffStart) = DateTime.UtcNow.Ticks;
            return new BlackBox(map, view, p, bytes);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            view?.Dispose();
            map?.Dispose();
            file?.Dispose();
            return null;
        }
    }

    /// <summary>Adds a record; never throws (libobs's threads call it), nothing after <see cref="Dispose"/>.</summary>
    public void Write(char kind, string thread, string text)
    {
        try
        {
            lock (_gate)
            {
                if (_closed)
                    return;
                int length = Encode(kind, thread, text);
                int need = Align(length);
                long head = Volatile.Read(ref *(long*)(_base + OffHead));
                int at = (int)(head % _size);
                if (at + need > _size)
                {
                    long end = head + (_size - at);
                    Free(end);
                    *(int*)(_base + HeaderBytes + at) = -1;
                    head = end;
                    at = 0;
                }
                Free(head + need);
                fixed (byte* s = _scratch)
                    Buffer.MemoryCopy(s, _base + HeaderBytes + at, need, length);
                Volatile.Write(ref *(long*)(_base + OffHead), head + need);
            }
        }
        catch
        {
            // a box that fails loses a line, never the caller (a libobs thread)
        }
    }

    /// <summary>
    /// The records not read out yet, marked read out. Without the writers' lock (a parse of up to 4 MB on the log thread,
    /// at the lowest priority, must never hold a libobs thread): read as another process reads a live box, the view kept
    /// mapped by a reference of its own. One reader at a time (<see cref="BoxLog"/> sees to it).
    /// </summary>
    public IReadOnlyList<BoxRecord> TakeNew()
    {
        var handle = _view.SafeMemoryMappedViewHandle;
        bool held = false;
        try
        {
            if (Volatile.Read(ref _closed))
                return [];
            handle.DangerousAddRef(ref held);
            var (records, head) = Records(_base, _size, whole: false);
            Volatile.Write(ref *(long*)(_base + OffReadOut), head);
            return records;
        }
        catch (ObjectDisposedException)
        {
            return [];
        }
        finally
        {
            if (held)
                handle.DangerousRelease();
        }
    }

    /// <summary>
    /// The changed pages to the disk now (a power cut then loses seconds): from the log writer's thread only, and without the
    /// writers' lock, as it waits on the disk (the view's own handle keeps it mapped meanwhile).
    /// </summary>
    public void Flush()
    {
        if (Volatile.Read(ref _closed))
            return;
        try
        {
            _view.Flush();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
        }
    }

    /// <summary>
    /// The records of the box at <paramref name="path"/> not read out yet (another process, or the run before after a kill),
    /// or with <paramref name="whole"/> every record it holds (a report's look); with <paramref name="markReadOut"/>, marked
    /// read out. Empty when there is no box, or not one this version reads.
    /// </summary>
    public static IReadOnlyList<BoxRecord> Read(string path, bool markReadOut, bool whole = false)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, markReadOut ? FileAccess.ReadWrite : FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (file.Length < HeaderBytes + MinRing)
                return [];
            var access = markReadOut ? MemoryMappedFileAccess.ReadWrite : MemoryMappedFileAccess.Read;
            using var map = MemoryMappedFile.CreateFromFile(file, null, 0, access, HandleInheritability.None, leaveOpen: true);
            using var view = map.CreateViewAccessor(0, file.Length, access);
            byte* p = null;
            view.SafeMemoryMappedViewHandle.AcquirePointer(ref p);
            try
            {
                p += view.PointerOffset;
                int size = *(int*)(p + OffSize);
                if (*(uint*)p != Magic || *(int*)(p + 4) != Version || size <= 0 || (size & 7) != 0 || HeaderBytes + (long)size != file.Length)
                    return [];
                var (records, head) = Records(p, size, whole);
                if (markReadOut)
                    Volatile.Write(ref *(long*)(p + OffReadOut), head);
                return records;
            }
            finally
            {
                view.SafeMemoryMappedViewHandle.ReleasePointer();
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return [];
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_closed)
                return;
            _closed = true;
            _view.SafeMemoryMappedViewHandle.ReleasePointer();
            _view.Dispose();
            _map.Dispose();
        }
    }

    static int Align(int length) => (length + 7) & ~7;

    /// <summary>The record into <see cref="_scratch"/>; its length.</summary>
    int Encode(char kind, string thread, string text)
    {
        var s = _scratch.AsSpan();
        Utf8.FromUtf16(thread, s.Slice(RecordHead, MaxThread), out _, out int threadBytes);
        Utf8.FromUtf16(text, s.Slice(RecordHead + threadBytes, MaxText), out _, out int textBytes); // whole letters only
        int length = RecordHead + threadBytes + textBytes;
        Unsafe.WriteUnaligned(ref s[0], length);
        Unsafe.WriteUnaligned(ref s[8], DateTime.UtcNow.Ticks);
        s[16] = (byte)kind;
        s[17] = (byte)threadBytes;
        Unsafe.WriteUnaligned(ref s[4], Fnv(s[8..length]));
        return length;
    }

    /// <summary>Moves <c>Tail</c> past every record the ring must give up for a write that ends at <paramref name="end"/>.</summary>
    void Free(long end)
    {
        long tail = Volatile.Read(ref *(long*)(_base + OffTail));
        bool moved = false;
        while (tail < end - _size)
        {
            int at = (int)(tail % _size);
            int length = *(int*)(_base + HeaderBytes + at);
            if (length != -1 && (length < RecordHead || at + length > _size))
            {
                tail = end; // not a record (the file was touched from outside): the ring starts again here
                moved = true;
                break;
            }
            tail += length < 0 ? _size - at : Align(length);
            moved = true;
        }
        if (moved)
            Volatile.Write(ref *(long*)(_base + OffTail), tail);
    }

    /// <summary>
    /// The whole records in [max(Tail, ReadOut), Head) (from Tail when <paramref name="whole"/>), and Head; those the writer
    /// took meanwhile are dropped.
    /// </summary>
    static (List<BoxRecord> Records, long Head) Records(byte* p, int size, bool whole)
    {
        byte* ring = p + HeaderBytes;
        long head = Volatile.Read(ref *(long*)(p + OffHead));
        long tail = Volatile.Read(ref *(long*)(p + OffTail));
        long from = whole ? tail : Math.Max(tail, Volatile.Read(ref *(long*)(p + OffReadOut)));
        var found = new List<(long At, BoxRecord Record)>();
        if (tail < 0 || head < tail || head - tail > size)
            return ([], head);
        var bytes = new byte[RecordHead + MaxThread + MaxText + 8];
        int restarts = 0;
        for (long at = from; at < head;)
        {
            int pos = (int)(at % size);
            int length = *(int*)(ring + pos);
            if (length == -1)
            {
                at += size - pos;
                continue;
            }
            bool intact = length >= RecordHead && length <= bytes.Length && pos + length <= size;
            if (intact)
                new ReadOnlySpan<byte>(ring + pos, length).CopyTo(bytes);
            var r = bytes.AsSpan(0, intact ? length : 0);
            if (!intact || r[17] + RecordHead > length || Unsafe.ReadUnaligned<uint>(ref r[4]) != Fnv(r[8..]))
            {
                // The writer took this part meanwhile (another process reading a live box): on from its new oldest record.
                long moved = Volatile.Read(ref *(long*)(p + OffTail));
                if (moved > at && restarts++ < 8)
                {
                    at = moved;
                    continue;
                }
                break; // cut short by a crash or a power cut: what came before is kept
            }
            int threadBytes = r[17];
            found.Add((at, new BoxRecord(Unsafe.ReadUnaligned<long>(ref r[8]), (char)r[16],
                Encoding.UTF8.GetString(r.Slice(RecordHead, threadBytes)), Encoding.UTF8.GetString(r[(RecordHead + threadBytes)..]))));
            at += Align(length);
        }
        long tailNow = Volatile.Read(ref *(long*)(p + OffTail)); // a writer meanwhile may have taken the oldest
        return ([.. found.Where(f => f.At >= tailNow).Select(f => f.Record)], head);
    }

    static uint Fnv(ReadOnlySpan<byte> bytes)
    {
        uint hash = 2166136261;
        foreach (byte b in bytes)
            hash = (hash ^ b) * 16777619;
        return hash;
    }
}
