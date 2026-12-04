using System.Diagnostics;
using System.Text.Json;
using System.Windows.Forms;
using Kairos.Engine;
using Kairos.Engine.Updates;
using Kairos.Engine.Voice;
using Kairos.Settings;
using Microsoft.Win32;

namespace Kairos.App;

/// <summary>The always-on background process: libobs pipeline, tray, hotkeys and the IPC server.</summary>
public sealed partial class EngineApp : ApplicationContext
{
    static readonly string ExePath = Environment.ProcessPath!;

    readonly Control _ui = new();
    readonly TrayController _tray = new();
    readonly HotkeyWatcher _hotkeys;
    readonly SaveToast _toast = new();
    readonly ClipIndex _clipIndex = new(ClipIndex.DefaultPath);
    readonly VoiceTrigger _voice = new(SpeechModels.DefaultDirectory, Path.Combine(SettingsStore.AppDataDir, "voice"));
    /// <summary>
    /// The clip being written: its length, whether a voice asked for it, its app and its place as the save was asked
    /// for (the disk writes it there itself). Set only once its save started: a second press meanwhile changes none of it.
    /// </summary>
    /// <param name="AskedUtc">When it was asked for: the clip ends then (its marks are placed from it).</param>
    /// <param name="Length">A save of another length (its own key): no camera file. 0: the replay's own.</param>
    /// <param name="Keep">Such a save from a replay in RAM: the seconds kept from the whole replay that comes. 0: all of it.</param>
    /// <param name="Trail">Where the pointer was over the clip's seconds, taken when it was asked (a save asked next has its own).</param>
    sealed record PendingSave(int Seconds, bool ByVoice, string? App, string? Target, DateTime AskedUtc = default, int Length = 0, int Keep = 0,
        IReadOnlyList<(double BeforeEnd, double X, double Y)>? Trail = null);
    PendingSave _pendingSave = new(0, false, null, null);
    readonly ClipMarks _marks = new(ClipMarks.DefaultPath);
    readonly MarkLog _markLog = new();
    /// <summary>The marks in the recording running now, as seconds into it.</summary>
    readonly List<double> _recordMarks = [];
    /// <summary>Where the pointer was while the replay ran (the editor's zoom can follow it); the last save's part of it.</summary>
    readonly Engine.CursorTrail _cursor = new();
    /// <summary>Smart Save: the save (its <see cref="CapturePipeline.SaveNumber"/>) whose clip ends with the phrase, and its seconds, cut before anything else touches it.</summary>
    (long Save, double Seconds)? _pendingCut;
    /// <summary>The newest clip saved in this session, until it is deleted from the tray.</summary>
    string? _undoClip;
    /// <summary>The clips folder looked through for the newest clip and screenshot at a build.</summary>
    string? _scannedFolder;
    readonly System.Windows.Forms.Timer _trayTimer = new() { Interval = 5000 };
    readonly BorderlessTips _tips = new();
    /// <summary>One app and Games modes only: the pipeline's once-a-second look at its scene.</summary>
    System.Windows.Forms.Timer? _sceneTimer;
    /// <summary>
    /// Games and screen: that look again the moment the window in front changes (Alt+Tab shows on the screen at once, not
    /// at the next second), and once more a moment later, when the screen copy has its picture and the game's hook goes.
    /// </summary>
    ForegroundHook? _frontHook;
    EventHandler? _frontLook;
    /// <summary>Separate sources only: which processes each sound row captures, every 2 s.</summary>
    AudioWatcher? _audioWatcher;
    /// <summary>The encoders that could not start on this PC (left out of the next pipeline), kept in hardware.json.</summary>
    EncoderFallback _encoders = new();
    HardwareProfile? _hardware;
    HardwareState _hardwareState = new();
    /// <summary>The encoders this run suspected, under each canvas's fingerprint (<see cref="HardwareState.NoteFailure"/>): kept across rebuilds.</summary>
    readonly HashSet<(string Fingerprint, string Id)> _suspectedThisRun = [];
    /// <summary>NVENC called the NVIDIA driver outdated: the Status page's note ("status.nvidiaDriver" or "...Restart").</summary>
    string? _nvidiaNote;
    /// <summary>A ring could not be written this run: the replay stays in RAM until the replay's disk settings change.</summary>
    bool _diskOff;

    /// <summary>The ring files' folder <paramref name="s"/> asks for (the clips folder's drive unless one is chosen), or null.</summary>
    string? RingFolder(AppSettings s) => s.Replay.OnDisk
        ? Engine.Replay.DiskReplayPlace.Folder(s.Replay.DiskDrive, _pipeline?.ClipsFolder is { Length: > 0 } clips ? clips : s.Output.Folder)
        : null;
    static string HardwarePath => Path.Combine(SettingsStore.AppDataDir, HardwareState.FileName);
    /// <summary>Automatic: over 2 % of the frames lagged or skipped in a minute, sampled each 5 s while the buffer runs.</summary>
    readonly LagGuard _skipping = new(0.02, 20);
    readonly PipeServer _pipe;
    AppSettings _settings;
    CapturePipeline? _pipeline;
    GameWatcher? _watcher;
    /// <summary>The listed games' screen colours (<see cref="GameColours"/>).</summary>
    readonly GameColours _colours;
    /// <summary>The folder name of what the running recording records.</summary>
    string _recordingApp = "";
    string? _lastClip;
    /// <summary>The newest screenshot saved in this session.</summary>
    string? _lastShot;
    /// <summary>The newest clip or screenshot saved in this session: what the tray shares.</summary>
    string? _lastSaved;
    string? _error;
    bool _pausedByUser;
    readonly SaveWatch _saveWatch = new();
    /// <summary>Failed starts and builds in a row, this engine's and those before it (<see cref="EngineRestart.RetryDelay"/>); 0 after a good build.</summary>
    int _failures;
    System.Windows.Forms.Timer? _retryTimer;
    /// <summary>libobs itself could not start: only a new engine process can try it again.</summary>
    bool _libobsFailed;
    bool _stopped;
    /// <summary>
    /// The screen was black with Automatic and shows with Windows Graphics Capture (<see cref="WatchScreenPicture"/>): for
    /// this run only. Kept for the PC, one black look (a screen asleep) left a user's 280 Hz screen copied 280 times a second.
    /// </summary>
    bool _screenWgc;
    bool _starting = true;
    readonly UpdateService _updates = UpdateService.ForThisInstall(SettingsStore.AppDataDir);
    /// <summary>When the replay buffer first ran (the first update check waits a minute after it).</summary>
    DateTime? _bufferActiveSince;
    /// <summary>What the settings window last said with its status question: in use or not, and when (a downloaded update waits for it).</summary>
    bool _windowSaidBusy;
    DateTime _windowAsked;

    /// <param name="paused">The replay starts paused: this engine replaces one the user had paused (<see cref="EngineRestart"/>).</param>
    /// <param name="restarted">This engine replaces one whose graphics device was lost.</param>
    /// <param name="tries">The failed starts before this engine (<see cref="EngineRestart.Tries"/>).</param>
    /// <param name="picturesStopped">This engine replaces one whose replay got no pictures (<see cref="PictureRestarts"/>).</param>
    public EngineApp(bool openSettings, bool background, bool paused = false, bool restarted = false, int tries = 0, bool picturesStopped = false)
    {
        _pictureRestarts = new PictureRestarts(spent: picturesStopped);
        _pausedByUser = paused;
        _failures = tries;
        _deviceWorked = !restarted;
        _startedAsOwn = !restarted;
        _ui.CreateControl();
        _hotkeys = new HotkeyWatcher(action => _ui.BeginInvoke(action));
        _trophies = new TrophyWatcher(action => _ui.BeginInvoke(action));
        _trophies.Unlocked += OnTrophy;
        _trophyQueue = new TrophyQueue(ShowTrophy, Once, TrophyEachMs);
        _trophyToast.Presented += CopyTrophyCard;
        _trophyToast.Hidden += () => _pipeline?.HideCard();
        ObsHost.UiPost = action => _ui.BeginInvoke(action);
        ObsHost.OnUiThread = () => !_ui.InvokeRequired;
        ObsLog.WindowThreadId = Environment.CurrentManagedThreadId; // its steps are watched (WatchWindowThread)
        PowerThrottling.OptOut();
        // The log first: the start's own messages ("Updated to …") are in it too.
        ObsLog.Open(Path.Combine(SettingsStore.AppDataDir, "logs"), box: true);
        ObsLog.Info($"kairos {AppInfo.Version}{(_updates.Available ? "" : " (not installed: a development run)")}");
        var (unclean, early) = Sentinel.Begin(Sentinel.DefaultPath, AppInfo.Version);
        _earlyEnds = early;
        _clearLeftovers = unclean;
        if (unclean)
        {
            ObsLog.Warn(LogLines.UncleanEnd(early, AppInfo.Version));
            ObsLog.ReadOutPrevious(Path.Combine(SettingsStore.AppDataDir, "logs")); // what it said before it ended, in its own file
        }
        // A crash in libobs or a driver: written beside the logs, and answered with a new engine (the driver may have
        // been reset: it waits for it to settle, as after a lost device).
        CrashGuard.Arm(Path.Combine(SettingsStore.AppDataDir, "logs"),
            () => _stopped ? null : EngineRestart.Arguments(Environment.ProcessId, _pausedByUser, crashed: true), early);

        bool firstRun = !File.Exists(SettingsStore.DefaultPath);
        _settings = SettingsStore.Load(SettingsStore.DefaultPath);
        // The install wizard's language and start-with-Windows choice, once after it ran.
        bool chosen = InstallChoices.ConsumeInto(_settings, SettingsStore.AppDataDir);
        if (firstRun || chosen)
            SettingsStore.Save(SettingsStore.DefaultPath, _settings);
        Text.Language = _settings.General.Language;
        ApplyTheme(); // before any window: the loading screen reads its colours once, when it is made
        // A screen's colours a crash left up go back first; the hook waits for a listed game (ApplySettings).
        _colours = GameColours.ForThisPc(Path.Combine(SettingsStore.AppDataDir, GameColours.MarkerName));
        _colours.LookChanged += saturation => _pipeline?.ApplyGameLook(saturation);
        // The games' filter files put back or brought up to date (after an update too), off the window's thread
        var filters = _settings.Filters;
        if (filters.Games.Count > 0 || filters.Leftovers.Count > 0)
            Task.Run(() => Logged("filters", () => GameFilters.Repair(filters)));

        _tray.SaveClicked += FromTray("save", () => SaveClip(quick: false));
        _tray.QuickClicked += FromTray("quick", () => SaveClip(quick: true));
        _tray.ScreenshotClicked += FromTray("screenshot", () => TakeScreenshot());
        _tray.PauseClicked += FromTray("pause", TogglePause);
        _tray.RecordClicked += FromTray("record", ToggleRecording);
        _tray.PauseRecordClicked += TogglePauseRecording;
        _tray.FolderClicked += OpenClipsFolder;
        _tray.DeleteLastClicked += DeleteLastClip;
        _tray.ShareClicked += ShareLastClip;
        _voice.Triggered += (action, startNs) => _ui.BeginInvoke(() =>
        {
            if (action == VoiceAction.Shot)
                TakeScreenshot(byVoice: true);
            else
                SaveClip(quick: false, byVoice: true, phraseNs: startNs);
        });
        _tray.SettingsClicked += OpenSettings;
        _tray.ExitClicked += () => Leave("the tray's Exit");
        _toast.DragOut += DragOut;
        _hotkeys.Pressed += OnHotkey;
        _trayTimer.Tick += (_, _) =>
        {
            Volatile.Write(ref _uiTick, DateTime.UtcNow.Ticks);
            // A settings window that closed while a hotkey box had focus never said typing ended.
            if (_hotkeys.Suspended && !ForegroundApp.IsKairos())
                ResumeHotkeys("the settings window is not in front");
            if (DateTime.UtcNow - _health.At >= HealthEvery)
                LogHealth();
            _pipeline?.ReleaseIdleMeters();
            _pipeline?.KeepAudio();
            if (_pipeline is { } stopping && RecordingStop.MustForce(stopping.StopAskedUtc, DateTime.UtcNow, stopping.Recording))
                stopping.ForceStopRecording();
            KeepAwake.Set(_pipeline is { Recording: true } rec && KeepAwake.Wanted(true, rec.RecordingPaused));
            _colours.Tick(); // only while a game's colours are up
            var now = DateTime.UtcNow;
            var frames = _pipeline is { } running && (running.BufferActive || running.Recording) ? running.FrameCounts() : default;
            // The app in front, looked at once a tick (a browser or a player is no game): a full-screen game names clips
            // saved from elsewhere; a game, a sure one when windowed, keeps the replay from a lighter step's rebuild.
            var (front, frontExe, frontPath, frontClass) = GameWatcher.FrontApp();
            if (front != null)
                _lastGame = ClipOrganizer.SeenInFront(_lastGame, front.Pid, front.Exe, GameDetect.Kind(front.Exe, front.Path, front.Class),
                    () => ForegroundApp.Folder(front.Pid, WindowTarget.Title(front.Window), front.Class), now);
            if (frontExe != null && GameWatcher.IsGame(frontExe, frontPath, front != null, frontClass))
            {
                (_lastPlayed, _lastPlayedExe) = (now, frontExe);
                if (_hardwareState.ReliefFor(frontExe) > 0)
                    _reliefGame = frontExe; // its own lighter step (RelieveWhenBehind)
                // The black box names a recovered clip after it (its folder, looked up once while it stays in front; an
                // overlay over it leaves it).
                if (frontExe != _blackBoxGame && GameDetect.Kind(frontExe, frontPath, frontClass) != AppKind.Overlay)
                {
                    Engine.Replay.RingRecovery.NoteGame(ForegroundApp.CurrentFolder());
                    _blackBoxGame = frontExe;
                }
                Engine.Replay.RingRecovery.GameInFront(now);
            }
            else
                _blackBoxGame = null; // an emulator's next game, after its frontend, is looked up again
            if (StartAgainWhenGraphicsLost(now)) // first: nothing is built again on a lost device
                return;
            if (StartAgainWhenSoundLags(now))
                return;
            EaseHourly(now);
            RetryEncoders(now);
            RelieveWhenBehind(now, frames, GameInReplay(now));
            WatchDisplays(now);
            RestartWhenPicturesStop(now);
            GuardRecordingDisk();
            if (_saveWatch.Tick(now, _lag.Behind) is { } never)
                NotSaved(never);
            RebuildIfWaiting(); // a recording that ended without its stop signal, too
            if (_stopped)
                return; // a leave that waited for the clip
            WatchUnenteredGame(front);
            if (!_ranHealthy && now - StartedUtc >= Sentinel.HealthyAfter)
            {
                _ranHealthy = true;
                Sentinel.Healthy(Sentinel.DefaultPath, AppInfo.Version, _earlyEnds);
            }
            bool engineError = !_starting && (!ObsHost.Started || _error != null && _pipeline is not { BufferActive: true } || _pictureRestarts.Dead);
            if (UpdateRules.ShouldCheck(_settings.General.CheckUpdates && _updates.Available, _bufferActiveSince, StartedUtc, engineError,
                    _updates.LastCheck, DateTime.UtcNow))
                CheckForUpdate();
            RemindUpdate();
            TellOtherRecorder(now);
            TryApplyUpdate();
            if (_stopped)
                return;
            RefreshTray();
        };
        _tray.UpdateClicked += () => _ = DownloadUpdate();
        SayWhenUpdated(hadSettings: !firstRun);
        _trayTimer.Start();
        WatchWindowThread();

        ObsLog.Info(LogLines.Settings(_settings, FolderKind));
        LogHealth(quiet: true); // the CPU's starting point for the first health line
        Resilience.RegisterRestart("--background");

        // A version that ended early twice in a row looks for a fixed one first (Sentinel).
        Action start = early >= 2 && _settings.General.CheckUpdates && _updates.Available ? () => _ = StartAfterCheck() : StartEngine;
        // Right after sign-in, let Windows finish booting before libobs and the GPU encoder start.
        if (background && Environment.TickCount64 < 120_000)
        {
            RefreshTray();
            Once(15_000, start);
        }
        else
        {
            start();
        }

        _pipe = new PipeServer(HandleCommand,
            () =>
            {
                // On the engine's own thread: the meters are made and freed there, beside the sources they measure.
                try
                {
                    return (IReadOnlyList<(string, double)>)_ui.Invoke(() => _pipeline is { } p ? p.TakeLevels() : []);
                }
                catch (Exception e) when (e is InvalidOperationException or ObjectDisposedException)
                {
                    return [];
                }
            },
            onRequest: (request, client) =>
            {
                if (request == "exit")
                    ObsLog.Info($"exit asked over the pipe by {ProcessName(client)}");
            },
            preview: () => new PreviewFeed(this),
            previewCard: () => new CardPreviewFeed(this));
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplaysChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;
        _displayPower = new DisplayPower(state => ObsLog.Info(LogLines.ScreensPower(state)));
        // Ended, not Ending: a sign-out another app or the user cancels must leave Kairos recording (review 2026-11-14).
        SystemEvents.SessionEnded += (_, _) => _ui.Invoke(() => Shutdown("Windows ending the session"));

        if (openSettings)
            OpenSettings();
    }

    // ---------------------------------------------------------------- pipeline

    void StartEngine()
    {
        _starting = false;
        bool started = false;
        try
        {
            ObsHost.Start(AppContext.BaseDirectory, SettingsStore.AppDataDir, Path.Combine(SettingsStore.AppDataDir, "logs"),
                new VideoConfig(1920, 1080, 1920, 1080, 60), _settings.Video.Codec);
            started = true;
            // The ring the last run left without closing it (a crash, a kill, a lost graphics card) is moved aside first,
            // so the new replay starts a fresh one; what it held is saved as a clip once the replay runs.
            string? leftovers = RingFolder(_settings) is { } rings ? Engine.Replay.RingRecovery.TakeLeftovers(rings) : null;
            _micWatch ??= new Engine.Audio.CoreAudio.MicWatch(MicDevicesChanged);
            try
            {
                ApplySettings();
            }
            finally
            {
                if (leftovers != null)
                    RecoverInBackground(leftovers); // also when the build failed: the taken ring is never left behind
            }
            _ui.BeginInvoke(ObsHost.LoadLater); // the slow encoder plugin, now that the replay buffer is up
        }
        catch (Exception e)
        {
            _libobsFailed = !started; // libobs may be half up (no plugin loaded): no rebuild can work then
            Fail(e);
        }
    }

    /// <summary>Ends of this version before it ran ten minutes, in a row up to this start (<see cref="Sentinel"/>).</summary>
    int _earlyEnds;
    /// <summary>This engine ran <see cref="Sentinel.HealthyAfter"/>: its end is no early one.</summary>
    bool _ranHealthy;

