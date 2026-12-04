namespace Kairos.Engine.Share;

/// <summary>
/// A clip Smart Save saved ends at the save, a few seconds after the phrase began: that tail (the phrase, and anything
/// said after it) is cut off the clip, as it is (no conversion), so the clip ends where the moment did.
/// </summary>
public static class PhraseCut
{
    /// <summary>
    /// Seconds from the phrase's start to the save, both on libobs's clock; 0 (cut nothing) when unknown, not before the
    /// save, or outside 0.3-8 s (a phrase is at most ~3 s with its pre-roll and the listener's queue at most 4 s: more is a
    /// clock problem).
    /// </summary>
    public static double Seconds(ulong phraseStartNs, ulong saveNs)
    {
        if (phraseStartNs == 0 || saveNs <= phraseStartNs)
            return 0;
        double seconds = (saveNs - phraseStartNs) / 1e9;
        return seconds is >= 0.3 and <= 8 ? seconds : 0;
    }

    /// <summary>
    /// The cut for the clip of save number <paramref name="save"/>: the waiting cut only when it was asked by that same
    /// save (a clip already being written when the phrase came is never cut); 0 otherwise.
    /// </summary>
    public static double For(long save, (long Save, double Seconds)? waiting) =>
        waiting is { } w && w.Save == save ? w.Seconds : 0;

    /// <summary>
    /// Cuts the last <paramref name="tail"/> seconds off <paramref name="clip"/> in place: every track and its name, the
    /// same file name. Any failure (the clip open elsewhere, deleted, no room) leaves it whole. Slow on a long clip: call
    /// it off the UI thread.
    /// </summary>
    /// <param name="last">Keeps only the last this many seconds before that (a save of another length from a replay in
    /// RAM, which always gives all it holds); 0: from the start. Its start is the key frame at or before (one each second).</param>
    public static bool Apply(string clip, double tail, double last = 0)
    {
        string? cut = null;
        try
        {
            double end = ClipTranscoder.Probe(clip).Duration - tail;
            double start = last > 0 ? Math.Max(0, end - last) : 0;
            if (end - start < 1)
                return false;
            // The editor's part-file pattern: swept if Kairos ends midway.
            string part = Path.Combine(Path.GetDirectoryName(clip)!, $".{Path.GetFileNameWithoutExtension(clip)}.{Guid.NewGuid():N}.edit.mp4");
            // "-faststart": the index stays at the end, as the replay wrote it (no second pass over the file); FFmpeg refuses "".
            cut = ClipCutter.Cut(clip, part, start, end, null, CancellationToken.None, movflags: "-faststart", allTracks: true).Path;
            // A clip whose times do not start at 0 would come out short: never put that in its place. A later start may
            // begin up to a second early, on its key frame.
            double got = ClipTranscoder.Probe(cut).Duration, keep = end - start;
            if (got < keep - 1 || got > keep + (start > 0 ? 1.5 : 1))
                throw new ShareException($"{got:F1} s came out instead of {keep:F1} s");
            if (!File.Exists(clip))
                throw new ShareException("the clip was deleted meanwhile"); // never brought back
            string done = cut;
            WholeFile.Flush(done); // it replaces the clip: on the disk first
            HeldFile.Retry(() => File.Move(done, clip, overwrite: true));
            cut = null;
            ObsLog.Info(tail > 0 ? $"smart save: {tail:F1} s cut from the clip's end (the phrase)" : $"save length: the last {keep:F0} s kept");
            return true;
        }
        catch (Exception e) // off the UI thread: nothing may end Kairos, and the clip stays as it was
        {
            ObsLog.Warn($"smart save: the phrase was not cut: {e.Message}");
            return false;
        }
        finally
        {
            if (cut != null)
                ClipTranscoder.TryDelete(cut);
        }
    }
}
