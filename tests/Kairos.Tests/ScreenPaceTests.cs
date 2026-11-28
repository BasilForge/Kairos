using System.Windows.Threading;
using Kairos.Ui;

namespace Kairos.Tests;

/// <summary>The players' tick (2026-11-07: with WPF's own, pictures came in clumps and looked like fewer frames than a real player).</summary>
public static class ScreenPaceTests
{
    static void Pump(double seconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    [Test]
    public static void Ticks_on_the_thread_that_made_it_until_disposed()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                int ticks = 0, owner = Environment.CurrentManagedThreadId;
                bool elsewhere = false;
                var pace = new ScreenPace(() =>
                {
                    ticks++;
                    elsewhere |= Environment.CurrentManagedThreadId != owner;
                });
                Pump(0.3);
                Assert.True(ticks >= 5, $"a refresh, or the clock without one, ticks many times in 0.3 s: {ticks}");
                Assert.True(!elsewhere, "ticks run on the window's thread");
                pace.Dispose();
                int stopped = ticks;
                Pump(0.1);
                Assert.Equal(stopped, ticks, "nothing ticks after it is stopped");
            }
            catch (Exception e)
            {
                failure = e;
            }
            Dispatcher.CurrentDispatcher.InvokeShutdown();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure != null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    /// <summary>The hard case, on a screen as fast as the clip: the clock sits right on "due" and shakes, and a tick is one refresh long.</summary>
    [Test]
    public static void A_60_Hz_screen_shows_each_picture_of_a_60_fps_clip_once()
    {
        var ready = new Queue<double>(Enumerable.Range(0, 700).Select(i => i / 60.0));
        var shake = new Random(7);
        int shown = 0, dropped = 0, empty = 0;
        for (int tick = 0; tick < 600; tick++)
        {
            double clock = tick / 60.0 - 0.004 + (shake.NextDouble() - 0.5) * 0.002;
            var (drop, show) = PreviewPlayer.Choose(ready.Take(12).ToArray(), clock);
            for (int i = 0; i < drop; i++)
                ready.Dequeue();
            dropped += drop;
            if (show)
            {
                ready.Dequeue();
                shown++;
            }
            else
                empty++;
        }
        Assert.Equal(0, dropped, "no picture is lost");
        Assert.True(empty <= 1, $"after one late start every refresh has its picture: {empty} empty, {shown} shown");
    }

    /// <summary>Ticks in <paramref name="seconds"/> on a window's thread, with <paramref name="due"/> asked at each refresh.</summary>
    static int TicksIn(double seconds, Func<bool> due)
    {
        int ticks = 0;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var pace = new ScreenPace(() => ticks++, due);
                Pump(seconds);
                pace.Dispose();
            }
            catch (Exception e)
            {
                failure = e;
            }
            Dispatcher.CurrentDispatcher.InvokeShutdown();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure != null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        return ticks;
    }

    /// <summary>2026-11-09: a 279 Hz screen sent 279 top-priority ticks a second to the window's thread with a 60 fps clip.</summary>
    [Test]
    public static void Without_a_picture_due_it_ticks_ten_times_a_second()
    {
        int ticks = TicksIn(0.5, () => false);
        Assert.True(ticks is >= 3 and <= 7, $"only the heartbeat: {ticks} in 0.5 s");
    }

    [Test]
    public static void With_a_picture_due_it_ticks_every_refresh()
    {
        int ticks = TicksIn(0.5, () => true);
        Assert.True(ticks >= 20, $"each refresh: {ticks} in 0.5 s");
    }

    [Test]
    public static void A_question_that_fails_still_ticks()
    {
        int ticks = TicksIn(0.3, () => throw new InvalidOperationException("gone"));
        Assert.True(ticks >= 5, $"the tick finds out what is wrong: {ticks} in 0.3 s");
    }

    [Test]
    public static void A_picture_is_due_first_at_once_then_on_time()
    {
        Assert.True(PreviewPlayer.PictureDue(5, shownFirst: false, clock: 0), "the first picture shows at once, whatever its time");
        Assert.True(!PreviewPlayer.PictureDue(1, shownFirst: true, clock: 0.9), "a later one waits for its time");
        Assert.True(PreviewPlayer.PictureDue(1, shownFirst: true, clock: 0.997), "a hair early is on time");
        Assert.True(PreviewPlayer.PictureDue(1, shownFirst: true, clock: 1.2), "a late one is due at once");
    }
}