    /// <summary>
    /// This version ended early twice in a row: an update is looked for first and an important one downloaded (five minutes
    /// at most, both), to go in before anything records; otherwise the engine starts as usual. Silent either way.
    /// </summary>
    async Task StartAfterCheck()
    {
        ObsLog.Warn("start: this version ended early twice: an update is looked for first");
        var now = DateTime.UtcNow;
        string language = Text.Language;
        // The check returns once it found one, its download going on: the fix must be in before this version ends again.
        var lookAndFetch = Task.Run(async () =>
        {
            await _updates.Check(now, language);
            await _updates.Fetching;
        });
        await Task.WhenAny(lookAndFetch, Task.Delay(TimeSpan.FromMinutes(5)));
        if (_stopped || ImportantUpdateGoesIn("an important update after early ends"))
            return;
        StartEngine();
    }

    /// <summary>
    /// An important update downloaded earlier (by this engine or the last) goes in now, before anything records: Kairos
    /// starts again into it, in the tray. False when there is none.
    /// </summary>
    bool ImportantUpdateGoesIn(string why)
    {
        if (!UpdateService.ApplyPendingImportant(SettingsStore.AppDataDir, ["--background"]))
            return false;
        Shutdown(why);
        return true;
    }

    /// <summary>The colours the saved appearance asks for.</summary>
    public static ThemePalette PaletteFor(AppSettings s) => ThemeChoice.Resolve(s.Appearance);

    void ApplyTheme() => ThemeColors.Use(PaletteFor(_settings));

    /// <summary>Applies everything; the pipeline (and with it the replay buffer) is rebuilt only when <paramref name="rebuild"/>.</summary>
    void ApplySettings(bool rebuild = true)
    {
        using var step = ObsLog.Step("settings: applying");
        foreach (string window in _settings.Capture.Apps.Append(_settings.Capture.Window))
            ObsLog.HideWindow(window); // the windows it captures: their titles masked in the logs
        Text.Language = _settings.General.Language;
        _voice.Configure(_settings.Voice.Enabled, _settings.Voice.Sensitivity);
        _colours.Configure(_settings.Colours);
        ApplyTheme();
        _trophies.Configure(_settings.Trophies.On);
        if (_settings.Trophies.On)
            TakeTrophyTheme();
        WatchHotkeys();

        // A test run (its own data folder) leaves the installed Kairos's start-up entry and language alone.
        if (!SettingsStore.OwnDataFolder)
        {
            Logged("autostart", () => Autostart.Sync(_settings.General.StartWithWindows, InstallPaths.LaunchExe));
            Logged("wizard language", () => WizardLanguage.Remember(_settings.General.Language));
        }

        if (!rebuild)
        {
            _pipeline?.ApplyLive(LiveAudio.Of(_settings.Audio));
            _pipeline?.ApplyCamera(_settings.Camera);
            _pipeline?.ApplyCursor(_settings.Capture.CaptureCursor);
            if (_pipeline != null)
                _pipeline.FreshAfterSave = _settings.Replay.FreshAfterSave;
            UpdateBufferState(); // instant replay may have been turned on or off
            RefreshTray();
            return;
        }

        RequestRebuild("settings saved", settings: true);
    }

    /// <summary>
    /// The settings as saved, applied (the "apply" command): live where they can be, else built again through
    /// <see cref="RequestRebuild"/> (once a recording or a clip being written has ended).
    /// </summary>
    void ApplyFromDisk()
    {
        var before = _settings;
        _settings = SettingsStore.Load(SettingsStore.DefaultPath);
        if (before.Replay.OnDisk != _settings.Replay.OnDisk || before.Replay.DiskDrive != _settings.Replay.DiskDrive)
            _diskOff = false; // the drive (or the choice) changed: try the disk again
        bool rebuild = _pipeline == null || SettingsDiff.NeedsRebuild(before, _settings);
        if (before.Video != _settings.Video)
        {
            ChoseVideo(); // the user's new choice is recorded as chosen (the rebuild takes it)
            ChoseFormat(_settings.Video.Codec); // any new video choice tries the card again, not only a new format
        }
        if (LogLines.Changes(before, _settings, FolderKind) is { } changed)
            ObsLog.Info($"settings changed: {changed} ({(rebuild ? "built again" : "applied live")})");
        if (ObsHost.Started)
            ApplySettings(rebuild: rebuild);
        if (!rebuild && before.Output.Folder != _settings.Output.Folder)
            _pipeline?.ApplyFolder(_settings.Output.Folder); // another folder on the ring's drive: no rebuild
    }

    /// <summary>A rebuild waiting for a recording to end or a clip being written to be saved (<see cref="RequestRebuild"/>).</summary>
    readonly RebuildGate _rebuild = new();
    /// <summary>The settings changed since the last build: the game watcher is made anew with the next one.</summary>
    bool _watcherDue;

    /// <summary>A recording runs or a clip is being written: a rebuild now would end the one and drop the other.</summary>
    bool Busy => _pipeline is { } p && (p.Recording || _saveWatch.Pending);

    /// <summary>
    /// The one way to build the pipeline again: now, or once the recording ends or the clip being written is saved
    /// (<see cref="RebuildIfWaiting"/>). Meanwhile the old pipeline goes on as it was.
    /// </summary>
    /// <param name="settings">The settings changed: the game watcher is made anew with the build.</param>
    void RequestRebuild(string why, bool settings = false)
    {
        _watcherDue |= settings;
        bool recording = _pipeline is { Recording: true };
        if (_rebuild.Ask(why, Busy))
            Build();
        else
            ObsLog.Info($"{why}: built again once the {(recording ? "recording" : "clip being written")} ends");
    }

    void Build()
    {
        if (_watcherDue)
        {
            _watcherDue = false;
            _watcher?.Dispose();
            _watcher = null;
            if (Engine.SceneRules.PausesWithoutGame(_settings))
            {
                _watcher = new GameWatcher();
                _watcher.Changed += _ => UpdateBufferState();
            }
        }
        RebuildPipeline();
    }

    /// <summary>
    /// After a recording ended or a clip was saved (or not), and on the tray's tick: a leave that waited for the clip goes
    /// now, else a rebuild that waited is built.
    /// </summary>
    void RebuildIfWaiting()
    {
        if (_stopped)
            return;
        if (_leaveWhenSaved is { } leaving && !WorkInFlight)
        {
            LeaveNow(leaving, _restartWhenSaved);
            return;
        }
        if (_rebuild.Waiting is { } why && _rebuild.Due(Busy))
        {
            ObsLog.Info($"{why}: built again now");
            Build();
        }
    }

    /// <summary>Why Kairos leaves once the clip being written is saved (<see cref="Leave"/>).</summary>
    string? _leaveWhenSaved;

    /// <summary>
    /// The user's Exit (the tray, the pipe): once the clip being written is saved, never by dropping it (a recording still
    /// ends at once: its file is closed properly). Windows ending the session and an update leave at once.
    /// </summary>
    void Leave(string why, bool restart = false)
    {
        if (!WorkInFlight)
        {
            LeaveNow(why, restart);
            return;
        }
        (_leaveWhenSaved, _restartWhenSaved) = (why, restart);
        ObsLog.Info($"leaving once the clip being written, cut or recovered is done ({why})");
        var (title, detail) = LeavingToast(restart);
        _toast.Show(title, detail, Text.IsRightToLeft, ToastIcon.Tip); // even with the save notes off: it answers the user's Exit
    }

    /// <summary>The card an Exit that waits for the clip being written shows: a disk save a game starves can take minutes.</summary>
    public static (string Title, string Detail) LeavingToast(bool restart) =>
        (Text.Get("toast.leaving"), Text.Get(restart ? "toast.leaving.restart" : "toast.leaving.close"));

    /// <summary>
    /// File work on threads of its own that leaving would cut off (<see cref="RunLow"/>, <see cref="RecoverInBackground"/>):
    /// a Smart Save cut left half done, or the black box's clip, whose folder the next start deletes. Counted here.
    /// </summary>
    int _background;

    /// <summary>A clip is being written, cut or recovered: leaving now would lose it.</summary>
    bool WorkInFlight => _saveWatch.Pending || _background > 0;

    /// <summary>That work ended: <paramref name="then"/> here, then a leave or an update that waited for it.</summary>
    void BackgroundDone(Action then)
    {
        try
        {
            _ui.BeginInvoke(() =>
            {
                _background--;
                then();
                RebuildIfWaiting();
                TryApplyUpdate();
            });
        }
        catch (Exception e) when (e is InvalidOperationException or ObjectDisposedException)
        {
            // Kairos is leaving.
        }
    }

    /// <summary>The leave that waits for the clip starts a new engine first (<see cref="RestartFromWindow"/>).</summary>
    bool _restartWhenSaved;

    void LeaveNow(string why, bool restart)
    {
        if (!restart)
        {
            Shutdown(why);
            return;
        }
        StartReplacement(settle: false);
        Shutdown(why, closeWindows: false);
    }

    /// <summary>Runs a step whose failure is only worth a line in the log.</summary>
    static void Logged(string what, Action step)
    {
        try
        {
            step();
        }
        catch (Exception e)
        {
            ObsLog.Warn($"{what}: {e.Message}");
        }
    }

    /// <summary>The hotkeys and pad combos of the settings, heard (<see cref="HotkeyWatcher"/>); one two actions share goes to the first.</summary>
    void WatchHotkeys()
    {
        var keys = new Dictionary<string, Hotkey>();
        var pads = new Dictionary<string, uint>();
        var taken = new HashSet<object>();
        _watchedKeys = [];
        foreach (var (id, key) in HotkeyList())
        {
            if (HotkeyParser.Binding(key) is not { } binding)
                continue;
            if (!taken.Add(binding))
            {
                ObsLog.Warn($"hotkey {id} ({key}) is already another Kairos action's");
                continue;
            }
            if (binding is Hotkey h)
                keys[id] = h;
            else
                pads[id] = (uint)binding;
            _watchedKeys[id] = key;
        }
        var held = _hotkeys.Set(keys, pads);
        LogHotkeys();
        if (held.Count > 0)
            ObsLog.Info($"hotkeys another app holds in Windows (heard by looking at the keys): {string.Join(", ", held)}");
    }

    /// <summary>Each action's key in the settings ("" for none; the quick clip's only while it is on).</summary>
    (string Id, string Key)[] HotkeyList() => _settings.WatchedHotkeys();

    /// <summary>A recording that could not start: what to try, in the user's language (OBS's own error goes to the log).</summary>
    public static (string Title, string Detail) RecordFailedToast() => (Text.Get("toast.recordFailed"), Text.Get("fix.closeRecorders"));

    /// <summary>
    /// A game Kairos cannot capture from inside is recorded from the screen, which a game in exclusive full screen leaves
    /// black: the tip to set its display mode to Borderless (nothing else changes), or to run Kairos as administrator (then
    /// Windows lets no clip be dragged out of the Library into a normal app).
    /// </summary>
    public static (string Title, string Detail) BorderlessToast(string game) =>
        // Right to left, the name's spaces kept from breaking: GDI+ widened the one in "Wuthering Waves" (left to right,
        // the same widened the space before it).
        (Text.Get("toast.borderless"), Text.Format("toast.borderlessDetail", NameInLine(game)));

    /// <summary>An app's name or a size inside a line: right to left, kept left to right with its spaces unbroken.</summary>
    static string NameInLine(string name) => Text.IsRightToLeft ? Text.Ltr(name.Replace(' ', '\u00A0')) : name;

    /// <summary>Another recorder runs beside Kairos (<see cref="OtherRecorders"/>): the tip to turn off its background recording.</summary>
    public static (string Title, string Detail) OtherRecorderToast(string name) =>
        (Text.Get("toast.otherRecorder"), Text.Format("toast.otherRecorderDetail", NameInLine(name)));

    bool _builtOnce;

    void RebuildPipeline()
    {
        using var step = ObsLog.Step("rebuild: building the pipeline");
        Logged("audio mixers", SetUpMixers); // a line in the log: the build goes on
        _lag.Reset();
        _pictures.Reset();
        if (_saveWatch.Pending)
        {
            _saveWatch.Cancel(); // the clip being written goes with the old pipeline: not said later as "could not write"
            ObsLog.Warn("save: the clip being written was dropped by the rebuild");
        }
        _replayLogged = null; // the new pipeline's replay is said again
        if (_builtOnce)
            ObsHost.LoadLater(); // every encoder plugin is in before a pick after the first
        _builtOnce = true;
        _sceneTimer?.Dispose();
        _sceneTimer = null;
        _frontLook = null;
        _audioWatcher?.Dispose();
        _audioWatcher = null;
        _cursor.Run(false);
        _pipeline?.Dispose();
        _pipeline = null;
        _error = null;
        CapturePipeline? p = null;
        try
        {
            _hardware = HardwareProfile.Read(SceneRules.CanvasScreen(_settings.Capture));
            if (_hardware.Fingerprint != _hardwareState.Fingerprint)
            {
                _hardwareState = HardwareState.Load(HardwarePath, _hardware.Fingerprint);
                bool eased = _hardwareState.EaseQuiet(DateTime.UtcNow);
                if (eased)
                    ObsLog.Info($"lighter recording: eased after quiet play: {ReliefLine()}");
                bool retried = _hardwareState.RetryRealtimeIfQuiet(DateTime.UtcNow);
                if (retried)
                    ObsLog.Info("gpu priority: a week since the encoder stopped at REALTIME: REALTIME again where hardware scheduling is off");
                _hardwareState.RetryFailedIfOld(DateTime.UtcNow);
                if (_hardwareState.RetryFailedIfNewBoot(HardwareState.BootedAt()))
                    ObsLog.Info("windows started again: the encoders that failed are tried again");
                if (_hardwareState.RetryFailedIfNewDrivers(_hardware.Drivers))
                    ObsLog.Info("graphics driver changed: the encoders that failed are tried again");
                // Always: a swap with Before changes the file too, or a third canvas leaves the oldest state on disk for
                // ChoseVideo and ChoseFormat to miss (they reach only what memory holds).
                _hardwareState.Save(HardwarePath);
                _encoders = new EncoderFallback(_hardwareState.Failed, _hardwareState.NoHdr);
                ObsLog.Info($"hardware: {_hardware.CaptureGpu} (drivers {_hardware.Drivers}) | {_hardware.Cpu} ({_hardware.CpuThreads} threads) | {_hardware.ScreenWidth}x{_hardware.ScreenHeight}@{_hardware.RefreshHz} " +
                            $"| known to fail: {string.Join(", ", _hardwareState.Failed)}");
            }
            var noted = (_hardwareState.NvidiaOutdatedDriver, _hardwareState.NvidiaRestartBoot);
            _nvidiaNote = _hardwareState.NvidiaNote(ObsLog.NvencOutdated, _hardware.NvidiaDriver, HardwareState.BootedAt());
            if ((_hardwareState.NvidiaOutdatedDriver, _hardwareState.NvidiaRestartBoot) != noted)
                _hardwareState.Save(HardwarePath); // kept, so a driver update without a restart says "restart the PC"; forgotten once NVENC loads
            KeepNewRingOffHardDisk();
            p = new CapturePipeline(_settings, voice: _voice, encoders: _encoders, screenWgc: _screenWgc, dxgiCopied: _dxgiCopied)
            {
                HookTries = _hookTries,
                BlackHooks = _blackHooks,
                HdrHookAnyway = _hdrHookAnyway,
                DiskOff = _diskOff,
                Hardware = _hardware,
                Relief = WantedRelief().Relief,
                Realtime = _hardwareState.RealtimeFroze == null,
                MicDevice = MicOpened(),
            };
            (_builtDisplays, _displaysPending) = (DisplaysKey(), null);
            _skipping.Reset();
            p.ReplaySaved += (path, quick, names) =>
            {
                long save = p.SavedNumber; // read here, on libobs's thread: a save started later has its own number
                _ui.BeginInvoke(() => OnClipSaved(path, names, quick, save));
            };
            // On the scene timer's tick (the UI thread). Each pipeline's report is looked at anew (WatchUnenteredGame): a
            // rebuild with the game in front, or one that cut a look short, left it unwatched until an Alt+Tab.
            p.CannotEnterGame += (exe, title) => (_unentered, _unenteredInFront) = ((exe, title), false);
            p.CameraSaved += (path, save) => _ui.BeginInvoke(() => OnCameraSaved(path, save));
            p.SaveEmpty += () => _ui.BeginInvoke(() =>
            {
                _saveWatch.Cancel();
                NotSaved("toast.notSaved.starting");
            });
            p.SaveFailed += () => _ui.BeginInvoke(() =>
            {
                if (_saveWatch.Saved(0, -1) is { } reason) // as a clip that came out empty: "not saved", now
                    NotSaved(reason);
            });
            p.DiskFailed += () => _ui.BeginInvoke(() =>
            {
                if (_diskOff || _stopped)
                    return;
                _diskOff = true; // a write failed: the replay goes on in RAM, never stopped
                ObsLog.Warn("replay on the disk: a write failed: the replay is rebuilt in RAM");
                RequestRebuild("the replay's disk failed"); // during a recording the replay stays off: the recording matters more
            });
            p.RecordingStopped += (path, seconds, names) => _ui.BeginInvoke(() => OnRecordingStopped(path, seconds, names));
            p.Build();
            _pipeline = p;
            p.ApplyGameLook(_colours.RecordingSaturation);
            ClearOldRings();
            _ = WatchScreenPicture(p); // every build: a rebuild once left the screen copy black (2026-11-13)
            _ = WatchGamePicture(p);
            // One app: the app in front, each second (its game layer hooks it when it fills the screen). Games and screen:
            // the game in front on any screen, each second (the screen under it goes off while the game gives its picture; a
            // game Kairos cannot open is recorded from the screen).
            EventHandler look = p.BuiltMode switch
            {
                CaptureMode.Window => (_, _) =>
                {
                    var (fullscreen, exe, _, _) = GameWatcher.FrontApp();
                    _pipeline?.WatchWindow(fullscreen, exe);
                },
                _ => (_, _) =>
                {
                    var front = GameWatcher.FrontApp();
                    _pipeline?.WatchGame(front.Fullscreen, front.Exe, GameWatcher.WindowedGame(front));
                },
            };
            _sceneTimer = new System.Windows.Forms.Timer { Interval = 1000 };
            _sceneTimer.Tick += look;
            _sceneTimer.Tick += (_, _) =>
            {
                _cursor.Screen = _pipeline?.PictureScreen;
                // Only while the replay records a screen: a hooked game hides or locks the pointer, so the trail would only
                // wake Kairos ten times a second during play for nothing.
                _cursor.Run(_pipeline is { BufferActive: true, GameHooked: false });
            };
            _sceneTimer.Start();
            _frontLook = p.BuiltMode == CaptureMode.Window ? null : look;
            _frontHook ??= new ForegroundHook((_, _) =>
            {
                _frontLook?.Invoke(null, EventArgs.Empty);
                Once(150, () => _frontLook?.Invoke(null, EventArgs.Empty)); // the screen copy has its picture by then
            });
            _frontHook.On = _frontLook != null;
            if (_settings.Audio.Layout == AudioLayout.Separate)
            {
                _audioWatcher = new AudioWatcher(() => _settings, (assignment, heardOn, offDefault, otherApps) => _pipeline?.UpdateAudioTargets(assignment, heardOn, offDefault, otherApps), () => ChosenWindow);
                _audioWatcher.Start();
            }
            if (!string.Equals(_scannedFolder, p.ClipsFolder, StringComparison.OrdinalIgnoreCase))
            {
                // One look through the folder per folder, not at each rebuild (one who never takes a screenshot has none to find).
                _scannedFolder = p.ClipsFolder;
                var found = ClipLibrary.Scan(p.ClipsFolder);
                _lastClip ??= found.FirstOrDefault(c => c.Kind == ClipKind.Video)?.Path;
                _lastShot ??= found.FirstOrDefault(c => c.Kind == ClipKind.Picture)?.Path;
            }
            ClearLeftovers(p.ClipsFolder);
            _failures = 0;
            _retryTimer?.Dispose(); // built meanwhile (the settings saved): nothing left to try again
            _retryTimer = null;
            UpdateBufferState();
        }
        catch (Exception e)
        {
            if (_pipeline == null)
                p?.Dispose(); // a half-built pipeline: its sources and encoders go, not left for the next try
            Fail(e);
        }
        RefreshTray();
    }

