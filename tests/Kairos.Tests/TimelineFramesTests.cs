using Kairos.Ui.Edit;

namespace Kairos.Tests;

/// <summary>The timeline's pictures: read as they come into view, kept up to a cap, the reader gone when idle.</summary>
public static class TimelineFramesTests
{
    static readonly string Clip = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Share", "clip-h264.mp4");

    static bool WaitFor(Func<bool> done, int ms = 10_000)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!done())
        {
            if (watch.ElapsedMilliseconds > ms)
                return false;
            Thread.Sleep(20);
        }
        return true;
    }

    [Test]
    public static void Wanted_pictures_arrive_and_the_nearest_stands_in()
    {
        TestFfmpeg.Load();
        int arrived = 0;
        using var frames = new TimelineFrames(Clip, 30, () => Interlocked.Increment(ref arrived), idleMs: 300);
        Assert.True(frames.Get(30) is null, "nothing read yet");
        frames.Want([(30, true), (60, false)], middle: 30);
        Assert.True(WaitFor(() => frames.Count == 2), $"both pictures arrive ({frames.Count})");
        Assert.True(arrived >= 2, "each one told");
        Assert.Equal(120, frames.Get(30)!.PixelWidth, "120 px wide");
        Assert.True(ReferenceEquals(frames.Get(32), frames.Get(30)), "a frame not read yet: the nearest one read");
        Assert.True(ReferenceEquals(frames.Get(50), frames.Get(60)), "nearer the later one");
        Assert.True(WaitFor(() => !frames.Running, 3000), "idle, the reader ends and frees its decoder");
        frames.Want([(15, true)], middle: 15);
        Assert.True(WaitFor(() => frames.Count == 3), "a new wish starts it again");
    }

    [Test]
    public static void The_cache_keeps_at_most_its_cap()
    {
        TestFfmpeg.Load();
        using var frames = new TimelineFrames(Clip, 30, () => { }, cap: 3, idleMs: 300);
        frames.Want([(0, false), (15, true), (30, true), (45, true), (60, true)], middle: 0);
        Assert.True(WaitFor(() => !frames.Running), "all read");
        Assert.Equal(3, frames.Count, "the oldest ones went");
    }

    [Test]
    public static void Keys_snap_to_key_frames_when_a_slot_is_a_second_or_more()
    {
        Assert.Equal((61L, true), TimelineFrames.KeyFor(1.02, 0.5, 60), "under a second a slot: its exact frame");
        Assert.Equal((60L, false), TimelineFrames.KeyFor(1.7, 1, 60), "a second a slot: the key frame before it");
        Assert.Equal((240L, false), TimelineFrames.KeyFor(5.9, 3, 60), "three seconds a slot: steps of two seconds");
        Assert.Equal(TimelineFrames.KeyFor(4.1, 2.5, 60), TimelineFrames.KeyFor(5.9, 3.5, 60), "nearby zooms ask for the same picture");
        Assert.Equal((30L, true), TimelineFrames.KeyFor(0.5, 0.2, 0), "no rate known: 60 a second");
    }

    [Test]
    public static void A_clip_that_cannot_be_read_shows_plain()
    {
        TestFfmpeg.Load();
        using var frames = new TimelineFrames(Path.Combine(AppContext.BaseDirectory, "Fixtures", "no-such-clip.mp4"), 30, () => { }, idleMs: 300);
        frames.Want([(0, false)], middle: 0);
        Assert.True(WaitFor(() => !frames.Running), "the reader stops");
        Assert.Equal(0, frames.Count, "no pictures");
    }
}
