using System.Diagnostics;
using Kairos.Engine.Filters;
using Kairos.Engine.Trophies;
using Microsoft.Win32;

namespace Kairos.App;

/// <summary>
/// The engine's side of trophy notifications: while they are on, it looks every two seconds at which game Steam says is
/// running (its RunningAppID), finds that game's process in the game's install folder, and starts the trophy helper
/// (<see cref="TrophyHelper"/>) beside it, once per game process; each unlock the helper reports is raised on the
/// engine's thread. The helper ends with the game; turned off, it is stopped at once.
/// </summary>
public sealed class TrophyWatcher : IDisposable
{
    readonly Action<Action> _post;
    readonly Func<uint> _runningApp;
    readonly Func<uint, (string Name, string Folder)?> _app;
    readonly Func<string, int?> _gameProcess;
    readonly Func<uint, int, ProcessStartInfo> _helperStart;
    readonly object _gate = new();
    System.Threading.Timer? _timer;
    Process? _helper;
    uint _helperApp;
    /// <summary>
    /// The app and game process the helper was last started for: never again for the same ones (it ends only with the
    /// game, so one that ended while the game runs could not read it, and would fail again).
    /// </summary>
    (uint App, int Pid) _started;

    /// <summary>An unlock (with the game's name), on the engine's thread.</summary>
    public event Action<TrophyLine, string>? Unlocked;

    /// <param name="post">Runs an action on the engine's thread.</param>
    /// <param name="runningApp">Tests: the app Steam says runs (0: none).</param>
    /// <param name="app">Tests: an app's name and install folder.</param>
    /// <param name="gameProcess">Tests: a running process inside a folder.</param>
    /// <param name="helper">Tests: the helper's program and arguments for an app and a game process.</param>
    /// <param name="now">Tests: the clock.</param>
    public TrophyWatcher(Action<Action> post, Func<uint>? runningApp = null, Func<uint, (string, string)?>? app = null, Func<string, int?>? gameProcess = null,
        Func<uint, int, ProcessStartInfo>? helper = null, Func<DateTime>? now = null)
    {
        _post = post;
        _now = now ?? (() => DateTime.UtcNow);
        _runningApp = runningApp ?? RunningApp;
        _app = app ?? (id => GameLibrary.SteamApp(id));
        _gameProcess = gameProcess ?? ProcessIn;
        _helperStart = helper ?? ((id, pid) => new ProcessStartInfo(Environment.ProcessPath!, $"--trophies {id} {pid}"));
    }

    public bool On => _timer != null;

    /// <summary>How long a game's unlocks make no trophy after the settings window said it changes them (<see cref="Quiet"/>).</summary>
    public const int QuietSeconds = 30;
    readonly Func<DateTime> _now;
    readonly Dictionary<uint, DateTime> _quietUntil = [];

    /// <summary>The settings window changes <paramref name="app"/>'s achievements itself: those are not earned, no trophy.</summary>
    public void Quiet(uint app)
    {
        lock (_gate)
            _quietUntil[app] = _now().AddSeconds(QuietSeconds);
    }

    internal bool Quieted(uint app)
    {
        lock (_gate)
            return _quietUntil.TryGetValue(app, out var until) && _now() < until;
    }

    /// <summary>How many helpers were started (tests).</summary>
    internal int Starts { get; private set; }

    public void Configure(bool on)
    {
        if (on == On)
            return;
        if (on)
            _timer = new System.Threading.Timer(_ => Look(), null, 0, 2000);
        else
        {
            _timer?.Dispose();
            _timer = null;
            StopHelper();
            lock (_gate)
                _started = default; // on again during the same game: it is read again
        }
    }

    static uint RunningApp() =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "RunningAppID", 0) is int id && id > 0 ? (uint)id : 0;

    /// <summary>One look: a helper for the game Steam runs, unless one was already started for that game's process.</summary>
    internal void Look()
    {
        try
        {
            lock (_gate)
            {
                uint app = _runningApp();
                if (app == 0 || _timer == null || (_helper is { HasExited: false } && _helperApp == app))
                    return;
                // Its helper ended while that game process runs (no achievements, Steam said no): nothing to look for until it ends
                if (_started.App == app && Engine.Trophies.TrophyHelper.Alive(_started.Pid))
                    return;
                if (_app(app) is not var (name, folder) || _gameProcess(folder) is not int pid || _started == (app, pid))
                    return;
                Start(app, pid, name);
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // On a timer, where a throw ends the engine: Steam's own files can be anything (a broken appmanifest's path).
            Engine.ObsLog.Warn($"trophies: {e.GetType().Name}: {e.Message}");
        }
    }

    void Start(uint app, int pid, string name)
    {
        StopHelper();
        _started = (app, pid);
        var start = _helperStart(app, pid);
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.RedirectStandardOutput = true;
        start.StandardOutputEncoding = System.Text.Encoding.UTF8;
        var helper = Process.Start(start)!;
        try { helper.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        (_helper, _helperApp) = (helper, app);
        Starts++;
        Engine.ObsLog.Info($"trophies: watching {name} ({app})");
        helper.OutputDataReceived += (_, e) =>
        {
            if (TrophyLine.Parse(e.Data) is not { } line)
                return;
            if (line.Error != null)
                Engine.ObsLog.Warn($"trophies: {name}: {line.Error}");
            else if (line.IsUnlock) // judged on the engine's thread: after a quiet the window sent just before, still on its way
                _post(() =>
                {
                    if (Quieted(app))
                    {
                        Quiet(app); // a big "unlock all" keeps sending past the first 30 s: quiet while its lines keep coming
                        Engine.ObsLog.Info($"trophies: {name}: an unlock made in Kairos's window, no trophy");
                    }
                    else
                        Unlocked?.Invoke(line, name);
                });
            else
                Engine.ObsLog.Info($"trophies: {name} has {line.Have} of {line.Total}");
        };
        helper.BeginOutputReadLine();
    }

    void StopHelper()
    {
        Process? helper;
        lock (_gate)
            (helper, _helper) = (_helper, null);
        if (helper == null)
            return;
        try
        {
            if (!helper.HasExited)
                helper.Kill();
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
        helper.Dispose();
    }

    /// <summary>A running process whose program is inside <paramref name="folder"/> (the game Steam started), or null.</summary>
    internal static int? ProcessIn(string folder)
    {
        string inside = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
        int? found = null;
        ProcessList.Any((pid, _) =>
        {
            if (ForegroundApp.ImagePath((int)pid) is { } path && path.StartsWith(inside, StringComparison.OrdinalIgnoreCase)
                && !IsCrashReporter(path))
                found = (int)pid;
            return found != null;
        });
        return found;
    }

    /// <summary>
    /// A game's crash reporter, beside it in its folder (never the game itself): told by its file's name, so a game named
    /// Crash (Crash Bandicoot's folder and program) is still found.
    /// </summary>
    internal static bool IsCrashReporter(string path) =>
        System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileNameWithoutExtension(path), "crash(handler|report|pad|sender)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    public void Dispose() => Configure(false);
}