    /// <summary>The ring folder the running pipeline was built with (null: the replay in RAM), and whether with the camera's own ring.</summary>
    string? _builtRings;
    bool _builtCamera;

    /// <summary>
    /// After a build: the replay back in RAM or in another folder, its old ring files give their space back (the old
    /// pipeline closed them); the camera's own when its file was turned off. Here, not where the settings change: a
    /// rebuild that waits for a recording still writes the old ones.
    /// </summary>
    void ClearOldRings()
    {
        string? old = _builtRings, now = RingFolder(_settings);
        bool hadCamera = _builtCamera;
        _builtRings = now;
        // Its own file only while the camera is on: a camera turned off left its ring (hundreds of MB) on the disk.
        _builtCamera = _settings.Camera is { Enabled: true, SeparateFile: true };
        if (old != null && old != now)
            Task.Run(() => Engine.Replay.DiskReplayPlace.Remove(old));
        else if (now != null && hadCamera && !_builtCamera)
            Task.Run(() => Engine.Replay.DiskReplayPlace.RemoveCamera(now));
    }

    /// <summary>The last engine ended without a clean exit, or this is a new version: its half-written clips are looked for once.</summary>
    bool _clearLeftovers;

    /// <summary>
    /// After the first good build, when <see cref="_clearLeftovers"/>: the clips a stopped engine left half written go
    /// (<see cref="Engine.Replay.RingMuxer.ClearLeftovers"/>), off this thread at the game's level. Not at every start: a
    /// big clips folder is walked only then.
    /// </summary>
    void ClearLeftovers(string clipsFolder)
    {
        if (!_clearLeftovers)
            return;
        _clearLeftovers = false;
        _ = Task.Run(() => CpuPriority.AtGameLevel(() =>
        {
            try
            {
                // Last written before this engine started (the engine lock let the old one end first): never one it writes,
                // and the crash's own part of seconds ago goes too. One another process still writes is open and stays.
                int gone = Engine.Replay.RingMuxer.ClearLeftovers(clipsFolder, StartedUtc);
                if (gone > 0)
                    ObsLog.Info($"clips a stopped Kairos left half written: {gone} removed");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                ObsLog.Warn("half-written clips: " + e.Message);
            }
        }));
    }

    void Fail(Exception e)
    {
        _error = e.Message;
        ObsLog.Error(e.ToString());
        RefreshTray();
        if (_stopped || _retryTimer != null)
            return;
        var wait = EngineRestart.RetryDelay(_failures++);
        ObsLog.Info($"engine: tried again in {wait.TotalSeconds:F0} s (try {_failures})");
        var retry = _retryTimer = new System.Windows.Forms.Timer { Interval = (int)wait.TotalMilliseconds };
        retry.Tick += (_, _) =>
        {
            retry.Dispose();
            _retryTimer = null;
            Retry();
        };
        retry.Start();
    }

    /// <summary>
    /// A failed start tried again (silent: the tray's error icon stays the only sign): libobs, which starts once a process,
    /// by a new engine that carries the count of tries (an important update downloaded meanwhile goes in instead: the new
    /// engine's start, a restart, skips it); a pipeline, built again.
    /// </summary>
    void Retry()
    {
        if (_stopped)
            return;
        if (!_libobsFailed)
        {
            RequestRebuild("a build that failed");
            return;
        }
        if (ImportantUpdateGoesIn("an important update after a failed start"))
            return;
        StartReplacement(_failures);
        Shutdown("libobs could not start: a new engine tries again", closeWindows: false);
    }

    /// <summary>Whether recording keeps up (<see cref="LagGuard"/>), sampled on the engine's tick.</summary>
    readonly LagGuard _lag = new();

    /// <summary>Kairos's share of the graphics card's memory, with the health line and when recording falls behind.</summary>
    static void LogGpuMemory()
    {
        if (GpuMemory.Read() is { } memory)
            ObsLog.Info(LogLines.GpuMemory(memory.Used, memory.Budget, memory.InSystem));
    }

    /// <summary>"Already as light as it goes" is logged once a run.</summary>
    bool _saidBehind;

    /// <summary>How long recording stays behind (<see cref="LagGuard.BehindFor"/>) before it is made lighter for the game.</summary>
    static readonly TimeSpan SustainedBehind = TimeSpan.FromMinutes(1);

    /// <summary>
    /// A clip was saved since the relief the pipeline waits for came (<see cref="_reliefWait"/>): building it again throws
    /// away nothing the player wants.
    /// </summary>
    bool _savedSinceStep;

    /// <summary>When a game (windowed too) was last in front, seen on the tray's tick.</summary>
    DateTime _lastPlayed = DateTime.MinValue;

    /// <summary>
    /// The replay may hold a game the player still wants: one was in front within the replay's length (an alt-tab to
    /// Kairos to press Save is no end of play), or One app mode records its app whatever is in front.
    /// </summary>
    bool GameInReplay(DateTime now) =>
        _settings.Capture.Mode == CaptureMode.Window
        || now - _lastPlayed <= TimeSpan.FromSeconds(ReplayHolds);

    /// <summary>
    /// Whether a rebuild for a waiting change loses nothing now: the replay running may go (<see cref="RebuildNow"/>); none
    /// running keeps nothing but a recording or a clip being written.
    /// </summary>
    bool LosesNothing(CapturePipeline p, DateTime now, bool savedSince) =>
        p.BufferActive ? RebuildNow(p, GameInReplay(now), now, savedSince) : !(p.Recording || _saveWatch.Pending);

    /// <summary>Kairos waits for a game: one is watched for and none plays, and the user did not pause it.</summary>
    bool WaitingForGame => _watcher != null && !_watcher.GameActive && !_pausedByUser;

    /// <summary>
    /// Whether building <paramref name="p"/> again throws away nothing the player may still save (<see cref="LagRelief.RebuildNow"/>):
    /// a game's picture is captured, or the replay holds a game played (<see cref="GameInReplay"/>).
    /// </summary>
    bool RebuildNow(CapturePipeline p, bool gameInReplay, DateTime now, bool savedSince) =>
        LagRelief.RebuildNow(p.Recording, _saveWatch.Pending, gameInReplay || p.GameGivesPicture, savedSince,
            nothingToKeep: _nearlyAllLostSince is { } since && now - since >= TimeSpan.FromSeconds(ReplayHolds));

    /// <summary>The seconds of play the replay can hold.</summary>
    int ReplayHolds => Engine.Replay.DiskReplayPlace.RingSeconds(_settings.Replay);

    /// <summary>Since when nearly every frame is lost (<see cref="LagRelief.NothingToKeep"/>).</summary>
    DateTime? _nearlyAllLostSince;

    /// <summary>
    /// Each 5 s, for everyone (the user's own settings or Automatic): when over 10 % of the frames lagged or were skipped
    /// in each 20 s for a minute (2 % with Automatic, which never goes onto the CPU for it), a game holds the graphics card
    /// and the clips stutter and come late, so recording gets one step lighter for that game (<see cref="LagRelief"/>),
    /// never shown to the user (Kairos solves, it does not explain what it does inside). Any other game records as chosen;
    /// with no game in front the desktop is stepped the same way, by the 10 % watch only and never onto the CPU, under its
    /// own step (<see cref="LagRelief.Desktop"/>), which a game coming in front drops. A step that did not lower the share
    /// lost by a quarter is that game's (or the desktop's) last this run. A change builds the pipeline again, which starts
    /// the replay empty, so with a game in front it waits for the next saved clip (<see cref="LagRelief.RebuildNow"/>)
    /// unless the game just started, and never comes during a recording or while a clip is written.
    /// </summary>
    void RelieveWhenBehind(DateTime now, FrameCount frames, bool gameInReplay)
    {
        if (_pipeline is { } any)
            _onDesktop = CausingGame(any, now) == LagRelief.Desktop;
        if (_pipeline is not { BufferActive: true } p)
        {
            if (_pipeline is { Recording: true })
                _lag.Add(now, frames); // the Status page's warning only: a step would wait for the recording to end anyway
            else
                _lag.Reset();
            _skipping.Reset();
            _nearlyAllLostSince = null;
            if (_pipeline is { } stopped && !Busy && stopped.Relief != WantedRelief().Relief)
                RequestRebuild("the lighter recording"); // no replay to lose: as wanted now (the game closed, a step eased)
            return;
        }
        double? hard = _lag.Add(now, frames);
        double? soft = _settings.Video.Auto ? _skipping.Add(now, frames) : null;
        _nearlyAllLostSince = hard >= LagRelief.NothingToKeep ? _nearlyAllLostSince ?? now : null;
        var (wanted, pid) = WantedRelief();
        if (wanted == p.Relief && StepWhenBehind(p, now, hard, soft) is { } step)
            wanted = step;
        if (wanted == p.Relief)
        {
            _reliefWait = null; // a save counts only for the change it was made under, not for the next one
            return;
        }
        if (_reliefWait != (p, wanted))
            (_reliefWait, _savedSinceStep) = ((p, wanted), false); // a clip saved before this change holds no minute after it
        if (RebuildNow(p, gameInReplay, now, _savedSinceStep) || wanted > p.Relief && JustStarted(p, pid, now)
            || LagRelief.DropsDesktopStep(p.Relief, wanted, _hardwareState.ReliefFor(LagRelief.Desktop), _onDesktop)
            && JustStarted(p, ProcessList.IdOf(CausingGame(p, now)), now))
            RequestRebuild("the lighter recording");
    }

    /// <summary>The game whose lighter step is recorded now (seen in front with one, or just stepped), until it closes.</summary>
    string? _reliefGame;

    /// <summary>The game last in front (<see cref="_lastPlayed"/>): the one recording falls behind for.</summary>
    string? _lastPlayedExe;

    /// <summary>The last step taken and the share lost before it: the next minute behind says whether it helped.</summary>
    /// <summary><c>Light</c>: AMD's or Intel's light encoder step, too small a change to judge the game by.</summary>
    (string Game, double Share, bool Light)? _lastStep;

    /// <summary>Games whose last step did not help (<see cref="LagRelief.Helped"/>): no further steps for them this run.</summary>
    readonly HashSet<string> _noFurtherSteps = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The pipeline and the relief it waits to be built with (a clip saved before that came does not count).</summary>
    (CapturePipeline Pipeline, int Relief)? _reliefWait;

    /// <summary>
    /// No game in front (<see cref="CausingGame"/>) on the last tick, replay running or not: the desktop's step is wanted
    /// (<see cref="WantedRelief"/>). Kept, so a rebuild gets what the tick saw (a new pipeline has said nothing yet). False
    /// at the start, which sees no game yet: built as for a game in front, the first tick on the desktop builds the desktop's
    /// step at once (no game in the replay).
    /// </summary>
    bool _onDesktop;

    /// <summary>When the kept steps were last looked at for easing (<see cref="EaseHourly"/>).</summary>
    DateTime _easedLook;

    /// <summary>
    /// The step the pipeline should record with: the one kept for <see cref="_reliefGame"/> while it runs (one process
    /// snapshot a tick, only while a step applies), with that game's process; else the desktop's while no game is in front
    /// (<see cref="_onDesktop"/>, no process); 0, as chosen, for any other game.
    /// </summary>
    (int Relief, uint Pid) WantedRelief()
    {
        int relief = _hardwareState.ReliefFor(_reliefGame);
        uint pid = relief > 0 ? ProcessList.IdOf(_reliefGame) : 0;
        if (relief > 0 && pid == 0)
        {
            ObsLog.Info($"lighter recording: {_reliefGame} closed: as chosen");
            relief = 0;
        }
        if (relief == 0)
            (_reliefGame, relief) = (null, _onDesktop ? _hardwareState.ReliefFor(LagRelief.Desktop) : 0);
        return (relief, pid);
    }

    /// <summary>
    /// One step lighter for the game recording fell behind for a minute (the desktop with none in front), kept in
    /// hardware.json; the step now wanted, or null. The 10 % watch (<paramref name="hard"/>) may go onto the CPU,
    /// Automatic's 2 % (<paramref name="soft"/>) not, and it never steps the desktop (<see cref="LagRelief.SoftSteps"/>).
    /// </summary>
    int? StepWhenBehind(CapturePipeline p, DateTime now, double? hard, double? soft)
    {
        bool hardFor = hard != null && _lag.BehindFor(now, SustainedBehind);
        string game = CausingGame(p, now);
        if (!hardFor && !(soft != null && LagRelief.SoftSteps(game) && _skipping.BehindFor(now, SustainedBehind)))
            return null;
        double share = hardFor ? hard!.Value : soft!.Value;
        string behind = $"recording falls behind: {share:P0} of the frames lagged or skipped for a minute";
        if (now - _lookedWhenBehind >= TimeSpan.FromMinutes(10))
        {
            _lookedWhenBehind = now;
            LookForOtherRecorders(); // another recorder may be the cause, before any lighter step
        }
        string? relieved = game == LagRelief.Desktop ? null : game; // the desktop's step is wanted through _onDesktop, no process
        string name = relieved ?? "the desktop";
        int kept = _hardwareState.ReliefFor(game);
        if (kept > p.Relief)
        {
            _reliefGame = relieved; // its own kept step first (One app's app, recorded while not in front)
            return kept;
        }
        if (_noFurtherSteps.Contains(game))
            return null;
        if (_lastStep is { Light: false } last && last.Game.Equals(game, StringComparison.OrdinalIgnoreCase) && !LagRelief.Helped(last.Share, share))
        {
            _noFurtherSteps.Add(game);
            ObsLog.Warn($"{behind}: the last step for {name} did not help ({last.Share:P0} before it): no further step this run");
            return null;
        }
        int next = LagRelief.Step(p.Relief, p.NextRelief, soft: !hardFor, game);
        if (next <= p.Relief)
        {
            if (!_saidBehind)
            {
                ObsLog.Warn($"{behind}, already as light as it goes");
                LogGpuMemory();
            }
            _saidBehind = true;
            return null;
        }
        _hardwareState.Relieve(game, now, next);
        _hardwareState.Save(HardwarePath);
        (_reliefGame, _lastStep) = (relieved, (game, share, next == LagRelief.LightEncoder && p.Choice is { Vendor: not EncoderVendor.Nvidia }));
        _lag.Reset();
        _skipping.Reset();
        ObsLog.Warn($"{behind}: lighter for {name} (relief {next})");
        LogGpuMemory();
        return next;
    }

    /// <summary>
    /// What recording fell behind for: One app's app while it is recorded, else the game in front within the last minute;
    /// <see cref="LagRelief.Desktop"/> with none, whose steps stop at the first that does not help, as a game's (a night
    /// once went relief 1 to 4 that way for nothing).
    /// </summary>
    string CausingGame(CapturePipeline p, DateTime now) =>
        (SceneRules.RecordsChosenWindow(_settings.Capture, p.CaptureNotice) ? WindowTarget.ExeName(ChosenWindow)
        : now - _lastPlayed <= SustainedBehind + TimeSpan.FromSeconds(10) ? _lastPlayedExe : null) ?? LagRelief.Desktop;

    /// <summary>
    /// The relieved game, or the one dropping the desktop's step (process <paramref name="pid"/>), started under a minute ago:
    /// the replay holds only its launch, so its step is built at once (never during a recording or while a clip is
    /// written). Asked only while its step waits.
    /// </summary>
    bool JustStarted(CapturePipeline p, uint pid, DateTime now) =>
        !p.Recording && !_saveWatch.Pending && pid > 0
        && ProcessList.StartedAt(pid) is { } started && now - DateTime.FromFileTimeUtc(started) < TimeSpan.FromMinutes(1);

    /// <summary>
    /// Once an hour on the tick: a game's step eases after a quiet day (a week when it came back), so a PC that sleeps
    /// instead of restarting does not stay light for weeks (easing used to wait for a new engine).
    /// </summary>
    void EaseHourly(DateTime now)
    {
        if (now - _easedLook < TimeSpan.FromHours(1))
            return;
        _easedLook = now;
        if (!_hardwareState.EaseQuiet(now))
            return;
        _hardwareState.Save(HardwarePath);
        ObsLog.Info($"lighter recording: eased after quiet play: {ReliefLine()}");
    }

    bool _soundLagSaid, _savedSinceSoundLag;

    /// <summary>
    /// libobs's sound buffering grew too far (<see cref="AudioBuffering.HealDue"/>): it never shrinks while libobs runs, so
    /// a new engine takes over, which starts from none. As a lighter step's rebuild: never in a recording or a save, with
    /// a game in the replay only after the next saved clip. Only an engine that is a start of its own does it: a
    /// microphone that does it at every start is not answered by a restart after a restart.
    /// </summary>
    bool StartAgainWhenSoundLags(DateTime now)
    {
        if (!ObsLog.AudioBuffering.HealDue || _stopped || !_startedAsOwn || _pipeline is not { } p)
            return false;
        if (!_soundLagSaid)
        {
            (_soundLagSaid, _savedSinceSoundLag) = (true, false);
            ObsLog.Warn($"sound: libobs's buffering grew to {ObsLog.AudioBuffering.Ms} ms{(ObsLog.AudioBuffering.Maxed ? " (its limit)" : "")}: " +
                        "Kairos starts again once nothing would be lost");
        }
        if (_background > 0 || !LosesNothing(p, now, _savedSinceSoundLag))
            return false;
        ObsLog.Warn("sound: Kairos starts again to clear libobs's sound buffering");
        StartReplacement(settle: false);
        Shutdown("sound buffering grew too far", closeWindows: false);
        return true;
    }

