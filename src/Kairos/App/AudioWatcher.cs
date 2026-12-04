using Kairos.Engine.Audio;
using Kairos.Settings;

namespace Kairos.App;

/// <summary>What the app in front gives the Game row (who is followed from it: <see cref="GameSound.Follow"/>).</summary>
public static class GameFollow
{
    /// <summary>
    /// The app in front as the Game row's game: one filling its screen that the game capture would hook (a browser's or
    /// the Claude app's full-screen video took the Game row, and their sound left their own rows), or a sure game in a
    /// window once it plays sound (a silent tool from a game library's folder is none); 0 for neither.
    /// </summary>
    /// <param name="frontExe">The front app's exe (no ".exe").</param>
    /// <param name="frontPath">Its program file, or null when it cannot be read (<see cref="Engine.GameDetect.Kind"/>).</param>
    /// <param name="frontClass">Its window's class (Minecraft Java is told by it).</param>
    /// <param name="hasSound">It plays sound, or Other sounds still holds it from when it did.</param>
    public static (uint Filling, uint Windowed) Front(bool fullscreen, uint front, string? frontExe, uint self, string? frontPath = null,
        string? frontClass = null, bool hasSound = false)
    {
        if (front == 0 || front == self || frontExe == null)
            return default;
        var kind = Engine.GameDetect.Kind(frontExe, frontPath, frontClass);
        if (fullscreen)
            return (Engine.GameDetect.MayHook(kind) ? front : 0, 0);
        return (0, kind == Engine.AppKind.Game && hasSound ? front : 0);
    }
}

