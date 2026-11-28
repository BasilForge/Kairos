using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Vortice.DXGI;

namespace Kairos.Ui;

/// <summary>
/// One tick per refresh of the screen the window is on, on the window's thread, while a clip plays and a picture is due
/// (ten a second while none is). WPF's own tick
/// (CompositionTarget.Rendering) comes in clumps: on a 1440p60 clip only 7% of the pictures reached Windows in their turn,
/// two together and then a long gap, which reads as fewer frames than a real player shows. Waiting for the refresh
/// itself keeps them even, and needs no fine timer.
/// </summary>
internal sealed class ScreenPace : IDisposable
{
    /// <summary>Between ticks when there is no refresh to wait for (a remote session, a screen asleep).</summary>
    const int WithoutRefreshMs = 4;

    /// <summary>How often it looks whether the window moved to another screen, was minimized, or the screens changed.</summary>
    const int LookEveryMs = 100;

    /// <summary>The longest time between two ticks while nothing is due: the clock, the end and a failure still go on.</summary>
    const int HeartbeatMs = 100;

    readonly Action _tick;
    readonly Func<bool>? _due;
    readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    readonly IntPtr _window;
    volatile bool _stop;
    int _queued;
    long _lastPosted;

    /// <param name="tick">Runs on the thread that made this.</param>
    /// <param name="due">Asked on this pace's own thread at each refresh: false when a tick would find nothing to show, and
    /// none is sent to the window's thread then (one every <see cref="HeartbeatMs"/> still is). Null: every refresh ticks.</param>
    public ScreenPace(Action tick, Func<bool>? due = null)
    {
        _tick = tick;
        _due = due;
        // No window (tests, nothing shown yet, or the app's windows on another thread): the primary screen.
        var app = Application.Current;
        var windows = app != null && app.Dispatcher.CheckAccess() ? app.Windows.OfType<Window>().ToList() : [];
        var window = windows.FirstOrDefault(w => w.IsActive) ?? windows.FirstOrDefault();
        _window = window == null ? IntPtr.Zero : new WindowInteropHelper(window).Handle;
        new Thread(Run) { IsBackground = true, Priority = ThreadPriority.AboveNormal, Name = "Kairos screen pace" }.Start();
    }

    void Run()
    {
        IDXGIFactory1? factory = NewFactory();
        IDXGIOutput? output = null;
        IntPtr monitor = IntPtr.Zero;
        bool fineTimer = false;
        long nextLook = 0;
        Action tick = OnTick;
        while (!_stop)
        {
            if (Environment.TickCount64 >= nextLook)
            {
                nextLook = Environment.TickCount64 + LookEveryMs;
                // Minimized: nobody sees it, so no drawing and no decoding; the sound goes on and the player catches up when it comes back.
                if (IsIconic(_window))
                {
                    nextLook = 0;
                    Thread.Sleep(50);
                    continue;
                }
                IntPtr now = MonitorFromWindow(_window, 1 /* MONITOR_DEFAULTTOPRIMARY */);
                // The screens changed: this factory only knows the old ones.
                if (factory != null && !factory.IsCurrent)
                {
                    factory.Dispose();
                    factory = NewFactory();
                    monitor = IntPtr.Zero;
                }
                if (now != monitor && factory != null)
                {
                    output?.Dispose();
                    output = OutputOn(factory, now);
                    monitor = now;
                }
            }
            long before = Stopwatch.GetTimestamp();
            // A screen asleep answers at once rather than at its refresh, and it would be asked as fast as it answers.
            if (!WaitForRefresh(output) || Stopwatch.GetElapsedTime(before).TotalMilliseconds < 1)
            {
                if (!fineTimer)
                    fineTimer = timeBeginPeriod(1) == 0;
                Thread.Sleep(WithoutRefreshMs);
            }
            // One at a time: a busy window's thread catches up with the next refresh, not with a queue of them. And only with
            // something to show: most refreshes of a fast screen have no new picture, and each tick goes before all else there.
            if (Volatile.Read(ref _queued) == 0 && Wanted() && Interlocked.Exchange(ref _queued, 1) == 0)
            {
                _lastPosted = Environment.TickCount64;
                _dispatcher.BeginInvoke(DispatcherPriority.Send, tick);
            }
        }
        if (fineTimer)
            timeEndPeriod(1);
        output?.Dispose();
        factory?.Dispose();
    }

    /// <summary>A tick has something to do: a picture due, or the heartbeat.</summary>
    bool Wanted()
    {
        if (_due == null || Environment.TickCount64 - _lastPosted >= HeartbeatMs)
            return true;
        try
        {
            return _due();
        }
        catch (Exception)
        {
            return true; // asked on this thread, it must never end the app: the tick itself finds out what is wrong
        }
    }

    void OnTick()
    {
        try
        {
            if (!_stop)
                _tick();
        }
        finally
        {
            // Only now: a refresh that came during a long tick queues nothing, so drawing and the input get their turn before the next.
            Volatile.Write(ref _queued, 0);
        }
    }

    static IDXGIFactory1? NewFactory()
    {
        try
        {
            return DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        }
        catch (Exception e) when (e is COMException or DllNotFoundException or SharpGen.Runtime.SharpGenException)
        {
            return null; // ticks by the clock
        }
    }

    static bool WaitForRefresh(IDXGIOutput? output)
    {
        try
        {
            if (output == null)
                return false;
            output.WaitForVBlank();
            return true;
        }
        catch (Exception e) when (e is COMException or SharpGen.Runtime.SharpGenException)
        {
            return false; // the screen was unplugged or the card reset: the next look finds it again, or the clock goes on
        }
    }

    /// <summary>That screen on whichever card drives it, or null.</summary>
    static IDXGIOutput? OutputOn(IDXGIFactory1 factory, IntPtr monitor)
    {
        try
        {
            for (uint a = 0; factory.EnumAdapters1(a, out var adapter).Success; a++)
                using (adapter)
                    for (uint o = 0; adapter.EnumOutputs(o, out var output).Success; o++)
                    {
                        if (output.Description.Monitor == monitor)
                            return output;
                        output.Dispose();
                    }
        }
        catch (Exception e) when (e is COMException or SharpGen.Runtime.SharpGenException)
        {
            // Ticks by the clock.
        }
        return null;
    }

    /// <summary>Stops ticking; the thread ends by itself at the next refresh (never waited for: it may be queuing a tick here).</summary>
    public void Dispose() => _stop = true;

    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr window);
    [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint milliseconds);
    [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint milliseconds);
}