    /// <summary>When the encoders left out were last looked at; one may be picked again and waits for its rebuild; a clip was saved since.</summary>
    DateTime _encoderLook;
    bool _encoderRetryDue, _savedSinceEncoder;

    /// <summary>
    /// An encoder that could not start is tried again later in the same run (<see cref="EncoderFallback.Forgive"/>): a
    /// driver reset or a full graphics card passes, and a PC that sleeps instead of restarting stayed on x264 for days.
    /// Its rebuild waits as a lighter step's does: never in a recording or a save, with a game in the replay only after
    /// the next saved clip. One that fails again is left out again by <see cref="TryNextEncoder"/>, for twice as long.
    /// </summary>
    void RetryEncoders(DateTime now)
    {
        if (now - _encoderLook >= TimeSpan.FromMinutes(5))
        {
            _encoderLook = now;
            if (_encoders.Forgive(now))
                (_encoderRetryDue, _savedSinceEncoder) = (true, false);
        }
        if (!_encoderRetryDue || _pipeline is not { } p)
            return;
        if (!LosesNothing(p, now, _savedSinceEncoder))
            return;
        _encoderRetryDue = false;
        ObsLog.Info("encoder: one that could not start earlier is tried again");
        RequestRebuild("an encoder is tried again");
    }

    /// <summary>The games kept lighter and their steps, for the log ("none" with none).</summary>
    string ReliefLine() => _hardwareState.Games.Count == 0 ? "none"
        : string.Join(", ", _hardwareState.Games.Select(g => $"{g.Key} relief {g.Value.Relief}"));

    /// <summary>
    /// The user chose video settings (a format, a size, a rate...): the format's encoders that could not start before are tried
    /// again (a full card or a driver hiccup passes), and HDR on every encoder.
    /// </summary>
    void ChoseFormat(Kairos.Settings.VideoCodec codec)
    {
        bool kept = _hardwareState.ChoseFormat(codec);
        if (_encoders.Retry(codec) | kept)
            ObsLog.Info($"video settings chosen: {EncoderCatalog.CodecName(codec)}'s encoders that failed before are tried again, and HDR");
        if (kept)
            _hardwareState.Save(HardwarePath);
    }

    /// <summary>The user chose new video settings: every game records as chosen again, its steps judged anew.</summary>
    void ChoseVideo()
    {
        _lastStep = null;
        _noFurtherSteps.Clear();
        if (_hardwareState.ChoseVideo())
            _hardwareState.Save(HardwarePath);
    }

    /// <summary>The screens the pipeline was built for (<see cref="Displays.Key"/>), and a change waiting to be built for.</summary>
    string? _builtDisplays, _displaysPending;

    /// <summary>A clip was saved since <see cref="_displaysPending"/> came: building again throws away nothing the player wants.</summary>
    bool _savedSinceDisplays;

    /// <summary>When Windows last said the screens changed (looked at once they settled).</summary>
    DateTime? _displaysChangedAt;

    string DisplaysKey() => Displays.Key(Displays.All(), d => Displays.ShownMode(d), SceneRules.CanvasScreen(_settings.Capture), Displays.Hdr);

    void OnDisplaysChanged(object? sender, EventArgs e) => _ui.BeginInvoke(() =>
    {
        ObsLog.Info(LogLines.Screens(Displays.All().Select(s =>
        {
            var mode = Displays.Mode(s.Device);
            return (mode.Width, mode.Height, mode.Hz, s.Primary);
        })));
        _displaysChangedAt = DateTime.UtcNow;
        _colours.DisplaysChanged();
    });

    /// <summary>
    /// On the tick, 3 s after Windows last said the screens changed (one plugged in or out, a new primary, a refresh rate):
    /// the pipeline reads its screen once, so it is built again, by the rule a lighter step keeps (<see cref="RebuildNow"/>:
    /// never during a recording or a save; with a game in the replay, after the next saved clip or once the game is left).
    /// </summary>
    void WatchDisplays(DateTime now)
    {
        if (_displaysChangedAt is { } at && now - at >= TimeSpan.FromSeconds(3))
        {
            _displaysChangedAt = null;
            string key = DisplaysKey();
            if (key == _builtDisplays)
                _displaysPending = null; // changed back
            else if (key != _displaysPending)
                (_displaysPending, _savedSinceDisplays) = (key, false);
        }
        if (_displaysPending is not { } pending || _pipeline is not { } p)
            return;
        if (!LosesNothing(p, now, _savedSinceDisplays))
            return;
        ObsLog.Info($"displays changed: {_builtDisplays} -> {pending}: built again");
        RequestRebuild("displays changed");
    }

    /// <summary>Whether pictures still reach the replay (<see cref="PictureWatch"/>), on the tray's tick.</summary>
    readonly PictureWatch _pictures = new();

    /// <summary>Restarts after pictures stopped, this run: a stop that comes back each time is not restarted for ever.</summary>
    readonly PictureRestarts _pictureRestarts;
    /// <summary>The count of pictures at the last tick: a higher one is a new picture (<see cref="PictureRestarts.Healthy"/>).</summary>
    long? _picturesSeen;

    /// <summary>Why the stopped pictures are left as they are was logged (once a stop).</summary>
    bool _saidPicturesLeft;

    /// <summary>
    /// A recorder's watchdog: no picture reached the replay for 10 s while it runs, so every clip would hold one
    /// picture over the sound. The pipeline is built again (the replay has nothing worth keeping); at REALTIME, where
    /// NVIDIA's encoder can freeze (hardware scheduling, a full graphics card memory), libobs's own class from then on for
    /// this PC. Rebuilds that do not help are followed by a new engine, then by the error state and a toast, with a
    /// rebuild tried every five minutes (<see cref="PictureRestarts"/>): the replay is never left looking on with no
    /// picture. Never during a recording or while a clip is written: looked at again on the next tick.
    /// </summary>
    void RestartWhenPicturesStop(DateTime now)
    {
        // The replay wanted and not running, with no start error: libobs stopped it on an encoder error, and no picture comes.
        long? pictures = _pipeline is { PicturesTaken: null, Recording: false, BufferError: null } && WantBuffer ? -1 : _pipeline?.PicturesTaken;
        if (pictures > 0 && pictures != _picturesSeen)
        {
            bool wasDead = _pictureRestarts.Dead;
            _pictureRestarts.Healthy(now);
            if (wasDead)
            {
                ObsLog.Info("replay: pictures come again");
                RefreshTray();
            }
        }
        _picturesSeen = pictures;
        if (!_pictures.Stopped(now, pictures) || _pipeline is not { } p)
        {
            _saidPicturesLeft = false;
            return;
        }
        string stopped = $"replay: no picture came for {PictureWatch.StopAfter.TotalSeconds:F0} s (the sound goes on)";
        int removed = p.Recording || _saveWatch.Pending ? 0 : GraphicsDevice.RemovedReason();
        string? held = p.Recording ? "not built again during a recording"
            : _saveWatch.Pending ? "a clip is being written"
            : removed != 0 ? $"the graphics card's device is lost ({LogLines.RemovedReason(removed)}): a rebuild cannot help (Kairos starts again)" : null;
        if (held != null)
        {
            if (!_saidPicturesLeft)
            {
                ObsLog.Warn($"{stopped}: {held}");
                ObsLog.ReadOutSoon("pictures stopped");
            }
            _saidPicturesLeft = true;
            return;
        }
        var action = _pictureRestarts.Next(now);
        _pictures.Reset(); // the next look is ten seconds after this step, whatever it does
        switch (action)
        {
            case PictureAction.None:
                return;
            case PictureAction.NewEngine:
                ObsLog.Warn($"{stopped}: built again {PictureRestarts.Rebuilds} times already: Kairos starts again");
                LogGpuMemory();
                // shortcut: a cut or black box still running is cut off here (three rebuilds take minutes: they are long done),
                // wait for _background if a log ever shows one.
                ObsLog.ReadOut("pictures stopped: Kairos starts again", always: true); // it leaves now: its next start reads nothing
                StartReplacement(picturesStopped: true);
                Volatile.Write(ref _leavingLost, true); // no clip is being written: an encoder that hangs the leaving is not waited for long
                Shutdown("no picture came after three rebuilds", closeWindows: false);
                return;
            case PictureAction.Tell:
                ObsLog.Error($"{stopped}: rebuilds and a new engine did not bring them back: said, and tried again every 5 minutes");
                Warn(NotSavedToast("toast.notSaved.failed"));
                RefreshTray();
                break; // and built again now: a rebuild often mends an encoder that froze
        }
        ObsLog.Warn($"{stopped}: built again");
        LogGpuMemory();
        ObsLog.ReadOutSoon("pictures stopped");
        if (GpuPriority.RaisedToRealtime)
        {
            _hardwareState.RealtimeFroze = now;
            _hardwareState.Save(HardwarePath);
            // At once, before the pipeline lets go of the encoder: a stuck one gets its best chance to finish.
            ObsLog.Warn($"gpu priority: the encoder stopped at REALTIME: {GpuPriority.SetClass(realtime: false)} for this PC for a week (or until a new driver)");
        }
        RequestRebuild("no picture came");
    }

    /// <summary>The graphics device was seen working past the first minute (<see cref="EngineRestart.Check"/>).</summary>
    bool _deviceWorked;
    /// <summary>Windows 10: the screens DXGI copied this session (a failed probe at the lock screen keeps DXGI for them).</summary>
    readonly HashSet<string> _dxgiCopied = [];
    /// <summary>The tries at hooking each game process, one set for this engine: rebuilds keep the count (three a process).</summary>
    readonly HookAttempts _hookTries = new();

    /// <summary>The games whose hook gave black pictures this run (<see cref="Engine.GameWatch"/>): kept across rebuilds.</summary>
    readonly HashSet<uint> _blackHooks = [];
    /// <summary>The HDR games back on their hook after a black screen copy this run (<see cref="CapturePipeline.HdrHookAnyway"/>): kept across rebuilds.</summary>
    readonly HashSet<string> _hdrHookAnyway = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>A device lost since this engine's restart, left as it is, was logged.</summary>
    bool _saidDeviceLeft;

    /// <summary>
    /// The graphics card's device was lost (<see cref="GraphicsDevice"/>): every picture would be black and no rebuild
    /// can fix it, so Kairos starts again on a new device (a recording ends and is kept), as OBS rebuilds its own, the
    /// user's pause kept and the settings window left open (it finds the new engine on the same pipe). Once Kairos has
    /// run a minute (<see cref="EngineRestart"/>), and never while a clip is written: its writer would hold the old
    /// engine past the new one's wait. Whether it is leaving.
    /// </summary>
    bool StartAgainWhenGraphicsLost(DateTime now)
    {
        if (WorkInFlight)
            return false;
        switch (EngineRestart.Check(GraphicsDevice.Lost, now - StartedUtc, ref _deviceWorked))
        {
            case RestartCheck.Restart:
                break;
            case RestartCheck.LeftLost when !_saidDeviceLeft:
                _saidDeviceLeft = true;
                ObsLog.Warn("graphics: the graphics card's device was lost again right after Kairos started again: left as it is");
                return false;
            default:
                return false;
        }
        ObsLog.Warn("graphics: the graphics card's device was lost (a driver reset or a card error): Kairos starts again · "
                    + LogLines.RemovedReason(GraphicsDevice.RemovedReason()));
        ObsLog.ReadOut("the graphics device was lost", always: true); // it leaves now: its next start reads nothing
        StartReplacement();
        Engine.Replay.ReplayRing.KeepLeftovers = true; // the new engine saves what the replay held
        Volatile.Write(ref _leavingLost, true);
        Shutdown("the graphics card's device was lost", closeWindows: false);
        return true;
    }

    void StartReplacement(int tries = 0, bool settle = true, bool picturesStopped = false) =>
        Process.Start(new ProcessStartInfo(ExePath, EngineRestart.Arguments(Environment.ProcessId, _pausedByUser, tries, settle, picturesStopped)) { UseShellExecute = false });

    /// <summary>
    /// The Status page's Restart Kairos: a new engine at once (no driver wait: nothing was reset), the user's pause kept and
    /// the window left open (it finds the new engine on the same pipe); a clip being written is finished first (<see cref="Leave"/>).
    /// </summary>
    void RestartFromWindow()
    {
        if (!_stopped)
            Leave("the window's Restart", restart: true);
    }

    /// <summary>The last tick of the window thread, and when <see cref="Shutdown"/> began (ticks; 0: not leaving).</summary>
    long _uiTick = DateTime.UtcNow.Ticks, _leavingAt;

