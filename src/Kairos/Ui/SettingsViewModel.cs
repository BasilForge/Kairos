using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Windows.Input;
using System.Windows.Threading;
using Kairos.App;
using Kairos.Engine;
using Kairos.Engine.Captions;
using Kairos.Settings;
using CaptureMode = Kairos.Settings.CaptureMode;

namespace Kairos.Ui;

/// <summary>
/// Settings being edited plus live engine status. Edits refresh every binding; option lists are cached so
/// dropdowns are not rebuilt, and the 1 s status poll only refreshes the status properties.
/// </summary>
public sealed partial class SettingsViewModel : INotifyPropertyChanged
{
    static readonly int[] SecondsSteps = [15, 30, 60, 90, 120, 180, 240, 300, 420, 600, 900, 1200];
    internal static readonly string[] StatusProperties =
    [
        nameof(CanCheckUpdates), nameof(IsCheckingUpdates), nameof(UpdateLookText), nameof(UpdateLookOk), nameof(UpdateLookFailed), nameof(UpdateLookIdle), nameof(CpuOnly), nameof(CpuOnlyText),
        nameof(EngineOnline), nameof(State), nameof(StateTitle), nameof(StateDetail), nameof(BufferProgress), nameof(BufferText),
        nameof(QualityPicture), nameof(QualityCodec), nameof(FramesNow), nameof(FramesLosing), nameof(LastClipPath), nameof(LastShotPath),
        nameof(LastClipName), nameof(LastShotName), nameof(HasLastClip), nameof(HasLastShot), nameof(CloudOff), nameof(FolderWarning), nameof(CaptureWarning), nameof(CameraOn), nameof(EffectiveFolder),
        nameof(SaveVisible), nameof(ReplayPauseVisible), nameof(ReplayPauseLabel), nameof(RecordState), nameof(RecordDetail),
        nameof(IsRecording), nameof(IsRecordingLive), nameof(StartPrimaryVisible), nameof(StartGhostVisible), nameof(RecordPauseLabel), nameof(RecordPauseTip),
        nameof(VoiceView), nameof(ShotView), nameof(VoiceStep), nameof(VoiceDone1), nameof(VoiceDone2), nameof(VoiceDone3), nameof(VoiceMessage),
        nameof(VoiceResult), nameof(VoiceLastMatch), nameof(VoiceStrength), nameof(VoiceNote), nameof(ShotNote), nameof(Av1NeedsExtension),
        nameof(ShowErrorActions), nameof(WelcomeView),
        nameof(LengthCost), // Automatic's pick comes with the status
    ];
    /// <summary>
    /// The status names bound on the Status page alone: while another page shows they wait, and they are read again when
    /// it comes back (a new one bound only there joins this list; StatusRaiseTests checks the pages).
    /// </summary>
    internal static readonly HashSet<string> StatusPageOnly =
    [
        nameof(EngineOnline), nameof(StateTitle), nameof(StateDetail), nameof(BufferProgress), nameof(BufferText),
        nameof(QualityPicture), nameof(QualityCodec), nameof(FramesNow), nameof(FramesLosing), nameof(LastClipName), nameof(LastShotName),
        nameof(HasLastClip), nameof(HasLastShot), nameof(FolderWarning), nameof(CaptureWarning), nameof(CameraOn), nameof(SaveVisible),
        nameof(ReplayPauseVisible), nameof(ReplayPauseLabel), nameof(RecordState),
        nameof(RecordDetail), nameof(IsRecording), nameof(IsRecordingLive), nameof(StartPrimaryVisible), nameof(StartGhostVisible), nameof(RecordPauseLabel), nameof(RecordPauseTip), nameof(ShowErrorActions), nameof(WelcomeView),
    ];
    static readonly System.Reflection.PropertyInfo[] StatusGetters = Array.ConvertAll(StatusProperties, name => typeof(SettingsViewModel).GetProperty(name)!);
    /// <summary>The status values the bindings were last told; a name missing here is told with the next status.</summary>
    readonly Dictionary<string, object?> _shown = [];

