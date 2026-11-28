namespace Kairos.Tests;

/// <summary>
/// The settings window's lock and its bring-forward event go the moment the window is gone, though its process may take
/// seconds more to end: a click on the icon meanwhile opened nothing (owner, 2026-11-14).
/// </summary>
public static class SettingsInstanceTests
{
    [Test]
    public static void A_closed_window_lets_the_next_one_open_while_its_process_still_ends()
    {
        string id = Guid.NewGuid().ToString("N");
        string lockName = $@"Local\Kairos.Test.{id}", showName = $@"Local\Kairos.Test.{id}.Show";
        using var open = new Ui.SettingsInstance(lockName, showName);
        Assert.True(open.First, "the first window takes the lock");
        int shown = 0;
        open.Listen(() => Interlocked.Increment(ref shown));
        // A start beside it (another thread holds a lock as another process would) brings it forward instead.
        Assert.True(!Second(lockName, showName), "a second start while the window is open is not a window");
        Assert.True(Until(() => Volatile.Read(ref shown) == 1), "the open window was brought forward");

        open.Release(); // the window closed; this process goes on ending
        Assert.True(Until(() => !EventWaitHandle.TryOpenExisting(showName, out var e) || Close(e)),
            $"the engine finds no window to wake (listener {open.ListenerState}, asked {Volatile.Read(ref shown)} times, thread {Thread.CurrentThread.GetApartmentState()} {SynchronizationContext.Current?.GetType().Name})");
        Assert.True(Second(lockName, showName), "the next start is the window, before the old process ends");
    }

    /// <summary>A start of the window on a thread of its own: whether it is the window.</summary>
    static bool Second(string lockName, string showName)
    {
        bool first = false;
        var t = new Thread(() =>
        {
            using var next = new Ui.SettingsInstance(lockName, showName);
            first = next.First;
            if (!first)
                Ui.SettingsInstance.BringForward(showName);
        });
        t.Start();
        t.Join();
        return first;
    }

    static bool Close(EventWaitHandle e)
    {
        e.Dispose();
        return false;
    }

    static bool Until(Func<bool> done)
    {
        for (int i = 0; i < 500 && !done(); i++) // 10 s at most: a thread below normal on a busy PC wakes late
            Thread.Sleep(20);
        return done();
    }
}
