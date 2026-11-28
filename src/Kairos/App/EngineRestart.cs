namespace Kairos.App;

/// <summary>What a look at the graphics card's device says (<see cref="EngineRestart.Check"/>).</summary>
public enum RestartCheck
{
    /// <summary>Too soon after the start to ask, or the device works.</summary>
    Wait,
    /// <summary>Lost after it worked: start again on a new device.</summary>
    Restart,
    /// <summary>Lost before it was ever seen working since a restart: left for now (no restart a minute for ever).</summary>
    LeftLost,
}

/// <summary>What the window thread's watcher does (<see cref="EngineRestart.Watch"/>).</summary>
public enum StuckAction { None, Restart, EndProcess }

/// <summary>
/// Kairos starting again by itself after its graphics card's device was lost (<see cref="Engine.GraphicsDevice"/>), as
/// OBS rebuilds its own: the new engine is started with "--background --after &lt;old pid&gt;" (and "--paused" when the
/// user had paused the replay), waits for the old one to let go of its lock, and carries on as it was.
/// </summary>
public static class EngineRestart
{
    /// <summary>A device lost this soon after a start is not asked about yet.</summary>
    static readonly TimeSpan MinimumRun = TimeSpan.FromMinutes(1);

    /// <summary>A restarted engine whose device was lost before it ever worked starts again after this long all the same.</summary>
    static readonly TimeSpan RetryLostAfter = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Whether to start again: <paramref name="lost"/> is asked only once Kairos has run a minute (it takes libobs's
    /// graphics lock). <paramref name="worked"/>: the device was seen working past that minute; a start of its own begins
    /// with it true, a restart with it false, so a device lost at every start is restarted every 10 minutes, not every
    /// minute (and a second driver reset right after a restart is still mended).
    /// </summary>
    public static RestartCheck Check(Func<bool> lost, TimeSpan ranFor, ref bool worked)
    {
        if (ranFor < MinimumRun)
            return RestartCheck.Wait;
        if (!lost())
        {
            worked = true;
            return RestartCheck.Wait;
        }
        return worked || ranFor >= RetryLostAfter ? RestartCheck.Restart : RestartCheck.LeftLost;
    }

    /// <summary>The window thread gave no tick for this long: it is stuck, not busy (the longest start measured is about 20 s).</summary>
    static readonly TimeSpan StuckAfter = TimeSpan.FromSeconds(90);

    /// <summary>
    /// Leaving takes well under this, unless a clip is being written (its writer is waited for: 60 s for each replay); the
    /// engine replacing this one waits for its lock for longer (<see cref="TakeOver"/>).
    /// </summary>
    static readonly TimeSpan LeavingLimit = TimeSpan.FromMinutes(2);

    /// <summary>Leaving a lost device (no clip is being written then: <see cref="EngineApp"/>): a hang only keeps the replay off longer.</summary>
    static readonly TimeSpan LeavingLostLimit = TimeSpan.FromSeconds(20);

    /// <summary>
    /// After a driver reset NVIDIA's encoder test fails for some seconds, and libobs then leaves its encoders out for the whole
    /// run: measured on a real reset, a start 1 s after it recorded on the CPU at 1080p30, one 7 s after it on the card.
    /// </summary>
    static readonly TimeSpan DriverSettles = TimeSpan.FromSeconds(15);

    /// <summary>
    /// What to do about the window thread: a <paramref name="leaving"/> that hangs ends the process; a stuck thread starts a
    /// new engine, after a minute's run (10 for an engine that is itself a restart, as <see cref="Check"/>: no restart a minute for ever).
    /// </summary>
    public static StuckAction Watch(TimeSpan sinceTick, TimeSpan? leaving, TimeSpan ranFor, bool restarted, bool deviceLost = false)
    {
        if (leaving is { } left)
            return left >= (deviceLost ? LeavingLostLimit : LeavingLimit) ? StuckAction.EndProcess : StuckAction.None;
        return sinceTick >= StuckAfter && ranFor >= (restarted ? RetryLostAfter : MinimumRun) ? StuckAction.Restart : StuckAction.None;
    }

    /// <summary>
    /// The arguments of the engine that replaces this one (whose pid it waits for), with the failed starts before it;
    /// <paramref name="settle"/> false: no wait for the graphics driver (the user's Restart, not a driver reset).
    /// </summary>
    /// <param name="picturesStopped">The new engine replaces one whose replay got no pictures (<see cref="PictureRestarts"/>).</param>
    /// <param name="crashed">The old engine crashed (<see cref="CrashGuard"/>): one still there after the wait is ended, not waited for.</param>
    public static string Arguments(int pid, bool paused, int tries = 0, bool settle = true, bool picturesStopped = false, bool crashed = false) =>
        $"--background --after {pid}" + (paused ? " --paused" : "") + (tries > 0 ? $" --tries {tries}" : "") + (settle ? "" : " --no-settle")
        + (picturesStopped ? " --pictures-stopped" : "") + (crashed ? " --crashed" : "");

    /// <summary>The engine this start replaces crashed ("--crashed").</summary>
    public static bool Crashed(string[] args) => Array.IndexOf(args, "--crashed") >= 0;

    /// <summary>
    /// Ends the engine this start replaces when it is still there (frozen while writing its crash dump, or hung while
    /// leaving past every wait): it holds the engine's lock, and no Kairos could start until the PC restarted. Only a
    /// process of this program's name that started before this one (never another program that got its number since).
    /// </summary>
    public static void EndOld(string[] args)
    {
        if (AfterPid(args) is not { } pid)
            return;
        try
        {
            using var old = System.Diagnostics.Process.GetProcessById(pid);
            using var self = System.Diagnostics.Process.GetCurrentProcess();
            if (!old.ProcessName.Equals(self.ProcessName, StringComparison.OrdinalIgnoreCase) || old.StartTime >= self.StartTime)
                return;
            old.Kill();
            old.WaitForExit(5000);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            // already gone, or not ours to end
        }
    }

    /// <summary>The engine this start replaces got no pictures for its replay ("--pictures-stopped").</summary>
    public static bool PicturesStopped(string[] args) => Array.IndexOf(args, "--pictures-stopped") >= 0;

    /// <summary>The failed starts before this engine ("--tries &lt;n&gt;"): its next one waits longer.</summary>
    public static int Tries(string[] args) =>
        Array.IndexOf(args, "--tries") is var at and >= 0 && at + 1 < args.Length && int.TryParse(args[at + 1], out int n) && n > 0 ? n : 0;

    /// <summary>The wait before a failed start is tried again: 3 s, 15 s, a minute, then every 5 minutes.</summary>
    public static TimeSpan RetryDelay(int failures) => failures switch
    {
        <= 0 => TimeSpan.FromSeconds(3),
        1 => TimeSpan.FromSeconds(15),
        2 => TimeSpan.FromMinutes(1),
        _ => TimeSpan.FromMinutes(5),
    };

    /// <summary>The engine this start replaces ("--after &lt;pid&gt;"), or null.</summary>
    public static int? AfterPid(string[] args) =>
        Array.IndexOf(args, "--after") is var at and >= 0 && at + 1 < args.Length && int.TryParse(args[at + 1], out int pid) ? pid : null;

    /// <summary>The engine this start replaces had the replay paused by the user ("--paused").</summary>
    public static bool Paused(string[] args) => Array.IndexOf(args, "--paused") >= 0;

    /// <summary>
    /// Waits (30 s at most) for the engine this start replaces to end, then for the graphics driver to settle (not after
    /// "--no-settle").
    /// </summary>
    public static void WaitForOld(string[] args)
    {
        if (AfterPid(args) is not { } pid)
            return;
        try
        {
            using var old = System.Diagnostics.Process.GetProcessById(pid);
            if (!old.WaitForExit(30_000) && Crashed(args))
                EndOld(args); // a crashed engine has nothing left to finish
        }
        catch (ArgumentException)
        {
            // already gone
        }
        if (Array.IndexOf(args, "--no-settle") < 0)
            Thread.Sleep(DriverSettles);
    }

    /// <summary>
    /// A restart that found the engine lock still held (the old engine still letting go, a clip still being written)
    /// waits for it, 3 minutes at most, instead of leaving no Kairos at all; whether it got the lock.
    /// </summary>
    public static bool TakeOver(Mutex engineLock, TimeSpan? wait = null)
    {
        try
        {
            return engineLock.WaitOne(wait ?? TimeSpan.FromMinutes(3));
        }
        catch (AbandonedMutexException)
        {
            return true; // the old engine ended without letting go: the lock is this one's now
        }
    }
}

/// <summary>What to do about a replay whose pictures stopped (<see cref="PictureRestarts"/>).</summary>
public enum PictureAction
{
    /// <summary>Nothing now: it was said, and the next try is not due.</summary>
    None,
    /// <summary>Build the pipeline again.</summary>
    Rebuild,
    /// <summary>Start a new engine (a new libobs, a new graphics device).</summary>
    NewEngine,
    /// <summary>Say it to the user, once: nothing Kairos can do brought the pictures back.</summary>
    Tell,
}

/// <summary>
/// The steps for a replay that gets no pictures (the encoder froze, a driver fault): three rebuilds, then one new
/// engine, then the user is told and a rebuild is tried every five minutes. Half an hour of pictures forgives it all,
/// so an engine that runs for weeks answers a stop next month like a first one. Never left as it is: a replay that
/// looks on and saves nothing is the one failure a recorder may not have.
/// </summary>
/// <param name="spent">This engine is the new one of <see cref="PictureAction.NewEngine"/>: a stop in it is told at once.</param>
public sealed class PictureRestarts(bool spent = false)
{
    public const int Rebuilds = 3;
    static readonly TimeSpan Forgiven = TimeSpan.FromMinutes(30);
    static readonly TimeSpan TriedAgainEvery = TimeSpan.FromMinutes(5);

    int _stops = spent ? Rebuilds + 1 : 0;
    bool _told;
    DateTime? _healthySince;
    DateTime _nextTry;

    /// <summary>Told and not mended: the replay counts as not running (the tray, the Status page, a save's toast).</summary>
    public bool Dead { get; private set; }

    /// <summary>The pictures stopped (asked again only after pictures came, or ten seconds later): the step to take.</summary>
    public PictureAction Next(DateTime now)
    {
        _healthySince = null;
        _stops++;
        if (_stops <= Rebuilds)
            return PictureAction.Rebuild;
        if (_stops == Rebuilds + 1)
            return PictureAction.NewEngine;
        Dead = true;
        if (!_told)
        {
            _told = true;
            _nextTry = now + TriedAgainEvery;
            return PictureAction.Tell;
        }
        if (now < _nextTry)
            return PictureAction.None;
        _nextTry = now + TriedAgainEvery;
        return PictureAction.Rebuild;
    }

    /// <summary>A new picture reached the replay.</summary>
    public void Healthy(DateTime now)
    {
        Dead = false;
        _healthySince ??= now;
        if (now - _healthySince < Forgiven)
            return;
        _stops = 0;
        _told = false;
    }
}
