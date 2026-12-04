using Kairos.Engine.Share;

namespace Kairos.Engine;

/// <summary>
/// A full recording is written in fragments (it survives a crash and plays while it grows); once it stops it is copied
/// into a normal MP4, its index first, which every player and editor opens and seeks at once. The copy is ClipCutter's
/// (no conversion, every sound track with its name); the fragmented file stays whenever anything goes wrong.
/// </summary>
static class RecordingFinish
{
    /// <summary>Room left beside the copy, so finishing a recording never fills the drive.</summary>
    const long Spare = 1L << 30;

    /// <summary>Whether <paramref name="path"/> was made a normal MP4 in place (false: left as it was written).</summary>
    /// <param name="heldMs">How long a file still held is waited for (the muxer lets go of it a moment after the stop).</param>
    public static bool Faststart(string path, CancellationToken ct, long spare = Spare, int heldMs = 5000)
    {
        if (!File.Exists(path))
            return false;
        long size = new FileInfo(path).Length, free = SaveWatch.FreeBytes(path);
        if (free < size + spare)
        {
            ObsLog.Warn($"recording finish: {size >> 20} MB with {Math.Max(0, free) >> 20} MB free: kept in fragments");
            return false;
        }
        using (var waits = HeldFile.Waits(heldMs).GetEnumerator())
        {
            while (HeldFile.InUse(path) && waits.MoveNext() && !ct.IsCancellationRequested)
                Thread.Sleep(waits.Current);
        }
        if (HeldFile.InUse(path))
        {
            ObsLog.Warn("recording finish: the recording is open in another app: kept in fragments");
            return false;
        }
        string? copy = null;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        CpuPriority.Background(true); // a game in front keeps the disk and the CPU
        try
        {
            var before = ClipTranscoder.Probe(path);
            copy = ClipCutter.Cut(path, path + ".faststart", 0, double.PositiveInfinity, null, ct, "+faststart", allTracks: true).Path;
            var after = ClipTranscoder.Probe(copy);
            if (Math.Abs(after.Duration - before.Duration) > 0.5 || after.AudioStreams != before.AudioStreams)
            {
                ObsLog.Warn($"recording finish: the copy has {after.Duration:F1} s and {after.AudioStreams} sound tracks, " +
                            $"the recording {before.Duration:F1} s and {before.AudioStreams}: kept in fragments");
                return false;
            }
            if (!File.Exists(path) || HeldFile.InUse(path))
                return false; // deleted, or opened meanwhile: as it is
            WholeFile.Flush(copy); // the only copy of the recording once it takes the name: on the disk first
            File.Move(copy, path, overwrite: true);
            copy = null;
            ObsLog.Info($"recording finish: {size >> 20} MB made a normal MP4 in {clock.Elapsed.TotalSeconds:F1} s");
            return true;
        }
        catch (Exception e) when (e is ShareException or IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            ObsLog.Warn($"recording finish: {e.Message}: kept in fragments");
            return false;
        }
        finally
        {
            CpuPriority.Background(false);
            if (copy != null)
                ClipTranscoder.TryDelete(copy);
        }
    }
}
