using Kairos.App;
using Kairos.Engine;

namespace Kairos.Tests;

public static class GraphicsLossTests
{
    /// <summary>
    /// Kairos starting again after its graphics card's device was lost waits for the old engine to let go of its lock:
    /// "--background --after &lt;pid&gt;"; any other start waits for nothing.
    /// </summary>
    [Test]
    public static void A_restart_waits_for_the_engine_it_replaces()
    {
        Assert.Equal(1234, EngineRestart.AfterPid(["--background", "--after", "1234"]), "the old engine's process");
        Assert.Equal(null, EngineRestart.AfterPid(["--background"]), "a start with Windows");
        Assert.Equal(null, EngineRestart.AfterPid(["--background", "--after"]), "no number");
        Assert.Equal(null, EngineRestart.AfterPid([]), "a plain start");
    }

    /// <summary>
    /// A lost device restarts Kairos once it has run a minute. An engine that is itself such a restart starts again only
    /// after its device was seen working past its first minute: one lost at every start is left as it is (no restart a
    /// minute for ever: it is tried again after 10 minutes).
    /// </summary>
    [Test]
    public static void A_lost_device_restarts_only_after_a_minute()
    {
        bool worked = true; // a start of its own (with Windows, from the menu)
        Assert.Equal(RestartCheck.Restart, EngineRestart.Check(() => true, TimeSpan.FromMinutes(5), ref worked), "lost while playing: start again");
        Assert.Equal(RestartCheck.Wait, EngineRestart.Check(() => throw new Exception("asked too soon"), TimeSpan.FromSeconds(20), ref worked),
            "right after a start: left, and the device is not even asked");
        Assert.Equal(RestartCheck.Wait, EngineRestart.Check(() => false, TimeSpan.FromHours(1), ref worked), "a working device");

        bool again = false; // a start that replaced a lost engine
        Assert.Equal(RestartCheck.LeftLost, EngineRestart.Check(() => true, TimeSpan.FromSeconds(61), ref again),
            "lost again before it worked: left as it is");
        Assert.Equal(RestartCheck.LeftLost, EngineRestart.Check(() => true, TimeSpan.FromMinutes(9), ref again), "and stays left a while");
        Assert.Equal(RestartCheck.Restart, EngineRestart.Check(() => true, TimeSpan.FromMinutes(10), ref again), "10 minutes on: tried again");
        bool fine = false;
        Assert.Equal(RestartCheck.Wait, EngineRestart.Check(() => false, TimeSpan.FromSeconds(61), ref fine), "working after its first minute");
        Assert.Equal(RestartCheck.Restart, EngineRestart.Check(() => true, TimeSpan.FromMinutes(30), ref fine), "then lost: start again");
    }

    /// <summary>The engine that replaces a lost one is told whose lock to wait for, and keeps the user's pause.</summary>
    [Test]
    public static void A_restart_keeps_the_users_pause()
    {
        Assert.Equal("--background --after 1234 --paused", EngineRestart.Arguments(1234, paused: true), "paused");
        Assert.Equal("--background --after 1234", EngineRestart.Arguments(1234, paused: false), "recording");
        string[] args = ["--background", "--after", "1234", "--paused"];
        Assert.True(EngineRestart.Paused(args) && EngineRestart.AfterPid(args) == 1234, "read back");
        Assert.True(!EngineRestart.Paused(["--background"]), "a start with Windows: not paused");
    }

