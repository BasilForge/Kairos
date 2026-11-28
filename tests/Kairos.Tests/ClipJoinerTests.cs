using Kairos.Engine.Audio;
using Kairos.Engine.Edit;
using Kairos.Engine.Share;

namespace Kairos.Tests;

/// <summary>Real joins of fixtures: the file plays through the join, with its tracks in place.</summary>
public static class ClipJoinerTests
{
    static string Share(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Share", name);

    /// <summary>How many pictures really decode, and the last one's time: a bad join stops or jumps.</summary>
    static (int Pictures, double Last) PlayThrough(string path)
    {
        var info = ClipTranscoder.Probe(path);
        using var playback = new ClipPlayback(path, 64, 36);
        playback.Seek(0);
        int pictures = 0;
        double last = 0;
        while (playback.NextPicture())
        {
            pictures++;
            last = playback.PictureTime;
        }
        return (pictures, last);
    }

    [Test]
    public static void The_same_clip_twice_is_copied_and_plays_through()
    {
        TestFfmpeg.Load();
        string dir = Folder(), clip = Share("clip-h264.mp4");
        try
        {
            var info = ClipTranscoder.Probe(clip);
            var joined = ClipJoiner.Join(clip, clip, dir, null, CancellationToken.None);
            var o = ClipTranscoder.Probe(joined.Path);
            Assert.True(Math.Abs(o.Duration - info.Duration * 2) < 0.3, $"the sum of both ({o.Duration} of {info.Duration})");
            Assert.True(Math.Abs(joined.AddedStart - info.Duration) < 0.2, $"the added one starts after the first ({joined.AddedStart})");
            Assert.True(Math.Abs(joined.AddedEnd - o.Duration) < 0.3, $"and ends at the end ({joined.AddedEnd})");
            var (pictures, last) = PlayThrough(joined.Path);
            Assert.True(pictures >= info.Duration * info.Fps * 1.9, $"every picture decodes ({pictures})");
            Assert.True(last > info.Duration * 1.8, $"to the end ({last})");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void A_clip_of_another_shape_is_fitted_to_the_first()
    {
        TestFfmpeg.Load();
        string dir = Folder(), first = Share("clip-h264.mp4"), other = Share("clip-vertical.mp4");
        try
        {
            var a = ClipTranscoder.Probe(first);
            var b = ClipTranscoder.Probe(other);
            var joined = ClipJoiner.Join(first, other, dir, null, CancellationToken.None);
            var o = ClipTranscoder.Probe(joined.Path);
            Assert.Equal((a.Width, a.Height), (o.Width, o.Height), "the first's picture");
            Assert.True(Math.Abs(o.Duration - (a.Duration + b.Duration)) < 0.5, $"the sum of both ({o.Duration})");
            var (pictures, last) = PlayThrough(joined.Path);
            Assert.True(last > a.Duration + b.Duration * 0.7, $"plays through the join ({last}, {pictures} pictures)");
            Assert.Equal(1, Directory.GetFiles(dir).Length, "the steps between are gone");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void A_track_the_added_clip_lacks_is_silent_and_the_others_stay_in_place()
    {
        TestFfmpeg.Load();
        string dir = Folder(), five = Share("clip-h264-5tracks.mp4"), one = Share("clip-h264.mp4");
        try
        {
            var a = ClipTranscoder.Probe(five);
            var joined = ClipJoiner.Join(five, one, dir, null, CancellationToken.None);
            var o = ClipTranscoder.Probe(joined.Path);
            Assert.Equal(a.AudioStreams, o.AudioStreams, "every track of the first");
            Assert.Equal(string.Join("|", a.AudioNames ?? []), string.Join("|", o.AudioNames ?? []), "with its names");
            var layout = TrackLayout.Of(o);
            int mic = layout.Roles.ToList().IndexOf(TrackRole.Microphone);
            var peaks = WavePeaks.Read(joined.Path, ClipTranscoder.AudioStreamIndex(joined.Path, mic), o.Duration, CancellationToken.None);
            double inFirst = peaks.Skip((int)(1.2 * WavePeaks.PerSecond)).Take(WavePeaks.PerSecond).Max();
            double inAdded = peaks.Skip((int)((joined.AddedStart + 1) * WavePeaks.PerSecond)).Take(WavePeaks.PerSecond).DefaultIfEmpty(0).Max();
            Assert.True(inFirst > 0.01, $"the first clip's mic is heard ({inFirst})");
            Assert.True(inAdded < 0.005, $"the added clip has no mic: silent ({inAdded})");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void Joining_something_that_is_not_a_clip_leaves_nothing()
    {
        TestFfmpeg.Load();
        string dir = Folder(), bad = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".mp4");
        try
        {
            File.WriteAllText(bad, "not a clip");
            bool threw = false;
            try
            {
                ClipJoiner.Join(Share("clip-h264.mp4"), bad, dir, null, CancellationToken.None);
            }
            catch (ShareException)
            {
                threw = true;
            }
            Assert.True(threw, "it says so");
            Assert.Equal(0, Directory.GetFiles(dir).Length, "nothing left");
        }
        finally
        {
            File.Delete(bad);
            Directory.Delete(dir, true);
        }
    }
}