    /// <summary>
    /// Off the window thread, every 5 s: libobs can block that thread for good (it waits with no limit for an output on a
    /// lost graphics device; a user's Kairos stayed frozen until killed, its tick and every restart with it). Stuck, this
    /// starts a new engine and ends the process; a recording's file is written in fragments, so it stays playable.
    /// </summary>
    void WatchWindowThread()
    {
        DateTime last = DateTime.UtcNow;
        _windowWatch = new System.Threading.Timer(_ =>
        {
            var now = DateTime.UtcNow;
            if (now - last > TimeSpan.FromSeconds(15))
                Volatile.Write(ref _uiTick, now.Ticks); // the PC slept: the window thread has had no chance to tick
            last = now;
            RecordStats(now);
            long leaving = Volatile.Read(ref _leavingAt);
            var action = EngineRestart.Watch(now - new DateTime(Volatile.Read(ref _uiTick), DateTimeKind.Utc),
                leaving == 0 ? null : now - new DateTime(leaving, DateTimeKind.Utc), now - StartedUtc, !_startedAsOwn, Volatile.Read(ref _leavingLost));
            if (action == StuckAction.None)
                return;
            var step = ObsLog.WindowStep;
            if (action == StuckAction.Restart)
                ObsLog.Warn(LogLines.WindowStuck(now - new DateTime(Volatile.Read(ref _uiTick), DateTimeKind.Utc), step?.What, step?.Since.ToLocalTime()));
            ObsLog.Warn(action == StuckAction.Restart ? "window thread stuck: Kairos starts again"
                : $"leaving took too long: the process ends · at: {step?.What ?? "no step said"}");
            ObsLog.ReadOut(action == StuckAction.Restart ? "the window thread is stuck" : "leaving took too long", always: true);
            if (action == StuckAction.Restart)
                StartReplacement();
            ObsLog.Flush();
            Process.GetCurrentProcess().Kill();
        }, null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
    }

    uint _statsFrames, _statsLagged;
    TimeSpan _statsCpu;
    DateTime _statsAt;

    /// <summary>
    /// The black box's stats record, from the window watch's timer (every 5 s), so it goes on while the window thread is
    /// stuck. Only what is safe off that thread: libobs's global frame counts (never an output's: a rebuild frees those),
    /// the process's CPU and memory, the card's memory through Kairos's own reference to its adapter.
    /// </summary>
    void RecordStats(DateTime now)
    {
        // shortcut: a read racing obs_shutdown is possible in theory (leaving is checked first, the read takes microseconds);
        // put it under a lock with the shutdown if a crash at exit ever points here.
        if (!ObsHost.Started || Volatile.Read(ref _leavingAt) != 0)
            return;
        try
        {
            uint frames = Native.Obs.obs_get_total_frames(), lagged = Native.Obs.obs_get_lagged_frames();
            using var self = Process.GetCurrentProcess();
            var cpu = self.TotalProcessorTime;
            if (_statsAt != default)
            {
                double cpuOfOneCore = (cpu - _statsCpu).TotalMilliseconds / Math.Max(1, (now - _statsAt).TotalMilliseconds) * 100;
                var step = ObsLog.WindowStep;
                ObsLog.Stats(LogLines.Stats(frames >= _statsFrames ? frames - _statsFrames : frames, lagged >= _statsLagged ? lagged - _statsLagged : lagged,
                    cpuOfOneCore, self.WorkingSet64 >> 20, Engine.GpuMemory.Read(), ObsLog.HookSilentSince is { } silent ? now - silent : null,
                    now - new DateTime(Volatile.Read(ref _uiTick), DateTimeKind.Utc), step?.What));
            }
            (_statsFrames, _statsLagged, _statsCpu, _statsAt) = (frames, lagged, cpu, now);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // a timer's exception would end the process: a stats record is never worth that
        }
    }

    System.Threading.Timer? _windowWatch;
    bool _leavingLost;
    readonly bool _startedAsOwn;

    /// <summary>Where the running recording is written (<see cref="ToggleRecording"/>).</summary>
    string? _recordingPath;

    /// <summary>
    /// A recording has no end of its own: a user's ran 21 h 52 min until the disk was full. Each 5 s: the low-disk note, and
    /// the stop before the disk runs out.
    /// </summary>
    void GuardRecordingDisk()
    {
        if (_pipeline is not { Recording: true } || _recordingPath == null)
            return;
        long free = SaveWatch.FreeBytes(_recordingPath);
        if (SaveWatch.RecordingMustStop(free))
        {
            ObsLog.Warn($"recording stopped: {free >> 20} MB left on its disk");
            ToggleRecording();
        }
        else if (_saveWatch.ShouldWarnLowDisk(free, DateTime.UtcNow))
            WarnLowDisk(_recordingPath, free);
    }

    bool WantBuffer => _settings.Replay.Enabled && !_pausedByUser && (_watcher == null || _watcher.GameActive);

    void UpdateBufferState()
    {
        if (_pipeline == null)
            return;
        bool active = _pipeline.SetBufferActive(WantBuffer);
        if (active)
            _bufferActiveSince ??= DateTime.UtcNow;
        if (active != _replayLogged)
        {
            _replayLogged = active;
            ObsLog.Info(active ? "replay: running" : $"replay: stopped ({ReplayOffReason()})");
        }
        if (active && !_readyLogged)
        {
            _readyLogged = true;
            using var self = System.Diagnostics.Process.GetCurrentProcess();
            ObsLog.Info($"replay buffer active {(DateTime.Now - self.StartTime).TotalMilliseconds:F0} ms after the process started");
        }
        // The replay's own error (a recording that could not start is said by its toast): cleared once it starts.
        _error = _pipeline.BufferError;
        RefreshTray();
        if (active && _pipeline.Choice is { } working && _hardwareState.NoteWorked(working.Id))
            _hardwareState.Save(HardwarePath); // it failed once before: that passed
        if (!active && _pipeline.BufferError != null)
            TryNextEncoder("the replay buffer");
    }

    /// <summary>
    /// An output that could not start: its encoder is left out and the pipeline is built again with the next one (an
    /// AMD driver without OpenCL fails every AMF encoder; x264 runs anywhere). Once per encoder, so a failure that is
    /// not the encoder's ends with x264's own message.
    /// </summary>
    void TryNextEncoder(string what)
    {
        if (_pipeline?.Choice is not { } choice
            || !_encoders.Failed(choice.Id, withBFrames: EncoderCatalog.RetriesLighter(choice, _pipeline.Plan), hdr: _pipeline.Hdr))
            return;
        ObsLog.Warn($"{what} could not start with {choice.Id}: trying again (excluded: {string.Join(", ", _encoders.Excluded)}; " +
                    $"lighter (without B-frames, AMD's without its cap too): {string.Join(", ", _encoders.WithoutBFrames)}; HDR {(_encoders.NoHdr(choice.Id) ? "off" : "kept")})");
        // Kept for good only when it fails in another run too: a second try in this run (RetryEncoders, or a new fallback after
        // a switch back to the other canvas) is the same run's.
        if (_encoders.Excluded.Contains(choice.Id) && _encoders.Retries(choice.Id) == 0)
            _hardwareState.NoteFailure(choice.Id, thisRun: _suspectedThisRun);
        _hardwareState.Save(HardwarePath);
        _ui.BeginInvoke(() => RequestRebuild($"{what} could not start with {choice.Id}"));
    }

    bool _readyLogged;

    /// <summary>
    /// A new replay ring whose clips drive is a hard disk goes to an SSD with room instead (the game loads from that hard
    /// disk undisturbed): the drive is written into the settings once, so it stays put and the Replay page shows it.
    /// Existing rings and chosen drives stay; silent.
    /// </summary>
    void KeepNewRingOffHardDisk()
    {
        if (SettingsStore.OwnDataFolder)
            return; // a test run's ring stays in its own data folder whatever the drive
        try
        {
            if (Engine.Replay.DiskReplayPlace.AutoDrive(_settings.Replay, _settings.Output.Folder, _diskOff) is not { } drive)
                return;
            SettingsStore.Update(SettingsStore.DefaultPath, s => s.Replay.DiskDrive ??= drive);
            _settings.Replay.DiskDrive = drive;
            ObsLog.Info($"replay on the disk: the clips drive is a hard disk: the replay is kept on {drive} (an SSD)");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ObsLog.Warn($"replay on the disk: no SSD picked: {e.Message}");
        }
    }

    // ------------------------------------------------------------------ the log's own lines (LogLines)

    /// <summary>The replay's state the log last said (null: not said since the pipeline was built).</summary>
    bool? _replayLogged;
    string? _hotkeysLogged;
    /// <summary>Each watched action's key (a key two actions share: the first's only): the log, the tray's menu and tooltip.</summary>
    Dictionary<string, string> _watchedKeys = [];
    int _clipsSaved, _clipsNotSaved, _shotsSaved, _hotkeyPresses;
    static readonly DateTime StartedUtc = DateTime.UtcNow;

    /// <summary>A health line this often (<see cref="LogLines.Health"/>): rare enough to cost nothing.</summary>
    static readonly TimeSpan HealthEvery = TimeSpan.FromMinutes(10);
    (DateTime At, TimeSpan Cpu, EngineStatus? Status) _health;
    /// <summary>What the engine had written to the disk at the last health line.</summary>
    long _written;

    /// <summary>The clips folder's place for the log: its cloud's name or its drive, never the path.</summary>
    static string FolderKind(string folder) => CloudFolders.Under(folder, CloudFolders.OnThisPc()) is { } cloud
        ? cloud.Kind.ToString()
        : (Path.GetPathRoot(folder) ?? "?").TrimEnd('\\');

    /// <summary>Why the replay is not running, as the log says it.</summary>
    string ReplayOffReason() =>
        !_settings.Replay.Enabled ? "turned off in the settings"
        : _pausedByUser ? "paused by the user"
        : _watcher is { GameActive: false } ? "waiting for a game: only while gaming is on"
        : _pipeline?.BufferError is { } error ? "error: " + error
        : "not started";

    /// <summary>A tray action, said in the log first (so a log shows where a save or a pause came from).</summary>
    static Action FromTray(string what, Action action) => () =>
    {
        ObsLog.Info("tray: " + what);
        action();
    };

    /// <summary>The hotkeys watched (<see cref="_watchedKeys"/>), when that changed since the log last said it.</summary>
    void LogHotkeys()
    {
        string line = LogLines.Hotkeys(HotkeyList().Select(k => (k.Id, _watchedKeys.GetValueOrDefault(k.Id, ""))));
        if (line == _hotkeysLogged)
            return;
        _hotkeysLogged = line;
        ObsLog.Info(line);
    }

    void ResumeHotkeys(string why)
    {
        if (!_hotkeys.Suspended)
            return;
        _hotkeys.Resume();
        ObsLog.Info($"hotkeys: watched again ({why})");
    }

    /// <summary>The health line (<see cref="LogLines.Health"/>); <paramref name="quiet"/>: only the starting point.</summary>
    void LogHealth(bool quiet = false)
    {
        var now = DateTime.UtcNow;
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        var cpu = self.TotalProcessorTime;
        var status = _pipeline?.GetStatus();
        long written = Ui.LoadMeter.Written(self.SafeHandle);
        if (!quiet)
        {
            double cpuOfOneCore = (cpu - _health.Cpu).TotalMilliseconds / Math.Max(1, (now - _health.At).TotalMilliseconds) * 100;
            string drive = "?";
            long freeGb = 0;
            try
            {
                if (Path.GetPathRoot(_settings.Output.Folder) is { Length: > 0 } root)
                {
                    drive = root.TrimEnd('\\');
                    freeGb = new DriveInfo(root).AvailableFreeSpace >> 30;
                }
            }
            catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException)
            {
                drive = "network";
            }
            ObsLog.Info(LogLines.Health(status, _health.Status, cpuOfOneCore, self.WorkingSet64 >> 20, drive, freeGb, written - _written,
                ObsLog.AudioBuffering.Ms));
            LogGpuMemory();
        }
        _health = (now, cpu, status);
        _written = written;
    }

    // ---------------------------------------------------------------- actions

    void OnHotkey(string id, bool byWindows)
    {
        if (_stopped)
            return; // fired as Kairos stopped: its pipeline is gone
        _hotkeyPresses++;
        ObsLog.Info($"hotkey: {id} ({(byWindows ? "Windows" : HotkeyParser.TryParsePad(_watchedKeys.GetValueOrDefault(id), out _) ? "pad" : "keys")})");
        switch (id)
        {
            case "save": SaveClip(quick: false); break;
            case "quick": SaveClip(quick: true); break;
            case "toggle": TogglePause(); break;
            case "record": ToggleRecording(); break;
            case "pauseRecord": TogglePauseRecording(); break;
            case "screenshot": TakeScreenshot(); break;
            case "mark": MarkMoment(); break;
            default:
                if (_settings.Hotkeys.LengthFor(id) is { } length)
                    SaveClip(quick: false, length: length.Seconds);
                break;
        }
    }

    /// <summary>
    /// The moment marked in the replay and in a recording that runs (not paused): the next clips that hold it show it on
    /// the player's bar. Nothing records: said, with the reason a save would give.
    /// </summary>
    void MarkMoment()
    {
        bool replay = _pipeline?.BufferActive == true;
        bool recording = _pipeline is { Recording: true } p && !p.GetStatus().RecordingPaused;
        if (!replay && !recording)
        {
            bool waiting = WaitingForGame;
            Warn((Text.Get("toast.notMarked"), Text.Get(SaveWatch.OffReason(_settings.Replay.Enabled, _pausedByUser, waiting, ShownError != null))));
            return;
        }
        if (replay)
            _markLog.Add(DateTime.UtcNow);
        if (recording)
            MarkRecording();
        ObsLog.Info("mark: added");
        Notify(Text.Get("toast.marked"), "");
    }

    void MarkRecording() => _recordMarks.Add(_pipeline!.GetStatus().RecordingSeconds);

    /// <summary>The marks inside a saved clip ending at <paramref name="endUtc"/> (after its phrase cut), written beside the settings.</summary>
    void WriteMarks(string clip, DateTime endUtc)
    {
        if (endUtc == default || Engine.Mp4Duration.Read(clip) is not { Seconds: > 0 } read)
            return;
        var inClip = _markLog.ForClip(endUtc, read.Seconds);
        try
        {
            _marks.Add(clip, inClip);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ObsLog.Warn($"marks: {e.Message}");
        }
    }

    /// <param name="phraseNs">Smart Save: when the phrase began (libobs's clock), cut from the clip's end.</param>
    /// <param name="length">A save of another length: its last seconds (at most what the replay holds).</param>
    void SaveClip(bool quick, bool byVoice = false, ulong phraseNs = 0, int length = 0)
    {
        bool waiting = WaitingForGame;
        bool failed = ShownError != null; // the pipeline could not be built, its replay could not start, or no picture reaches it
        string offReason = SaveWatch.OffReason(_settings.Replay.Enabled, _pausedByUser, waiting, failed);
        if (_pipeline == null || _pictureRestarts.Dead) // a clip of one still picture over the sound is no clip
        {
            NotSaved(offReason);
            return;
        }
        int held = _pipeline.GetStatus().BufferSeconds;
        int seconds = quick ? _settings.Replay.QuickSeconds : length > 0 ? Math.Min(length, held) : held;
        string? app = CapturedApp(seconds);
        // Where the clip goes: on the disk it is written straight there (no move after), in RAM it is moved there. A free
        // name: a quick clip and a clip in the same second never replace each other.
        string target = ClipOrganizer.FreePath(ClipOrganizer.TargetPath(_pipeline.ClipsFolder, app ?? ClipOrganizer.AppFolderName(null, null, null),
            DateTime.Now, _settings.Output.PerAppFolders));
        double cut = byVoice ? Engine.Share.PhraseCut.Seconds(phraseNs, Native.Obs.os_gettime_ns()) : 0; // the clip ends now
        var request = _pipeline.RequestSave(quick, target, length);
        if (request == SaveWatch.Request.Started)
        {
            // In RAM the whole replay comes: cut to its last seconds after (on the disk only those are written).
            int keep = length > 0 && length < held && !_pipeline.ReplayOnDisk ? length : 0;
            _pendingSave = new PendingSave(seconds, byVoice, app, target, DateTime.UtcNow, length, keep, _cursor.Last(seconds));
            if (_pipeline is { Recording: true } p && !p.GetStatus().RecordingPaused)
                MarkRecording(); // a save during a full recording marks it too
            if (cut > 0) // a save refused, or one with no phrase, never touches the cut of a clip still being written
                _pendingCut = (_pipeline.SaveNumber, cut);
        }
        else
            ObsLog.Info($"save not started: {request} (active={_pipeline.BufferActive})");
        if (_saveWatch.Requested(request, DateTime.UtcNow, _pipeline.BufferBytes, offReason, _pipeline.ReplayOnDisk) is { } reason)
            NotSaved(reason);
    }

    /// <summary>The file's sound tracks named; a recording's file still held by its muxer is tried again on a timer.</summary>
    static void NameTracks(string clip, IReadOnlyList<string> names) =>
        Engine.Audio.TrackNaming.Name(clip, names, (delay, retry) => Once((int)delay.TotalMilliseconds, retry));

    /// <summary>A save that did not happen, said with the reason (no sound: only a saved clip chimes).</summary>
    void NotSaved(string reason)
    {
        // Its folder refused the clip: looked at again now (a security app may guard it since the build), so the next press
        // saves where it works; the replay still holds the moment.
        if (reason == "toast.notSaved.write" && _pipeline is { } p && p.ApplyFolder(_settings.Output.Folder) && p is { FolderBlocked: true, FolderUnusable: false })
            reason = "toast.notSaved.protected";
        _clipsNotSaved++;
        ObsLog.Warn($"clip not saved: {reason}");
        if (OffersDesktop(reason, SaveToast.CanActNow))
        {
            var (title, detail) = DesktopOffer();
            _toast.Show(title, detail, Text.IsRightToLeft, ToastIcon.Tip, ToastTiming.Calm, action: new ToastAction.Click(RecordDesktopToo));
        }
        else
            Warn(NotSavedToast(reason, _settings.Hotkeys));
        RebuildIfWaiting();
    }

    /// <summary>
    /// A save pressed while the replay waits for a game (nothing held: it records only while gaming) offers to record
    /// the desktop too, with a click on the card, when the card can take one (<see cref="SaveToast.CanAct"/>).
    /// </summary>
    public static bool OffersDesktop(string reason, bool canAct) => reason == "toast.notSaved.waiting" && canAct;

    /// <summary>The card that offers to record the desktop too: its line is what the click does.</summary>
    public static (string Title, string Detail) DesktopOffer() => (Text.Get("toast.notSaved"), Text.Get("toast.waitingDesktop"));

    /// <summary>The offer clicked: "Only while gaming" off, applied as a change in the window is (the window reloads by itself).</summary>
    void RecordDesktopToo()
    {
        ObsLog.Info("toast: record the desktop too (clicked)");
        SettingsStore.Update(SettingsStore.DefaultPath, s => s.General.OnlyWhenGaming = false);
        ApplyFromDisk();
    }

    /// <summary>A Library rename (ClipRenamer) as the pipe says it: the tray's delete-last follows it.</summary>
    internal static bool RenamedInPlace(string from, string to) => Path.IsPathFullyQualified(from) && Path.IsPathFullyQualified(to)
        && string.Equals(Path.GetDirectoryName(from), Path.GetDirectoryName(to), StringComparison.OrdinalIgnoreCase)
        && string.Equals(Path.GetExtension(from), Path.GetExtension(to), StringComparison.OrdinalIgnoreCase); // never a path elsewhere

    /// <summary>
    /// "Clip not saved" and the reason with what mends it; when instant replay could not start, that, and what to try; a
    /// folder a security app guards, the key that saves it in another one now; paused, the key that resumes it (<paramref name="keys"/>).
    /// </summary>
    public static (string Title, string Detail) NotSavedToast(string reason, HotkeySettings? keys = null) => reason switch
    {
        "toast.notSaved.failed" => (Text.Get(reason), Text.Get("fix.closeRecorders")),
        "toast.notSaved.protected" => (Text.Get("toast.notSaved"),
            keys?.Save is { Length: > 0 } key ? Text.Format(reason, key) : Text.Get("toast.notSaved.protectedNoKey")),
        "toast.notSaved.paused" when keys?.ToggleBuffer is { Length: > 0 } key => (Text.Get("toast.notSaved"), Text.Format("toast.notSaved.pausedKey", key)),
        _ => (Text.Get("toast.notSaved"), Text.Get(reason)),
    };

    /// <summary>
    /// The app being captured now (its folder name): the chosen window's app while it is recorded, or what is in front;
    /// for a clip of <paramref name="clipSeconds"/>, the game played just before when that is the desktop or Kairos
    /// (<see cref="ClipOrganizer.SaveFolderName"/>).
    /// </summary>
    string? CapturedApp(double? clipSeconds = null)
    {
        if (SceneRules.RecordsChosenWindow(_settings.Capture, _pipeline?.CaptureNotice) && WindowTarget.ExeName(ChosenWindow) is { } exe)
            return ForegroundApp.FolderForExe(exe, WindowTarget.Title(ChosenWindow));
        // No length given (a recording, a screenshot): the game whose picture is captured, however long ago it was in front.
        double? within = clipSeconds ?? (_pipeline is { GameGivesPicture: true } ? double.MaxValue : null);
        string front = ForegroundApp.CurrentFolder();
        if (within is not { } seconds || _lastGame is not { } last)
            return front;
        return ClipOrganizer.SaveFolderName(front, ForegroundApp.IsKairos, () => last.Folder, DateTime.UtcNow - last.At, seconds);
    }

    /// <summary>The last full-screen app in front (a game, usually), its clip folder and when, seen on the tray's tick.</summary>
    (uint Pid, string Exe, string Folder, DateTime At)? _lastGame;

    /// <summary>
    /// The camera's own clips and the clips they go with, by save number, each kept (with when it came) until its other
    /// half comes. A clip's half carries the phrase cut off it: its camera file ends at the same moment.
    /// </summary>
    readonly List<(long Save, string Path, DateTime At)> _cameraHalves = [];
    readonly List<(long Save, string Path, DateTime At, double Cut)> _clipHalves = [];

    /// <summary>Clips deleted from the tray while their camera's half had not come yet (<see cref="DeleteLastClip"/>).</summary>
    readonly HashSet<string> _deletedUnpaired = [];

    /// <summary>The two halves of one save come within a minute of each other (a long buffer takes a while to write).</summary>
    static readonly TimeSpan PairWindow = TimeSpan.FromMinutes(1);

    /// <summary>Apps: the chosen app recorded now (the first one while there is no pipeline).</summary>
    string? ChosenWindow => _pipeline?.CapturedWindow ?? _settings.Capture.Apps.FirstOrDefault();

    void OnCameraSaved(string raw, long save)
    {
        _cameraHalves.Add((save, raw, DateTime.UtcNow));
        PlaceCameraIfPaired();
    }

    /// <summary>
    /// Each camera clip beside the clip of its own save, named after it ("….camera.mp4"): the Library shows them as one.
    /// A half whose other half never came (that save failed) is let go after <see cref="PairWindow"/>.
    /// </summary>
    void PlaceCameraIfPaired()
    {
        Pair();
        // Then what waited too long goes: after the pairing, so a clip half that came late (a Smart Save cut of over a
        // minute) still finds its camera half; and no camera half goes while a cut runs (its clip half comes after it).
        // Save numbers are unique, so an old half only ever pairs with its own clip.
        DateTime now = DateTime.UtcNow;
        bool StaleCamera((long Save, string Path, DateTime At) h) => now - h.At > PairWindow && _background == 0;
        foreach (string stale in _cameraHalves.Where(StaleCamera).Select(h => h.Path)
                     .Concat(_clipHalves.Where(h => now - h.At > PairWindow).Select(h => h.Path)))
            ObsLog.Warn($"camera clip left unpaired: {stale}");
        _cameraHalves.RemoveAll(h => StaleCamera(h));
        _clipHalves.RemoveAll(h => now - h.At > PairWindow);
        _deletedUnpaired.RemoveWhere(p => !_clipHalves.Any(h => h.Path == p));
    }