    /// <summary>The Status page's Restart Kairos: nothing was reset, so the new engine skips the 15 s wait for the driver.</summary>
    [Test]
    public static void A_restart_from_the_window_skips_the_driver_wait()
    {
        Assert.Equal("--background --after 1234 --paused --no-settle", EngineRestart.Arguments(1234, paused: true, settle: false), "the window's restart");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        EngineRestart.WaitForOld(["--background", "--after", "-1", "--no-settle"]); // no such engine: gone already
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"no driver wait ({clock.Elapsed})");
    }

    /// <summary>
    /// REALTIME only where the graphics card's hardware scheduling is off: with it on, NVIDIA's driver can hang at REALTIME
    /// (Sunshine's notes; a 1.1.2 PC lost its graphics device in a DX12 game, 2026-10-25), so HIGH there, as OBS and
    /// Sunshine run; libobs's own class where REALTIME froze the encoder, or on Intel graphics.
    /// </summary>
    [Test]
    public static void Realtime_only_without_hardware_scheduling()
    {
        Assert.Equal(GpuPriority.ClassRealtime, GpuPriority.WantedClass(realtime: true, intel: false, hardwareScheduling: false, libobs: GpuPriority.ClassNormal),
            "scheduling off: REALTIME");
        Assert.Equal(GpuPriority.ClassHigh, GpuPriority.WantedClass(realtime: true, intel: false, hardwareScheduling: true, libobs: GpuPriority.ClassHigh),
            "scheduling on, libobs at HIGH: HIGH");
        Assert.Equal(GpuPriority.ClassHigh, GpuPriority.WantedClass(realtime: true, intel: false, hardwareScheduling: true, libobs: GpuPriority.ClassNormal),
            "scheduling on, libobs could set none: HIGH");
        Assert.Equal(GpuPriority.ClassNormal, GpuPriority.WantedClass(realtime: false, intel: false, hardwareScheduling: false, libobs: GpuPriority.ClassNormal),
            "REALTIME froze the encoder here: libobs's own");
        Assert.Equal(GpuPriority.ClassNormal, GpuPriority.WantedClass(realtime: true, intel: true, hardwareScheduling: false, libobs: GpuPriority.ClassNormal),
            "Intel: left as it is");
    }

    /// <summary>Without libobs started there is no device to look at: never lost.</summary>
    [Test]
    public static void No_device_is_never_lost()
    {
        Assert.True(!GraphicsDevice.Lost(), "libobs not started");
    }

    [Test]
    public static void A_recording_stops_before_its_disk_is_full()
    {
        Assert.True(SaveWatch.RecordingMustStop(0) && SaveWatch.RecordingMustStop((1L << 30) - 1), "under a gigabyte");
        Assert.True(!SaveWatch.RecordingMustStop(1L << 30) && !SaveWatch.RecordingMustStop(-1), "enough, or unknown (a network disk)");
    }

    [Test]
    public static void A_stuck_window_thread_starts_Kairos_again_and_a_stuck_exit_ends_it()
    {
        TimeSpan S(int seconds) => TimeSpan.FromSeconds(seconds);
        Assert.Equal(StuckAction.None, EngineRestart.Watch(S(30), null, S(600), false), "a busy thread");
        Assert.Equal(StuckAction.Restart, EngineRestart.Watch(S(90), null, S(600), false), "stuck");
        Assert.Equal(StuckAction.None, EngineRestart.Watch(S(90), null, S(50), false), "too soon after the start");
        Assert.Equal(StuckAction.None, EngineRestart.Watch(S(90), null, S(300), true), "a restart: not every minute");
        Assert.Equal(StuckAction.Restart, EngineRestart.Watch(S(90), null, S(600), true), "a restart, ten minutes on");
        Assert.Equal(StuckAction.None, EngineRestart.Watch(S(90), S(10), S(600), false), "leaving: no restart");
        Assert.Equal(StuckAction.None, EngineRestart.Watch(S(90), S(70), S(600), false), "leaving with a clip being written: it finishes");
        Assert.Equal(StuckAction.EndProcess, EngineRestart.Watch(S(90), S(120), S(600), false), "leaving that hangs: the process ends");
        Assert.Equal(StuckAction.EndProcess, EngineRestart.Watch(S(90), S(20), S(600), false, deviceLost: true), "a lost device: no clip to wait for");
    }
}
