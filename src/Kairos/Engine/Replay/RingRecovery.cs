using System.Security.Cryptography;
using System.Text.Json;

namespace Kairos.Engine.Replay;

/// <summary>
/// What a recovery needs of the main ring besides its packets (replay.ring.meta, kept beside it while it runs); its
/// <see cref="Id"/> is the ring's (<see cref="RingCipher.Id"/>).
/// </summary>
internal sealed record RingMeta(long Id, long Capacity, int BlockBytes, double Seconds, string[] Tracks, StreamInfo Video, StreamInfo[] Audio,
    string Game, DateTime GameSeenUtc);

/// <summary>
/// The black box: what the main replay on the disk held when Kairos stopped without closing it (a crash, a kill, the
/// restart after the graphics card was lost) is saved as a clip at the next start, when a game was in front within the
/// replay's length before the stop (a replay of the desktop is left: a power cut would otherwise drop a desktop clip into
/// the Library at the next sign-in). Only the main ring keeps what this needs: its key, meta and journal.
/// </summary>
public static class RingRecovery
{
    public sealed record Recovered(string Path, string Game, double Seconds, IReadOnlyList<string> Tracks);

    static volatile string _game = "";
    static long _seenTicks;

    /// <summary>The game in front changed (its folder name): a recovered clip is named after it.</summary>
    public static void NoteGame(string folderName) => _game = folderName;

    /// <summary>A game was in front at <paramref name="utc"/> (no I/O: the ring's writer writes it down now and then).</summary>
    public static void GameInFront(DateTime utc) => Interlocked.Exchange(ref _seenTicks, utc.Ticks);

    internal static string Game => _game;

    internal static DateTime GameSeenUtc => new(Interlocked.Read(ref _seenTicks), DateTimeKind.Utc);

    /// <summary>What a recoverable ring at <paramref name="ring"/> keeps beside it while it runs: its key, meta and journal.</summary>
    internal static string[] Leftovers(string ring) => [ring + ".key", ring + ".meta", .. RingJournal.Paths(ring), RingJournal.FlushedPath(ring)];

    /// <summary>When Windows last started (tests stand in for it): a ring last written before it went through a restart.</summary>
    internal static Func<DateTime> BootUtc = () => DateTime.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64);

    /// <summary>
    /// The ring the last run left in <paramref name="folder"/> with everything a recovery needs, moved into its recover
    /// folder (renames: instant), so the new replay makes a fresh ring; that folder, or null. A key, meta or journal left
    /// without the rest is deleted, and so is a recover folder an earlier start could not finish (killed while saving).
    /// Called before the first pipeline of a run is built.
    /// </summary>
    public static string? TakeLeftovers(string folder)
    {
        if (!Directory.Exists(folder))
            return null;
        string ring = Path.Combine(folder, DiskReplayPlace.FileName);
        string[] others = Leftovers(ring);
        string recover = Path.Combine(folder, DiskReplayPlace.RecoverFolder);
        try
        {
            if (Directory.Exists(recover))
                Directory.Delete(recover, recursive: true); // one an earlier start could not finish
            if (!File.Exists(ring) || !File.Exists(others[0]) || !File.Exists(others[1]) || !RingJournal.Paths(ring).Any(File.Exists))
            {
                foreach (string file in others)
                    File.Delete(file); // none there: nothing happens
                return null;
            }
            Directory.CreateDirectory(recover);
            foreach (string file in others.Prepend(ring).Where(File.Exists))
                File.Move(file, Path.Combine(recover, Path.GetFileName(file)));
            return recover;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ObsLog.Warn($"black box: the last replay's files could not be taken: {e.Message}");
            return null;
        }
    }

    /// <summary>
    /// The last seconds of the ring in <paramref name="recoverFolder"/> (from <see cref="TakeLeftovers"/>) as a clip in
    /// <paramref name="clipsFolder"/>, named after the game and the time Kairos stopped; null when no game was in front
    /// during the replay or nothing could be read (said in the log). The folder is always deleted at the end.
    /// </summary>
    public static Recovered? Recover(string recoverFolder, string clipsFolder, bool perAppFolders)
    {
        string ring = Path.Combine(recoverFolder, DiskReplayPlace.FileName);
        try
        {
            var meta = JsonSerializer.Deserialize<RingMeta>(File.ReadAllText(ring + ".meta")) ?? throw new IOException("no meta");
            DateTime stopped = RingJournal.Paths(ring).Where(File.Exists).Max(File.GetLastWriteTimeUtc);
            if (meta.GameSeenUtc < stopped - TimeSpan.FromSeconds(meta.Seconds + 60))
            {
                ObsLog.Info("black box: no game in front during the replay before Kairos stopped: nothing kept");
                return null;
            }
            var cipher = new RingCipher(ProtectedData.Unprotect(File.ReadAllBytes(ring + ".key"), null, DataProtectionScope.CurrentUser));
            var entries = meta.Id == cipher.Id ? RingJournal.Read(ring, meta.Capacity, cipher.Id) : [];
            // Windows started again since (a power cut, a blue screen): what it had not put on the drive is not there, and the
            // journal may name it; only what the flushed mark says is kept. A crash of Kairos alone keeps every block.
            if (BootUtc() > stopped)
            {
                long flushed = RingJournal.FlushedEnd(ring);
                entries = [.. entries.Where(e => e.Pos + e.Size <= flushed)];
            }
            if (entries.Count == 0)
            {
                ObsLog.Info("black box: the replay held nothing yet (or its files are not one ring's)");
                return null;
            }
            // A block may have been half written after the journal's last record: what it reached is left out.
            long end = entries[^1].Pos + entries[^1].Size;
            int room = 2 * Math.Max(meta.BlockBytes, entries.Max(e => e.Size));
            long oldest = ReplayRing.Placed(end, room, meta.Capacity) + room - meta.Capacity;
            using var old = ReplayRing.OpenLeftover(ring, meta.Capacity, cipher, end);
            RingEntry[] kept = [.. entries.Where(e => e.Pos >= oldest)];
            if (old.Slice(kept, meta.Seconds) is not { } slice)
            {
                ObsLog.Info("black box: no picture to start a clip from");
                return null;
            }
            // The clip is at most the blocks it is cut from: never written onto a drive it would fill (a save checks the same)
            if (!SaveWatch.Fits(SaveWatch.FreeBytes(clipsFolder), kept.Sum(e => (long)e.Size)))
            {
                ObsLog.Warn("black box: no room on the clips drive for the last replay's clip");
                return null;
            }
            string game = meta.Game is { Length: > 0 } g ? g : ClipOrganizer.AppFolderName(null, null, null);
            string target = ClipOrganizer.TargetPath(clipsFolder, game, stopped.ToLocalTime(), perAppFolders);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            string path = RingMuxer.Write(target, meta.Video, meta.Audio, slice);
            var pictures = slice.Packets.Where(p => p.Track == 0).ToList();
            return new Recovered(path, game, (pictures[^1].DtsUsec - pictures[0].DtsUsec) / 1e6, meta.Tracks);
        }
        catch (Exception e)
        {
            ObsLog.Warn($"black box: the last replay could not be saved: {e.Message}");
            return null;
        }
        finally
        {
            try
            {
                Directory.Delete(recoverFolder, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                ObsLog.Warn($"black box: the last replay's files not removed: {e.Message}");
            }
        }
    }
}