/// <summary>
/// Separate sources: every 2 s, which processes each row captures (<see cref="AudioPartition"/>), worked out off the
/// window thread and handed to <paramref name="apply"/> on it. Only made for that layout: nothing runs otherwise.
/// </summary>
/// <param name="captured">Apps: the chosen app's window recorded now.</param>
/// <param name="apply">Each row's processes, the named rows heard on a device row instead (row id, device id), the rows
/// whose app plays on another device than Windows' default one, and the apps Other sounds hears or leaves out.</param>
public sealed class AudioWatcher(Func<AppSettings> settings,
    Action<IReadOnlyDictionary<string, uint[]>, IReadOnlyDictionary<string, string>, IReadOnlySet<string>, IReadOnlyList<OtherApp>> apply,
    Func<string?> captured)
    : IDisposable
{
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 2000 };
    (uint Pid, bool Windowed) _followed;

    /// <summary>The front app's program file, read once a process (only the one tick at a time touches it).</summary>
    (uint Pid, string? Path) _frontPath;

    bool _busy;
    /// <summary>What is heard on a device row (only this watcher's ticks, one at a time, touch it).</summary>
    readonly DeviceRowPlayers _onOutputs = new();
    /// <summary>What Other sounds captures, kept while it runs (<see cref="AudioPartition.AssignKeeping"/>; the ticks' alone too).</summary>
    readonly HashSet<uint> _kept = [];
    /// <summary>The game's "audio map" lines in the log (the ticks' alone too).</summary>
    readonly SoundMap _map = new();

    public void Start()
    {
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
        Tick();
    }

    void Tick()
    {
        if (_busy)
            return;
        _busy = true;
        var s = settings();
        var front = GameWatcher.Front(); // cheap, and only right on this thread
        bool fullscreen = front.Fullscreen && !ForegroundApp.IsKairos(); // Kairos's own full-screen player is no game to follow
        string? window = captured();
        uint self = (uint)Environment.ProcessId;
        var following = _followed;
        var ui = SynchronizationContext.Current;
        Task.Run(() =>
        {
            var processes = ProcessList.All();
            var running = processes.Select(p => p.Pid).ToHashSet();
            if (_frontPath.Pid != front.Pid)
                _frontPath = (front.Pid, front.Pid == 0 ? null : ForegroundApp.ImagePath((int)front.Pid));
            var sessions = new List<SoundMap.Session>();
            var (withSound, onRows, byDefault) = CoreAudio.Sound(s.Audio.Sources, sessions);
            // shortcut: the front process's own sound or a direct child's; a game whose sound is deeper in its tree is
            // the Game row's only while it fills its screen
            bool frontHasSound = processes.Any(p => (withSound.Contains(p.Pid) || _kept.Contains(p.Pid)) && (p.Pid == front.Pid || p.Parent == front.Pid));
            var (filling, windowed) = GameFollow.Front(fullscreen, front.Pid, processes.FirstOrDefault(p => p.Pid == front.Pid).Name, self,
                _frontPath.Path, front.Class, frontHasSound);
            (uint Pid, bool Windowed) followed = Chosen(s, processes, window) is { } chosen ? (chosen, false)
                : GameSound.Follow(following, filling, windowed, running.Contains);
            var onOutputs = _onOutputs.Update(onRows?.Playing, onRows?.Idle, onRows?.PlayingElsewhere, onRows?.PlayingOnMain);
            var heardOn = new Dictionary<string, string>();
            var input = new PartitionInput(followed.Pid, s.Audio.Sources, ProcessList.SelfName, onOutputs, s.Audio.LeavesOut);
            var seen = new HashSet<uint>(); // what AssignKeeping looks at, before it changes _kept
            // Each process opened once a tick, though both partitions below ask.
            var started = new Dictionary<uint, long?>();
            var paths = new Dictionary<uint, string?>();
            Func<uint, long?> startedAt = pid => started.TryGetValue(pid, out var at) ? at : started[pid] = ProcessList.StartedAt(pid);
            Func<uint, string?> pathOf = pid => paths.TryGetValue(pid, out var path) ? path : paths[pid] = ForegroundApp.ImagePath((int)pid);
            var assignment = AudioPartition.AssignKeeping(_kept, processes, withSound, input, startedAt, heardOn, pathOf, seen);
            var otherId = s.Audio.Sources.FirstOrDefault(r => r.Kind == AudioSourceKind.OtherSounds)?.Id;
            var otherApps = otherId == null ? [] // no Other sounds row: none it hears, none left out of it
                : OtherApps.List(processes, seen, assignment.GetValueOrDefault(otherId, []),
                    OtherApps.LeftOut(processes, seen, input, assignment, startedAt, pathOf), ProcessList.SelfName);
            if (followed.Pid != 0 && _map.Note(followed.Pid, processes, sessions, assignment, s.Audio.Sources, ProcessList.SelfName,
                    CoreAudio.DefaultRenderId(), CoreAudio.DefaultCallsId()) is { } map)
                Engine.ObsLog.Info(map);
            return (followed, assignment, heardOn, offDefault: RowFallback.OffDefault(assignment, processes, byDefault.OnDefault, byDefault.Elsewhere), otherApps);
        }).ContinueWith(t =>
        {
            ui?.Post(_ =>
            {
                _busy = false;
                if (t.IsCompletedSuccessfully)
                {
                    _followed = t.Result.followed;
                    apply(t.Result.assignment, t.Result.heardOn, t.Result.offDefault, t.Result.otherApps);
                }
                else if (t.Exception is { } e)
                    Engine.ObsLog.Warn($"audio watcher: {e.GetBaseException().Message}");
            }, null);
        });
    }

    /// <summary>The game named outright: the app recorded in Apps mode.</summary>
    static uint? Chosen(AppSettings s, IReadOnlyList<ProcInfo> processes, string? captured)
    {
        if (s.Capture.Mode != CaptureMode.Window || WindowTarget.ExeName(captured) is not { } exe)
            return null;
        return processes.FirstOrDefault(p => p.Name.Equals(exe, StringComparison.OrdinalIgnoreCase)).Pid;
    }

    public void Dispose() => _timer.Dispose();
}