    AppSettings _s = new();
    string _savedJson = "";
    CapsDto? _caps;
    StatusDto? _status;
    string _message = "";
    readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromMilliseconds(500) };
    readonly DispatcherTimer _messageTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    bool _polling;

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? LanguageChanged;
    /// <summary>Asks the window to show a page ("voice" from the Status card).</summary>
    public event Action<string>? NavigateRequested;

    public SettingsViewModel()
    {
        Load();
        _poll.Tick += (_, _) => Poll();
        _loadTimer.Tick += (_, _) => ReadLoad();
        _firstRead.Tick += (_, _) =>
        {
            _firstRead.Stop();
            ReadLoad();
        };
        _liveTimer.Tick += (_, _) => SaveLive();
        _messageTimer.Tick += (_, _) => { _messageTimer.Stop(); _message = ""; Raise(nameof(Message), nameof(ShowBar)); };
        _applyTimer.Tick += (_, _) => ApplyWaiting();
        SaveNowCommand = new RelayCommand(_ => SendAsync("save"));
        PauseCommand = new RelayCommand(_ => SendAsync("toggle"));
        RecordCommand = new RelayCommand(_ => SendAsync("record"));
        PauseRecordCommand = new RelayCommand(_ => SendAsync("pause-record"));
        OpenFolderCommand = new RelayCommand(_ => OpenFolder(EffectiveFolder));
        ReportCommand = new RelayCommand(_ => SaveReport());
        OpenLastClipCommand = new RelayCommand(_ => { if (HasLastClip) VideoRequested?.Invoke(LastClipPath!); });
        StartEngineCommand = new RelayCommand(_ => StartEngine());
        ApplyCommand = new RelayCommand(_ => Apply(), _ => IsDirty);
        RevertCommand = new RelayCommand(_ => Load(), _ => IsDirty);
        SaveAndCloseCommand = new RelayCommand(_ => AnswerClose(save: true));
        CloseWithoutSavingCommand = new RelayCommand(_ => AnswerClose(save: false));
        KeepOpenCommand = new RelayCommand(_ => AskingClose = false);
        RefreshCapsCommand = new RelayCommand(_ => LoadCapsAsync());
        BrowseFolderCommand = new RelayCommand(_ => BrowseFolder());
        VoiceRecordCommand = new RelayCommand(_ => RecordPhrase("voice-enroll"));
        VoiceTestCommand = new RelayCommand(_ => { TestCard = "clip"; VoiceCommand("voice-test"); });
        VoiceTestShotCommand = new RelayCommand(_ => { TestCard = "shot"; VoiceCommand("voice-test"); });
        VoiceCancelCommand = new RelayCommand(_ => VoiceCommand("voice-cancel"));
        VoiceDeleteCommand = new RelayCommand(_ => VoiceCommand("voice-delete"));
        VoiceRecordShotCommand = new RelayCommand(_ => RecordPhrase("voice-enroll-shot"));
        VoiceDeleteShotCommand = new RelayCommand(_ => VoiceCommand("voice-delete-shot"));
        ScreenshotCommand = new RelayCommand(_ => SendAsync("screenshot"));
        ResetHotkeysCommand = new RelayCommand(_ => ResetHotkeys());
        ShareLastClipCommand = new RelayCommand(_ => { if (HasLastClip) ShareRequested?.Invoke(LastClipPath!); });
        ShareLastShotCommand = new RelayCommand(_ => { if (HasLastShot) ShareRequested?.Invoke(LastShotPath!); });
        ViewLastShotCommand = new RelayCommand(_ => { if (HasLastShot) PictureRequested?.Invoke(LastShotPath!); });
        VoiceSetUpCommand = new RelayCommand(_ => NavigateRequested?.Invoke("voice"));
        ShowHotkeysCommand = new RelayCommand(_ => NavigateRequested?.Invoke("hotkeys"));
        InstallAv1Command = new RelayCommand(_ => InstallAv1());
    }

    public void Start()
    {
        LoadCapsAsync();
        Poll();
        _poll.Start();
        WatchSettingsFile();
    }

    public void Stop()
    {
        if (Voice?.Mode is "enrolling" or "testing") // either card's (the screenshot phrase's too)
            PipeClient.Send("voice-cancel", 800);
        _poll.Stop();
        WindowShown = false; // the load figures and the preview end with the window
        _watcher?.Dispose();
        // A change still waiting is written and applied before the window's process ends (after the volumes still on
        // their way, so none lands after it).
        _liveSends.Wait(1500);
        if (_discarded)
            return; // "close without saving": nothing more written or told
        FlushLive(wait: true);
        if (_applyOwed)
        {
            _applyOwed = false;
            Send("apply", 4000);
        }
        if (IsDirty && !_liveFailed)
            try
            {
                SaveBeforeClose(); // a change in its pause: applied, never dropped
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                ObsLog.Warn($"settings: not saved as the window went ({e.GetType().Name})");
            }
    }

    FileSystemWatcher? _watcher;
    readonly DispatcherTimer _reloadDelay = new() { Interval = TimeSpan.FromMilliseconds(300) };

    /// <summary>
    /// Reloads when settings.json changes outside this window (another window, the tray, a script), so a
    /// window left open can never write an old copy back. Unsaved edits in this window are kept.
    /// </summary>
    void WatchSettingsFile()
    {
        string path = SettingsStore.DefaultPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _reloadDelay.Tick += (_, _) => { _reloadDelay.Stop(); ReloadIfChangedOutside(); };
        _watcher = new FileSystemWatcher(Path.GetDirectoryName(path)!, Path.GetFileName(path))
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
        };
        FileSystemEventHandler changed = (_, _) => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            _reloadDelay.Stop();
            _reloadDelay.Start();
        });
        _watcher.Changed += changed;
        _watcher.Created += changed;
        _watcher.Renamed += (s, e) => changed(s, e);
        _watcher.EnableRaisingEvents = true;
    }

    public void ReloadIfChangedOutside()
    {
        if (IsDirty || LiveDue || ApplyDue)
            return;
        var onDisk = SettingsStore.Load(SettingsStore.DefaultPath);
        if (SettingsStore.Serialize(onDisk) != _savedJson)
            Load();
    }

    /// <summary>Shows instant replay on or off without saving it (used by --render).</summary>
    public void SeedReplay(bool enabled)
    {
        _s.Replay.Enabled = enabled;
        _savedJson = SettingsStore.Serialize(_s);
        RaiseAll();
    }

    /// <summary>Applies a status/caps snapshot directly (used by --render).</summary>
    public void Seed(StatusDto? status, CapsDto? caps)
    {
        _status = status;
        ShowLookForAMoment();
        UpdateLatestPictures(StatusRead.Of(status));
        SetCaps(caps);
        RefreshAudioRowStates();
        FollowLooking();
    }

    /// <summary>A status as if the poll had brought it (the tests' way in).</summary>
    public void SeedStatus(StatusDto status)
    {
        _status = status;
        UpdateLatestPictures(StatusRead.Of(status));
        RaiseStatus();
        FollowLooking();
    }

    /// <summary>
    /// The engine's status changed: only the values that changed are told (the Status page's own only while it shows), the
    /// update bar only when the update did.
    /// </summary>
    void RaiseStatus()
    {
        if (_voiceNote.Length > 0 && Note(_noteCard).Length == 0)
            _voiceNote = ""; // its cause has gone: a later one (a rebuild drops the microphone a moment) is no refused press
        foreach (var getter in StatusGetters)
        {
            string name = getter.Name;
            if (!OnStatusPage && StatusPageOnly.Contains(name))
                continue;
            object? value = getter.GetValue(this);
            if (_shown.TryGetValue(name, out object? shown) && Equals(shown, value))
                continue;
            _shown[name] = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
        ShowLookForAMoment();
        // The card's lines come as a new list with each status but change only with the version: left out of the comparison.
        var update = Update is { } u ? u with { Summary = null } : null;
        if (update == _updateShown)
            return;
        _updateShown = update;
        RaiseUpdate();
        // WPF asks a button again only after input: a bar that just appeared would keep its Update grey until a click.
        CommandManager.InvalidateRequerySuggested();
    }

    Engine.Updates.UpdateStatus? _updateShown;

    /// <summary>The Status page's Latest card asks the window to share a file or to view a screenshot.</summary>
    public event Action<string>? ShareRequested, PictureRequested, VideoRequested;
    public ICommand ShareLastClipCommand { get; }
    public ICommand ShareLastShotCommand { get; }
    public ICommand ViewLastShotCommand { get; }

    public bool HasLastClip => _hasLastClip;
    public bool HasLastShot => _hasLastShot;
    bool _hasLastClip, _hasLastShot;
    public string LastShotName => HasLastShot ? Text.Ltr(Path.GetFileNameWithoutExtension(LastShotPath!)) : Text.Get("status.noShot");
    public System.Windows.Media.Imaging.BitmapSource? LastClipThumbnail { get; private set; }
    public System.Windows.Media.Imaging.BitmapSource? LastShotThumbnail { get; private set; }
    string? _clipThumbFor, _shotThumbFor;

    /// <summary>Small pictures of the latest clip and screenshot, fetched again only when they change.</summary>
    void UpdateLatestPictures(StatusRead read)
    {
        void Fetch(string? path, bool there, ref string? fetchedFor, Action<System.Windows.Media.Imaging.BitmapSource?> set)
        {
            if (string.Equals(path, fetchedFor, StringComparison.OrdinalIgnoreCase))
                return;
            fetchedFor = path;
            set(null);
            if (path == null || !there)
                return;
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            ShellThumbnail.Request(path, image => dispatcher?.BeginInvoke(() => set(image)));
        }
        // Checked on disk once per status (off the window's thread), not by every reader.
        _hasLastClip = read.ClipThere;
        _hasLastShot = read.ShotThere;
        if (_s.General.WelcomeSince is { } since && _hasLastClip && File.GetLastWriteTimeUtc(LastClipPath!) >= since)
        {
            // The first clip since the install (an older one in the folder never counts): shown this session, gone next time.
            _welcomeReady = true;
            Set(() => _s.General.WelcomeSince = null);
            FlushLive();
        }
        Fetch(LastClipPath, read.ClipThere, ref _clipThumbFor, image => { LastClipThumbnail = image; Raise(nameof(LastClipThumbnail)); });
        Fetch(LastShotPath, read.ShotThere, ref _shotThumbFor, image => { LastShotThumbnail = image; Raise(nameof(LastShotThumbnail)); });
    }

    /// <summary>A status with its latest files looked for on disk: read off the window's thread, taken on it.</summary>
    readonly record struct StatusRead(StatusDto? Status, bool ClipThere, bool ShotThere)
    {
        public static StatusRead Of(StatusDto? status) => new(status, File.Exists(status?.LastClip), File.Exists(status?.LastShot));
    }

    void Raise(params string[] names)
    {
        foreach (string n in names)
        {
            _shown.Remove(n); // told now: the next status tells it again
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
        }
    }

    void RaiseAll()
    {
        _shown.Clear(); // every binding reads again: so does the next status
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        if (_lengthRows != null) // the rows shown read again (a row removed meanwhile is not among them)
            foreach (var row in SaveLengths)
                row.Refresh();
    }

    /// <summary>
    /// A change: what applies without a rebuild is written and applied once the changes pause (<see cref="SaveLive"/>);
    /// what needs one (it empties the replay) applies by itself a moment later (<see cref="ApplyWaiting"/>): no Save to press.
    /// </summary>
    void Set(Action change)
    {
        change();
        _s.Normalize();
        IsDirty = SettingsDiff.NeedsRebuild(Saved, _s) || _liveFailed;
        _applyTimer.Stop();
        if (IsDirty && !_liveFailed)
            _applyTimer.Start(); // a slider dragged or a list stepped through: built again once, after the last step
        if (IsDirty)
            _message = "";
        if (SettingsStore.Serialize(_s) != _savedJson)
        {
            _liveTimer.Stop();
            _liveTimer.Start();
        }
        RaiseAll();
    }

    /// <summary>A volume or mute: heard at once (the engine sets it on its sources), and saved with the other live changes.</summary>
    void SetLive(Action change)
    {
        Set(change);
        SendLiveAudio();
    }

    DateTime _liveSentUtc;
    bool _livePending;
    /// <summary>The volume lines in the order they were made: each waits for the one before (never an older one last).</summary>
    Task _liveSends = Task.CompletedTask;

    /// <summary>The volumes and mutes to the engine, at most 20 times a second (the last one always goes).</summary>
    void SendLiveAudio()
    {
        if (_livePending)
            return;
        var wait = TimeSpan.FromMilliseconds(50) - (DateTime.UtcNow - _liveSentUtc);
        if (wait > TimeSpan.Zero)
        {
            _livePending = true;
            _ = Task.Delay(wait).ContinueWith(_ => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                _livePending = false;
                SendLiveAudio();
            }));
            return;
        }
        _liveSentUtc = DateTime.UtcNow;
        string line = Ipc.LiveLine(_s.Audio);
        var send = Send;
        _liveSends = _liveSends.ContinueWith(_ => send(line, 500), TaskScheduler.Default);
    }

    public void Load()
    {
        FlushLive(); // Revert undoes what waits for Save; a live change made a moment ago was applied already
        _applyTimer.Stop();
        _liveFailed = false;
        _s = SettingsStore.Load(SettingsPath);
        _savedJson = SettingsStore.Serialize(_s);
        IsDirty = false;
        RebuildAudioRows();
        RebuildColourRows();
        BuildTextOptions();
        RebuildOptions();
        ApplyTheme(now: true);
        RaiseAll();
    }

    public bool IsDirty { get; private set; }

    // ---------------------------------------------------------------- the update bar

    Engine.Updates.UpdateStatus? Update => _status?.Update;

    void RaiseUpdate() => Raise(nameof(UpdateBarVisible), nameof(UpdatePopupVisible), nameof(UpdateImportant), nameof(UpdateSummary), nameof(UpdateCardTitle),
        nameof(UpdateText), nameof(UpdateActionVisible), nameof(UpdateActionText), nameof(UpdateNotesVisible));

    /// <summary>The Status page is shown (the window sets it).</summary>
    public bool OnStatusPage
    {
        get => _onStatusPage;
        set
        {
            if (_onStatusPage == value)
                return;
            _onStatusPage = value;
            FollowLooking();
            // Its words waited while it was hidden (what they last showed is kept): those that changed are told at once.
            if (value)
                RaiseStatus();
        }
    }
    bool _onStatusPage;

    bool UpdateOffered => Update is { Offered: true };

    /// <summary>The slim bar above every page, once Update was pressed: how the download goes, or Try again.</summary>
    public bool UpdateBarVisible => UpdateOffered && Update!.State != Engine.Updates.UpdateState.Available;

    /// <summary>
    /// A newer Kairos found: its card over the pages (under Share and the editor) with what it brings, Update and X, until
    /// one is pressed; closed with X it is gone for good, only Check now brings it back (owner, 2026-11-26).
    /// </summary>
    public bool UpdatePopupVisible => Update is { State: Engine.Updates.UpdateState.Available, Dismissed: false } u && u.Version != _closedHere;

    /// <summary>The version closed with X here: hidden at once, before the engine's status says so.</summary>
    string? _closedHere;

    public ICommand DismissUpdateCommand => _dismissUpdate ??= new RelayCommand(_ =>
    {
        _closedHere = Update?.Version;
        RaiseUpdate();
        SendAsync("update-dismiss");
    });
    RelayCommand? _dismissUpdate;

    public bool UpdateImportant => Update?.Important == true;

    public string UpdateCardTitle => Update is { } u ? Text.Format("update.ready", AppInfo.Display(u.Version)) : "";

    public IReadOnlyList<string> UpdateSummary => Update?.Summary ?? [];

    public string UpdateText => Update switch
    {
        { State: Engine.Updates.UpdateState.Downloading } u => Text.Format("update.downloading", u.Percent),
        { State: Engine.Updates.UpdateState.WaitingForRecording } => Text.Get("update.waiting"),
        { State: Engine.Updates.UpdateState.WaitingForWindow } => Text.Get("update.waitingWindow"),
        { State: Engine.Updates.UpdateState.WaitingForGame } => Text.Get("update.waitingGame"),
        { State: Engine.Updates.UpdateState.Failed } => Text.Get("update.failed"),
        { State: Engine.Updates.UpdateState.Ready } => Text.Get("update.restarting"),
        { } u => Text.Format("update.available", AppInfo.Display(u.Version)),
        null => "",
    };

    public bool UpdateActionVisible => Update?.State is Engine.Updates.UpdateState.Available or Engine.Updates.UpdateState.Failed;

    public string UpdateActionText => Text.Get(Update?.State == Engine.Updates.UpdateState.Failed ? "update.retry" : "update.now");

    /// <summary>Downloads and restarts into the update; not while settings changes are unsaved (the restart would lose them).</summary>
    public ICommand UpdateCommand => _updateCommand ??= new RelayCommand(_ =>
    {
        FlushLive();
        SendAsync("update-download");
    }, _ => !IsDirty && UpdateActionVisible);
    RelayCommand? _updateCommand;

    public bool UpdateNotesVisible => Update?.NotesUrl != null;

    /// <summary>The window in use beyond unsaved settings: the editor or the share panel open, an edit still saving (the window sets it).</summary>
    public Func<bool> InUse { get; set; } = () => false;

    /// <summary>The status question; "busy" while the window is in use, so a downloaded update waits instead of closing it.</summary>
    internal string StatusQuestion => IsDirty || LiveDue || InUse() ? "status busy" : "status";

    public ICommand UpdateNotesCommand => _updateNotesCommand ??= new RelayCommand(_ =>
    {
        if (Update?.NotesUrl is { } url)
            App.ShellPaths.Open(url);
    });
    RelayCommand? _updateNotesCommand;

    public ICommand OpenDiscordCommand { get; } = new RelayCommand(_ => App.ShellPaths.Open(AppInfo.DiscordUrl));
    /// <summary>The bar's line: a short message after a change applied, or that the settings could not be written.</summary>
    public string Message => _liveFailed ? Text.Get("bar.notSaved") : _message;
    public bool ShowBar => _liveFailed || _message.Length > 0;
    /// <summary>Writing the settings failed (the file held, the disk full): the bar's Save tries again.</summary>
    public bool SaveFailed => _liveFailed;
    public string VersionText => Text.Format("general.version", AppInfo.Display(AppInfo.Version));

    // ---------------------------------------------------------------- auto captions model (General > Storage)

    CaptionModel _captionModel = CaptionModel.Default;
    RelayCommand? _removeCaptionModel;

    /// <summary>The captions engine downloaded with the model (tests give their own).</summary>
    public CaptionRuntime CaptionRuntime { get; set; } = CaptionRuntime.Default;

    public CaptionModel CaptionModel
    {
        get => _captionModel;
        set
        {
            _captionModel = value;
            RefreshCaptionModel();
        }
    }

    /// <summary>The model or the engine is on this PC (a partial model too, or a download cut short: it can be removed).</summary>
    public bool CaptionModelOnDisk => File.Exists(_captionModel.Path) || File.Exists(_captionModel.PartPath) || CaptionRuntime.DiskBytes > 0;

    public string CaptionModelText => CaptionModelOnDisk
        ? Text.Format("general.captionsSize", Math.Max(1, (int)Math.Round(CaptionBytes / (1024.0 * 1024))))
        : Text.Get("general.captionsNone");

    long CaptionBytes => Bytes(_captionModel) + CaptionRuntime.DiskBytes;

    /// <summary>A model's file and its download cut short, in bytes.</summary>
    static long Bytes(CaptionModel model) => new[] { model.Path, model.PartPath }.Sum(f => new FileInfo(f) is { Exists: true } file ? file.Length : 0);

    CaptionModel _arabicCaptionModel = CaptionModel.DefaultArabic;
    RelayCommand? _removeArabicCaptionModel;

    /// <summary>The Arabic model: a big file of its own, so a row of its own, shown once it is on this PC (tests give their own).</summary>
    public CaptionModel ArabicCaptionModel
    {
        get => _arabicCaptionModel;
        set
        {
            _arabicCaptionModel = value;
            RefreshCaptionModel();
        }
    }

    /// <summary>The Arabic model is on this PC (a download cut short too: it can be removed).</summary>
    public bool ArabicCaptionModelOnDisk => File.Exists(_arabicCaptionModel.Path) || File.Exists(_arabicCaptionModel.PartPath);

    public string ArabicCaptionModelText => ArabicCaptionModelOnDisk
        ? Text.Format("general.captionsSize", Math.Max(1, (int)Math.Round(Bytes(_arabicCaptionModel) / (1024.0 * 1024))))
        : Text.Get("general.captionsNone");

    /// <summary>Removes the Arabic model alone: the engine and the Whisper model stay (the first row's).</summary>
    public ICommand RemoveArabicCaptionModelCommand => _removeArabicCaptionModel ??= new RelayCommand(_ =>
    {
        if (App.SideEffects.Held("remove the Arabic captions model"))
            return;
        try
        {
            _arabicCaptionModel.Remove();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // In use by captions running right now: it stays, and the row says so.
        }
        RefreshCaptionModel();
    }, _ => ArabicCaptionModelOnDisk);

    public ICommand RemoveCaptionModelCommand => _removeCaptionModel ??= new RelayCommand(_ =>
    {
        if (App.SideEffects.Held("remove the auto captions engine and model"))
            return;
        try
        {
            _captionModel.Remove();
            CaptionRuntime.Remove();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // In use by captions running right now: it stays, and the row says so.
        }
        RefreshCaptionModel();
    }, _ => CaptionModelOnDisk);

    /// <summary>Reads the model's state again (after the editor downloaded it).</summary>
    public void RefreshCaptionModel()
    {
        Raise(nameof(CaptionModelOnDisk), nameof(CaptionModelText), nameof(ArabicCaptionModelOnDisk), nameof(ArabicCaptionModelText));
        CommandManager.InvalidateRequerySuggested();
    }

    // ------------------------------------------------------------------ cached option lists

    public List<Option> Monitors { get; private set; } = [];
    public List<Option> Windows { get; private set; } = [];
    public List<Option> Speakers { get; private set; } = [];
    public List<Option> Mics { get; private set; } = [];
    public List<Option> Resolutions { get; private set; } = [];
    public List<Option> FpsOptions { get; private set; } = [];
    public List<Option> QuickOptions { get; private set; } = [];
    public List<Option> AudioBitrates { get; private set; } = [];
    public List<Option> FolderLimits { get; private set; } = [];
    public List<Option> Languages { get; } = [.. Text.Languages.Select(l => new Option(l.Name, l.Code))];

    /// <summary>The fixed lists, labelled in the current language (built again after a language switch).</summary>
    void BuildTextOptions()
    {
        _diskDrives = null;
        FpsOptions = [.. new[] { 30, 60, 90, 120, 144, 165, 240 }.Select(f => new Option(Text.Ltr($"{f} {Text.Get("unit.fps")}"), f))];
        QuickOptions = [.. new[] { 10, 15, 20, 30, 45, 60 }.Select(s => new Option(Text.Format("unit.seconds", s), s))];
        AudioBitrates = [.. new[] { 128, 160, 192, 256, 320 }.Select(b => new Option(Text.Ltr($"{b} {Text.Get("unit.kbps")}"), b))];
        FolderLimits =
        [
            new(Text.Get("saving.noLimit"), 0), .. new[] { 25, 50, 100, 200, 500 }.Select(g => new Option(Text.Ltr($"{g} {Text.Get("unit.gb")}"), g)),
            new(Text.Ltr($"1 {Text.Get("unit.tb")}"), 1000),
        ];
        CameraKeyColors = [new(Text.Get("capture.keyGreen"), CameraKey.Green), new(Text.Get("capture.keyBlue"), CameraKey.Blue), new(Text.Get("capture.keyMagenta"), CameraKey.Magenta)];
        if (CameraDevices.Count > 0) // the list's first line is a word too: the cameras' own names stay
            CameraDevices = [new Option(Text.Get(CameraDevices.Count > 1 ? "capture.cameraFirst" : "capture.cameraNone"), ""), .. CameraDevices.Skip(1)];
        LengthOptions = [.. SecondsSteps.Select(s => new Option(Text.Duration(s), s))];
    }

    void SetCaps(CapsDto? caps)
    {
        _caps = caps;
        RebuildOptions();
        RaiseAll();
    }

    void RebuildOptions()
    {
        Monitors = [.. (_caps?.Monitors ?? []).Select(m => new Option(MonitorLabel(m), m.Id))];

        // "[Spotify.exe]: Spotify" read left to right, or a right-to-left window turns its brackets round.
        Windows = [.. (_caps?.Windows ?? []).Select(w => new Option(Text.Ltr(w.Name), w.Value))];

        Speakers = DeviceOptions(_caps?.Speakers);
        Mics = DeviceOptions(_caps?.Mics);
        RebuildResolutions();
    }

    (int W, int H) _resolutionsFor;

    /// <summary>On a screen above 1440p: what the default 1440p does to its clips, and what Native keeps.</summary>
    public string ResolutionHint => BaseSize.H > 1440 ? Text.Get("quality.res4k") : "";

    void RebuildResolutions()
    {
        var size = BaseSize;
        if (size == _resolutionsFor && Resolutions.Count > 0)
            return;
        _resolutionsFor = size;
        Resolutions = [.. ResolutionOptions.For(size.H).Select(r => new Option(ResolutionLabel(r, size), r))];
    }

    static string ResolutionLabel(OutputResolution r, (int W, int H) native) => r switch
    {
        OutputResolution.Native => $"{Text.Get("quality.native")} • {Text.Ltr($"{native.W}×{native.H}")}",
        OutputResolution.P2160 => "4K • 2160p",
        OutputResolution.P1440 => "2K • 1440p",
        OutputResolution.P1080 => "1080p",
        _ => "720p",
    };

    static string MonitorLabel(MonitorInfo m)
    {
        string name = m.Name.Split(':')[0].Trim();
        return $"{name} • {Text.Ltr($"{m.Width}×{m.Height}")}{(m.Primary ? Text.Get("capture.primary") : "")}";
    }

    static List<Option> DeviceOptions(List<NameValue>? devices)
    {
        var list = (devices ?? [])
            .Select(d => new Option(d.Value == "default" ? Text.Get("audio.default") : Text.Ltr(d.Name), d.Value)).ToList();
        if (list.All(o => (string)o.Value != "default"))
            list.Insert(0, new Option(Text.Get("audio.default"), "default"));
        return list;
    }

    // ------------------------------------------------------------------ capture

    public CaptureMode Mode
    {
        get => _s.Capture.Mode;
        set
        {
            Set(() => _s.Capture.Mode = value);
            RebuildResolutions(); // Apps sizes its clips from the primary screen (SceneRules.CanvasScreen)
            Raise(nameof(Resolutions), nameof(Resolution));
        }
    }

    /// <summary>Windows 10 with Apps chosen: the line saying its yellow frame around the app is not in the clip.</summary>
    public bool AppsYellowFrame => Mode == CaptureMode.Window && WindowsCaptureFrame.Shown;

    /// <summary>Shown selection: the saved monitor, or the one the engine will actually use (primary).</summary>
    public string MonitorId
    {
        get => VideoMath.PickMonitor(_caps?.Monitors ?? [], _s.Capture.MonitorId)?.Id ?? _s.Capture.MonitorId;
        set
        {
            if (value == null || value == MonitorId)
                return;
            Set(() => _s.Capture.MonitorId = value);
            RebuildResolutions();
            Raise(nameof(Resolutions), nameof(Resolution));
        }
    }

    /// <summary>Apps mode: the chosen apps, named by their app (by the exe's name while closed).</summary>
    public List<Option> ChosenApps => AppLists().Chosen;

    /// <summary>The open apps not chosen yet.</summary>
    public List<Option> AddableApps => AppLists().Addable;

    (string Apps, List<Option> Windows, List<Option> Chosen, List<Option> Addable)? _appLists;

    /// <summary>The two lists, made again only when the apps or the open windows change (every change raises them all).</summary>
    (List<Option> Chosen, List<Option> Addable) AppLists()
    {
        string apps = string.Join("|", _s.Capture.Apps);
        if (_appLists is not { } made || made.Apps != apps || made.Windows != Windows)
        {
            var chosen = _s.Capture.Apps.Select(App.WindowTarget.AppKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
            made = (apps, Windows, [.. _s.Capture.Apps.Select(a => new Option(AppLabel(a), a))],
                // One line per app: the one in front is recorded, so an app's second window adds nothing.
                [.. Windows.Where(o => !chosen.Contains(App.WindowTarget.AppKey((string)o.Value)))
                    .DistinctBy(o => App.WindowTarget.AppKey((string)o.Value), StringComparer.OrdinalIgnoreCase)]);
            _appLists = made;
        }
        return (made.Chosen, made.Addable);
    }

    public bool CanAddApp => _s.Capture.Apps.Count < CaptureSettings.MaxApps;

    /// <summary>Picking an open app adds it (the list then shows it; this choice empties again).</summary>
    public string? AppToAdd
    {
        get => null;
        set
        {
            if (value is { Length: > 0 } && CanAddApp)
                Set(() => _s.Capture.Apps.Add(value));
        }
    }

    public ICommand RemoveAppCommand => _removeApp ??= new RelayCommand(p =>
    {
        if (p is string app)
            Set(() => _s.Capture.Apps.Remove(app));
    });
    RelayCommand? _removeApp;

    // By its app, not its saved window title (Discord's title is the channel it was on when added).
    string AppLabel(string app) =>
        Windows.FirstOrDefault(o => string.Equals(App.WindowTarget.AppKey((string)o.Value), App.WindowTarget.AppKey(app), StringComparison.OrdinalIgnoreCase))?.Label
        ?? Text.Ltr(App.WindowTarget.ExeName(app) ?? App.WindowTarget.Title(app) ?? app);

    // The camera: off until turned on; its list is asked of the engine only then (win-dshow loads then, never before).
    public bool CameraEnabled
    {
        get => _s.Camera.Enabled;
        set
        {
            Set(() => _s.Camera.Enabled = value);
            if (value && CameraDevices.Count == 0)
                LoadCameras();
        }
    }

    public List<Option> CameraDevices { get; private set; } = [];
    /// <summary>The camera (and its light) is on now: the Status page says so.</summary>
    public bool CameraOn => _status?.Engine?.CameraOn == true;
    /// <summary>
    /// The chosen camera. A null from the list (the saved camera unplugged, or the list not read yet) is WPF's, not the
    /// user's: it never replaces the saved choice.
    /// </summary>
    public string CameraDevice
    {
        get => _s.Camera.Device;
        set
        {
            if (value != null)
                Set(() => _s.Camera.Device = value);
        }
    }
    public CameraLayout CameraLayout { get => _s.Camera.Layout; set => Set(() => _s.Camera.Layout = value); }
    public bool CameraRound { get => _s.Camera.Shape == CameraShape.Round; set => Set(() => _s.Camera.Shape = value ? CameraShape.Round : CameraShape.Square); }
    public double CameraX { get => _s.Camera.X; set => Set(() => _s.Camera.X = value); }
    public double CameraY { get => _s.Camera.Y; set => Set(() => _s.Camera.Y = value); }
    public double CameraSize { get => _s.Camera.Size; set => Set(() => _s.Camera.Size = value); }
    public bool CameraSeparateFile { get => _s.Camera.SeparateFile; set => Set(() => _s.Camera.SeparateFile = value); }
    public bool CameraGreenScreen { get => _s.Camera.GreenScreen; set => Set(() => _s.Camera.GreenScreen = value); }
    public CameraKey CameraKeyColor { get => _s.Camera.KeyColor; set => Set(() => _s.Camera.KeyColor = value); }
    public List<Option> CameraKeyColors { get; private set; } = [];

    void LoadCameras() => Task.Run(LoadCamerasNow);

    void LoadCamerasNow()
    {
        string? reply = PipeClient.Send("cameras", 6000);
        if (reply == null)
            return; // the engine did not answer: the list stays empty, so it is asked again once the engine is online
        List<NameValue> found = [];
        try
        {
            found = JsonSerializer.Deserialize<List<NameValue>>(reply, Ipc.Json) ?? [];
        }
        catch (JsonException)
        {
        }
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            CameraDevices = [new Option(Text.Get(found.Count > 0 ? "capture.cameraFirst" : "capture.cameraNone"), ""),
                .. found.Select(c => new Option(c.Name, c.Value))];
            Raise(nameof(CameraDevices), nameof(CameraDevice));
        });
    }
    public bool CaptureCursor { get => _s.Capture.CaptureCursor; set => Set(() => _s.Capture.CaptureCursor = value); }

    public int SecondsIndex
    {
        get => Array.FindIndex(SecondsSteps, v => v >= _s.Replay.Seconds) is int i and >= 0 ? i : SecondsSteps.Length - 1;
        set => Set(() => _s.Replay.Seconds = SecondsSteps[Math.Clamp(value, 0, SecondsSteps.Length - 1)]);
    }
    public int SecondsMaxIndex => SecondsSteps.Length - 1;
    public string BufferLength => Text.Duration(_s.Replay.Seconds);
    public bool QuickEnabled { get => _s.Replay.QuickEnabled; set => Set(() => _s.Replay.QuickEnabled = value); }
    /// <summary>The quick clip is on but has no hotkey: only the tray menu would save one.</summary>
    public bool QuickNeedsKey => _s.Replay.QuickEnabled && string.IsNullOrWhiteSpace(_s.Hotkeys.Quick);
    public ICommand ShowHotkeysCommand { get; }
    public int QuickSeconds { get => _s.Replay.QuickSeconds; set => Set(() => _s.Replay.QuickSeconds = value); }
    public bool FreshAfterSave { get => _s.Replay.FreshAfterSave; set => Set(() => _s.Replay.FreshAfterSave = value); }

    /// <summary>The replay in a ring file on a drive instead of RAM (<see cref="Engine.Replay.ReplayRing"/>).</summary>
    public bool ReplayOnDisk { get => _s.Replay.OnDisk; set => Set(() => _s.Replay.OnDisk = value); }

    IReadOnlyList<DriveKinds.Drive>? _drives;
    List<Option>? _diskDrives;

    /// <summary>The fixed drives, asked once per window (free space and kind barely change while it is open).</summary>
    IReadOnlyList<DriveKinds.Drive> Drives => _drives ??= FixedDrives();

    /// <summary>The PC's fixed drives; tests set their own.</summary>
    internal static Func<IReadOnlyList<DriveKinds.Drive>> FixedDrives = DriveKinds.Fixed;

    /// <summary>
    /// "D: · HDD · 820 GB free" for each drive (right-to-left marks around the dots keep its order in Arabic); asked only
    /// once the switch is on (a drive scan can wake a sleeping hard disk).
    /// </summary>
    public List<Option> DiskDrives => !ReplayOnDisk ? NoDrives : _diskDrives ??= [.. Drives.Select(d => new Option(
        string.Join(Text.IsRightToLeft ? " \u200F·\u200F " : " · ", new[] { Text.Ltr(d.Name), d.Hdd switch { true => Text.Ltr("HDD"), false => Text.Ltr("SSD"), _ => null },
            Text.Format("capture.diskFree", Text.Ltr(FormatSize(d.FreeBytes))) }.Where(p => p != null)), d.Name))];

    /// <summary>One empty list while the switch is off: a new one on every refresh would make the list pick again.</summary>
    static readonly List<Option> NoDrives = [];

    /// <summary>
    /// The replay's drive: the chosen one, else the clips folder's. The list's own "nothing picked" (null, while it
    /// fills or empties) and the same drive again change nothing: a change refreshes the list, which would set it again.
    /// </summary>
    public string DiskDrive
    {
        get => _s.Replay.DiskDrive ?? (Engine.Replay.DiskReplayPlace.IsFixed(EffectiveFolder) && Path.GetPathRoot(EffectiveFolder) is { Length: > 0 } root
            ? root.TrimEnd('\\').ToUpperInvariant()
            : (Path.GetPathRoot(Environment.SystemDirectory) ?? "C:").TrimEnd('\\'));
        set
        {
            if (!string.IsNullOrEmpty(value) && !value.Equals(DiskDrive, StringComparison.OrdinalIgnoreCase))
                Set(() => _s.Replay.DiskDrive = value);
        }
    }

    /// <summary>The replay's drive is a hard disk: a game on it may load slower.</summary>
    public bool DiskDriveIsHdd => ReplayOnDisk && Drives.FirstOrDefault(d => d.Name.Equals(DiskDrive, StringComparison.OrdinalIgnoreCase))?.Hdd == true;

    /// <summary>The place bar's disk side: the drive's kind once chosen, both kinds while RAM is (no drive asked then).</summary>
    public string DiskKind => !ReplayOnDisk ? "SSD/HDD" : DiskDriveIsHdd ? "HDD" : "SSD";

    // ------------------------------------------------------------------ quality

    /// <summary>
    /// The encoders libobs has, or null while not known: none came yet, or an empty list, sent before libobs starts (the
    /// boot's wait, an update check first, libobs failing). Once it runs there is always x264.
    /// </summary>
    IReadOnlyCollection<string>? EncoderIds => _caps?.Encoders is { Count: > 0 } ids ? ids : null;

    CapsDto? _cardOf;
    IReadOnlyCollection<string> _card = [];

    /// <summary>The encoders of the card that records (<see cref="EncoderCatalog.FirstCard"/>), worked out once per engine answer.</summary>
    IReadOnlyCollection<string>? CardIds
    {
        get
        {
            if (EncoderIds is not { } ids)
                return null;
            if (_cardOf != _caps)
                (_cardOf, _card) = (_caps, EncoderCatalog.FirstCard(ids));
            return _card;
        }
    }

    /// <summary>The chosen format, or what records instead when this card cannot (its card greyed out, never ticked).</summary>
    public VideoCodec Codec
    {
        get => CardIds is { } card ? SmartSetup.ManualCodec(_s.Video.Codec, card) : _s.Video.Codec;
        set => Set(() => _s.Video.Codec = value);
    }
    public bool Av1Available => CodecAvailable(VideoCodec.Av1);
    public bool HevcAvailable => CodecAvailable(VideoCodec.Hevc);
    public bool H264Available => CodecAvailable(VideoCodec.H264);
    bool CodecAvailable(VideoCodec c) => CardIds is not { } card || EncoderCatalog.HasHardware(c, card);

    /// <summary>HDR clips under Windows HDR (<see cref="VideoSettings.Hdr"/>); off, SDR as the screen shows it.</summary>
    public bool RecordHdr { get => _s.Video.Hdr; set => Set(() => _s.Video.Hdr = value); }

    /// <summary>
    /// Each format's line: its size, nothing more. One the card cannot record is greyed out; a note (not supported, an
    /// add-on Windows lacks) read as "your card cannot" to players whose card can (owner, 2026-11-26).
    /// </summary>
    public string Av1Tip => Text.Get("quality.codecAv1Tip");
    public string HevcTip => Text.Get("quality.codecHevcTip");
    public string H264Tip => Text.Get("quality.codecH264Tip");

    /// <summary>
    /// No card encoder, or the card's could not start (<see cref="EngineStatus.CardFailed"/>): the processor records. Not when
    /// relief chose the processor with the card working.
    /// </summary>
    public bool CpuOnly => EncoderIds != null && (!Av1Available && !HevcAvailable && !H264Available || _status?.Engine?.CardFailed == true);

    /// <summary>
    /// Why: NVIDIA's driver is too old for its encoder (the Status page's note: update or restart), the card could not
    /// start (its driver, to reinstall), or it has no encoder.
    /// </summary>
    public string CpuOnlyText => Text.Get(_status?.Engine switch
    {
        { NvidiaNote: { } nvidia } => nvidia,
        { CardFailed: true } => "quality.cardFailed",
        _ => "quality.cpuOnly",
    });

    /// <summary>Whether Windows plays a format (<see cref="CodecPlayback"/>); tests set their own.</summary>
    internal static Func<VideoCodec, bool> Plays = CodecPlayback.CanPlay;

    /// <summary>
    /// AV1 is recorded (chosen, or H.264's HDR clips, AV1 under Windows HDR on a card with it: <see cref="HdrVideo.TenBit"/>,
    /// as the engine says) and Windows cannot play it (Windows 10 often): its free extension is offered.
    /// </summary>
    public bool Av1NeedsExtension => (Codec == VideoCodec.Av1 || RecordHdr && Codec == VideoCodec.H264
                                      && _status?.Engine?.Encoder is { Length: > 0 } id && EncoderCatalog.ById(id).Codec == VideoCodec.Av1)
                                     && !Plays(VideoCodec.Av1);
    public bool Av1Installing { get; private set; }
    public bool Av1InstallReady => !Av1Installing;
    public ICommand InstallAv1Command { get; }

    /// <summary>
    /// The free AV1 Video Extension from the Microsoft Store through winget, hidden; where that did not install it (no
    /// winget, no Store), the Store's page opens instead.
    /// </summary>
    async void InstallAv1()
    {
        Av1Installing = true;
        Raise(nameof(Av1Installing), nameof(Av1InstallReady));
        bool plays = await Task.Run(() =>
        {
            try
            {
                var psi = new ProcessStartInfo(App.ShellPaths.Winget, $"install --id {CodecPlayback.Av1ExtensionId} --source msstore --silent " +
                                                         "--accept-package-agreements --accept-source-agreements --disable-interactivity")
                { UseShellExecute = false, CreateNoWindow = true };
                using var p = Process.Start(psi);
                p?.WaitForExit(180_000);
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
            CodecPlayback.Forget(VideoCodec.Av1);
            return Plays(VideoCodec.Av1); // asked off the window's thread
        });
        if (!plays)
            App.ShellPaths.Open($"ms-windows-store://pdp/?ProductId={CodecPlayback.Av1ExtensionId}");
        Av1Installing = false;
        Raise(nameof(Av1Installing), nameof(Av1InstallReady), nameof(Av1NeedsExtension));
    }

    /// <summary>Saved resolution, or Native when the saved one is not offered on this monitor.</summary>
    public OutputResolution Resolution
    {
        get => Resolutions.Any(o => (OutputResolution)o.Value == _s.Video.Resolution) ? _s.Video.Resolution : OutputResolution.Native;
        set => Set(() => _s.Video.Resolution = value);
    }

    public int Fps { get => _s.Video.Fps; set => Set(() => _s.Video.Fps = value); }
    public QualityPreset Quality { get => _s.Video.Quality; set => Set(() => _s.Video.Quality = value); }
    public int CustomCq { get => _s.Video.CustomCq; set => Set(() => _s.Video.CustomCq = value); }
    public int CustomMbps { get => _s.Video.CustomMbps; set => Set(() => _s.Video.CustomMbps = value); }
    public int PresetLevel
    {
        get => VideoSettings.Level(_s.Video.Preset);
        set => Set(() => _s.Video.Preset = $"p{Math.Clamp(value, 1, VideoSettings.MaxPreset)}");
    }

    /// <summary>The encoder speed in words (<see cref="EncoderCatalog.SpeedStep"/>): faster (1–2), balanced (3–4), best quality (5).</summary>
    public string PresetWord => Text.Get(EncoderCatalog.SpeedStep(_s.Video.Preset, false) switch { 0 => "quality.speedFast", 1 => "quality.speedBalanced", _ => "quality.speedBest" });

    (int W, int H) BaseSize
    {
        get
        {
            var m = VideoMath.PickMonitor(_caps?.Monitors ?? [], SceneRules.CanvasScreen(_s.Capture));
            return m == null ? (2560, 1440) : (m.Width, m.Height);
        }
    }

    public string EstimateText
    {
        get
        {
            var (disk, bytes) = ReplayCost();
            return Text.Format(disk ? "quality.estimateDisk" : "quality.estimate", Text.Ltr(FormatSize(bytes)));
        }
    }

    /// <summary>Beside the replay's length: about what it takes on the disk (or in memory), said to be an estimate.</summary>
    public string LengthCost
    {
        get
        {
            var (disk, bytes) = ReplayCost();
            return Text.Format(disk ? "capture.costDisk" : "capture.costRam", Text.Ltr(FormatSize(bytes)));
        }
    }

    /// <summary>
    /// What the replay takes at its length: its ring on the disk, or its memory; from the quality it records with
    /// (Automatic's own pick once the engine told it, else the chosen settings) and the picture's size.
    /// </summary>
    (bool Disk, long Bytes) ReplayCost()
    {
        var (bw, bh) = BaseSize;
        var video = _s.Video;
        var (w, h) = VideoMath.OutputSize(bw, bh, video.Resolution);
        if (video.Auto && _status?.Engine?.Auto is { } auto)
        {
            video = video with { Codec = EncoderCatalog.ById(auto.Encoder).Codec, Fps = auto.Fps, Quality = auto.Quality };
            (w, h) = (auto.Height * bw / Math.Max(1, bh) & ~1, auto.Height);
        }
        var plan = EncoderPresets.Plan(video.Codec, video.Quality, w, h, video.Fps, video.CustomCq,
            video.CustomMbps, video.Preset);
        if (_s.Replay.OnDisk)
            return (true, Engine.Replay.DiskReplayPlace.RingBytes(
                plan.MaxBitrateKbps + _s.Audio.BitrateKbps * Math.Max(1, _s.Audio.Layout == AudioLayout.Separate ? 6 : 3),
                Engine.Replay.DiskReplayPlace.RingSeconds(_s.Replay))); // the quick clip's seconds too, as the ring holds them
        int estimate = EncoderPresets.EstimateBufferMb(plan.MaxBitrateKbps, _s.Replay.Seconds);
        return (false, Math.Min(estimate, BufferBudget.CapMb(estimate, BufferBudget.PhysicalMemoryBytes)) * 1024L * 1024);
    }

    // ------------------------------------------------------------------ audio

    public bool AudioSystem { get => _s.Audio.System; set => Set(() => _s.Audio.System = value); }
    /// <summary>A null is no choice (the list lost the device: unplugged): the chosen one stays, as the microphone's does.</summary>
    public string SystemDevice
    {
        get => _s.Audio.SystemDevice;
        set
        {
            if (value != null && value != _s.Audio.SystemDevice)
                Set(() => _s.Audio.SystemDevice = value);
        }
    }
    public double SystemVolume { get => Math.Round(_s.Audio.SystemVolume * 100); set => SetLive(() => _s.Audio.SystemVolume = value / 100.0); }
    public bool Mic { get => _s.Audio.Mic; set => Set(() => _s.Audio.Mic = value); }
    public string MicDevice
    {
        get => _s.Audio.MicDevice;
        set
        {
            if (value != null && value != _s.Audio.MicDevice)
                Set(() => _s.Audio.SelectMic(value));
        }
    }
    public double MicVolume { get => Math.Round(_s.Audio.MicVolume * 100); set => SetLive(() => _s.Audio.MicVolume = value / 100.0); }
    public bool SeparateTracks { get => _s.Audio.SeparateTracks; set => Set(() => _s.Audio.SeparateTracks = value); }
    public bool SourceAudioOnly { get => _s.Audio.SourceAudioOnly; set => Set(() => _s.Audio.SourceAudioOnly = value); }

    /// <summary>Apps keep their apps' own sound, Games and screen the game's (<see cref="Engine.SceneRules.GameSoundOnly"/>).</summary>
    public bool SourceAudioPossible => Engine.Audio.ProcessAudioSupport.Available;

    /// <summary>Separate sources need Windows 10 version 2004 or later (an app's own sound).</summary>
    public bool SeparateSourcesAvailable => Engine.Audio.ProcessAudioSupport.Available;

    public string SeparateSourcesNote => SeparateSourcesAvailable ? "" : Text.Get("audio.separateNeedsWindows");
    public int AudioBitrate { get => _s.Audio.BitrateKbps; set => Set(() => _s.Audio.BitrateKbps = value); }


    // ------------------------------------------------------------------ hotkeys

    public string HkSave { get => _s.Hotkeys.Save; set => Set(() => _s.Hotkeys.Save = value ?? ""); }
    public string HkQuick { get => _s.Hotkeys.Quick; set => Set(() => _s.Hotkeys.Quick = value ?? ""); }
    public string HkToggle { get => _s.Hotkeys.ToggleBuffer; set => Set(() => _s.Hotkeys.ToggleBuffer = value ?? ""); }
    public string HkRecord { get => _s.Hotkeys.Record; set => Set(() => _s.Hotkeys.Record = value ?? ""); }
    /// <summary>The pause key in use; picking the recording's keys plus Shift keeps it following them, Backspace leaves none.</summary>
    public string HkPauseRecord
    {
        get => _s.Hotkeys.EffectivePause();
        set => Set(() => _s.Hotkeys.PauseRecord = string.IsNullOrEmpty(value) ? "" : value == HotkeyParser.WithShift(_s.Hotkeys.Record) ? null : value);
    }
    public string HkScreenshot { get => _s.Hotkeys.Screenshot; set => Set(() => _s.Hotkeys.Screenshot = value ?? ""); }

    public ICommand ResetHotkeysCommand { get; }

    /// <summary>Where the settings are saved and how the engine is told (tests: a temp file and no engine).</summary>
    internal string SettingsPath { get; set; } = SettingsStore.DefaultPath;
    internal Func<string, int, string?> Send { get; set; } = (command, timeout) => PipeClient.Send(command, timeout);

    /// <summary>Kairos's own keys back, applied at once like any key.</summary>
    public void ResetHotkeys() => Set(() => _s.Hotkeys = new HotkeySettings());

    public string HkSaveWarning => KeyWarning("save");
    public string HkQuickWarning => KeyWarning("quick");
    public string HkToggleWarning => KeyWarning("toggle");
    public string HkRecordWarning => KeyWarning("record");
    public string HkPauseRecordWarning => KeyWarning("pauseRecord");
    public string HkScreenshotWarning => KeyWarning("screenshot");
    public string HkMark { get => _s.Hotkeys.Mark; set => Set(() => _s.Hotkeys.Mark = value ?? ""); }
    public string HkMarkWarning => KeyWarning("mark");

    /// <summary>The save lengths' rows (one each, three at most): made again only when one is added or removed.</summary>
    public IReadOnlyList<SaveLengthRow> SaveLengths =>
        _lengthRows is { } rows && rows.Count == _s.Hotkeys.Lengths.Count ? rows
            : _lengthRows = [.. _s.Hotkeys.Lengths.Select((_, i) => new SaveLengthRow(this, i))];
    List<SaveLengthRow>? _lengthRows;
    public bool CanAddLength => _s.Hotkeys.Lengths.Count < HotkeySettings.MaxLengths;
    /// <summary>A new row, a minute long and with no key (Kairos adds no default keys).</summary>
    public ICommand AddLengthCommand => _addLength ??= new RelayCommand(_ => Set(() => _s.Hotkeys.Lengths.Add(new SaveLength())), _ => CanAddLength);
    RelayCommand? _addLength;
    /// <summary>The lengths a row offers: the replay's own steps.</summary>
    public IReadOnlyList<Option> LengthOptions { get; private set; } = []; // one list for every row, built again with the language

    internal SaveLength LengthAt(int index) => _s.Hotkeys.Lengths[Math.Min(index, _s.Hotkeys.Lengths.Count - 1)];
    internal void SetLength(int index, Action<SaveLength> change) => Set(() => change(_s.Hotkeys.Lengths[index]));
    internal void RemoveLength(int index) => Set(() => _s.Hotkeys.Lengths.RemoveAt(index));
    internal string LengthWarning(int index) => KeyWarning(HotkeySettings.LengthId(index));

    /// <summary>
    /// The line under a hotkey box: the action before it in the list that has the same key or pad combo (the engine gives
    /// it to the first only), a key games use too, or a single pad button; "" when fine. Each action's label is
    /// "hotkeys." + its id.
    /// </summary>
    string KeyWarning(string id)
    {
        var keys = _s.WatchedHotkeys();
        int at = Array.FindIndex(keys, k => k.Id == id);
        if (at < 0 || HotkeyParser.Binding(keys[at].Key) is not { } mine)
            return "";
        for (int i = 0; i < at; i++)
            if (mine.Equals(HotkeyParser.Binding(keys[i].Key)))
                return Text.Format("hotkeys.usedBy", _s.Hotkeys.LengthFor(keys[i].Id) is { } length
                    ? Text.Format("hotkeys.saveLast", Text.Ltr(Text.Duration(length.Seconds))) : Text.Get("hotkeys." + keys[i].Id));
        return mine switch
        {
            Hotkey key when HotkeyParser.UsedInGames(key) => Text.Get("hotkeys.gameKey"),
            uint pad when uint.IsPow2(pad) => Text.Get("hotkeys.gameButton"),
            _ => "",
        };
    }

    // ------------------------------------------------------------------ general

    public string Folder { get => _s.Output.Folder; set => SetFolder(value ?? ""); }

    /// <summary>
    /// A new clips folder; this window's log and its report write it %CLIPS% from now on, as the engine's log does (the
    /// one read when the window opened left the new one in a report: D:\Sara\Clips).
    /// </summary>
    void SetFolder(string folder)
    {
        Set(() => _s.Output.Folder = folder);
        if (_s.Output.Folder is { Length: > 0 } chosen)
            Engine.ObsLog.ClipsFolder = chosen;
    }
    public bool PerAppFolders { get => _s.Output.PerAppFolders; set => Set(() => _s.Output.PerAppFolders = value); }

    /// <summary>OneDrive, Dropbox and Google Drive on this PC: one press saves new clips in its Kairos folder.</summary>
    public IReadOnlyList<Option> CloudChoices => _cloudChoices ??= [.. Clouds().Select(c => new Option(CloudName(c.Kind), c.Path))];
    IReadOnlyList<Option>? _cloudChoices;
    public bool HasCloud => Clouds().Count > 0;

    /// <summary>The cloud apps on this PC (<see cref="App.CloudFolders.OnThisPc"/>); tests and renders set their own.</summary>
    internal static Func<IReadOnlyList<App.CloudFolder>> Clouds = App.CloudFolders.OnThisPc;
    public ICommand SaveToCloudCommand => _saveToCloud ??= new RelayCommand(p =>
    {
        if (p is string provider)
            SetFolder(Path.Combine(provider, AppInfo.Name));
    });
    RelayCommand? _saveToCloud;

    static string CloudName(App.CloudKind kind) => kind switch
    {
        App.CloudKind.OneDrive => "OneDrive",
        App.CloudKind.Dropbox => "Dropbox",
        _ => "Google Drive",
    };

    App.CloudFolder? FolderCloud => App.CloudFolders.Under(Folder, Clouds());
    /// <summary>The clips folder is in OneDrive or Dropbox: the switch to keep saved files online only shows.</summary>
    public bool ShowsFreeLocal => FolderCloud is { Streams: false };
    /// <summary>The clips folder is in Google Drive, which keeps them online by itself.</summary>
    public bool ShowsCloudStreams => FolderCloud is { Streams: true };
    /// <summary>The clips folder is in a cloud whose app is not running: said, as nothing uploads until it runs.</summary>
    /// <remarks>Read on every change and every status poll: the process snapshot is taken at most every few seconds.</remarks>
    public string CloudOff
    {
        get
        {
            var cloud = FolderCloud;
            if (_cloudOff is not { } c || c.Kind != cloud?.Kind || DateTime.UtcNow - c.At > TimeSpan.FromSeconds(5))
                _cloudOff = c = (cloud?.Kind, DateTime.UtcNow,
                    cloud != null && !App.CloudFolders.ClientRunning(cloud.Kind) ? Text.Format("general.cloudOff", CloudName(cloud.Kind)) : "");
            return c.Text;
        }
    }
    (App.CloudKind? Kind, DateTime At, string Text)? _cloudOff;
    public bool FreeLocalCopies { get => _s.Output.FreeLocalCopies; set => Set(() => _s.Output.FreeLocalCopies = value); }
    public int MaxFolderGb { get => _s.Output.MaxFolderGb; set => Set(() => _s.Output.MaxFolderGb = value); }
    public bool StartWithWindows { get => _s.General.StartWithWindows; set => Set(() => _s.General.StartWithWindows = value); }
    public bool CheckUpdates { get => _s.General.CheckUpdates; set => Set(() => _s.General.CheckUpdates = value); }

    // ------------------------------------------------------------------ check now (General's update row)

    Engine.Updates.UpdateLook? Look => _status?.Look;

    /// <summary>The engine's count of looks when Check now was pressed; null before any press (a daily look is not shown).</summary>
    int? _lookAsked;

    /// <summary>An installed Kairos can look (a development run cannot): the button shows.</summary>
    public bool CanCheckUpdates => Look?.Works == true;

    /// <summary>Pressed, and the engine has not ended a look since: "Checking…", the button waits.</summary>
    public bool IsCheckingUpdates => _lookAsked is { } asked && (Look?.Done ?? 0) <= asked;

    /// <summary>How the look after the press ended; null before a press or while it runs.</summary>
    Engine.Updates.LookResult? Answered => _lookAsked is { } asked && Look is { } look && look.Done > asked ? look.Last : null;

    /// <summary>
    /// The button's words: Check now, "Checking…", then for a moment how it went (up to date, the version found while its
    /// bar shows, or could not check), and Check now again (no version on the row, the result in the button).
    /// </summary>
    public string UpdateLookText => IsCheckingUpdates ? Text.Get("general.checking") : Answered switch
    {
        Engine.Updates.LookResult.UpToDate => Text.Get("general.upToDate"),
        Engine.Updates.LookResult.Failed => Text.Get("general.checkFailed"),
        Engine.Updates.LookResult.Found when Update is { } found => Text.Format("update.available", AppInfo.Display(found.Version)),
        _ => Text.Get("general.checkNow"),
    };

    public bool UpdateLookOk => Answered == Engine.Updates.LookResult.UpToDate;
    public bool UpdateLookFailed => Answered == Engine.Updates.LookResult.Failed;
    /// <summary>Check now itself (its refresh icon shows).</summary>
    public bool UpdateLookIdle => !IsCheckingUpdates && Answered == null;

    static readonly string[] LookProperties =
        [nameof(IsCheckingUpdates), nameof(UpdateLookText), nameof(UpdateLookOk), nameof(UpdateLookFailed), nameof(UpdateLookIdle)];

    /// <summary>How long the button says how the look went.</summary>
    static readonly TimeSpan LookShown = TimeSpan.FromSeconds(3);
    System.Windows.Threading.DispatcherTimer? _lookTimer;

    /// <summary>A look's ending just came in the status: shown in the button for a moment (<see cref="LookShown"/>).</summary>
    void ShowLookForAMoment()
    {
        if (Answered == null || _lookTimer != null)
            return;
        _lookTimer = new System.Windows.Threading.DispatcherTimer { Interval = LookShown };
        _lookTimer.Tick += (_, _) => EndLookShown();
        _lookTimer.Start();
    }

    /// <summary>The moment is over: Check now again.</summary>
    internal void EndLookShown()
    {
        _lookTimer?.Stop();
        _lookTimer = null;
        _lookAsked = null;
        Raise(LookProperties);
        CommandManager.InvalidateRequerySuggested();
    }

    public ICommand CheckUpdatesNowCommand => _checkNowCommand ??= new RelayCommand(_ =>
    {
        _lookTimer?.Stop();
        _lookTimer = null;
        _lookAsked = Look?.Done ?? 0;
        _closedHere = null; // an update it finds shows its card again
        Raise(LookProperties);
        SendAsync("update-check");
    }, _ => CanCheckUpdates && !IsCheckingUpdates);
    ICommand? _checkNowCommand;
    public bool OnlyWhenGaming { get => _s.General.OnlyWhenGaming; set => Set(() => _s.General.OnlyWhenGaming = value); }
    /// <summary>Read once (the whole sound file), not with every setting's change; the two buttons below read it again.</summary>
    public bool HasOwnSaveSound => _ownSaveSound ??= SaveSound.ReadValid() != null;
    bool? _ownSaveSound;

    public ICommand ChooseSaveSoundCommand => field ??= new RelayCommand(_ =>
    {
        if (App.SideEffects.Held("sound picker"))
            return;
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = $"{Text.Get("general.soundFiles")}|*.wav;*.mp3;*.m4a;*.ogg;*.opus;*.flac;*.aac;*.mp4;*.mkv;*.mov" };
        if (dialog.ShowDialog() == true && SaveSound.Import(dialog.FileName))
        {
            _ownSaveSound = null;
            Raise(nameof(HasOwnSaveSound));
        }
    });

    public ICommand DefaultSaveSoundCommand => field ??= new RelayCommand(_ =>
    {
        SaveSound.Clear();
        _ownSaveSound = null;
        Raise(nameof(HasOwnSaveSound));
    });

    public bool SoundOnSave { get => _s.General.SoundOnSave; set => Set(() => _s.General.SoundOnSave = value); }
    public bool ToastOnSave { get => _s.General.ToastOnSave; set => Set(() => _s.General.ToastOnSave = value); }
    /// <summary>Applied at once: written, and the window opens again in it (with any change still waiting for Save).</summary>
    public string Language
    {
        get => _s.General.Language;
        set
        {
            Set(() => _s.General.Language = value ?? Text.Fallback);
            FlushLive();
            if (_s.General.Language == Text.Language)
                return;
            ApplyLanguage(_s.General.Language);
            LanguageChanged?.Invoke();
        }
    }

    // ------------------------------------------------------------------ Smart Save

    public bool VoiceEnabled { get => _s.Voice.Enabled; set => Set(() => _s.Voice.Enabled = value); }
    public VoiceSensitivity VoiceSensitivity { get => _s.Voice.Sensitivity; set => Set(() => _s.Voice.Sensitivity = value); }

    Engine.Voice.VoiceStatus? Voice => _status?.Voice;
    /// <summary>The text key of the last refused phrase button, and the card it was on ("clip" or "shot").</summary>
    string _voiceNote = "", _noteCard = "clip";

    /// <summary>
    /// The card a test was started from ("clip" or "shot"): it shows the test. A test listens for both phrases and
    /// says which one it heard.
    /// </summary>
    public string TestCard
    {
        get => _testCard;
        set
        {
            _testCard = value;
            Raise(nameof(VoiceView), nameof(ShotView));
        }
    }
    string _testCard = "clip";

    /// <summary>The clip phrase's card: "none", "ready", "enrolling" or "testing".</summary>
    public string VoiceView => Voice?.Mode switch
    {
        "enrolling" when Voice.EnrollingFor == "clip" => "enrolling",
        "testing" when _testCard == "clip" => "testing",
        _ => Voice?.HasPhrase == true ? "ready" : "none",
    };

    /// <summary>The screenshot phrase's card: "none", "ready", "enrolling" or "testing".</summary>
    public string ShotView => Voice?.Mode switch
    {
        "enrolling" when Voice.EnrollingFor == "shot" => "enrolling",
        "testing" when _testCard == "shot" => "testing",
        _ => Voice?.HasShotPhrase == true ? "ready" : "none",
    };
    public string VoiceStep => Text.Format("voice.step", Math.Min(3, (Voice?.Samples ?? 0) + 1));
    public bool VoiceDone1 => Voice?.Samples >= 1;
    public bool VoiceDone2 => Voice?.Samples >= 2;
    public bool VoiceDone3 => Voice?.Samples >= 3;
    public string VoiceMessage => Voice?.Message is { } key && key.StartsWith("voice.err.") ? Text.Get(key) : "";
    public string VoiceResult => Voice?.LastScore == null ? ""
        : Text.Get(!Voice.LastMatch ? "voice.notMatched" : Voice.LastPhrase == "shot" ? "voice.matchedShot" : "voice.matchedClip");
    public bool VoiceLastMatch => Voice?.LastMatch == true;
    public double VoiceStrength => Voice is { LastScore: double score } v ? Engine.Voice.PhraseMatcher.Strength(score, v.Threshold) : 0;
    public string VoiceNote => Note("clip");
    public string ShotNote => Note("shot");

    /// <summary>
    /// The refused button's note, under its own card, until what caused it is gone (it stayed after the microphone had
    /// started), and then for good (<see cref="RaiseStatus"/>).
    /// </summary>
    string Note(string card) => card != _noteCard ? "" : _voiceNote switch
    {
        "voice.err.engine" when _status == null => Text.Get(_voiceNote),
        "voice.err.smartSaveOff" when !VoiceEnabled && Voice?.Available != true => Text.Get(_voiceNote),
        "voice.err.noMic" when Voice?.Available != true => Text.Get(_voiceNote),
        "voice.err.files" when Voice?.ModelsFound == false => Text.Get(_voiceNote),
        _ => "",
    };

    public ICommand VoiceRecordCommand { get; }
    public ICommand VoiceTestCommand { get; }
    public ICommand VoiceTestShotCommand { get; }
    public ICommand VoiceCancelCommand { get; }
    public ICommand VoiceDeleteCommand { get; }
    public ICommand VoiceRecordShotCommand { get; }
    public ICommand VoiceDeleteShotCommand { get; }
    public ICommand ScreenshotCommand { get; }
    public ICommand VoiceSetUpCommand { get; }

    void VoiceCommand(string command)
    {
        _voiceNote = _status == null ? "voice.err.engine"
            : Voice?.ModelsFound == false && command is "voice-enroll" or "voice-enroll-shot" or "voice-test" ? "voice.err.files"
            // Test with Smart Save off and the microphone not recorded: nothing opens it, and no setting changes behind the player
            : Voice?.Available != true && command == "voice-test" && !VoiceEnabled ? "voice.err.smartSaveOff"
            : Voice?.Available != true && command is "voice-enroll" or "voice-enroll-shot" or "voice-test" ? "voice.err.noMic"
            : "";
        _noteCard = command.EndsWith("-shot", StringComparison.Ordinal) || command == "voice-test" && _testCard == "shot" ? "shot" : "clip";
        Raise(nameof(VoiceNote), nameof(ShotNote));
        if (_voiceNote.Length == 0)
            SendAsync(command);
    }

    /// <summary>Recording a phrase means Smart Save is wanted: it is turned on (at once where the microphone is there already).</summary>
    void RecordPhrase(string command)
    {
        if (!VoiceEnabled)
            VoiceEnabled = true;
        FlushLive();
        VoiceCommand(command);
    }

    /// <summary>The share panel's last choices.</summary>
    public ShareSettings SharePrefs => _s.Share;

    /// <summary>The share choices, saved at once (any change waiting for Save stays pending).</summary>
    public void RememberShare(ShareSettings share)
    {
        Set(() => _s.Share = share.Copy());
        FlushLive();
    }

    bool _themeWaiting;

    /// <summary>
    /// Puts the chosen theme on every window: once before the next frame however many changes came (a drag in the picker sets
    /// it on every mouse move), or at once (<paramref name="now"/>: the settings just read, before any window draws with them).
    /// </summary>
    void ApplyTheme(bool now = false)
    {
        if (System.Windows.Application.Current is not { } app)
            return;
        if (now)
        {
            _themeWaiting = false;
            ThemeAccent.Apply(app.Resources, ThemeChoice.Resolve(_s.Appearance));
        }
        else if (!_themeWaiting)
        {
            _themeWaiting = true;
            _poll.Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
            {
                if (_themeWaiting)
                    ApplyTheme(now: true);
            });
        }
    }

    public string EffectiveFolder => _status?.Engine?.ClipsFolder is { Length: > 0 } f ? f : _s.Output.Folder;

    // ------------------------------------------------------------------ live status

    public bool EngineOnline => _status != null;

    /// <summary>Instant replay (the buffer kept in the background); off, Kairos is a plain recorder.</summary>
    public bool ReplayEnabled { get => _s.Replay.Enabled; set => Set(() => _s.Replay.Enabled = value); }
    /// <summary>Save clip and the instant replay pause need the buffer.</summary>
    public bool SaveVisible => EngineOnline && _s.Replay.Enabled;
    public bool ReplayPauseVisible => SaveVisible;
    public string ReplayPauseLabel => Text.Get(PausedByUser ? "status.resume" : "status.pause");

    // Recording: while it runs, the action row's Start becomes Stop (with the time), Pause on its end.
    public string RecordState => StatusLogic.RecordState(_status);
    public string RecordDetail => _status?.Engine is { Recording: true } r
        ? StatusLogic.RecordingDetail(r.RecordingSeconds, r.RecordingBytes)
        : "";
    public bool IsRecording => Recording;
    public bool IsRecordingLive => RecordState == "recording";
    /// <summary>Instant replay off: recording is the page's main action.</summary>
    public bool StartPrimaryVisible => EngineOnline && !Recording && !_s.Replay.Enabled;
    public bool StartGhostVisible => EngineOnline && !Recording && _s.Replay.Enabled;
    // An icon alone beside "Pause instant replay": its name says what it pauses.
    public string RecordPauseLabel => Text.Get(RecordingPaused ? "tray.resumeRecord" : "tray.pauseRecord");
    /// <summary>Pause's part on Stop is its icon alone: its name, then its key when it has one, in its tooltip (as the row's own "Name (Key)").</summary>
    public string RecordPauseTip => HkPauseRecord is { Length: > 0 } key ? $"{RecordPauseLabel} ({key})" : RecordPauseLabel;
    bool PausedByUser => _status?.PausedByUser == true;
    bool Recording => _status?.Engine?.Recording == true;

    /// <summary>active | paused | waiting | recording | error | offline</summary>
    bool RecordingPaused => _status?.Engine?.RecordingPaused == true;

    /// <summary>The instant replay card's state (the recording has its own card).</summary>
    public string State => StatusLogic.ReplayState(_status, _s.Replay.Enabled);

    public string StateTitle => Text.Get("status." + State);

    public string StateDetail => StatusLogic.ReplayDetail(State);

    public double BufferProgress => _s.Replay.Enabled && _status?.Engine is { BufferTargetSeconds: > 0 } e ? (double)e.BufferSeconds / e.BufferTargetSeconds : 0;
    public string BufferText => !_s.Replay.Enabled ? Text.Get("status.replayOff")
        : _status?.Engine is { } e ? $"{Text.Duration(e.BufferSeconds)} / {Text.Duration(e.BufferTargetSeconds)}" : "–";

    public string QualityPicture => _status?.Engine is { } e ? $"{e.Height}p{Math.Round(e.Fps)}" : "–";
    public string QualityCodec => _status?.Engine is { } e ? $"{CodecName(e.Encoder)} • {EncoderText}" : "";

    /// <summary>What the recorder writes (the Status page's frame rate), while this window looks.</summary>
    public FrameRateHistory FrameHistory { get; } = new();
    public string FramesNow => FrameHistory.Rates.Count > 0 ? FormattableString.Invariant($"{Math.Round(FrameHistory.Latest)}") : "–";
    /// <summary>Pictures were lost in the last 20 s (the frame rate shows in the warning colour).</summary>
    public bool FramesLosing => FrameHistory.LostShare is { } lost && Math.Round(lost * 100, 1) > 0;

    /// <summary>A share as the load figures say it: one decimal under 10 %.</summary>
    static string Percent(double percent) => percent.ToString(percent < 9.95 ? "0.0" : "0", System.Globalization.CultureInfo.InvariantCulture);

    void NoteFrames()
    {
        if (_status?.Engine is { } e && (e.BufferActive || e.Recording))
            FrameHistory.Add(e.Frames, Environment.TickCount64 / 1000.0);
        else
            FrameHistory.Stop();
    }

    // ------------------------------------------------------------------ the load figures (only while the Status page shows)

    /// <summary>The window is on screen (not minimised or hidden): the Status page's load figures and preview run only then.</summary>
    public bool WindowShown
    {
        get => _windowShown;
        set
        {
            if (_windowShown == value)
                return;
            _windowShown = value;
            FollowLooking();
        }
    }
    bool _windowShown;

    /// <summary>The Status page shows in a window on screen and the recorder answers: its load figures are read once a second.</summary>
    internal bool Looking => OnStatusPage && WindowShown && EngineOnline;

    readonly DispatcherTimer _loadTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    /// <summary>A meter's second reading, soon after its first: the processor's and the encoder's shares need two.</summary>
    readonly DispatcherTimer _firstRead = new() { Interval = TimeSpan.FromMilliseconds(250) };
    LoadMeter? _meter;
    LoadReading? _load;

    /// <summary>Starts or stops what runs only while the Status page is looked at.</summary>
    void FollowLooking()
    {
        bool look = Looking;
        if (look == _loadTimer.IsEnabled)
            return;
        // The page hears first: its picture on the card claims the place before the one through memory would open.
        Raise(nameof(PreviewLive));
        FollowPreview();
        if (look)
        {
            _loadTimer.Start();
            ReadLoad();
            // A meter just made has nothing earlier to measure from: its shares come a quarter of a second later, not a second.
            if (_load?.CpuPercent == null)
                _firstRead.Start();
            return;
        }
        // Stopped, not dropped: back on the page its first reading is measured from the last one, at once (made anew each
        // time, the processor's share showed "-" and the encoder's 0 % for a second, the owner 2026-11-11).
        _loadTimer.Stop();
        _firstRead.Stop();
    }

    /// <summary>The Status page is looked at: its live picture runs (on the card, <see cref="LiveStage"/>, when it can).</summary>
    public bool PreviewLive => Looking;

    /// <summary>The page's picture comes on the card: the picture through memory stays closed (set by the page's <see cref="LiveStage"/>).</summary>
    public bool PreviewOnCard
    {
        get => _previewOnCard;
        set
        {
            _previewOnCard = value;
            FollowPreview();
        }
    }
    bool _previewOnCard;

    /// <summary>The picture through memory: only while the page is looked at and the card does not bring it.</summary>
    void FollowPreview()
    {
        bool want = Looking && !_previewOnCard;
        if (want == (_previewStream != null))
            return;
        if (want)
        {
            var dispatcher = _poll.Dispatcher;
            if ((_previewStream = PreviewFactory()) is { } stream)
                stream.Changed += frame => QueuePreview(stream, dispatcher, frame);
            return;
        }
        _previewStream?.Dispose();
        _previewStream = null;
        ShowPreview(null);
        _previewBitmap = null; // its picture's memory goes too
        lock (_pendingGate)
            Array.Clear(_pendingBuffers);
    }

    /// <summary>The load figures are being read (tests).</summary>
    internal bool LoadRunning => _loadTimer.IsEnabled;
    /// <summary>The live preview's stream is open (tests).</summary>
    internal bool PreviewOpen => _previewStream != null;

    /// <summary>Opens the Status page's live preview (tests and --render give none).</summary>
    internal static Func<PreviewStream?> PreviewFactory = () => new PreviewStream();
    PreviewStream? _previewStream;
    System.Windows.Media.Imaging.WriteableBitmap? _previewBitmap;

    /// <summary>What the recorder records now, small and about 30 times a second, while the Status page is looked at; null when there is none.</summary>
    public System.Windows.Media.ImageSource? Preview { get; private set; }

    // The stream's newest picture, copied off its reader (whose buffer is read over next) into one of two buffers until
    // the window takes it: the window then draws from that one while the next picture goes into the other, so neither
    // waits on the other, and a window busy for a moment skips pictures instead of queueing them.
    readonly object _pendingGate = new();
    readonly byte[]?[] _pendingBuffers = new byte[2][];
    int _pendingIndex, _pendingWidth, _pendingHeight;
    bool _pendingPosted;

    void QueuePreview(PreviewStream stream, Dispatcher dispatcher, ScreenshotFrame? frame)
    {
        lock (_pendingGate)
        {
            _pendingWidth = frame?.Width ?? 0;
            _pendingHeight = frame?.Height ?? 0;
            if (frame != null)
            {
                int size = frame.Width * frame.Height * 4;
                if (_pendingBuffers[_pendingIndex] is not { } b || b.Length < size)
                    _pendingBuffers[_pendingIndex] = new byte[size];
                Buffer.BlockCopy(frame.Bgra, 0, _pendingBuffers[_pendingIndex]!, 0, size);
            }
            if (_pendingPosted)
                return;
            _pendingPosted = true;
        }
        dispatcher.BeginInvoke(() =>
        {
            ScreenshotFrame? show;
            lock (_pendingGate)
            {
                _pendingPosted = false;
                if (_previewStream != stream)
                    return;
                show = _pendingWidth > 0 ? new ScreenshotFrame(_pendingBuffers[_pendingIndex]!, _pendingWidth, _pendingHeight) : null;
                _pendingIndex ^= 1;
            }
            ShowPreview(show);
        });
    }

    /// <summary>A picture from the stream (null: none now; the place stays calm and empty). Written into one bitmap, never kept.</summary>
    internal void ShowPreview(ScreenshotFrame? frame)
    {
        bool fresh = false;
        if (frame != null)
        {
            if (fresh = _previewBitmap is not { } b || b.PixelWidth != frame.Width || b.PixelHeight != frame.Height)
                _previewBitmap = new System.Windows.Media.Imaging.WriteableBitmap(frame.Width, frame.Height, 96, 96, System.Windows.Media.PixelFormats.Bgr32, null);
            _previewBitmap!.WritePixels(new System.Windows.Int32Rect(0, 0, frame.Width, frame.Height), frame.Bgra, frame.Width * 4, 0);
        }
        // The same bitmap drawn over shows by itself: told only when it appears, goes or changes size.
        if (!fresh && (Preview != null) == (frame != null))
            return;
        Preview = frame != null ? _previewBitmap : null;
        Raise(nameof(Preview));
    }

    void ReadLoad()
    {
        if (_status is not { EnginePid: > 0 })
            return;
        try
        {
            if (_meter != null && _meter.EnginePid != _status?.EnginePid)
            {
                _meter.Dispose();
                _meter = null;
            }
            if (_status is { EnginePid: > 0 } s)
                _meter ??= new LoadMeter(s.EnginePid);
            _load = _meter?.Read();
        }
        catch (InvalidOperationException)
        {
            _load = null; // the recorder ended between two looks: the next status says so
        }
        Raise(LoadFigures);
    }

    /// <summary>Shows made-up load figures (used by --render).</summary>
    internal void SeedLoad(LoadReading reading) => _load = reading;

    // Kairos's own share of the PC (the recorder and this window), one figure at a time; "–" while there is no reading.
    public string LoadCpuText => _load?.CpuPercent is { } cpu ? Text.Ltr(Percent(cpu) + "%") : "–";
    // Recording on the processor: no video encoder to read, its share is in the CPU figure.
    public string LoadEncoderText => _load?.EncoderPercent is { } enc ? Text.Ltr(Percent(enc) + "%")
        : _status?.Engine is { } e && Engine.EncoderCatalog.ById(e.Encoder).Vendor == Engine.EncoderVendor.Software ? Text.Get("load.cpu") : "–";
    public string LoadMemoryText => _load is { } r ? Text.Ltr(FormatSize(r.MemoryBytes)) : "–";
    static readonly string[] LoadFigures = [nameof(LoadCpuText), nameof(LoadEncoderText), nameof(LoadMemoryText)];

    string EncoderText => _status?.Engine is { } e ? StatusLogic.EncoderName(e) : "";

    static string CodecName(string encoderId) =>
        encoderId.Contains("av1") ? "AV1" : encoderId.Contains("hevc") || encoderId.Contains("h265") ? "HEVC" : "H.264";


    public string? LastClipPath => _status?.LastClip;
    /// <summary>The newest screenshot the engine took (the Clips page refreshes when it changes).</summary>
    public string? LastShotPath => _status?.LastShot;
    // A clip's name keeps its Latin words and numbers in order inside Arabic.
    public string LastClipName => HasLastClip ? Text.Ltr(Path.GetFileNameWithoutExtension(LastClipPath!)) : Text.Get("status.noClip");
    /// <summary>Clips do not go to the chosen folder: none takes them, a security app keeps Kairos out of it, or it is gone.</summary>
    public string FolderWarning => _status?.Engine switch
    {
        { FolderUnusable: true } => Text.Get("status.folderNone"),
        { FolderBlocked: true } e => Text.Format("status.folderBlocked", Whole(_s.Output.Folder), Whole(e.ClipsFolder)),
        { FolderFellBack: true } e => Text.Format("status.folderFallback", Whole(e.ClipsFolder)),
        _ => "",
    };

    /// <summary>A folder in a line of text: left to right, and onto the next line only as a whole (it broke at a "\").</summary>
    static string Whole(string folder) => Text.Ltr(folder.Replace("\\", "⁠\\⁠"));
    public string CaptureWarning => StatusLogic.CaptureWarning(_status?.Engine, SpeakerName) is { Length: > 0 } engine ? engine
        : SystemDeviceWarning is { Length: > 0 } device ? device : MicDeviceWarning;

    /// <summary>A playback device by its name ("default" the one Windows has), or as libobs said it when it is not listed.</summary>
    string SpeakerName(string device) => _caps?.Speakers is { } speakers
        && Engine.Audio.VirtualAudio.Chosen(speakers, device, _caps.DefaultSpeaker)?.Name is { } name ? Shown(name) : device;

    // ------------------------------------------------------------------ commands

    public ICommand SaveNowCommand { get; }
    public ICommand PauseCommand { get; }
    public ICommand RecordCommand { get; }
    public ICommand PauseRecordCommand { get; }
    public ICommand OpenFolderCommand { get; }
    public ICommand ReportCommand { get; }
    /// <summary>The error card's Restart Kairos: the engine starts again; the window stays and finds the new one.</summary>
    public ICommand RestartCommand => _restart ??= new RelayCommand(_ => SendAsync("restart"));
    RelayCommand? _restart;
    /// <summary>Instant replay could not start: the big card offers Restart Kairos and Save a report.</summary>
    public bool ShowErrorActions => State == "error";

    /// <summary>
    /// A new install's welcome card on the Status page: "ready" (its first clip, this session only), "" otherwise (and
    /// while instant replay is off, offline or failed).
    /// </summary>
    public string WelcomeView => State is "offline" or "error" or "off" || !_welcomeReady ? "" : "ready";
    bool _welcomeReady;
    /// <summary>The welcome card's X: gone for good (the Smart Save card comes next).</summary>
    public ICommand EndWelcomeCommand => _endWelcome ??= new RelayCommand(_ =>
    {
        _welcomeReady = false;
        Set(() => _s.General.WelcomeSince = null);
        FlushLive();
    });
    RelayCommand? _endWelcome;

    /// <summary>A short line in the bar at the bottom for a few seconds.</summary>
    void ShowMessage(string text)
    {
        _message = text;
        Raise(nameof(Message), nameof(ShowBar));
        _messageTimer.Stop();
        _messageTimer.Start();
    }

    /// <summary>The logs and settings in a zip on the Desktop, shown in File Explorer (to send when something goes wrong).</summary>
    void SaveReport()
    {
        try
        {
            if (App.SideEffects.Held("save a report on the Desktop"))
                return;
            // The open windows' titles stay out: they are the person's, and the log names the one captured.
            string status = System.Text.Json.JsonSerializer.Serialize(new { status = _status, caps = _caps is { } c ? c with { Windows = [] } : null },
                new System.Text.Json.JsonSerializerOptions(App.Ipc.Json) { WriteIndented = true });
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            var ui = System.Windows.Application.Current?.Dispatcher;
            // Zipped off the window's thread (a long log would hold the window); said back on it.
            _ = Task.Run(() =>
            {
                try
                {
                    string zip = Report.Save(SettingsStore.AppDataDir, desktop, DateTime.Now, status);
                    ui?.BeginInvoke(() =>
                    {
                        ShowMessage(Text.Format("status.reportSaved", Path.GetFileName(zip)));
                        App.ShellPaths.ShowInExplorer(zip);
                    });
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    string line = App.UserErrors.Line(e, "error.generic", "report");
                    ui?.BeginInvoke(() => ShowMessage(line));
                }
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ShowMessage(App.UserErrors.Line(e, "error.generic", "report"));
        }
    }

    /// <summary>Above the recorded screen's own refresh rate the extra frames are never seen.</summary>
    public string FpsWarning => ScreenHz is > 0 and var hz && Fps > hz ? Text.Format("quality.fpsAboveScreen", hz) : "";

    /// <summary>
    /// The refresh rate of the screen each mode sizes its canvas from (<see cref="BaseSize"/>'s): a mode switch changes it
    /// before the engine rebuilds; the engine's own when the screens carry none.
    /// </summary>
    int ScreenHz => VideoMath.PickMonitor(_caps?.Monitors ?? [], SceneRules.CanvasScreen(_s.Capture)) is { Hz: > 0 } m ? m.Hz : _caps?.RefreshHz ?? 0;
    public ICommand OpenLastClipCommand { get; }
    public ICommand StartEngineCommand { get; }
    public ICommand ApplyCommand { get; }
    public ICommand RevertCommand { get; }
    public ICommand RefreshCapsCommand { get; }
    public ICommand BrowseFolderCommand { get; }

    void Apply()
    {
        bool languageChanged = _s.General.Language != Text.Language; // its live save failed: it switches with this one
        try
        {
            Persist();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            SaveFailedNow($"settings: not saved ({e.GetType().Name})");
            return;
        }
        _message = "";
        RaiseAll();
        var send = Send;
        bool replay = Saved.Replay.Enabled;
        Task.Run(() =>
        {
            string? reply = send("apply", 4000);
            var read = reply != null ? ReadStatus(reply) : default;
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                UseStatus(read);
                SayApplied(reply != null, IsRecording, replay);
            });
        });
        if (languageChanged)
        {
            ApplyLanguage(_s.General.Language);
            LanguageChanged?.Invoke();
        }
    }

    bool _askingClose;

    /// <summary>The window was closed with unsaved changes: "save them?" shows over it (they were dropped without a word).</summary>
    public bool AskingClose
    {
        get => _askingClose;
        private set
        {
            _askingClose = value;
            Raise(nameof(AskingClose));
        }
    }

    /// <summary>The answer to that question, true to save first: the window closes next.</summary>
    public event Action<bool>? CloseAnswered;
    public ICommand SaveAndCloseCommand { get; }
    public ICommand CloseWithoutSavingCommand { get; }
    public ICommand KeepOpenCommand { get; }

    /// <summary>
    /// The window is closing: a change still in its pause is written now and the engine told once the window has gone
    /// (<see cref="Stop"/>: the engine answers after building the recorder again, which held the shown window up to 20 s);
    /// it stays open and asks only when the settings could not be written.
    /// </summary>
    public bool AskBeforeClose()
    {
        if (IsDirty && !_liveFailed)
            try
            {
                Persist();
                _applyOwed = true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                SaveFailedNow($"settings: not saved as the window closed ({e.GetType().Name})");
            }
        return AskingClose = IsDirty;
    }

    /// <summary>Written as the window closed: the engine is told when it has gone (<see cref="Stop"/>).</summary>
    bool _applyOwed;

    /// <summary>"Close without saving" was answered: nothing more is written as the window goes.</summary>
    bool _discarded;

    void AnswerClose(bool save)
    {
        AskingClose = false;
        _discarded = !save;
        CloseAnswered?.Invoke(save);
    }

    /// <summary>The settings could not be written: the bar says so with Save to try again (its button enabled at once).</summary>
    void SaveFailedNow(string log)
    {
        _liveFailed = true;
        IsDirty = true;
        _applyTimer.Stop(); // nothing applies by itself until a write works again (SaveLive starts it then)
        ObsLog.Warn(log);
        RaiseAll();
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>
    /// Saves for a window that is closing, the engine told and waited for: a send left running would end with the
    /// window's process, and the engine would keep the old settings until it starts again.
    /// </summary>
    public void SaveBeforeClose()
    {
        Persist();
        Send("apply", 4000);
    }

    /// <summary>These settings written, and nothing unsaved any more (Save, and Save as the window closes).</summary>
    void Persist()
    {
        // The engine may have written meanwhile (a mixer set up, the replay's drive, a toast's choice): this window's whole
        // copy can be older than the file, so only the sections changed here go over it.
        var disk = File.Exists(SettingsPath) ? SettingsStore.Load(SettingsPath) : null;
        if (disk != null && SettingsStore.Serialize(disk) != _savedJson)
        {
            _s = SettingsDiff.Merge(Saved, _s, disk);
            RebuildAudioRows();
            RebuildColourRows();
        }
        SettingsStore.Save(SettingsPath, _s);
        _applyTimer.Stop();
        _liveTimer.Stop(); // the live changes went with it
        _liveFailed = false;
        _savedJson = SettingsStore.Serialize(_s);
        IsDirty = false;
    }

    /// <summary>
    /// A change that builds the recorder again waits this long for the next one (longer than a live one): a slider dragged
    /// or a list stepped through empties the replay once.
    /// </summary>
    readonly DispatcherTimer _applyTimer = new() { Interval = TimeSpan.FromMilliseconds(1500) };

    /// <summary>A change that builds the recorder again is waiting for its pause to end.</summary>
    internal bool ApplyDue => _applyTimer.IsEnabled;

    /// <summary>The change that builds the recorder again, written and applied (the engine waits for a recording to end).</summary>
    internal void ApplyWaiting()
    {
        _applyTimer.Stop();
        if (IsDirty && !_liveFailed)
            Apply();
    }

    /// <summary>
    /// The bar's short line after a change applied, gone after a few seconds: applied (instant replay starts fresh), applied
    /// once the recording ends (the engine waits for it), or saved only (no engine answered).
    /// </summary>
    internal void SayApplied(bool answered, bool recording, bool replay)
    {
        _message = Text.Get(!answered ? "bar.savedOnly" : recording ? "bar.appliesAfterRecording" : replay ? "bar.appliedFresh" : "bar.applied");
        RaiseAll();
        _messageTimer.Stop();
        _messageTimer.Start();
    }

    /// <summary>A live change waits this long for the next one, so a slider dragged or a key typed is written and applied once.</summary>
    readonly DispatcherTimer _liveTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };

    /// <summary>A live change is waiting to be written.</summary>
    internal bool LiveDue => _liveTimer.IsEnabled;

    /// <summary>Writing the live changes failed (the file held, the disk full): the bar offers Save until a save works.</summary>
    bool _liveFailed;

    /// <summary>The settings as last saved, read again only when they were saved again.</summary>
    AppSettings Saved
    {
        get
        {
            if (_saved is not { } known || !ReferenceEquals(known.Json, _savedJson))
                _saved = known = (_savedJson, SettingsStore.Deserialize(_savedJson));
            return known.Settings;
        }
    }

    (string Json, AppSettings Settings)? _saved;

    /// <summary>Writes the live changes still waiting now (the window going, an update, another language).</summary>
    internal void FlushLive(bool wait = false)
    {
        if (LiveDue)
            SaveLive(wait);
    }

    /// <summary>
    /// The changes that apply without a rebuild, written onto the file as it is now (an engine's own write in between is
    /// kept) and applied by the engine; one that needs a rebuild waits for Save. <paramref name="wait"/>: the engine is
    /// told before this returns (the window's process ends next).
    /// </summary>
    internal void SaveLive(bool wait = false)
    {
        _liveTimer.Stop();
        var saved = Saved;
        AppSettings written, disk;
        bool changed;
        try
        {
            disk = File.Exists(SettingsPath) ? SettingsStore.Load(SettingsPath) : saved;
            written = SettingsDiff.LiveSave(disk, _s);
            changed = SettingsStore.Serialize(written) != SettingsStore.Serialize(disk);
            if (changed)
                SettingsStore.Save(SettingsPath, written);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            SaveFailedNow($"settings: not saved at once ({e.GetType().Name})");
            return;
        }
        string json = SettingsStore.Serialize(written);
        // Only live changes in this window: what the engine wrote meanwhile (a mixer set up) comes into it too.
        if (!SettingsDiff.NeedsRebuild(saved, _s) && json != SettingsStore.Serialize(_s))
        {
            _s = SettingsStore.Copy(written);
            RebuildAudioRows();
            RebuildColourRows();
        }
        // A rebuild waits its pause: the engine's write goes into the sections not changed here, or the Save after writes over it
        else if (SettingsDiff.NeedsRebuild(saved, _s) && SettingsStore.Serialize(disk) != _savedJson)
        {
            _s = SettingsDiff.Merge(saved, _s, written);
            RebuildAudioRows();
            RebuildColourRows();
        }
        _savedJson = json;
        _liveFailed = false;
        IsDirty = SettingsDiff.NeedsRebuild(written, _s);
        if (IsDirty && !ApplyDue)
            _applyTimer.Start(); // a change that waited while the file could not be written applies now too
        RaiseAll();
        if (!changed)
            return;
        var send = Send;
        if (wait)
            send("apply", 4000);
        else
            Task.Run(() => send("apply", 4000));
    }

    /// <summary>
    /// Switches the text language and relabels every list in it (they were built in the old one, and the window that
    /// reopens in the new language keeps this view model).
    /// </summary>
    public void ApplyLanguage(string language)
    {
        Text.Language = language;
        BuildTextOptions();
        _resolutionsFor = default; // "native" is a word too
        RebuildOptions();
        RaiseAll();
    }

    Task _typingSent = Task.CompletedTask;

    /// <summary>
    /// Tells the engine a hotkey box has focus (or not), so a key typed there is not run. Sent one after another, so a
    /// quick focus and blur arrive in order.
    /// </summary>
    public void SetTypingHotkey(bool typing)
    {
        string command = typing ? "hotkeys-typing" : "hotkeys-typed";
        _typingSent = _typingSent.ContinueWith(_ => PipeClient.Send(command, 800), TaskScheduler.Default);
    }

    /// <summary>Asks the engine (its reply, or null); tests set their own, so they never reach a running Kairos.</summary>
    internal static Func<string, string?> PipeSend = command => PipeClient.Send(command);

    void SendAsync(string command) => Task.Run(() =>
    {
        string? reply = PipeSend(command);
        if (reply == null)
            return;
        var read = ReadStatus(reply);
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => { UseStatus(read); RaiseStatus(); });
    });

    async void Poll()
    {
        if (_polling)
            return;
        _polling = true;
        // Asked without a thread waiting on the answer. The answer is handed to the window's thread explicitly: the first
        // poll runs before the window's message loop does, where an await has no context to come back to.
        var dispatcher = _poll.Dispatcher;
        string? reply = await PipeClient.SendAsync(StatusQuestion, 800).ConfigureAwait(false);
        var read = reply != null ? ReadStatus(reply) : default; // parsed and its files looked for here, off the window's thread
        // While a page or the player moves the reply is dropped and the next poll asks again: its many changed bindings,
        // drawn mid-motion, made frames come late (measured 2026-11-08). A motion lasts well under a second.
        _ = dispatcher.BeginInvoke(() =>
        {
            if (HoldStatus(Spring.MovingNow > 0, _status != null))
                _polling = false;
            else
                TakeStatus(reply != null, read);
        });
    }

    /// <summary>
    /// A status that comes while something moves waits for the next poll, except while none was taken yet: the window
    /// opening with its page's rise showed "Kairos isn't recording" for a second or two while it was recording (the owner,
    /// 2026-11-10), every answer dropped until the rise ended.
    /// </summary>
    internal static bool HoldStatus(bool moving, bool hasStatus) => moving && hasStatus;

    /// <summary>How long each status took on the window's thread (--perf startup sets it; nothing is timed otherwise).</summary>
    internal static Action<double>? StatusTaken;

    void TakeStatus(bool answered, StatusRead read)
    {
        long started = StatusTaken != null ? Stopwatch.GetTimestamp() : 0;
        _polling = false;
        bool wasOnline = _status != null;
        if (!answered)
            _status = null;
        else
            UseStatus(read);
        if (_status != null && AskCapsAgain(EncoderIds != null, cameOnline: !wasOnline, DateTime.UtcNow - _capsAsked))
            LoadCapsAsync();
        RefreshAudioRowStates();
        RaiseStatus();
        FollowLooking();
        _poll.Interval = TimeSpan.FromMilliseconds(Voice?.Mode is "enrolling" or "testing" ? 200 : 500);
        StatusTaken?.Invoke(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }

    /// <summary>The engine's answer as a status, its files looked for on disk (any thread); none for an error's reply, which has no version.</summary>
    static StatusRead ReadStatus(string json)
    {
        try
        {
            var s = JsonSerializer.Deserialize<StatusDto>(json, Ipc.Json);
            return s != null && !string.IsNullOrEmpty(s.Version) ? StatusRead.Of(s) : default;
        }
        catch (JsonException)
        {
            return default;
        }
    }

    /// <summary>A status that was read becomes the window's (an answer that was not one leaves the last).</summary>
    void UseStatus(StatusRead read)
    {
        if (read.Status == null)
            return;
        _status = read.Status;
        UpdateLatestPictures(read);
        NoteFrames();
    }

    /// <summary>
    /// The screens, windows, devices and encoders asked for again while no encoders came: libobs starts after the boot's
    /// wait (or an update check, or not at all), and the window would keep "your card can't record" until reopened. At
    /// once when the engine comes back, else every few seconds.
    /// </summary>
    internal static bool AskCapsAgain(bool encodersKnown, bool cameOnline, TimeSpan sinceAsked) =>
        !encodersKnown && (cameOnline || sinceAsked >= TimeSpan.FromSeconds(5));

    /// <summary>1 while a caps question is out (one at a time), and when the last was asked.</summary>
    int _capsAsking;
    DateTime _capsAsked;

    void LoadCapsAsync()
    {
        if (Interlocked.Exchange(ref _capsAsking, 1) == 1)
            return;
        _capsAsked = DateTime.UtcNow;
        Task.Run(() =>
        {
            try
            {
                // The camera's list beside the encoders' when it is on (asked of the engine only then: win-dshow loads then), on
                // its own so the screens, windows and devices never wait for it.
                if (_s.Camera.Enabled && CameraDevices.Count == 0)
                    LoadCameras();
                string? reply = PipeClient.Send("caps", 3000);
                if (reply == null)
                    return;
                var caps = JsonSerializer.Deserialize<CapsDto>(reply, Ipc.Json);
                // Still no encoders (libobs not up): the same lists again, so nothing is rebuilt under an open list
                if (caps?.Encoders.Count > 0 || _caps is not { Encoders.Count: 0 })
                    System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => SetCaps(caps));
            }
            catch (JsonException) { }
            finally
            {
                Volatile.Write(ref _capsAsking, 0);
            }
        });
    }

    static void StartEngine()
    {
        if (!App.SideEffects.Held("start the engine"))
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--background") { UseShellExecute = false });
    }

    void BrowseFolder()
    {
        if (App.SideEffects.Held("folder picker"))
            return;
        var dialog = new Microsoft.Win32.OpenFolderDialog { InitialDirectory = Directory.Exists(Folder) ? Folder : "" };
        if (dialog.ShowDialog() == true)
            Folder = dialog.FolderName;
    }

    static void OpenFolder(string folder) => App.ShellPaths.OpenFolder(folder);

    public static string FormatSize(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.0} {Text.Get("unit.gb")}",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0} {Text.Get("unit.mb")}",
        _ => $"{bytes / 1024.0:0} {Text.Get("unit.kb")}",
    };
}

/// <summary>One save length's row on the Hotkeys page: its length, its key, the line under the key and its remove button.</summary>
public sealed class SaveLengthRow(SettingsViewModel vm, int index) : INotifyPropertyChanged
{
    public int Seconds { get => vm.LengthAt(index).Seconds; set => vm.SetLength(index, l => l.Seconds = value); }
    public string Key { get => vm.LengthAt(index).Key; set => vm.SetLength(index, l => l.Key = value ?? ""); }
    public string Warning => vm.LengthWarning(index);
    public ICommand RemoveCommand => _remove ??= new RelayCommand(_ => vm.RemoveLength(index));
    RelayCommand? _remove;

    public event PropertyChangedEventHandler? PropertyChanged;
    internal void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
}