    void Pair()
    {
        foreach (var clip in _clipHalves.ToList())
        {
            int i = _cameraHalves.FindIndex(c => c.Save == clip.Save);
            if (i < 0)
                continue;
            string raw = _cameraHalves[i].Path;
            _cameraHalves.RemoveAt(i);
            _clipHalves.Remove(clip);
            if (_deletedUnpaired.Remove(clip.Path))
            {
                // Its clip was deleted from the tray before this half came: it goes to the Recycle Bin too, never left alone.
                Logged("camera clip of a deleted clip", () => ClipDeleter.Recycle([raw]));
                continue;
            }
            string target = ClipLibrary.CameraOf(clip.Path);
            try
            {
                HeldFile.Retry(() => File.Move(raw, target, overwrite: false)); // OBS's file, just written
                bool free = _settings.Output.FreeLocalCopies;
                if (clip.Cut > 0) // it ends at the same moment as its clip
                    RunLow(() => Engine.Share.PhraseCut.Apply(target, clip.Cut), () => CloudFolders.Saved(target, free, shown: false));
                else
                    CloudFolders.Saved(target, free, shown: false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                ObsLog.Warn($"camera clip not placed: {e.Message}");
            }
        }
    }

    void OnClipSaved(string rawPath, IReadOnlyList<string> names, bool quick, long savedNumber)
    {
        var save = _pendingSave;
        string app = save.App ?? ClipOrganizer.AppFolderName(null, null, null);
        string final = rawPath;
        try
        {
            if (!ClipOrganizer.IsAt(rawPath, save.Target)) // written there already (the replay on the disk)
            {
                string target = ClipOrganizer.TargetPath(_pipeline?.ClipsFolder ?? Path.GetDirectoryName(rawPath)!, app,
                    DateTime.Now, _settings.Output.PerAppFolders);
                final = ClipOrganizer.Move(rawPath, target);
            }
        }
        catch (Exception e)
        {
            ObsLog.Warn($"could not move clip: {e.Message}");
        }
        // Smart Save's phrase is cut first: naming the tracks writes into the file, and a cloud folder must not free it before.
        double cut = Engine.Share.PhraseCut.For(savedNumber, _pendingCut);
        if (cut > 0)
            _pendingCut = null;
        // A save of another length has no camera file (like the quick clip); from RAM it is cut to its length first.
        bool noCamera = quick || save.Length > 0, later = cut > 0 || save.Keep > 0;
        void Settled(double c, DateTime endUtc) => Settle(final, names, noCamera, c, endUtc, savedNumber, save.Trail);
        if (!later)
            Settled(0, save.AskedUtc);
        _lastClip = final;
        _lastSaved = final;
        _undoClip = later ? null : final; // a clip still being cut is not offered for deleting yet: the cut holds it
        long free = SaveWatch.FreeBytes(final);
        long bytes = File.Exists(final) ? new FileInfo(final).Length : 0;
        string? problem0 = _saveWatch.Saved(bytes, free);
        var late = _saveWatch.TakeLate(); // after Saved: a write long after the give-up is said late, without the chime
        if (problem0 is { } problem)
        {
            if (later)
                Settled(0, save.AskedUtc);
            _undoClip = final;
            NotSaved(problem);
            return;
        }
        _clipsSaved++;
        _savedSinceStep = true; // a lighter step waiting for it is taken on the next tick
        _savedSinceDisplays = true; // so is a change of screens
        _savedSinceEncoder = true; // and an encoder's next try
        _savedSinceSoundLag = true; // and a new engine for the sound's buffering
        ObsLog.Info($"clip saved{(save.ByVoice ? " by voice" : "")}: {final}");

        _tray.FlashSaved();
        if (_settings.General.SoundOnSave && late is null)
            PlayChime();
        string title = late is { } asked ? Text.Format("toast.savedLate", asked.ToLocalTime().ToString("HH:mm")) : Text.Get("toast.saved");
        Notify(title, $"{app} • {Text.Duration(save.Seconds)}" + (save.ByVoice ? " • " + Text.Get("toast.byVoice") : ""),
            later ? null : final); // a phrase cut or a cut to length rewrites the file next: nothing to drag out yet
        RefreshTray();
        if (later)
        {
            bool done = false;
            RunLow(() => done = Engine.Share.PhraseCut.Apply(final, cut, save.Keep), () =>
            {
                // Marks in the phrase cut off are gone with it. Not cut (the file held, a probe error): neither are the camera
                // file and the pointer trail, or they no longer line up with the clip.
                Settled(done ? cut : 0, done && save.AskedUtc != default ? save.AskedUtc - TimeSpan.FromSeconds(cut) : save.AskedUtc);
                if (_lastSaved == final) // no newer clip since
                    _undoClip = final;
                RefreshTray();
                EnforceFolderLimit();
            });
        }
        else
            EnforceFolderLimit();
        if (_saveWatch.ShouldWarnLowDisk(free, DateTime.UtcNow))
            WarnLowDisk(final, free);
        RebuildIfWaiting();
    }

    /// <summary>A saved clip's tracks named, its camera file placed beside it (with the same phrase cut), its marks kept, and the clip listed.</summary>
    /// <param name="endUtc">When the clip ends now (its save, less the phrase cut off it).</param>
    /// <param name="save">Its <see cref="CapturePipeline.SaveNumber"/>: its camera clip is the one of the same save.</param>
    void Settle(string clip, IReadOnlyList<string> names, bool quick, double cut, DateTime endUtc, long save,
        IReadOnlyList<(double BeforeEnd, double X, double Y)>? trail)
    {
        WriteMarks(clip, endUtc);
        NameTracks(clip, names);
        if (trail is { Count: > 0 })
        {
            try
            {
                Engine.CursorTrail.Write(clip, trail, cut);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                ObsLog.Warn($"pointer trail not written: {e.GetType().Name}"); // the clip is fine; its zoom just cannot follow the pointer
            }
        }
        if (!quick && _pipeline?.HasCameraFile == true)
        {
            _clipHalves.Add((save, clip, DateTime.UtcNow, cut));
            PlaceCameraIfPaired();
        }
        Index(clip);
    }

    /// <summary>Slow file work on a thread of its own at the lowest priority (the engine runs above normal), then <paramref name="then"/> here.</summary>
    void RunLow(Action work, Action then)
    {
        _background++;
        new Thread(() =>
        {
            try
            {
                work();
            }
            finally
            {
                BackgroundDone(then);
            }
        }) { IsBackground = true, Name = "Phrase cut", Priority = ThreadPriority.Lowest }.Start();
    }

    /// <summary>A saved clip or screenshot joins the list of files Kairos made (the folder limit only removes those).</summary>
    void Index(string path)
    {
        try
        {
            _clipIndex.Add(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ObsLog.Warn($"clip index: {e.Message}");
        }
        CloudFolders.Saved(path, _settings.Output.FreeLocalCopies);
    }

    /// <summary>"Low disk space", a moment after the saved card (so both are read).</summary>
    void WarnLowDisk(string clip, long free)
    {
        string drive = (Path.GetPathRoot(clip) ?? "").TrimEnd('\\');
        ObsLog.Warn($"low disk space: {free / (1024 * 1024)} MB left on {drive}");
        Once(3500, () => Warn(LowDiskToast(free, drive, RecycleBin.BytesOn(drive + "\\"))));
    }

    /// <summary>
    /// "Low disk space": what is left on <paramref name="drive"/>, and what its Recycle Bin holds when that is 1 GB or more
    /// (the folder limit only recycles clips, so emptying the bin is what frees the space).
    /// </summary>
    public static (string Title, string Detail) LowDiskToast(long free, string drive, long binBytes) => (Text.Get("toast.lowDisk"),
        binBytes >= 1L << 30
            ? Text.Format("toast.lowDiskBin", NameInLine(Ui.SettingsViewModel.FormatSize(free)), Text.Ltr(drive), NameInLine(Ui.SettingsViewModel.FormatSize(binBytes)))
            : Text.Format("toast.lowDiskBody", NameInLine(Ui.SettingsViewModel.FormatSize(free)), Text.Ltr(drive)));

    void EnforceFolderLimit()
    {
        if (_settings.Output.MaxFolderGb > 0 && _pipeline != null)
        {
            string folder = _pipeline.ClipsFolder;
            int limit = _settings.Output.MaxFolderGb;
            // The clips kept with the star (the window writes that list) never go.
            // The cloud apps looked for again each time (not once a process): one signed in to since, its clips would go from the cloud too.
        Task.Run(() => StorageJanitor.Enforce(folder, limit, _clipIndex, CloudFolders.Under(folder, CloudFolders.Find(new WindowsCloudSources())),
            new ClipIndex(ClipIndex.KeptPath)));
        }
    }

    async Task ShotAfterLook(bool byVoice)
    {
        for (int wait = 0; wait < 100 && ScreenshotGrabber.BusyWithLook; wait++) // a look gives up after 2 s (ScreenCheck)
            await Task.Delay(25);
        TakeScreenshot(byVoice, again: true);
    }

    /// <summary>
    /// Saves a picture of what is being captured where a clip would go. The GPU copy and the PNG happen off the UI
    /// thread; a press while one is under way is ignored.
    /// </summary>
    void TakeScreenshot(bool byVoice = false, bool again = false)
    {
        var pipeline = _pipeline;
        if (pipeline == null)
        {
            ShotFailed();
            return;
        }
        if (ScreenshotGrabber.Busy)
        {
            // The screen watch's small look takes a frame or two: the press is taken just after it, never lost (review
            // 2026-11-14); a press during another screenshot is still ignored.
            if (ScreenshotGrabber.BusyWithLook && !again)
                _ = ShotAfterLook(byVoice);
            else if (again && ScreenshotGrabber.BusyWithLook)
                ShotFailed(); // the look outlasted the wait: said, never lost silently
            return;
        }
        string app = CapturedApp() ?? ClipOrganizer.AppFolderName(null, null, null);
        string target = ClipOrganizer.TargetPath(pipeline.ClipsFolder, app, DateTime.Now, _settings.Output.PerAppFolders, ".png");
        // The capture that gives the picture, at its own size: no camera, never the 9:16 band (taken here: a rebuild may follow).
        var (source, mayWarm) = pipeline.ShotSource();
        var shot = ScreenshotGrabber.GrabSource(source, mayWarm, TimeSpan.FromSeconds(2));
        Task.Run(async () =>
        {
            string? path = null;
            try
            {
                if (await shot is { } frame)
                    CpuPriority.AtGameLevel(() => path = ScreenshotWriter.Write(target, frame));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.ExternalException)
            {
                ObsLog.Warn($"screenshot not saved: {e.Message}");
            }
            _ui.BeginInvoke(() => OnShotTaken(path, app, byVoice));
        });
    }

    void OnShotTaken(string? path, string app, bool byVoice)
    {
        if (path == null)
        {
            ShotFailed();
            return;
        }
        Index(path);
        _shotsSaved++;
        ObsLog.Info($"screenshot saved{(byVoice ? " by voice" : "")}: {path}");
        _lastShot = path;
        _lastSaved = path;
        _undoClip = path;
        _tray.FlashSaved();
        if (_settings.General.SoundOnSave)
            PlayMuted(ShotSound.Play, 400);
        Notify(Text.Get("toast.shot"), app + (byVoice ? " • " + Text.Get("toast.byVoice") : ""), path);
        RefreshTray();
        EnforceFolderLimit();
    }

    /// <summary>
    /// The Status page's picture size and the canvas it shows, or null for none: nothing records, the scene is let go (it
    /// is never attached for this) or recording falls behind.
    /// </summary>
    (int Width, int Height, int CanvasWidth, int CanvasHeight)? PreviewSize(int maxWidth = PreviewWire.MaxWidth, int maxHeight = PreviewWire.MaxHeight)
    {
        (int W, int H)? canvas;
        try
        {
            canvas = _ui.Invoke(() => _pipeline is { PictureAttached: true } p && (p.BufferActive || p.Recording) && !_lag.Behind ? p.Base : ((int, int)?)null);
        }
        catch (Exception e) when (e is InvalidOperationException or ObjectDisposedException)
        {
            return null;
        }
        return canvas is { } c && PreviewWire.Size(c.W, c.H, maxWidth, maxHeight) is { Width: > 0 } size ? (size.Width, size.Height, c.W, c.H) : null;
    }

    /// <summary>
    /// One Status page's live picture: the canvas small, about 30 times a second (<see cref="PreviewTap"/>); what it may
    /// show is looked at 4 times a second. Ends with the page's connection.
    /// </summary>
    sealed class PreviewFeed : IPreviewFeed
    {
        readonly EngineApp _app;
        long _seen, _nextLook;
        byte[]? _picture;
        bool _showing;

        public PreviewFeed(EngineApp app)
        {
            _app = app;
            PreviewTap.Open();
        }

        public ScreenshotFrame? Next(out bool none)
        {
            none = false;
            if (Environment.TickCount64 >= _nextLook)
            {
                _nextLook = Environment.TickCount64 + 250;
                var size = _app.PreviewSize();
                none = _showing && size == null; // told once, as the picture goes
                _showing = size != null;
                PreviewTap.Want(size);
            }
            return PreviewTap.Take(ref _seen, ref _picture);
        }

        public void Dispose() => PreviewTap.Close();
    }

    /// <summary>
    /// One Status page's live picture shared on the card (<see cref="PreviewShare"/>, as OBS Studio draws its own): every
    /// frame of the canvas, never through memory. What it may show is looked at with each line, 4 times a second.
    /// </summary>
    sealed class CardPreviewFeed : ICardPreviewFeed
    {
        readonly EngineApp _app;

        public CardPreviewFeed(EngineApp app)
        {
            _app = app;
            PreviewShare.Open();
        }

        public string Line()
        {
            PreviewShare.Want(_app.PreviewSize(PreviewShare.MaxWidth, PreviewShare.MaxHeight));
            return PreviewShare.Refused ? PreviewWire.RefusedLine
                : PreviewShare.Shared is { } s ? FormattableString.Invariant($"{s.Width} {s.Height} {s.Handle}") : "";
        }

        public void Dispose() => PreviewShare.Close();
    }

    /// <summary>Undo for an accidental save: sends the clip saved last in this session to the Recycle Bin.</summary>
    void DeleteLastClip()
    {
        string? clip = _undoClip;
        _undoClip = null;
        if (clip != null && File.Exists(clip))
        {
            try
            {
                ClipDeleter.Recycle([.. ClipLibrary.FilesOf(clip)]); // its camera file goes with it
                if (_clipHalves.Any(h => h.Path == clip))
                    _deletedUnpaired.Add(clip); // and one still to come follows it (PlaceCameraIfPaired)
                ObsLog.Info($"deleted from the tray: {clip}");
                if (_lastClip == clip)
                    _lastClip = _pipeline != null ? NewestClip(_pipeline.ClipsFolder) : null;
                if (_lastShot == clip)
                    _lastShot = null;
                if (_lastSaved == clip)
                    _lastSaved = null;
            }
            catch (Exception e)
            {
                ObsLog.Warn($"could not delete clip: {e.Message}");
            }
        }
        RefreshTray();
    }

    /// <summary>The newest video in the clips folder, as the Clips page lists them (no hidden folders or caches).</summary>
    static string? NewestClip(string folder) => ClipLibrary.NewestVideo(folder);

    /// <summary>Plays the save chime with system capture muted for a moment, so the chime stays out of future clips.</summary>
    void PlayChime() => PlayMuted(Chime.Play, SaveSound.MuteMs(SaveSound.ReadValid()));

    /// <summary>Plays a feedback sound with the captured system audio muted meanwhile, so it never lands in a clip.</summary>
    void PlayMuted(Action play, int milliseconds)
    {
        var pipeline = _pipeline;
        if (pipeline is not { HearsKairos: true })
        {
            play(); // nothing that is recorded hears it: no gap in the game's sound
            return;
        }
        _muteHolds.Begin(pipeline);
        pipeline.SetSystemMuted(true);
        play();
        Once(milliseconds, () =>
        {
            if (_muteHolds.End(pipeline) && ReferenceEquals(pipeline, _pipeline)) // the last of these sounds still playing
                pipeline.SetSystemMuted(false);
        });
    }

    readonly MuteHolds _muteHolds = new();

    void TogglePause()
    {
        _pausedByUser = !_pausedByUser;
        UpdateBufferState();
    }

    void ToggleRecording()
    {
        if (_pipeline is not { } p)
            return;
        bool was = p.Recording;
        if (was && p.RecordStartedUtc is { } startedUtc && RecordingStop.IsDoubleFire(startedUtc, DateTime.UtcNow))
        {
            ObsLog.Info("recording: a second press within 1 s of the start: ignored");
            return;
        }
        string? target = null;
        if (!was && GraphicsDevice.Lost())
        {
            // No picture can come, and such an output never finishes stopping: the tick starts Kairos again.
            Warn(RecordFailedToast());
            return;
        }
        if (!was)
        {
            // Like a clip: in the folder of what is being recorded (Desktop, or the game), named with the time it starts.
            _recordingApp = CapturedApp() ?? ClipOrganizer.AppFolderName(null, null, null);
            target = ClipOrganizer.FreePath(ClipOrganizer.TargetPath(p.ClipsFolder, _recordingApp, DateTime.Now, _settings.Output.PerAppFolders), _pendingSave?.Target);
        }
        bool now = p.ToggleRecording(target);
        _recordingPath = now ? target ?? _recordingPath : null;
        if (!was)
            _recordMarks.Clear();
        if (!was && now)
            Notify(Text.Get("toast.recordStarted"),
                _settings.Hotkeys.Record.Length > 0 ? Text.Format("toast.recordHint", _settings.Hotkeys.Record) : "");
        else if (!was)
        {
            Warn(RecordFailedToast());
            if (!p.BufferActive) // the buffer runs on the same encoder: the encoder works, the recording's file does not
                TryNextEncoder("a recording");
        }
        RefreshTray();
    }

    void TogglePauseRecording()
    {
        if (_pipeline is not { } p || !p.TogglePauseRecording())
            return;
        var st = p.GetStatus();
        Notify(Text.Get(st.RecordingPaused ? "toast.recordPaused" : "toast.recordResumed"),
            Ui.StatusLogic.RecordingDetail(st.RecordingSeconds, st.RecordingBytes));
        RefreshTray();
    }

    /// <summary>The recording file is closed: it becomes the last clip (to play or share), with a note of its length and size.</summary>
    void OnRecordingStopped(string path, double seconds, IReadOnlyList<string> names)
    {
        // An update pressed during the recording goes ahead now (after this clip's toast and last-clip note).
        _ui.BeginInvoke(TryApplyUpdate);
        long bytes = File.Exists(path) ? new FileInfo(path).Length : 0;
        if (bytes > 0)
        {
            _lastClip = _lastSaved = path; // it plays already, in fragments; the tray shares it (never deletes it: no _undoClip)
            try
            {
                _marks.Add(path, [.. _recordMarks.Where(s => s <= seconds)]);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                ObsLog.Warn($"marks: {e.Message}");
            }
            FinishRecording(path, names);
            ObsLog.Info($"recording saved: {path} ({seconds:F1} s)");
            if (SaveWatch.RecordingMustStop(SaveWatch.FreeBytes(path)))
                Warn((Text.Get("toast.recordSaved"), Text.Get("toast.notSaved.disk")));
            else
            {
                Notify(Text.Get("toast.recordSaved"), $"{_recordingApp} • " + Ui.StatusLogic.RecordingDetail(seconds, bytes));
                if (_settings.General.SoundOnSave) // the same chime as a saved clip
                    PlayChime();
            }
        }
        RefreshTray();
        RebuildIfWaiting();
    }

    /// <summary>Stopped recordings still being made normal MP4s (<see cref="FinishRecording"/>): an update waits for them.</summary>
    int _finishing;

    /// <summary>The last recording's finish: the next one waits for it (one copy on the disk at a time).</summary>
    Task _finished = Task.CompletedTask;

    readonly CancellationTokenSource _leaving = new();

    /// <summary>
    /// The recording and its camera file, if any, made normal MP4s on a pool thread (<see cref="RecordingFinish"/>); then
    /// their sound tracks named and the cloud told, so it uploads the final file once with the names in it.
    /// </summary>
    void FinishRecording(string path, IReadOnlyList<string> names)
    {
        _finishing++;
        string camera = ClipLibrary.CameraOf(path);
        var ct = _leaving.Token;
        _finished = _finished.ContinueWith(_ =>
        {
            try
            {
                RecordingFinish.Faststart(path, ct);
                RecordingFinish.Faststart(camera, ct);
            }
            catch (Exception e) // the recording stays in fragments, still whole; the names and the cloud still follow
            {
                ObsLog.Warn($"recording finish: {e.GetType().Name}: {e.Message}");
            }
            if (!ct.IsCancellationRequested)
                _ui.BeginInvoke(() =>
                {
                    _finishing--;
                    NameTracks(path, names);
                    CloudFolders.Saved(path, _settings.Output.FreeLocalCopies);
                    CloudFolders.Saved(camera, _settings.Output.FreeLocalCopies, shown: false);
                    TryApplyUpdate();
                });
        }, TaskScheduler.Default);
    }

    /// <summary>A problem: the amber card, shown even with the save notes turned off, over a full-screen game too.</summary>
    void Warn((string Title, string Detail) toast) => _toast.Show(toast.Title, toast.Detail, Text.IsRightToLeft, ToastIcon.Warning);

    /// <summary>A screenshot could not be taken: said even with the save notes off, over the game it was taken in.</summary>
    void ShotFailed() => _toast.Show(Text.Get("toast.shotFailed"), "", Text.IsRightToLeft);

    /// <summary>The last game in front that Kairos could not open (<see cref="CapturePipeline.CannotEnterGame"/>).</summary>
    (string Exe, string Title)? _unentered;

    /// <summary>The game Kairos cannot open fills the screen in exclusive full screen now (<see cref="WatchUnenteredGame"/>).</summary>
    bool _unenteredInFront;

    /// <summary>Each time the game comes in front: a look begun before it left and came back stops.</summary>
    int _unenteredVisit;

    /// <summary>
    /// On the tray's tick: a game Kairos cannot open that comes to fill the screen in exclusive full screen has its
    /// recorded picture looked at (the screen copy can come out black there, where some recorders stop recording; in
    /// Borderless it records as it is). Black, it gets the Borderless tip at once, over the game, so no more clips
    /// are lost before the player knows (<see cref="BorderlessTips"/>); a picture that records gets nothing.
    /// </summary>
    void WatchUnenteredGame(FullscreenApp? front)
    {
        bool inFront = _unentered is { } game && string.Equals(front?.Exe, game.Exe, StringComparison.OrdinalIgnoreCase)
            && SaveToast.FullScreenGame;
        if (inFront && !_unenteredInFront && _pipeline is { } p && !_tips.Told(_unentered!.Value.Exe))
            _ = CheckUnenteredPicture(p, _unentered.Value, ++_unenteredVisit);
        _unenteredInFront = inFront;
        if (_tips.Pending)
            ShowTip();
    }

    /// <summary>
    /// The picture recorded while the game fills the screen: black at two looks 10 s apart (a loading screen is black
    /// for a moment, never twice), it is told to the player (<see cref="BorderlessTips.SawBlack"/>).
    /// </summary>
    async Task CheckUnenteredPicture(CapturePipeline p, (string Exe, string Title) game, int visit)
    {
        bool Left() => PipelineGone(p) || !_unenteredInFront || visit != _unenteredVisit;
        try
        {
            foreach (int wait in new[] { 5000, 10_000 })
            {
                await Task.Delay(wait);
                if (Left() || !await ScreenIsBlack(p, $"{game.Exe} in exclusive full screen"))
                    return;
            }
            if (Left())
                return;
            if (p.HookHdrGameAfterAll(game.Exe))
                return; // washed-out colours are better than black
            ObsLog.Warn($"capture: {game.Exe} fills the screen in exclusive full screen and records black: the Borderless tip");
            _tips.SawBlack(game.Exe, game.Title);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            ObsLog.Warn("game picture check: " + e.Message);
        }
    }

    /// <summary>
    /// The Borderless tip waiting, shown even with the save notes turned off and over the game: the calm card and its
    /// chime (with the save sound on). Never over presentation mode.
    /// </summary>
    void ShowTip()
    {
        // Asked first: the card's own "not shown" line would be logged at every tick of a presentation.
        if ((SaveToast.FullScreenBusy && !SaveToast.FullScreenGame) || !_tips.TryShow(game =>
            {
                var (title, detail) = BorderlessToast(game);
                return _toast.Show(title, detail, Text.IsRightToLeft, ToastIcon.Tip, ToastTiming.Calm);
            }))
            return;
        // Not where the capture hears Kairos (all PC sound, a device fallback): the chime would be in the next clip, and a tip
        // is not worth a gap in the game's sound.
        if (_settings.General.SoundOnSave && _pipeline is not { HearsKairos: true })
            Chime.PlayTip();
    }

    /// <summary>
    /// What the player just did (a clip or screenshot saved, a recording started or saved): the small card (never in
    /// captures; no sound, which a recording would pick up), over a full-screen game too, where it was done (a VALORANT
    /// save showed nothing: Windows calls such a game full screen).
    /// </summary>
    /// <param name="file">
    /// The file saved: away from games the card can be dragged into Discord or a folder. Not a recording: its file is
    /// rewritten for fast start just after.
    /// </param>
    void Notify(string title, string detail, string? file = null)
    {
        if (_settings.General.ToastOnSave)
            _toast.Show(title, detail, Text.IsRightToLeft, action: file != null ? new ToastAction.Drag(file) : null);
    }

    /// <summary>The card's file dragged out, as the Library drags a clip (a copy; the engine's UI thread is STA).</summary>
    void DragOut(string path)
    {
        if (!File.Exists(path))
            return;
        ObsLog.Info("toast: the file dragged out");
        Application.OleRequired();
        _ui.DoDragDrop(new DataObject(DataFormats.FileDrop, new[] { path }), DragDropEffects.Copy);
    }

    void OpenClipsFolder() => ShellPaths.OpenFolder(_pipeline?.ClipsFolder ?? _settings.Output.Folder);

    /// <summary>What the tray shares: the newest clip or screenshot saved in this session, else the newest clip.</summary>
    string? LastSaved => new[] { _lastSaved, _lastClip }.FirstOrDefault(p => p != null && File.Exists(p));

    /// <summary>Opens the settings window on the share panel for the newest clip.</summary>
    void ShareLastClip()
    {
        string? last = LastSaved;
        if (last == null)
            return;
        ShareRequest.Write(ShareRequest.DefaultPath, last, DateTime.UtcNow);
        OpenSettings();
    }

    void OpenSettings()
    {
        // An open window is brought forward by its own listener (no process started for each click on the icon).
        if (EventWaitHandle.TryOpenExisting(AppInfo.SettingsShowEvent, out var shown))
        {
            using (shown)
            {
                // The click on the icon lets Kairos come to the front: passed on, so the window's Activate is not refused.
                AllowSetForegroundWindow(-1);
                shown.Set();
            }
            return;
        }
        // The window's shape at once, the ring turning, while its process starts (about a second): gone at its first frame.
        LoadingWindow.ShowFor(_ui);
        Process.Start(new ProcessStartInfo(ExePath, "--settings") { UseShellExecute = false });
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int processId);

    /// <summary>Downloads the update found (the settings window's Update), then restarts into it when nothing is under way.</summary>
    async Task DownloadUpdate()
    {
        await Task.Run(_updates.Download).ConfigureAwait(true);
        TryApplyUpdate();
    }

    /// <summary>Looks for an update off this thread (Velopack's first steps would hold up hotkeys and the tray).</summary>
    /// <param name="asked">General's Check now (an update whose card was closed is offered again).</param>
    void CheckForUpdate(bool asked = false)
    {
        var now = DateTime.UtcNow;
        string language = Text.Language;
        _ = Task.Run(() => _updates.Check(now, language, asked));
    }

    /// <summary>
    /// A newer Kairos opens the window on its card, once each start until the card is closed with X (owner, 2026-11-26),
    /// when no full-screen app (a game) is in front, so it never covers one; otherwise asked again on the next tick.
    /// </summary>
    void RemindUpdate()
    {
        if (!_updates.RemindDue() || Gaming())
            return;
        _updates.Reminded();
        ObsLog.Info($"update: the window opened on {_updates.Status?.Version}");
        OpenSettings();
    }

    /// <summary>The recorder found beside Kairos and not told of yet (<see cref="OtherRecorders"/>), told once no game is in front.</summary>
    (string Key, string Name)? _otherRecorder;

    /// <summary>The looks for other recorders taken: a minute after the replay first ran, at the first game captured from inside.</summary>
    bool _lookedAfterStart, _lookedAtHook;

    /// <summary>When recording last fell behind with a look for other recorders (one each 10 minutes).</summary>
    DateTime _lookedWhenBehind;

    /// <summary>
    /// Another recorder running beside Kairos, looked for at three moments only (a minute after the replay first runs, when a
    /// game is first captured from inside, when recording falls behind): told once ever per recorder, never over a game.
    /// </summary>
    void TellOtherRecorder(DateTime now)
    {
        bool afterStart = !_lookedAfterStart && now - _bufferActiveSince >= TimeSpan.FromMinutes(1);
        bool atHook = !_lookedAtHook && _pipeline?.GameGivesPicture == true;
        if (afterStart || atHook)
        {
            (_lookedAfterStart, _lookedAtHook) = (_lookedAfterStart || afterStart, _lookedAtHook || atHook);
            LookForOtherRecorders();
        }
        if (_otherRecorder is not { } found || Gaming())
            return;
        var (title, detail) = OtherRecorderToast(found.Name);
        if (!_toast.Show(title, detail, Text.IsRightToLeft, ToastIcon.Tip, ToastTiming.Calm, overGame: false))
            return;
        _otherRecorder = null;
        _hardwareState.RecordersTold.Add(found.Key);
        _hardwareState.Save(HardwarePath);
    }

    /// <summary>Looks for another recorder off this thread (a registry value, a process snapshot, NVIDIA's counters).</summary>
    void LookForOtherRecorders()
    {
        var told = _hardwareState.RecordersTold.ToHashSet();
        bool nvidia = _hardware?.NvidiaDriver != null;
        _ = Task.Run(() =>
        {
            try
            {
                if (OtherRecorders.Find(told, nvidia) is not { } found)
                    return;
                _ui.BeginInvoke(() =>
                {
                    if (_otherRecorder?.Key != found.Key && !_hardwareState.RecordersTold.Contains(found.Key))
                    {
                        ObsLog.Info($"another recorder: {found.Name}");
                        _otherRecorder = found;
                    }
                });
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                ObsLog.Warn($"other recorders: {e.GetType().Name}"); // no message: it may name a user's folder
            }
        });
    }

    /// <summary>
    /// The screen's picture while this pipeline records it (<see cref="ScreenWatch"/>): looked at after the build and every
    /// few seconds after, a copy gone black copied afresh. Read off the canvas small (<see cref="ScreenCheck"/>), never over a
    /// screenshot the user takes.
    /// </summary>
    async Task WatchScreenPicture(CapturePipeline p)
    {
        try
        {
            await ScreenWatch.Run(new ScreenWatchHooks(
                Gone: () => PipelineGone(p),
                // While a game gives the picture the screen is not even copied under it, and while nothing records nothing is
                // copied at all: the canvas tells nothing about it (nor a moment after it is attached again).
                // One app: only while the screen stands in for the app (its own window is never watched: a minimised one
                // keeps its last picture, protected content records black by design).
                Lookable: () => p.ShowsScreen && !p.GameGivesPicture && p.PictureSettled,
                IsBlack: (way, quiet) => ScreenIsBlack(p, way, quiet),
                Wgc: () => p.ScreenWgc,
                UseWgc: p.UseWgcForScreen,
                Keep: wgc => _screenWgc = wgc,
                Delay: wait => Task.Delay(wait),
                Info: ObsLog.Info,
                Warn: ObsLog.Warn));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            ObsLog.Warn("screen check: " + e.Message);
        }
    }

    /// <summary>
    /// A hooked game's picture is watched as the screen's is (<see cref="GameWatch"/>): black for half a minute while its
    /// screen shows a picture, its hook is let go and the screen records it. Looks only while a game gives the picture.
    /// </summary>
    async Task WatchGamePicture(CapturePipeline p)
    {
        static async Task<double?> Lit(IntPtr source, bool mayWarm) =>
            await ScreenshotGrabber.GrabSource(source, mayWarm, TimeSpan.FromSeconds(2), ScreenCheck.Width, ScreenCheck.Height) is { } frame
                ? ScreenCheck.LitShare(frame) : null;
        try
        {
            await GameWatch.Run(new GameWatchHooks(
                Gone: () => PipelineGone(p),
                Hooked: () => p.HookedGame,
                LitGame: () => Lit(p.HookedSource, mayWarm: false),
                // The screen is not copied under a hooked game: its copy is made to show for the look.
                LitScreen: () => Lit(p.ScreenUnderGame, mayWarm: true),
                LetGo: (pid, _) => p.LeaveHookBlack(pid),
                Delay: wait => Task.Delay(wait),
                Info: ObsLog.Info,
                Warn: ObsLog.Warn));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            ObsLog.Warn("game check: " + e.Message);
        }
    }

    /// <summary>A look at <paramref name="p"/>'s picture no longer counts: built again since, or Kairos stopping.</summary>
    bool PipelineGone(CapturePipeline p) => p != _pipeline || _stopped;

    static async Task<bool> ScreenIsBlack(CapturePipeline p, string method, bool quiet = false)
    {
        var looks = new List<string>();
        for (int i = 0; i < 3; i++)
        {
            if (i > 0)
                await Task.Delay(700);
            // The screen copy alone: a camera over the canvas read as a picture over a black screen (review 2026-11-14).
            double? lit = p.PictureSettled ? await ScreenCheck.LookLitScreen(p.ShownScreen) : null;
            looks.Add(lit is { } share ? $"{share:P1}" : "no look");
            if (lit is not { } seen || !ScreenCheck.IsBlack(seen))
            {
                if (!quiet) // the watch's looks every few seconds: only a black one is written down
                    ObsLog.Info($"screen check ({method}): lit {string.Join(", ", looks)}: a picture");
                return false;
            }
        }
        ObsLog.Info($"screen check ({method}): lit {string.Join(", ", looks)}: black");
        return true;
    }

    /// <summary>
    /// A game (an app filling its screen, not Kairos) is in front: the game watcher's look when it runs (its grace keeps a
    /// minimised game counted), else one look at the window in front.
    /// </summary>
    bool Gaming() => !ForegroundApp.IsKairos() && (_watcher?.GameActive ?? GameWatcher.ForegroundIsGame());

    /// <summary>The first start of a newer Kairos says so once; the version that ran is kept in last-version.txt.</summary>
    void SayWhenUpdated(bool hadSettings)
    {
        string file = Path.Combine(SettingsStore.AppDataDir, "last-version.txt");
        try
        {
            string? last = File.Exists(file) ? File.ReadAllText(file).Trim() : null;
            _clearLeftovers |= last != AppInfo.Version; // the version before may have left some
            if (last != AppInfo.Version)
                File.WriteAllText(file, AppInfo.Version);
            if (!UpdateRules.JustUpdated(last, AppInfo.Version, hadSettings))
                return;
            UpdateService.ForgetImportant(SettingsStore.AppDataDir);
            _toast.Show(Text.Format("toast.updated", AppInfo.Display(AppInfo.Version)), Text.Get("toast.updatedDetail"), Text.IsRightToLeft, overGame: false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ObsLog.Warn("last version: " + e.Message);
        }
    }

    /// <summary>
    /// On this thread (where recordings start and stop): a downloaded update goes in unless a recording is under way or the
    /// settings window is in use; then it waits, tried again on the tray's tick and when a recording ends. Kairos comes back
    /// with its window only when a Kairos window was in front (the user was in it), never over a game.
    /// </summary>
    void TryApplyUpdate()
    {
        if (_stopped || !_updates.Settle(_pipeline is { } p && (p.Recording || p.Saving) || _finishing > 0 || _background > 0,
                UpdateRules.WindowBusy(_windowSaidBusy, _windowAsked, DateTime.UtcNow), Gaming()))
            return;
        // Velopack's updater first (it waits for Kairos to leave): if it cannot start, Kairos keeps running and says so.
        if (_updates.Apply(openWindow: ForegroundApp.IsKairos()))
            Shutdown($"an update to {_updates.Status?.Version}");
    }

    /// <summary>"D:\…\Kairos.exe (pid 123)" for the log.</summary>
    static string ProcessName(int id) => $"{ForegroundApp.ImagePath(id) ?? "?"} (pid {id})";

    /// <summary>Leaves Kairos (after an update's hand-over, Velopack's updater then puts the new version in and starts it).</summary>
    /// <param name="closeWindows">Close the settings windows too (not when a new engine takes over: they find it).</param>
    void Shutdown(string why, bool closeWindows = true)
    {
        if (_stopped)
            return;
        ObsLog.Info(LogLines.Session(DateTime.UtcNow - StartedUtc, _clipsSaved, _clipsNotSaved, _shotsSaved, _hotkeyPresses));
        ObsLog.Info($"leaving: {why}");
        _stopped = true;
        Volatile.Write(ref _leavingAt, DateTime.UtcNow.Ticks);
        using var step = ObsLog.Step("leaving: letting go");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        if (closeWindows)
            CloseSettingsWindows();
        _trayTimer.Stop();
        _sceneTimer?.Dispose();
        _frontLook = null;
        if (_frontHook != null)
            _frontHook.On = false;
        _audioWatcher?.Dispose();
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplaysChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        _displayPower?.Dispose();
        _pipe.Dispose();
        _watcher?.Dispose();
        _colours.Dispose(); // the screens' own colours back
        _trophies.Dispose(); // its helper ends now, not with the game
        _hotkeys.Dispose();
        _leaving.Cancel(); // a recording's finish stops between packets and deletes its copy: the recording stays in fragments
        _finished.Wait(TimeSpan.FromSeconds(2));
        _micWatch?.Dispose();
        _cursor.Dispose();
        long before = clock.ElapsedMilliseconds;
        _pipeline?.Dispose();
        _pipeline = null;
        _voice.Dispose();
        ObsLog.Info($"leaving: windows and pipe closed in {before} ms, pipeline freed in {clock.ElapsedMilliseconds - before} ms");
        ObsHost.Shutdown();
        ObsLog.Flush();
        _tray.Dispose();
        _toast.Dispose();
        _trophyToast.Dispose();
        _trophyTheme?.Dispose();
        CrashGuard.Leave();
        Sentinel.End(Sentinel.DefaultPath); // last: a kill while leaving counts as no clean exit
        ExitThread();
    }

    /// <summary>
    /// The settings window runs as its own Kairos process; leaving Kairos from the tray closes it as its own X would
    /// (the window's own close: no kill).
    /// </summary>
    static void CloseSettingsWindows()
    {
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(ExePath)))
        {
            using (process)
            {
                try
                {
                    // Its own copy's windows only: a test or development run never closes the installed Kairos's window.
                    if (process.Id != Environment.ProcessId && process.MainWindowHandle != IntPtr.Zero
                        && string.Equals(process.MainModule?.FileName, ExePath, StringComparison.OrdinalIgnoreCase))
                        process.CloseMainWindow();
                }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // It closed meanwhile, or it is not ours to read.
                }
            }
        }
    }

    /// <summary>The screens' power (<see cref="DisplayPower"/>): a line in the log each change.</summary>
    DisplayPower? _displayPower;

    void OnSessionSwitch(object? sender, SessionSwitchEventArgs e) => ObsLog.Info(LogLines.Session(e.Reason));

    void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.StatusChange) // a battery's or a plan's change comes often and explains nothing
            ObsLog.Info(LogLines.Power(e.Mode));
        if (e.Mode != PowerModes.Resume)
            return;
        _ui.BeginInvoke(() => Once(5000, () =>
        {
            if (_stopped)
                return;
            _colours.DisplaysChanged(); // a driver may give the screens their own colours back on a wake
            if (_libobsFailed)
                Retry(); // a new engine at once: the PC may be fine now
            else if (ObsHost.Started) // not before the engine started (the boot's wait, an update looked for first)
                RequestRebuild("a wake from sleep");
        }));
    }

    // ---------------------------------------------------------------- tray + IPC

    void RefreshTray()
    {
        var st = _pipeline?.GetStatus();
        bool recording = st?.Recording == true;
        bool recordingPaused = st?.RecordingPaused == true;
        bool waiting = WaitingForGame;
        TrayState state = _starting ? TrayState.Starting
            : _error != null && st?.BufferActive != true || _pictureRestarts.Dead ? TrayState.Error
            : recording ? TrayState.Recording
            : _pausedByUser || !_settings.Replay.Enabled ? TrayState.Paused
            : waiting ? TrayState.Waiting
            : st?.BufferActive == true ? TrayState.Active
            : TrayState.Starting;
        // Each path looked at once (on this thread, every 5 s: a clips folder on a sleeping or network drive answers slowly).
        string? last = LastSaved;
        _tray.Update(state, _settings.Replay.QuickEnabled, _settings.Replay.QuickSeconds, _pausedByUser, recording,
            canUndo: _undoClip != null && (_undoClip == last || File.Exists(_undoClip)), canShare: last != null, recordingPaused,
            lastIsShot: last != null && ClipOrganizer.IsPicture(last),
            update: _updates.Status is { Offered: true } update ? AppInfo.Display(update.Version) : null,
            tip: TrayController.Tip(state, !_settings.Replay.Enabled, _settings.Replay.Seconds, _watchedKeys), keys: _watchedKeys);
    }

    string HandleCommand(string command)
    {
        try
        {
            return (string)_ui.Invoke(() => Execute(command));
        }
        catch (Exception e)
        {
            ObsLog.Warn($"command {command}: {e.Message}");
            return JsonSerializer.Serialize(new { error = e.Message }, Ipc.Json);
        }
    }

    string Execute(string command)
    {
        if (command.StartsWith("live ", StringComparison.Ordinal))
        {
            // A slider moving in the settings window: on the sources now, the saved settings untouched.
            _pipeline?.ApplyLive(Ipc.ParseLive(command["live ".Length..]));
            return JsonSerializer.Serialize(new { ok = true }, Ipc.Json);
        }
        if (command.StartsWith("trophy-quiet ", StringComparison.Ordinal))
        {
            // The settings window is about to change this game's achievements itself: not earned, no trophy for them
            if (uint.TryParse(command["trophy-quiet ".Length..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out uint app))
                _trophies.Quiet(app);
            return JsonSerializer.Serialize(new { ok = true }, Ipc.Json);
        }
        if (command.StartsWith("renamed ", StringComparison.Ordinal))
        {
            // The Library renamed a clip: Kairos's own list (the size limit's) follows it, and so do its marks and the last
            // clip's paths, listed or not (a recording is never on the list: its marks were lost). No path is logged.
            var paths = command["renamed ".Length..].Split('\t');
            try
            {
                if (paths.Length == 2)
                {
                    _clipIndex.RenameListed(paths[0], paths[1], _pipeline?.ClipsFolder ?? _settings.Output.Folder);
                    if (RenamedInPlace(paths[0], paths[1]) && File.Exists(paths[1]))
                    {
                        _marks.Rename(paths[0], paths[1]);
                        string? Follow(string? path) => string.Equals(path, paths[0], StringComparison.OrdinalIgnoreCase) ? paths[1] : path;
                        (_lastClip, _lastShot, _lastSaved, _undoClip) = (Follow(_lastClip), Follow(_lastShot), Follow(_lastSaved), Follow(_undoClip));
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                ObsLog.Warn("library rename: Kairos's list of its clips was not updated");
            }
            return JsonSerializer.Serialize(Status(), Ipc.Json);
        }
        if (command is "save" or "quick" or "toggle" or "record" or "pause-record" or "screenshot" or "delete-last" or "mark")
            ObsLog.Info("command: " + command); // the settings window's buttons, or Kairos.exe --send (a Stream Deck, a macro)
        switch (command)
        {
            case "save": SaveClip(false); break;
            case "quick": SaveClip(true); break;
            case "toggle": TogglePause(); break;
            case "record": ToggleRecording(); break;
            case "pause-record": TogglePauseRecording(); break;
            case "screenshot": TakeScreenshot(); break;
            case "mark": MarkMoment(); break;
            case "open-settings": OpenSettings(); break;
            case "voice-enroll": _voice.StartEnroll(); break;
            case "voice-test": _voice.StartTest(); break;
            case "voice-cancel": _voice.Cancel(); break;
            case "voice-delete": _voice.DeletePhrase(); break;
            case "voice-enroll-shot": _voice.StartEnroll(VoiceAction.Shot); break;
            case "voice-delete-shot": _voice.DeletePhrase(VoiceAction.Shot); break;
            case "delete-last": DeleteLastClip(); break;
            case "hotkeys-typing": // a hotkey box has focus: what is typed there runs nothing
                if (!_hotkeys.Suspended)
                {
                    _hotkeys.Suspend();
                    ObsLog.Info("hotkeys: not watched while one is typed in the settings");
                }
                break;
            case "hotkeys-typed": ResumeHotkeys("typing ended"); break;
            case "update-check": CheckForUpdate(asked: true); break;
            case "update-dismiss": _updates.Dismiss(); break;
            case "trophy-test": ShowSampleTrophy(); break;
            case "update-download": _ = DownloadUpdate(); break;
#if DEV_TOOLS
            // L14's measurement (Kairos.exe --send, tools\graphics-thread-ab.ps1): dev builds only, never published (C26).
            case "dev-graphics-critical" or "dev-graphics-normal":
                ObsLog.Info($"cpu priority: {CpuPriority.SetGraphicsThread(command == "dev-graphics-critical")} (measurement)");
                break;
#endif
            case "exit":
                _ui.BeginInvoke(() => Leave("the exit command"));
                return JsonSerializer.Serialize(new { exiting = true }, Ipc.Json);
            case "restart": // the Status page's error card
                ObsLog.Info("command: restart");
                _ui.BeginInvoke(() => RestartFromWindow());
                break;
            case "apply":
                ApplyFromDisk();
                break;
            case "caps":
                ObsHost.LoadLater(); // the encoder list is complete
                return JsonSerializer.Serialize(Caps(), Ipc.Json);
            case "cameras":
                // Asked only once the camera is turned on in the settings: win-dshow loads then, never before.
                return JsonSerializer.Serialize(ObsHost.Started ? ObsHost.Cameras().Select(c => new NameValue(c.Name, c.Value)).ToList() : [], Ipc.Json);
            case "status" or "status busy":
                // Only the settings window asks twice a second, saying whether it is in use.
                _windowSaidBusy = command == "status busy";
                _windowAsked = DateTime.UtcNow;
                break;
            default:
                return JsonSerializer.Serialize(new { error = $"unknown command {command}" }, Ipc.Json);
        }
        return JsonSerializer.Serialize(Status(), Ipc.Json);
    }

    /// <summary>
    /// The engine's error as the tray and the window show it: the build's or the replay's own, or a replay that runs
    /// and gets no picture (<see cref="PictureRestarts.Dead"/>), which the window is told as a replay that is off.
    /// </summary>
    string? ShownError => _error ?? (_pictureRestarts.Dead ? "No picture reaches the replay" : null);

    EngineStatus? PipelineStatus()
    {
        if (_pipeline is not { } p)
            return null;
        string behindFor = CausingGame(p, DateTime.UtcNow); // StepWhenBehind's own state: no second rule for when a step comes
        bool willStep = LagRelief.WillStep(behindFor, soft: false, p.Relief, p.NextRelief, _hardwareState.ReliefFor(behindFor), _noFurtherSteps.Contains(behindFor),
            p.Recording);
        var status = p.GetStatus() with { NvidiaNote = _nvidiaNote, Behind = LagRelief.Warn(_lag.Behind, willStep) };
        return _pictureRestarts.Dead ? status with { BufferActive = false } : status;
    }

    StatusDto Status() => new(
        PipelineStatus(),
        _lastClip, ShownError, _pausedByUser,
        _watcher != null && !_watcher.GameActive,
        AppInfo.Version,
        _voice.Status(),
        _lastShot,
        _updates.Status,
        _updates.Look,
        Environment.ProcessId);

    /// <summary>
    /// A sound mixer (SteelSeries Sonar, GoXLR) here for the first time: the sound set up for it once, before this build
    /// records. Asked at every build (the start, a wake from sleep, a save), so a mixer turned on while Kairos runs is too.
    /// </summary>
    void SetUpMixers()
    {
        var (speakers, mics) = (List("wasapi_output_capture", "device_id"), List("wasapi_input_capture", "device_id"));
        string? defaultMic = Engine.Audio.CoreAudio.DefaultCaptureId();
        bool separate = Engine.Audio.ProcessAudioSupport.Available;
        var done = Engine.Audio.MixerSetup.FirstTime(_settings, speakers, mics, defaultMic, separate);
        if (done.Count == 0)
            return;
        // The same setup onto the file as saved, not this copy written whole (it can be older than the file).
        SettingsStore.Update(SettingsStore.DefaultPath, s => Engine.Audio.MixerSetup.FirstTime(s, speakers, mics, defaultMic, separate));
        foreach (string line in done)
            ObsLog.Info($"audio: {line}");
    }

    /// <summary>A libobs source's list (devices, windows) as names and values; none before libobs starts.</summary>
    static List<NameValue> List(string source, string prop) =>
        ObsHost.Started ? ObsHost.ListProperty(source, prop).Select(i => new NameValue(i.Name, i.Value)).ToList() : [];

    CapsDto Caps()
    {
        string versionFile = Path.Combine(AppContext.BaseDirectory, "libobs-version.txt");
        return new CapsDto(
            // The Quality page reads the screen each mode records (Apps the primary, Full screen its own).
            ObsHost.Started ? [.. ObsHost.Monitors().Select(AsRecorded)] : [],
            ObsHost.Started ? WindowTarget.AppWindows(ObsHost.ListProperty("window_capture", "window")) : [],
            List("wasapi_input_capture", "device_id"),
            List("wasapi_output_capture", "device_id"),
            ObsHost.Started ? [.. UsableEncoders()] : [],
            File.Exists(versionFile) ? File.ReadAllText(versionFile).Trim() : "",
            Engine.Audio.CoreAudio.DefaultRenderId(),
            _hardware?.RefreshHz ?? 0,
            Engine.Audio.CoreAudio.DefaultCaptureId(),
            Engine.Audio.CoreAudio.Mics(),
            Engine.Audio.CoreAudio.DefaultCallsId());
    }

    /// <summary>
    /// A screen with its own rate and the size its clips are: a stretched resolution in the shape the screen shows it, as
    /// the build records it (1440x1080 stretched on a 1080p panel: 1920x1080).
    /// </summary>
    static MonitorInfo AsRecorded(MonitorInfo m)
    {
        if (Displays.For(m.Id) is not { } screen)
            return m with { Hz = 0 };
        var (w, h) = Displays.Shown(screen.Device, m.Width, m.Height);
        return m with { Hz = Displays.Mode(screen.Device).Hz, Width = w, Height = h };
    }

    Engine.Audio.CoreAudio.MicWatch? _micWatch;
    int _micCheckPosted;

    /// <summary>
    /// The device the microphone opens (<see cref="Engine.Audio.MicChoice.Opened"/>): on Default, not a Bluetooth
    /// headset's call microphone while another real one is here. Windows is asked only when a microphone opens on Default.
    /// </summary>
    string MicOpened()
    {
        var a = _settings.Audio;
        if (!(a.Layout == AudioLayout.Separate || a.Mic || _settings.Voice.Enabled) || a.MicDevice is not ("" or "default"))
            return a.MicDevice;
        string opened = Engine.Audio.MicChoice.Opened(a.MicDevice, Engine.Audio.CoreAudio.Mics(), List("wasapi_input_capture", "device_id"));
        if (opened != a.MicDevice && opened != _pipeline?.MicDevice) // said once: at the build, or when a device change brings it
            ObsLog.Info("microphone: Default is a Bluetooth headset's: another microphone opens instead");
        return opened;
    }

    /// <summary>A recording device came, went or became Windows' default (on Windows' thread): Default's choice is made again, once.</summary>
    void MicDevicesChanged()
    {
        if (Interlocked.Exchange(ref _micCheckPosted, 1) != 0)
            return;
        try
        {
            _ui.BeginInvoke(() =>
            {
                Volatile.Write(ref _micCheckPosted, 0);
                if (!_stopped && _pipeline is { HasMic: true } p)
                    p.UseMicDevice(MicOpened());
            });
        }
        catch (Exception e) when (e is InvalidOperationException or ObjectDisposedException)
        {
            // Kairos is leaving.
        }
    }

    /// <summary>
    /// The Quality page's formats: what the card encodes, as libobs's own tests asked its driver (QSV only for an Intel
    /// screen). One that failed to start here still shows: greyed, it read as "not supported" to players whose card has
    /// it (owner, 2026-11-26); picked again, it is tried again (<see cref="ChoseFormat"/>).
    /// </summary>
    IReadOnlyList<string> UsableEncoders()
    {
        var ids = ObsHost.EncoderIds();
        return _hardware is { } hw ? SmartSetup.Usable(ids, hw) : ids;
    }

    // ---------------------------------------------------------------- black box

    /// <summary>The exe of the last game in front (the black box looks its name up only when it changes).</summary>
    string? _blackBoxGame;

    /// <summary>
    /// What the ring the last run left held (<paramref name="leftovers"/>, from <see cref="Engine.Replay.RingRecovery.TakeLeftovers"/>)
    /// saved as a clip on a thread of its own at the lowest priority (it reads up to gigabytes), then shown as a saved
    /// clip is: the card, the Library, the tray's share and delete. A failure is a line in the log, nothing shown.
    /// </summary>
    void RecoverInBackground(string leftovers)
    {
        string clips = _pipeline?.ClipsFolder ?? _settings.Output.Folder;
        bool perApp = _settings.Output.PerAppFolders;
        _background++;
        new Thread(() =>
        {
            CpuPriority.Background(true); // below the game for the disk too, as a save is: it writes gigabytes, often mid-game
            Engine.Replay.RingRecovery.Recovered? clip = null;
            try
            {
                clip = Engine.Replay.RingRecovery.Recover(leftovers, clips, perApp);
            }
            finally
            {
                BackgroundDone(() =>
                {
                    if (clip != null)
                        OnRecovered(clip);
                    // The new ring was made while the old one still took its room: on a nearly full drive the replay went to
                    // RAM, and that ring is gone now.
                    if (_settings.Replay is { Enabled: true, OnDisk: true } && !_diskOff && !_stopped && _pipeline is { ReplayOnDisk: false })
                        RequestRebuild("black box done: the replay tries the disk again");
                });
            }
        }) { IsBackground = true, Priority = ThreadPriority.Lowest, Name = "Kairos black box" }.Start();
    }

    void OnRecovered(Engine.Replay.RingRecovery.Recovered clip)
    {
        NameTracks(clip.Path, clip.Tracks);
        Index(clip.Path);
        _lastClip = _lastSaved = _undoClip = clip.Path;
        ObsLog.Info($"black box: the last {clip.Seconds:F0} s before Kairos stopped saved as a clip");
        Notify(Text.Get("toast.recovered"), RecoveredDetail(clip.Game, clip.Seconds), clip.Path);
        RefreshTray();
    }

    /// <summary>The recovered clip's card line: its game and how long it is.</summary>
    public static string RecoveredDetail(string game, double seconds) =>
        Text.Format("toast.recoveredDetail", Text.Ltr(game), Text.Duration((int)Math.Round(seconds)));
}
