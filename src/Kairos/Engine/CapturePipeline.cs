using Kairos.App;
using Kairos.Engine.Audio;
using Kairos.Engine.Replay;
using Kairos.Native;
using Kairos.Settings;

namespace Kairos.Engine;

/// <summary>Scene, capture and audio sources, encoders and outputs built from <see cref="AppSettings"/>.</summary>
public sealed class CapturePipeline : IDisposable
{
    const uint ChannelVideo = 0, ChannelDesktop = 1, ChannelMic = 3;
    /// <summary>The microphone Smart Save hears when the recorded one is its filtered copy (<see cref="RecordedMic"/>).</summary>
    const uint ChannelVoice = 2;
    /// <summary>Extra sound sources from here on: the chosen apps' (Apps).</summary>
    const uint ChannelExtraSound = 4;
    static readonly TimeSpan MinBufferBeforeSave = TimeSpan.FromSeconds(2);

    readonly AppSettings _s;
    readonly List<IntPtr> _sources = [];
    readonly List<IntPtr> _audioEncoders = [];
    readonly List<(IntPtr Meter, ObsVolmeterCallback Callback)> _meters = [];
    readonly LevelMeter _systemLevel = new();
    readonly LevelMeter _micLevel = new();
    /// <summary>The sources of the system-sound track: the desktop, the chosen app, or the game.</summary>
    readonly List<IntPtr> _systemSources = [];
    /// <summary>The tracks this pipeline records, and which each source feeds (<see cref="TrackPlanner"/>).</summary>
    TrackPlan _plan = null!;
    /// <summary>The volumes and mutes as set last (a slider, or Save): a source made later takes them too.</summary>
    LiveAudio _live = new(1, 1, []);
    /// <summary>Separate sources: each row's source (an app row's follows its process), and the process each follows now.</summary>
    readonly Dictionary<string, IntPtr> _rowSources = [];
    readonly Dictionary<string, uint> _rowPids = [];
    /// <summary>Separate sources: "Other sounds", one source per process (<see cref="AudioPartition"/>).</summary>
    readonly Dictionary<uint, IntPtr> _otherSources = [];
    /// <summary>Separate sources: the output channel each source plays on (libobs has 64; 0 is the picture).</summary>
    readonly Dictionary<IntPtr, uint> _channels = [];
    /// <summary>The mode the scene was built in (<see cref="SceneRules.BuildMode"/>).</summary>
    CaptureMode _mode;
    /// <summary>
    /// One app: its window capture; Games and screen: the game capture. Under either, the screen: One app shows it while
    /// the window gives no picture; Games and screen while the game gives none (<see cref="PlaceScreen"/>). One app's
    /// window itself is not captured while its game gives the picture over it (<see cref="PlaceWindow"/>).
    /// </summary>
    IntPtr _window, _game, _screenLayer, _windowItem;
    /// <summary>The game capture whose "unhooked" signal brings back, at once, the capture under it.</summary>
    IntPtr _hookSource;
    ObsSignalCallback? _onUnhooked;
    /// <summary>
    /// The captures under a game (the screen, One app's window) change on the engine's tick and on libobs's graphics
    /// thread (the signal): one at a time.
    /// </summary>
    readonly object _underGate = new();
    WindowPresence _presence = new();
    /// <summary>One app: a game capture over its window, for the app when it fills the screen (<see cref="GameOverlay"/>).</summary>
    IntPtr _gameLayerSource, _gameLayer;
    readonly GameOverlay _overlay = new();
    /// <summary>The camera over the picture (null: off), and in the 9:16 layout the band the game fills.</summary>
    CameraLayer? _camera;
    /// <summary>A trophy's card copied into the video, over everything (null: gone with the pipeline); under <see cref="_cardGate"/>.</summary>
    CardLayer? _card;
    readonly object _cardGate = new();
    (int X, int Y, int W, int H)? _gameBand;
    /// <summary>One app: the chosen window's exe (read once when built).</summary>
    /// <summary>Window mode: the chosen app recorded now.</summary>
    string _target = "";
    IntPtr _scene, _videoEncoder, _replay, _quick, _record;
    ObsSignalCallback? _onReplaySaved, _onQuickSaved, _onRecordStopped;
    // Environment.TickCount64, never the wall clock: Windows setting its clock back an hour kept every save refused as busy
    long _bufferStartedMs;
    long _saveRequestedMs;
    static TimeSpan Since(long ms) => TimeSpan.FromMilliseconds(Environment.TickCount64 - ms);
    volatile bool _saving;
    /// <summary>Each pipeline numbers its saves in a block of its own: a save from before a rebuild never shares a number with one after it.</summary>
    static long _saveBlocks;
    long _saveNumber = Interlocked.Add(ref _saveBlocks, 1L << 32), _savedNumber;

    /// <summary>The number of the newest save started (one more each).</summary>
    public long SaveNumber => Interlocked.Read(ref _saveNumber);

    /// <summary>Read in <see cref="ReplaySaved"/>: the <see cref="SaveNumber"/> of the clip it reports.</summary>
    public long SavedNumber => Interlocked.Read(ref _savedNumber);
    /// <summary>A clip is being written (an update waits for it).</summary>
    public bool Saving => _saving;
    string? _recordPath;

    readonly Func<IReadOnlyList<string>, IReadOnlyList<string>>? _encoderFilter;
    readonly Voice.VoiceTrigger? _voice;
    IntPtr _micSource;
    ObsAudioCaptureCallback? _micTap;

    /// <param name="encoderFilter">Self-test hook that narrows the encoder list, e.g. to force Intel QSV.</param>
    /// <param name="voice">Smart Save listener that hears the microphone source.</param>
    /// <param name="encoders">The encoders that failed this session: left out, or (B-frames) asked less of.</param>
    /// <param name="screenWgc">The screen capture was black with Automatic this run: Windows Graphics Capture from the start
    /// (<see cref="ScreenCheck"/>).</param>
    /// <param name="dxgiCopied">The screens DXGI copied this session (Windows 10), kept by the engine across rebuilds.</param>
    public CapturePipeline(AppSettings settings, Func<IReadOnlyList<string>, IReadOnlyList<string>>? encoderFilter = null,
        Voice.VoiceTrigger? voice = null, EncoderFallback? encoders = null, bool screenWgc = false, ISet<string>? dxgiCopied = null)
    {
        _s = settings;
        _screenWgc = screenWgc;
        _dxgiCopied = dxgiCopied;
        _encoderFilter = encoderFilter;
        _voice = voice;
        _encoders = encoders;
    }

    readonly EncoderFallback? _encoders;
    bool _screenWgc;
    /// <summary>DXGI copies the chosen screen (asked at each build, on Windows 10 only).</summary>
    bool _dxgiCopies;
    /// <summary>The screens DXGI copied this session (the engine's, kept across rebuilds).</summary>
    readonly ISet<string>? _dxgiCopied;
    /// <summary>The screen captures in the scene (their method can change while it runs).</summary>
    readonly List<IntPtr> _monitorSources = [];

    /// <summary>The video settings recorded with: the user's own, or Automatic's choice.</summary>
    VideoSettings _video = new();

    /// <summary>The hardware (the engine reads it once; tests and self-tests leave it to the pipeline).</summary>
    public HardwareProfile? Hardware { get; init; }

    /// <summary>How much lighter to record because recording fell behind a game (<see cref="LagRelief"/>; 0: as chosen).</summary>
    public int Relief { get; init; }

    /// <summary>
    /// The REALTIME GPU class from the start where the card's hardware scheduling is off, as OBS and Sunshine run (HIGH
    /// with it on: <see cref="GpuPriority.WantedClass"/>); false where NVIDIA's encoder froze at
    /// it (<see cref="App.HardwareState.RealtimeFroze"/>): libobs's own class.
    /// </summary>
    public bool Realtime { get; init; } = true;

    /// <summary>
    /// The encoded pictures the replay (or, without one, the recording) has taken since it started, for
    /// <see cref="PictureWatch"/>; null with neither running, or with the recording paused (the pause holds the encoders
    /// both share: no picture comes by design).
    /// </summary>
    public long? PicturesTaken =>
        RecordingPaused ? null
        : BufferActive ? Obs.obs_output_get_total_frames(_replay)
        : Recording ? Obs.obs_output_get_total_frames(_record) : null;

    /// <summary>
    /// What Automatic records with: its pick, at its own encoder speed (never a speed set by hand while it was off, which
    /// the Quality page no longer shows), the user's custom numbers kept for when Automatic is turned off.
    /// </summary>
    internal static VideoSettings AutoVideo(SmartChoice smart, VideoSettings user) => new()
    {
        Auto = true, Codec = smart.Encoder.Codec, Resolution = smart.Resolution, Fps = smart.Fps, Quality = smart.Quality,
        CustomCq = user.CustomCq, CustomMbps = user.CustomMbps, Preset = VideoSettings.DefaultPreset,
    };

    /// <summary>The next lighter step (<see cref="LagRelief.Next"/>); <see cref="Relief"/> itself when none is left.</summary>
    public int NextRelief { get; private set; }

    /// <summary>Automatic: what it records with; null when the user chose.</summary>
    public AutoPick? Auto { get; private set; }

    public string ClipsFolder { get; private set; } = "";
    public bool FolderFellBack { get; private set; }
    /// <summary>The chosen folder refused Kairos in a place security apps guard (Controlled folder access, an antivirus).</summary>
    public bool FolderBlocked { get; private set; }
    /// <summary>No folder takes clips: the chosen one is kept, and said as such.</summary>
    public bool FolderUnusable { get; private set; }
    public EncoderPlan? Plan { get; private set; }
    public EncoderChoice? Choice { get; private set; }
    public int Fps { get; private set; }
    public (int W, int H) Output { get; private set; }
    /// <summary>The canvas: the captured monitor's own size (the 9:16 picture's with the camera on top).</summary>
    public (int W, int H) Base { get; private set; }
    /// <summary>Why the replay buffer could not start, until it starts.</summary>
    public string? BufferError { get; private set; }
    /// <summary>Why the last recording could not start, until one starts.</summary>
    public string? RecordError { get; private set; }
    public string? LastError => RecordError ?? BufferError;
    /// <summary>The mode the scene was built in: One app wants <see cref="WatchWindow"/> each second, Games and screen <see cref="WatchGame"/>.</summary>
    public CaptureMode BuiltMode => _mode;
    /// <summary>Why the full screen is recorded instead of the chosen capture (a text key), or null.</summary>
    public string? CaptureNotice { get; private set; }
    public bool BufferActive => _replay != IntPtr.Zero && Obs.obs_output_active(_replay);
    public bool Recording => _record != IntPtr.Zero && Obs.obs_output_active(_record);
    public bool RecordingPaused => Recording && Obs.obs_output_paused(_record);
    readonly RecordingClock _recordClock = new();

    /// <summary>Raised on a libobs thread with the raw file path, whether it was the quick buffer, and its track names.</summary>
    public event Action<string, bool, IReadOnlyList<string>>? ReplaySaved;

    /// <summary>Raised on a libobs thread with the finished recording's path, its length without pauses, and its track names.</summary>
    public event Action<string, double, IReadOnlyList<string>>? RecordingStopped;

    public void Build()
    {
        var monitor = VideoMath.PickMonitor(ObsHost.Monitors(), SceneRules.CanvasScreen(_s.Capture));
        int baseW = monitor?.Width ?? 1920, baseH = monitor?.Height ?? 1080;
        // A "stretched resolution" (4:3 on a 16:9 panel the card or the screen stretches): the clip in the shape the
        // screen shows it, as 1.1 made it by keeping the canvas it started with; the screen's picture stretched onto it
        // too (FitLikeTheScreen).
        _screenDevice = Displays.For(monitor?.Id)?.Device;
        _screenSize = (baseW, baseH);
        _screenSeen = _windowSeen = default; // this build's items are new: each fitted again
        if (monitor != null && Displays.Panel(_screenDevice) is { } p) // no screen from libobs: the 1080p placeholder, as before
        {
            var shown = VideoMath.ShownSize(baseW, baseH, p.W, p.H, p.KeepsShape);
            ObsLog.Info($"screen: {baseW}x{baseH} on a {p.W}x{p.H} panel that {(p.KeepsShape ? "keeps a picture's shape" : "stretches a picture")}" +
                        (shown != (baseW, baseH) ? $": recorded {shown.W}x{shown.H}, as it shows it" : ""));
            (baseW, baseH) = shown;
        }
        if (WindowsCaptureFrame.Shown)
        {
            // A probe at the lock screen (a rebuild after sleep) fails: a screen DXGI copied this session keeps it, and
            // libobs's DXGI copy retries by itself once the desktop is back.
            string id = monitor?.Id ?? "";
            var probe = ObsHost.ProbeDxgi(Displays.Monitor(Displays.For(monitor?.Id)?.Device));
            if (probe == DxgiProbe.Copies)
                _dxgiCopied?.Add(id);
            // Refused on a screen libobs's card has (the lock screen): kept if it copied before. Out of its reach (the
            // screen moved, not found): Automatic, whose own test then takes Windows Graphics Capture.
            _dxgiCopies = probe == DxgiProbe.Copies || probe == DxgiProbe.Refused && _dxgiCopied?.Contains(id) == true;
            ObsLog.Info($"screen capture: Windows 10: {probe switch
            {
                DxgiProbe.Copies => "DXGI copies the screen (no yellow frame)",
                _ when _dxgiCopies => "DXGI refused now but copied the screen earlier: kept",
                _ => $"DXGI cannot copy the screen ({probe}): Automatic",
            }}");
        }
        Base = (baseW, baseH);
        var ids = ObsHost.EncoderIds();
        var hw = Hardware ?? HardwareProfile.Read(monitor?.Id);
        var usable = _encoders?.Usable(ids) ?? ids;
        usable = _encoderFilter?.Invoke(usable) ?? usable;
        if (LagRelief.OnCpu(Relief) && usable.Contains(EncoderCatalog.X264))
            usable = [EncoderCatalog.X264]; // the CPU: no time on the busy graphics card (Automatic's own CPU choice)
        if (_s.Video.Auto)
        {
            var smart = SmartSetup.Choose(hw, usable);
            Choice = smart.Encoder;
            _video = AutoVideo(smart, _s.Video);
        }
        else
        {
            Choice = SmartSetup.PickChosen(_s.Video.Codec, usable, hw);
            _video = _s.Video;
        }
        NextRelief = LagRelief.Next(_video, Relief, LagRelief.Max(hw.CpuThreads, Choice.Vendor == EncoderVendor.Software && !LagRelief.OnCpu(Relief)),
            EncoderCatalog.LightStepHelps(Choice.Vendor, _video.Preset), baseH);
        if (GpuPriority.SetClass(Realtime) is { } priority)
            ObsLog.Info($"gpu priority: {priority}");
        _video = LagRelief.Video(_video, Relief, baseH);
        // HDR clips on and Windows HDR on the captured screen: the clip records HDR10 on the card's 10-bit HEVC or AV1. Else
        // SDR in the chosen format, an HDR screen made SDR by Windows (force_sdr), so the clip looks as the screen does.
        // Encoders that could not start in HDR before are skipped (kept with the hardware): SDR from the start, said on Status.
        bool screenHdr = HdrScreenForTest ?? Displays.Hdr(_screenDevice);
        IReadOnlyCollection<string> noHdr = _encoders?.WithoutHdr ?? [];
        var tenBit = HdrVideo.TenBit(Choice, usable, screenHdr, _s.Video.Hdr, noHdr);
        _hdrRefused = HdrVideo.CardRefused(Choice, usable, screenHdr, _s.Video.Hdr, noHdr);
        Hdr = tenBit != null;
        Choice = tenBit is { } ten ? SmartSetup.Limited(ten, hw) : Choice;
        if (_encoders?.NoBFrames(Choice.Id) == true)
            Choice = Choice with { NoBFrames = true }; // a start with B-frames failed on this encoder
        Output = VideoMath.OutputSize(baseW, baseH, _video.Resolution);
        Fps = _video.Fps;
        if (Choice.Vendor == EncoderVendor.Software && !_s.Video.Auto)
            (Output, Fps) = EncoderCatalog.LimitForSoftware(Output, Fps);
        int uncappedH = Output.H; // a vertical clip is never near H.264's width limit: it keeps the height from before it
        if (EncoderCatalog.LimitForH264(Output, Choice) is var narrow && narrow != Output)
        {
            ObsLog.Info($"video: {Choice.Id} takes H.264 up to {Edit.EditExporter.H264MaxWidth} wide: {Output.W}x{Output.H} recorded as {narrow.W}x{narrow.H}");
            Output = narrow;
        }
        _gameBand = null;
        // The canvas is the output's size: each capture is scaled once onto it (Area when smaller, SmoothScaling), not
        // drawn at the screen's size and scaled again; a game at the output size is drawn 1:1.
        (baseW, baseH) = Output;
        Base = Output;
        if (_s.Camera is { Enabled: true, Layout: CameraLayout.Vertical })
        {
            // 9:16: the picture is made at its own size (no scaling); the camera on top, the game below it.
            Output = CameraMath.VerticalSize(_video.Resolution, uncappedH);
            (baseW, baseH) = Output;
            Base = Output;
            _gameBand = CameraMath.Bands(baseW, baseH).Game;
        }
        if (EncoderCatalog.SplitsFrames(Choice, Output.H, Fps, hw.EncodeGpu))
            Choice = Choice with { SplitEncode = true };
        Auto = _s.Video.Auto ? new AutoPick(Choice.Id, Choice.Vendor == EncoderVendor.Software ? hw.Cpu : hw.EncodeGpu ?? "", Output.H, Fps, _video.Quality) : null;
        if (!ObsHost.ResetVideo(new VideoConfig(baseW, baseH, Output.W, Output.H, Fps), Hdr))
            throw new InvalidOperationException("Could not set up video");
        Obs.obs_enter_graphics();
        try
        {
            SetSdrWhite(_screenDevice, Obs.gs_is_monitor_hdr(Displays.Monitor(_screenDevice)));
        }
        finally
        {
            Obs.obs_leave_graphics();
        }

        ResolveClipsFolder();

        _mode = SceneRules.BuildMode(_s.Capture);
        if (_mode == CaptureMode.Window)
            _target = AppTargets.Pick(_s.Capture.Apps, null, Open(App.WindowTarget.OpenApps(_s.Capture.Apps)), null) ?? "";
        FreshAfterSave = _s.Replay.FreshAfterSave;
        if (_mode != _s.Capture.Mode)
        {
            CaptureNotice = "status.captureNoApp";
            ObsLog.Info("capture: no window chosen, recording the screen");
        }
        _plan = TrackPlanner.Plan(_s.Audio);
        _live = LiveAudio.Of(_s.Audio);
        BuildScene(monitor?.Id ?? "", baseW, baseH);
        _oneAppsSound = ProcessAudioSupport.OneAppsSound(_s, _mode);
        if (_oneAppsSound)
            SpatialNow(); // the Status page's notice from the first status (All PC sound asks in WithoutKairos)
        if (_s.Audio.Layout == AudioLayout.Separate)
            BuildSeparateAudio();
        else
            BuildAudio();
        BuildEncoders();
        bool cameraFile = _camera != null && _s.Camera.SeparateFile;
        PlanDisk(cameraFile);
        if (_camera != null && cameraFile)
        {
            try
            {
                _camera.BuildFile((w, h, fps) => CreateVideoEncoder(CameraPlan(w, h, fps), "Kairos camera video", main: false),
                    NewReplayHere("Kairos camera replay", "Kairos camera %CCYY-%MM-%DD %hh-%mm-%ss", _s.Replay.Seconds,
                        _diskFolder == null ? null : new DiskRing(Path.Combine(_diskFolder, DiskReplayPlace.CameraFile), _cameraRingBytes, _keepSeconds), camera: true),
                    _audioEncoders[0], Fps);
            }
            catch (InvalidOperationException e)
            {
                // The replay matters more: it runs, with the camera in the picture and no file of its own.
                ObsLog.Warn($"camera file left out: {e.Message}");
                _camera.ReleaseFile();
            }
        }
        _replay = CreateReplayOutput("Kairos replay", "Kairos %CCYY-%MM-%DD %hh-%mm-%ss", _s.Replay.Seconds,
            _diskFolder == null ? null : new DiskRing(Path.Combine(_diskFolder, DiskReplayPlace.FileName), _mainRingBytes, _keepSeconds), main: true);
        _onReplaySaved = (_, _) => OnSaved(_replay, quick: false);
        Obs.signal_handler_connect(Obs.obs_output_get_signal_handler(_replay), "saved", _onReplaySaved, IntPtr.Zero);

        if (_s.Replay.QuickEnabled)
        {
            // On the disk the quick clip comes from the main ring: nothing written twice.
            _quick = CreateReplayOutput("Kairos quick", "Kairos quick %CCYY-%MM-%DD %hh-%mm-%ss", _s.Replay.QuickSeconds,
                ReplayOnDisk ? new DiskRing(null, 0, _keepSeconds, Share: "Kairos replay") : null);
            _onQuickSaved = (_, _) => OnSaved(_quick, quick: true);
            Obs.signal_handler_connect(Obs.obs_output_get_signal_handler(_quick), "saved", _onQuickSaved, IntPtr.Zero);
        }

        ObsLog.Info($"pipeline built: mode={_s.Capture.Mode} {baseW}x{baseH} -> {Output.W}x{Output.H}@{Fps} " +
                    $"{Choice.Id}{(Hdr ? " HDR10" : "")} {App.LogLines.EncoderNumbers(Choice, Plan!)} folder={App.LogLines.ClipsFolder(ClipsFolder, FolderFellBack, FolderBlocked)}" +
                    (Relief > 0 ? $" lighter (relief {Relief}): it fell behind a game" : "") +
                    (ReplayOnDisk ? $" replay on the disk: {App.LogLines.Drive(_diskFolder!)} ({(_mainRingBytes + _cameraRingBytes) >> 20} MB)" : ""));
    }

    void BuildScene(string monitorId, int baseW, int baseH)
    {
        _scene = Obs.obs_scene_create("Kairos");
        switch (_mode)
        {
            case CaptureMode.Window:
                // The game layer's source first, as in Games and screen: libobs ticks it before the window's when its game goes.
                var gameOver = CreateGameLayerSource();
                using (var d = new ObsData()
                           .Set("window", _target).Set("priority", 2L).Set("method", 2L)
                           .Set("cursor", _s.Capture.CaptureCursor).Set("client_area", true).Set("force_sdr", !Hdr))
                    _windowItem = AddToScene(_window = CreateSource("window_capture", "Window", d), baseW, baseH);
                AddGameLayer(baseW, baseH, gameOver); // the chosen window from its game, when it is fullscreen or gives no picture
                WatchUnhook(gameOver);
                // Over the window, shown only when it is needed (it then covers any picture the capture kept); not open
                // now: the screen from the first frame, not black until the first check.
                _presence = new WindowPresence(showScreen: !App.WindowTarget.IsOpen(_target));
                _screenLayer = AddToScene(CreateMonitorSource(monitorId), baseW, baseH);
                FitLikeTheScreen(_screenLayer, _screenSize, ref _screenSeen);
                Obs.obs_sceneitem_set_visible(_screenLayer, _presence.ShowScreen);
                if (_presence.ShowScreen)
                {
                    CaptureNotice = "status.captureGone";
                    ObsLog.Info("capture: the chosen app isn't open, recording the screen");
                }
                break;

            default:
                // Games and screen. The game capture is made first: libobs ticks sources in the order they were made, so
                // when its game goes (the "unhooked" signal comes in its tick) the screen's tick that same frame starts
                // copying. It takes the game in front, on any screen, and keeps it while it runs (WatchGame).
                _game = CreateGameCapture("Game");
                _screenLayer = AddToScene(_screenSource = CreateMonitorSource(monitorId), baseW, baseH);
                FitLikeTheScreen(_screenLayer, _screenSize, ref _screenSeen);
                _otherItem = AddToScene(_otherSource = CreateMonitorSource(monitorId), baseW, baseH); // its screen set when needed
                Obs.obs_sceneitem_set_visible(_otherItem, false);
                _gameItem = AddToScene(_game, baseW, baseH);
                if (GameSoundOnly)
                {
                    // The game's whole process tree from Kairos's own capture (in 7.1, folded as ITU does), not the game
                    // capture's: that one takes only the game window's process, in stereo as Windows folds it.
                    _gameSound = ProcessSource(0, "Game audio");
                    AddSystemSound(_gameSound);
                    Obs.obs_set_output_source(ChannelDesktop, _gameSound);
                }
                WatchUnhook(_game);
                WatchGame();
                break;
        }
        if (_s.Camera.Enabled)
        {
            try
            {
                _camera = new CameraLayer(_scene, _s.Camera, baseW, baseH, CameraClip);
                _camera.FileSaved += path =>
                {
                    CameraSaved?.Invoke(path, _cameraSaves.TryDequeue(out long save) ? save : 0);
                    if (FreshAfterSave)
                        Task.Run(() =>
                        {
                            lock (_outputsGate)
                                _camera?.StartFresh();
                        });
                };
            }
            catch (InvalidOperationException e)
            {
                ObsLog.Warn($"camera: {e.Message}"); // recording goes on without it
            }
        }
        try
        {
            lock (_cardGate)
                _card = new CardLayer(_scene, baseW, baseH); // last: over the picture and the camera
        }
        catch (InvalidOperationException e)
        {
            ObsLog.Warn($"card: {e.Message}"); // the trophy shows on screen only
        }
        // Not on the canvas yet: the scene is attached when something records (UpdateAttached).
    }

    /// <summary>A card on screen copied into the video (<see cref="CardLayer.Show"/>): on the engine's thread, each frame it shows.</summary>
    public void ShowCard(System.Drawing.Bitmap picture, System.Drawing.Rectangle onScreen, byte alpha, System.Drawing.Rectangle monitor)
    {
        lock (_cardGate)
            _card?.Show(picture, onScreen, alpha, monitor);
    }

    /// <summary>The card gone from the video.</summary>
    public void HideCard()
    {
        lock (_cardGate)
            _card?.Hide();
    }

    /// <summary>Self-tests on a PC without a camera: a clip that plays as the camera.</summary>
    public string? CameraClip { get; init; }

    /// <summary>
    /// The camera's own clip was written: its raw path and the <see cref="SaveNumber"/> it goes with (the engine puts it
    /// beside that save's clip; two saves close together never swap them).
    /// </summary>
    public event Action<string, long>? CameraSaved;

    /// <summary>The saves whose camera clip is coming, oldest first: the camera writes them in the order they were asked.</summary>
    readonly System.Collections.Concurrent.ConcurrentQueue<long> _cameraSaves = new();
    long _cameraAskedMs;

    /// <summary>
    /// No camera clip is still coming, so the camera may be asked for one; one asked longer ago than a save may take
    /// (<paramref name="limit"/>) never came: its number goes.
    /// </summary>
    internal static bool CameraFree(System.Collections.Concurrent.ConcurrentQueue<long> coming, TimeSpan sinceAsked, TimeSpan limit)
    {
        if (!coming.IsEmpty && sinceAsked > limit)
            coming.Clear();
        return coming.IsEmpty;
    }

    /// <summary>The camera's own clip is made with each save.</summary>
    public bool HasCameraFile => _camera?.HasFile == true;

    /// <summary>The camera gives a picture (the Status page's mark with <see cref="CameraOn"/>, self-tests).</summary>
    public bool CameraHasPicture => _camera?.HasPicture == true;

    /// <summary>The camera is open now (the Status page's mark): while the buffer or a recording runs.</summary>
    public bool CameraOn => _camera?.Active == true;

    /// <summary>The camera's place, size and shape changed in the settings: set on the running scene (no rebuild).</summary>
    public void ApplyCamera(CameraSettings camera) => _camera?.Place(camera);

    /// <summary>The clips folder: the chosen one, else one that takes clips (<see cref="ClipOrganizer.ResolveFolder"/>), and why.</summary>
    void ResolveClipsFolder()
    {
        var choice = ClipOrganizer.ResolveFolder(_s.Output.Folder, f => (ClipOrganizer.Usable(f, App.InstallPaths.Root, out bool denied), denied));
        (ClipsFolder, FolderFellBack, FolderUnusable, FolderBlocked) = choice;
        ObsLog.ClipsFolder = ClipsFolder; // clips' paths in the log name no one
        if (choice.Blocked)
            ObsLog.Warn("clips folder: the chosen folder refuses Kairos (a protected folder: Controlled folder access or an antivirus): " +
                        (choice.NoneUsable ? "no other folder takes clips either" : "saving to the fallback"));
    }

    /// <summary>
    /// The clips folder set again without a rebuild (the replay keeps what it holds): it changed in the settings, or a clip
    /// could not be written in it (looked at again: a security app may guard it now). The replays write their next clips
    /// there; recordings and screenshots take it as they start. Whether clips go to another folder now.
    /// </summary>
    public bool ApplyFolder(string folder)
    {
        string was = ClipsFolder;
        _s.Output.Folder = folder;
        ResolveClipsFolder();
        if (ClipsFolder == was)
            return false;
        ObsLog.Info("clips folder: changed without a rebuild");
        _folderUntold = true;
        if (!_saving)
            TellFolder(); // else just before the next save: libobs reads the folder while it writes a clip
        return true;
    }

    /// <summary>The replays have not been told <see cref="ClipsFolder"/> yet (a clip was being written).</summary>
    bool _folderUntold;

    /// <summary>The replays (the quick clip's and the camera's too) write their next clips into <see cref="ClipsFolder"/>.</summary>
    void TellFolder()
    {
        _folderUntold = false;
        foreach (IntPtr output in new[] { _replay, _quick, _camera?.Replay ?? IntPtr.Zero })
        {
            if (output == IntPtr.Zero)
                continue;
            using var d = new ObsData().Set("directory", ClipsFolder);
            Obs.obs_output_update(output, d.Handle); // libobs's replay in RAM reads it when it writes a clip
            DiskReplayOutput.SetDirectory(output, ClipsFolder); // the disk's own: a clip with no path placed (the camera's)
        }
    }

    /// <summary>
    /// The mouse cursor on or off, set on the running captures (no rebuild: a game capture that lets its game go while
    /// the game is left may not hook it again). libobs's game capture keeps its hook for a cursor change.
    /// </summary>
    public void ApplyCursor(bool on)
    {
        if (_s.Capture.CaptureCursor == on)
            return;
        _s.Capture.CaptureCursor = on;
        foreach (var (source, key) in new[] { (_game, "capture_cursor"), (_gameLayerSource, "capture_cursor"), (_window, "cursor") }
                     .Concat(_monitorSources.Select(m => (m, "capture_cursor"))))
        {
            if (source == IntPtr.Zero)
                continue;
            using var d = new ObsData().Set(key, on);
            Obs.obs_source_update(source, d.Handle);
        }
    }

    const string LookFilter = "Kairos game look";
    double _look;

    /// <summary>
    /// Game colours' "same colours in clips": libobs's colour filter with this saturation on the captures (the game's, the
    /// window's, the screens'; never the camera), while a game's colours are up; 0 takes it off. The screen's own colour
    /// setting is applied after the picture Kairos copies, so clips would otherwise keep the plain colours.
    /// </summary>
    public void ApplyGameLook(double saturation)
    {
        if (saturation == _look || saturation > 0 && !ObsHost.LoadFilters())
            return;
        _look = saturation;
        foreach (IntPtr source in new[] { _game, _gameLayerSource, _window }.Concat(_monitorSources))
        {
            if (source == IntPtr.Zero)
                continue;
            IntPtr filter = Obs.obs_source_get_filter_by_name(source, LookFilter);
            if (saturation <= 0)
            {
                if (filter != IntPtr.Zero)
                    Obs.obs_source_filter_remove(source, filter);
            }
            else
            {
                using var d = new ObsData().Set("saturation", saturation);
                if (filter == IntPtr.Zero)
                    AddFilter(source, "color_filter_v2", LookFilter, d);
                else
                    Obs.obs_source_update(filter, d.Handle);
            }
            if (filter != IntPtr.Zero)
                Obs.obs_source_release(filter);
        }
    }

    /// <summary>
    /// A game capture with no target yet, over the capture and stretched to the canvas as the screen shows the game; it
    /// is targeted only when a game fills the screen (nothing is hooked before).
    /// </summary>
    void AddGameLayer(int baseW, int baseH, IntPtr source)
    {
        _gameLayerSource = source;
        _gameLayer = AddToScene(_gameLayerSource, baseW, baseH);
        if (_gameBand == null)
            Obs.obs_sceneitem_set_bounds_type(_gameLayer, ObsConst.BoundsStretch);
        Obs.obs_sceneitem_set_visible(_gameLayer, false);
    }

    IntPtr CreateGameLayerSource() => CreateGameCapture("Game over capture");

    /// <summary>The tries at hooking each game (<see cref="HookAttempts"/>).</summary>
    readonly HookAttempts _hookTries = new();

    /// <summary>The engine's tries, kept across rebuilds: a rebuild never gives a game three new helpers.</summary>
    public HookAttempts HookTries { get => _hookTries; init => _hookTries = value; }

    /// <summary>The window the game capture has now: none between two tries.</summary>
    string _hookHeld = "";

    /// <summary>A hook frees and makes its capture again within 2 s as a rule (311 of 316 in users' logs).</summary>
    static readonly TimeSpan HookSilentLimit = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Once a second: the game capture has <paramref name="wanted"/> ("" for none) only when it may start a helper for
    /// it or needs none (<see cref="HookAttempts"/>), <paramref name="maxTries"/> helpers at most (<see cref="GameDetect.HookTries"/>).
    /// </summary>
    /// <param name="inFront">The game is in front: only then does its hook giving no picture count against it.</param>
    void SteerHook(IntPtr source, string wanted, uint pid, bool mayTry, DateTime now, int maxTries = HookAttempts.MaxTries, bool inFront = true)
    {
        string held = wanted;
        // The hook freed its capture and made no new one: libobs keeps showing the last picture as if it were the game's (a
        // user's Overwatch, 374 s). Let go, so the screen comes back; the next look takes the hook again, without a helper.
        if (wanted.Length > 0 && Obs.obs_source_get_width(source) > 0 && ObsLog.HookSilentSince is { } silent && now - silent >= HookSilentLimit)
        {
            ObsLog.HookSilentSince = null;
            ObsLog.Info("capture: the hook freed its picture and made no new one: let go");
            held = "";
        }
        else if (wanted.Length > 0 && Obs.obs_source_get_width(source) == 0)
        {
            bool hookIn = GameHook.In(pid);
            mayTry &= hookIn || now >= FirstTry(pid, now);
            bool helper = mayTry && !hookIn && !_hookTries.GaveUpOn(pid) && GameHook.HelperRunning();
            var step = _hookTries.Update(pid, hookIn, helper, mayTry, now, maxTries, inFront);
            if (step.EndHelper && GameHook.EndHelpers() is var ended and > 0)
                ObsLog.Info($"capture: {ended} inject helper(s) did not end by themselves: ended them");
            if (!step.Target)
                held = "";
        }
        if (held == _hookHeld)
            return;
        _hookHeld = held;
        using var d = new ObsData().Set("window", held);
        Obs.obs_source_update(source, d.Handle);
    }

    /// <summary>When each game process may get its first helper (<see cref="HookNeighbours"/>), worked out once.</summary>
    readonly Dictionary<uint, DateTime> _firstTry = [];

    DateTime FirstTry(uint pid, DateTime now)
    {
        if (pid == 0)
            return DateTime.MinValue;
        if (_firstTry.TryGetValue(pid, out var at))
            return at;
        string? wrapper = App.ForegroundApp.ImagePath((int)pid) is { } path ? HookNeighbours.Wrapper(path) : null;
        var wait = HookNeighbours.FirstTryAfter(HookNeighbours.OtherHooksRunning(), wrapper != null);
        at = wait > TimeSpan.Zero && App.ProcessList.StartedAt(pid) is { } created ? DateTime.FromFileTimeUtc(created) + wait : DateTime.MinValue;
        if (at > now)
            ObsLog.Info($"capture: first hook {wait.TotalSeconds:F0} s after the game started: " +
                        (wrapper != null ? $"{wrapper} beside it (a ReShade-style wrapper)" : "RTSS or Discord hooks it too"));
        _firstTry[pid] = at;
        return at;
    }

    /// <summary>A game capture of a window named later (none yet: nothing is hooked); the game's sound is <see cref="KeepGameSound"/>'s.</summary>
    IntPtr CreateGameCapture(string name)
    {
        using var d = new ObsData().Set("capture_mode", "window").Set("window", "").Set("priority", 2L)
            // Overlays too (the owner, 2026-11-28): Steam's achievement pop-up is part of the moment; so are Discord's and RTSS's
            .Set("capture_cursor", _s.Capture.CaptureCursor).Set("anti_cheat_hook", true).Set("capture_overlays", true);
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        IntPtr source = CreateSource("game_capture", name, d);
        if (!_gameSourceMade)
        {
            // The first in a run waits for OBS's hook helpers to read the graphics offsets (2.4 s in a user's cold start).
            _gameSourceMade = true;
            double waited = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            if (waited > 200)
                ObsLog.Info($"capture: the first game source waited {waited:F0} ms for OBS's hook helpers");
        }
        return source;
    }

    /// <summary>A game capture was made in this run (the first one's wait is logged).</summary>
    static bool _gameSourceMade;

    /// <summary>
    /// One app, once a second: the game layer takes the chosen app's window when it is a sure game, fullscreen or its
    /// capture has no picture (<see cref="AppTargets.HookWindow"/>), and shows its picture.
    /// </summary>
    /// <param name="pid">The process of <paramref name="front"/>, 0 when it is not known (a chosen app that is not in front).</param>
    /// <param name="tries">The helpers its game gets (<see cref="GameDetect.HookTries"/>).</param>
    /// <param name="mayTry">A helper may start now: the app is in front (a hook already in is taken whenever).</param>
    void UpdateGameLayer(string? front, uint pid, int tries = HookAttempts.MaxTries, bool mayTry = true)
    {
        if (_gameLayerSource == IntPtr.Zero)
            return;
        HoldGameLayer(front != null);
        var now = DateTime.UtcNow;
        var (retarget, show) = _overlay.Update(front, Obs.obs_source_get_width(_gameLayerSource) > 0, now);
        if (retarget != null)
        {
            if (retarget != _layerWanted)
                ObsLog.Info($"capture: game layer on {App.WindowTarget.ExeName(retarget)}"); // a re-hook every 8 s is not logged
            _layerWanted = retarget;
            _layerPid = pid != 0 ? pid : App.ProcessList.IdOf(App.WindowTarget.ExeName(retarget));
        }
        else if (pid != 0 && front == _layerWanted)
            _layerPid = pid; // the same game started again
        if (front != null)
            _layerTries = tries;
        if (front != null || _hookHeld.Length > 0) // no game in front and none held: nothing to look at
            SteerHook(_gameLayerSource, _layerWanted, _layerPid, front != null && mayTry, now, _layerTries, inFront: front != null && mayTry);
        if (show != Obs.obs_sceneitem_visible(_gameLayer))
            Obs.obs_sceneitem_set_visible(_gameLayer, show);
    }

    /// <summary>
    /// The screen under the game capture (<see cref="SceneRules.ScreenUnderGame"/>): hidden, libobs stops copying it (its
    /// Desktop Duplication is let go, not only left out of the picture); shown again, it starts copying on its next tick.
    /// It goes too while another screen records a game (<see cref="OtherScreenRecords"/>).
    /// </summary>
    /// <summary>libobs's frames drawn when <see cref="PlaceScreen"/> last showed the screen (null: hidden since, or shown from the start).</summary>
    uint? _screenShownAt;

    /// <summary>
    /// The screen copy has its picture: shown for more than <see cref="SceneRules.PreRollFrames"/> frames (its first tick
    /// draws black), so a game left for another app is let go with no black frame in the video.
    /// </summary>
    bool ScreenHasPicture => ScreenCopied && (_screenShownAt is not { } at || Obs.obs_get_total_frames() - at > SceneRules.PreRollFrames);

    void PlaceScreen(bool gamePicture)
    {
        bool show, other;
        lock (_underGate)
        {
            if (_screenLayer == IntPtr.Zero)
                return;
            other = OtherScreenRecords;
            show = KeepCaptureUnder || (SceneRules.ScreenUnderGame(gamePicture) && !other);
            if (Obs.obs_sceneitem_visible(_screenLayer) == show)
                return;
            Obs.obs_sceneitem_set_visible(_screenLayer, show);
            _screenShownAt = show ? Obs.obs_get_total_frames() : null;
        }
        // From libobs's signal too: the log only queues the line (a frame never waits on the disk).
        ObsLog.Info(show ? "capture: the screen is copied (no picture from a game)"
                : other ? "capture: another screen records the game: the chosen screen is not copied"
                : "capture: the game gives its picture: the screen is not copied");
    }

    /// <summary>
    /// One app: the chosen window's capture (Windows Graphics Capture) goes off while its game, fullscreen in front, gives
    /// its picture through the game layer: hidden, libobs lets the capture go (it copied each frame of the game too).
    /// It comes back when the game is left or its hook stops; the layer stays over it until the window gives a picture
    /// again (the layer is targeted while the window gives none), so leaving the game shows no black frame.
    /// </summary>
    void PlaceWindow(bool gamePicture)
    {
        bool show = KeepCaptureUnder || !gamePicture;
        lock (_underGate)
        {
            if (_screenLayer == IntPtr.Zero || Obs.obs_sceneitem_visible(_windowItem) == show)
                return;
            Obs.obs_sceneitem_set_visible(_windowItem, show);
        }
        ObsLog.Info(show ? "capture: the window is copied (its game is left or gave no picture)" : "capture: the game gives its picture: the window is not copied");
    }

    /// <summary>
    /// The game capture lost its game (closed, minimised, its picture made anew): the screen comes back the same moment,
    /// on libobs's graphics thread, not at the next once-a-second look. The game's picture is gone at once and the copy
    /// gives its first picture a frame later: one black frame, at times up to four at 30 fps while starting the copy holds
    /// the graphics thread (measured; OBS's game capture stays black).
    /// </summary>
    void WatchUnhook(IntPtr source)
    {
        _hookSource = source;
        _onUnhooked = (_, _) =>
        {
            _unhooked = true; // libobs's thread: the next look drops the SDR looks (LeftForHdr)
            if (_mode == CaptureMode.Window)
                PlaceWindow(gamePicture: false);
            else
                PlaceScreen(gamePicture: false);
        };
        Obs.signal_handler_connect(Obs.obs_source_get_signal_handler(source), "unhooked", _onUnhooked, IntPtr.Zero);
    }

    /// <summary>
    /// Games and screen, once a second: the game capture takes the game in front as its window, on any screen, and only a
    /// game Kairos can open (<see cref="GameDetect"/>); never libobs's "any fullscreen", which hooked a full-screen
    /// browser and then never tried the game. It keeps the game while it runs and lets go once it closes; while another
    /// app is in front (<see cref="SceneRules.LeftGame"/>) its hook is let go, so the screen records what is on it, and
    /// taken again (no new helper) once the game is back in front. The screen goes off under a hooked game and is copied
    /// whenever no game gives a picture (<see cref="PlaceScreen"/>), a game Kairos cannot open
    /// (<see cref="CannotEnterGame"/>) included.
    /// </summary>
    /// <param name="frontExe">The app in front's exe (without ".exe"), full screen or not.</param>
    /// <param name="windowedGame">The process of a sure game in front in a window; 0 for none.</param>
    public void WatchGame(App.FullscreenApp? front = null, string? frontExe = null, uint windowedGame = 0)
    {
        if (_mode != CaptureMode.Screen)
            return;
        if (!_attached)
            return; // nothing records: no game targeted, no hook tried
        var now = DateTime.UtcNow;
        bool hooked = GameHooked;
        var kind = front == null ? AppKind.NotGame : GameDetect.Kind(front.Exe, front.Path, front.Class);
        bool game = GameDetect.MayHook(kind);
        bool hookable = game && Hookable(front!);
        // A game Kairos cannot open fills the captured screen: the screen records it. A kept game still giving its picture
        // behind it (borderless) is let go after an overlay's wait, or every clip would hold the game behind.
        bool unhookableFront = game && !hookable && OnCapturedScreen(front!);
        // Game sound only: the game in front is followed for its sound whatever becomes of its picture: a sure game, or
        // one that cannot be hooked (an unknown app that hooks is followed by its hook). One that is no longer in front
        // is asked about every 5 s only (a snapshot of the processes).
        bool followed = kind == AppKind.Game || unhookableFront;
        // A sure game in a window is followed too (it had no sound at all). It takes the sound at once from none or from
        // another windowed one; from a full-screen game that has closed, at the next 5 s look.
        // shortcut: taken without asking whether it plays sound (no session list at hand here), so a silent tool from a
        // game library's folder in front in a window is followed until a game is in front again; ask CoreAudio here
        // if that is ever reported
        bool windowedTakes = windowedGame != 0 && windowedGame != _gameSoundFollowed.Pid && (_gameSoundFollowed.Pid == 0 || _gameSoundFollowed.Windowed);
        if (_gameSound != IntPtr.Zero && (followed || windowedTakes || Environment.TickCount64 >= _followedLookAt))
        {
            _followedLookAt = Environment.TickCount64 + 5000;
            _gameSoundFollowed = GameSound.Follow(_gameSoundFollowed, followed ? front!.Pid : 0, windowedGame, pid => App.ProcessList.NameOf(pid) != null);
        }
        _unhookableSince = unhookableFront ? _unhookableSince ?? now : null;
        // One on another screen: that screen records it once it stays there (OtherScreen), the kept game let go as well.
        if (_otherScreen.Update(game && !hookable && !unhookableFront ? front!.Monitor : null, now))
            ShowOtherScreen(front?.Exe);
        _unhookableInFront = (unhookableFront && (!hooked || now - _unhookableSince >= GameOverlay.Settle)) || _otherScreen.Device != null;
        // A closed game is looked for no more; and while a game Kairos cannot open fills the captured screen, the kept game
        // is let go: hooked again in the background, it would hide the screen and record the game behind (targeted again
        // when it is next in front).
        if (_unhookableInFront || (!hooked && GameClosed()))
            TargetGame("", 0);
        else if (_gameTargets.Update(hookable ? front!.Window : null, hooked, now).Retarget is { } window)
            TargetGame(window, front!.Pid, GameDetect.HookTries(kind));
        // The kept game in front: stretched in its screen's shape while it fills it, fitted with bars in a window.
        if (App.WindowTarget.ExeName(GameTargetNow) is { } kept && (front?.Exe ?? frontExe)?.Equals(kept, StringComparison.OrdinalIgnoreCase) == true
            && _gamePlace != (front != null, front?.Monitor ?? ""))
        {
            _gamePlace = (front != null, front?.Monitor ?? "");
            PlaceGamePicture(_gameItem, front != null, ScreenShape(front?.Monitor ?? ""));
        }
        // The kept game fills its screen in front now: its hook's picture can be told from that screen's (GameWatch).
        _hookedFront = front != null && App.WindowTarget.ExeName(GameTargetNow) is { } held && front.Exe.Equals(held, StringComparison.OrdinalIgnoreCase)
            ? front : null;
        bool left = SceneRules.LeftGame(App.WindowTarget.ExeName(GameTargetNow), front?.Exe ?? frontExe);
        // Left: the screen is copied first, under the game's picture, and the hook let go at a later look (the engine's comes
        // 150 ms after the window in front changed) once the copy has its picture: let go together, its first tick was a
        // black frame in the video.
        SteerHook(_game, left && ScreenHasPicture ? "" : GameTargetNow, (uint)(_gameProcess?.Id ?? 0), mayTry: true, now, _gameTries, inFront: _hookedFront != null);
        KeepGameSound();
        PlaceScreen(gamePicture: hooked && !left && !_unhookableInFront);
        LeaveOtherScreen();
        SmoothScaling(_gameItem, _game, "Game");
        FitLikeTheScreen(_screenLayer, PictureSize(_screenSource), ref _screenSeen);
        SmoothScaling(_screenLayer, _screenSource, "Screen");
        SmoothScaling(_otherItem, _otherSource, "Other screen");
    }

    /// <summary>A game's screen's size as Windows has it set, in the shape the screen shows it (<see cref="App.Displays.ShownMode"/>; the primary screen's when it is not known).</summary>
    static (int W, int H) ScreenShape(string device)
    {
        var (w, h, _) = App.Displays.ShownMode(device.Length > 0 ? device : null);
        return (w, h);
    }

    /// <summary>
    /// Games and screen: the chosen screen's capture, and under the game another screen's (hidden, so copying nothing)
    /// for a game Kairos cannot hook in front on another screen (<see cref="OtherScreen"/>).
    /// </summary>
    IntPtr _screenSource, _otherSource, _otherItem;
    readonly OtherScreen _otherScreen = new();

    /// <summary>Another screen records (<see cref="OtherScreen"/>) and gives its picture: the chosen one is let go.</summary>
    bool OtherScreenRecords => _otherScreen.Device != null && Obs.obs_sceneitem_visible(_otherItem) && Obs.obs_source_get_width(_otherSource) > 0;

    /// <summary>
    /// <see cref="OtherScreen.Device"/> changed: that screen starts copying over the chosen one, which goes once it gives a
    /// picture (<see cref="PlaceScreen"/>); back to the chosen screen, <see cref="LeaveOtherScreen"/> does the same the other
    /// way. Neither switch records a black frame.
    /// </summary>
    void ShowOtherScreen(string? exe)
    {
        if (_otherScreen.Device is not { } device)
        {
            ObsLog.Info("capture: back to the chosen screen");
            return;
        }
        if (App.Displays.All().FirstOrDefault(s => s.Device.Equals(device, StringComparison.OrdinalIgnoreCase)) is not { } screen)
            return; // not attached now: the chosen screen records, as before
        // No interface from Windows: libobs takes the GDI device itself (its own id then, "falling back to szDevice").
        string id = screen.MonitorId is { Length: > 0 } interfaceId ? interfaceId : screen.Device;
        using (var d = new ObsData().Set("monitor_id", id))
            Obs.obs_source_update(_otherSource, d.Handle);
        lock (_underGate)
            Obs.obs_sceneitem_set_visible(_otherItem, true);
        ObsLog.Info($"capture: {exe} cannot be hooked on another screen: that screen is recorded");
    }

    /// <summary>Back on the chosen screen: the other one goes once the chosen screen (or a hooked game) gives a picture again.</summary>
    void LeaveOtherScreen()
    {
        if (_otherScreen.Device != null || !Obs.obs_sceneitem_visible(_otherItem))
            return;
        if (GameHooked || Obs.obs_source_get_width(_screenSource) > 0)
            lock (_underGate)
                Obs.obs_sceneitem_set_visible(_otherItem, false);
    }

    /// <summary>
    /// Games and screen: the screen whose picture records now ("\\.\DISPLAY2"): a hooked game's when it fills its screen,
    /// another screen's, else the chosen one; null when not known (One app, a windowed game, a single screen).
    /// </summary>
    public string? PictureScreen =>
        _mode != CaptureMode.Screen ? null
        : GameHooked && !_unhookableInFront ? _gamePlace is (true, { Length: > 0 } game) ? game : null
        : OtherScreenRecords ? _otherScreen.Device
        : _screenDevice;

    /// <summary>Games: which game the capture takes, and when it is hooked again.</summary>
    GameOverlay _gameTargets = new();

    /// <summary>Games: the window the game capture takes now ("" for none).</summary>
    internal string GameTargetNow { get; private set; } = "";

    /// <summary>Games: the targeted game's process, to know when it closes.</summary>
    System.Diagnostics.Process? _gameProcess;
    /// <summary>Games: when that process started (null: not known). Process holds no handle, so its id may run another program since.</summary>
    long? _gameStarted;

    /// <summary>Games: the helpers the targeted game gets (<see cref="GameDetect.HookTries"/>).</summary>
    int _gameTries = HookAttempts.MaxTries;

    void TargetGame(string window, uint pid, int tries = HookAttempts.MaxTries)
    {
        if (window.Length == 0 && GameTargetNow.Length == 0)
            return;
        _gameTries = tries;
        string? before = App.WindowTarget.ExeName(GameTargetNow);
        GameTargetNow = window;
        if (App.WindowTarget.ExeName(window) is { } exe && exe != before)
            ObsLog.Info($"capture: game capture on {exe}"); // a re-hook after 8 s is not logged
        if (window.Length == 0)
            _gameTargets = new GameOverlay(); // the same game started again is a new target
        if (_gameProcess?.Id == (int)pid)
            return;
        _gameProcess?.Dispose();
        _gameProcess = null;
        _gameStarted = null;
        if (pid != 0)
            try
            {
                _gameProcess = System.Diagnostics.Process.GetProcessById((int)pid);
                _gameStarted = App.ProcessList.StartedAt(pid);
            }
            catch (ArgumentException)
            {
                // already gone: the next look lets it go
            }
    }

    /// <summary>Targets <paramref name="window"/> of <paramref name="pid"/> and asks whether that game has closed (tests; <paramref name="started"/>: its start as if seen at targeting).</summary>
    internal bool ClosedForTest(string window, uint pid, long? started = null)
    {
        TargetGame(window, pid);
        if (started != null)
            _gameStarted = started;
        return GameClosed();
    }

    /// <summary>Games: the targeted game has closed (or could not be found when it was targeted).</summary>
    bool GameClosed()
    {
        if (GameTargetNow.Length == 0)
            return false;
        try
        {
            // HasExited opens the id again: one Windows gave a program started since reads as the game, so its start says
            return _gameProcess == null || _gameProcess.HasExited
                   || _gameStarted is { } started && App.ProcessList.StartedAt((uint)_gameProcess.Id) is { } now && now != started;
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false; // cannot be asked: left as it is
        }
    }

    /// <summary>Games: the game in front cannot be opened, so the screen records it (<see cref="WatchGame"/>).</summary>
    bool _unhookableInFront;
    /// <summary>Games: since when a game Kairos cannot open fills the captured screen (null: none does).</summary>
    DateTime? _unhookableSince;

    /// <summary><paramref name="front"/> fills the screen Kairos captures (the primary one when none is chosen).</summary>
    bool OnCapturedScreen(App.FullscreenApp front) =>
        _screenDevice == null || front.Monitor.Equals(_screenDevice, StringComparison.OrdinalIgnoreCase);

    /// <summary>Games: its capture has a game's picture.</summary>
    public bool GameHooked => _game != IntPtr.Zero && Obs.obs_source_get_width(_game) > 0;

    /// <summary>A game capture gives the picture now (One app's layer shows, or Games and screen has hooked a game).</summary>
    public bool GameGivesPicture => GameLayerShown || GameHooked;

    /// <summary>
    /// Self-tests: the game layer lets its game go, as when a game makes its picture anew (a new resolution, Alt+Enter):
    /// libobs stops the capture and says "unhooked", the game still open.
    /// </summary>
    internal void DropGameLayerHookForTest()
    {
        _hookHeld = "";
        using var d = new ObsData().Set("window", "");
        Obs.obs_source_update(_gameLayerSource, d.Handle);
    }

    /// <summary>Self-tests: the game in front counts as one Kairos cannot open (run as administrator, or guarded).</summary>
    internal bool NoHookForTest { get; set; }

    /// <summary>Self-tests: Games's capture takes this window (a test game parked off-screen is never fullscreen).</summary>
    internal void TargetGameForTest(string window, uint pid)
    {
        TargetGame(window, pid, GameDetect.HookTries(GameDetect.Kind(App.WindowTarget.ExeName(window) ?? "", null)));
        SteerHook(_game, window, pid, mayTry: true, DateTime.UtcNow, _gameTries);
    }

    /// <summary>Self-tests (--compare-copy): the capture under the game (the screen, One app's window) stays on, as before 1.1.1.</summary>
    internal bool KeepCaptureUnder { get; set; }

    /// <summary>The screen under the game is captured now (self-tests: libobs copies it only while it shows).</summary>
    public bool ScreenCopied => _monitorSources.Any(Obs.obs_source_showing);

    /// <summary>One app: the chosen window is captured now (self-tests).</summary>
    public bool WindowCopied => _window != IntPtr.Zero && Obs.obs_source_showing(_window);

    /// <summary>The window the game layer is after, its process and the helpers it gets (<see cref="SteerHook"/>).</summary>
    string _layerWanted = "";
    uint _layerPid;
    int _layerTries = HookAttempts.MaxTries;
    bool _layerHeld;

    /// <summary>
    /// game_capture hooks only while its source is showing, and its item stays hidden until it has a picture: while a
    /// game is targeted the source is held showing, so it hooks; let go when there is none (the hook is dropped).
    /// </summary>
    void HoldGameLayer(bool hold)
    {
        if (hold == _layerHeld)
            return;
        _layerHeld = hold;
        if (hold)
            Obs.obs_source_inc_showing(_gameLayerSource);
        else
            Obs.obs_source_dec_showing(_gameLayerSource);
    }

    /// <summary>The screen captured (Windows's device name), or null for the primary one.</summary>
    public string? CaptureDevice => _screenDevice;

    /// <summary>The game layer shows now.</summary>
    public bool GameLayerShown => _gameLayer != IntPtr.Zero && Obs.obs_sceneitem_visible(_gameLayer);

    /// <summary>The front game last asked about, and whether libobs can open it (<see cref="Hookable"/>).</summary>
    (uint Pid, bool Ok) _hookable;
    readonly HashSet<string> _toldNotHookable = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A game in front that Kairos cannot open (its exe and its window's title), once a game a pipeline.</summary>
    public event Action<string, string>? CannotEnterGame;

    /// <summary>
    /// A game run as administrator (or guarded by its anti-cheat) cannot be hooked by Kairos: libobs tried every 2 s for
    /// ever (a user's log: 6,000 "could not open process" lines for Genshin Impact, Star Rail, Wuthering Waves and
    /// Endfield), and neither can one that took none of the tries (<see cref="HookAttempts"/>). It is left to the screen
    /// capture, which records it as before; asked once a process, said once a game.
    /// </summary>
    bool Hookable(App.FullscreenApp front)
    {
        // Windows reuses process ids: what was learnt about another game says nothing about this one.
        // shortcut: the same game started again on its old id keeps its tries; rare enough to leave.
        // The black hooks are kept across rebuilds, as the tries are: the tries' own list tells an id reused since.
        if (_hookTries.Seen(front.Pid, front.Exe))
            BlackHooks.Remove(front.Pid);
        if (_exeOfPid.TryGetValue(front.Pid, out string? was) && !was.Equals(front.Exe, StringComparison.OrdinalIgnoreCase))
        {
            _hdrLooks.Remove(front.Pid);
            BlackHooks.Remove(front.Pid);
        }
        _exeOfPid[front.Pid] = front.Exe;
        if (_hookable.Pid != front.Pid)
            _hookable = (front.Pid, !NoHookForTest && App.ProcessList.CanBeHooked(front.Pid));
        bool black = BlackHooks.Contains(front.Pid); // said when it was let go (LeaveHookBlack)
        bool hookable = _hookable.Ok && !_hookTries.GaveUpOn(front.Pid) && !LeftForHdr(front) && !black;
        // Early: its first helper brought no hook and Windows says it holds the screen in exclusive full screen, where the
        // screen copy recording it meanwhile can be black: its picture is looked at now, not after the last try (~50 s).
        bool early = hookable && _hookTries.Failed(front.Pid, DateTime.UtcNow) && !GameHook.In(front.Pid) && App.SaveToast.FullScreenGame;
        if ((!hookable || early) && !black && _toldNotHookable.Add(front.Exe))
        {
            if (early)
                ObsLog.Info($"capture: {front.Exe} took no hook yet and holds the screen in exclusive full screen: its picture is looked at");
            else if (_hookable.Ok && !_hookTries.GaveUpOn(front.Pid))
                ObsLog.Info($"capture: {front.Exe} under Windows HDR gives a 10-bit or HDR picture: the screen records it");
            else
                ObsLog.Info($"capture: {front.Exe} cannot be hooked (run as administrator, or guarded by its anti-cheat): the screen records it");
            CannotEnterGame?.Invoke(front.Exe, App.WindowTarget.Title(front.Window) ?? "");
        }
        return hookable;
    }

    readonly Dictionary<uint, string> _exeOfPid = [];

    /// <summary>The game processes whose hook gave a black picture while their screen showed one (<see cref="GameWatch"/>): the screen records them.</summary>
    public HashSet<uint> BlackHooks { get; init; } = [];

    /// <summary>The hooked game while it fills a screen in front (once a second); null otherwise.</summary>
    App.FullscreenApp? _hookedFront;

    /// <summary>The game whose hook gives the recorded picture now, full screen and in front (what <see cref="GameWatch"/> looks at); null for none.</summary>
    public (uint Pid, string Exe)? HookedGame =>
        PictureSettled && _hookedFront is { } front && (_mode == CaptureMode.Screen ? GameHooked && !_unhookableInFront : GameLayerShown)
            ? (front.Pid, front.Exe) : null;

    /// <summary>The game capture that gives that picture.</summary>
    public IntPtr HookedSource => _mode == CaptureMode.Screen ? _game : _gameLayerSource;

    /// <summary>The copy of the screen that game fills: the recorded screen's; none for a game on another screen (nothing to compare with).</summary>
    public IntPtr ScreenUnderGame => _hookedFront is { } front && OnCapturedScreen(front) ? _monitorSources.FirstOrDefault() : IntPtr.Zero;

    /// <summary>Its hook is left for this pipeline: the screen records the game from the next look (<see cref="Hookable"/>).</summary>
    public void LeaveHookBlack(uint pid) => BlackHooks.Add(pid);

    /// <summary>What a look at a hooked game process found (<see cref="LeftForHdr"/>).</summary>
    readonly Dictionary<uint, bool> _hdrLooks = [];
    volatile bool _unhooked;

    /// <summary>
    /// Games whose screen copy recorded black: their washed-out hook is better (<see cref="HookHdrGameAfterAll"/>). The
    /// engine's, kept across rebuilds as <see cref="BlackHooks"/> is: a rebuild mid-game (a lighter step after a save) left
    /// the game to the black copy again, with nothing to look at it anew.
    /// shortcut: kept by exe for the run, so a game set to Borderless later stays on its hook until Kairos restarts; key it
    /// by process if a player meets that.
    /// </summary>
    public HashSet<string> HdrHookAnyway { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Tests: a look at a hooked game process found its picture left to the screen copy, or not (no libobs here).</summary>
    internal void HdrLookForTest(uint pid, string exe, bool left) => (_exeOfPid[pid], _hdrLooks[pid]) = (exe, left);

    /// <summary>Tests: <see cref="LeftForHdr"/> for a game already looked at.</summary>
    internal bool LeftForHdrForTest(App.FullscreenApp front) => LeftForHdr(front);

    /// <summary>Self-tests: the game's screen counts as in Windows HDR, or not.</summary>
    internal bool? HdrForTest { get; set; }

    /// <summary>The clip records HDR10 (P010, Rec. 2100 PQ, 10-bit HEVC or AV1): HDR clips on and the captured screen in Windows HDR.</summary>
    public bool Hdr { get; private set; }

    /// <summary>The clip is SDR only because the card's encoders could not start in HDR (<see cref="HdrVideo.CardRefused"/>).</summary>
    bool _hdrRefused;

    /// <summary>Self-tests: the captured screen counts as in Windows HDR (with HDR clips on, an HDR clip on any screen), or not.</summary>
    internal static bool? HdrScreenForTest { get; set; }

    /// <summary>
    /// A game's 10-bit picture under Windows HDR is left to the screen. The hook hands over the raw buffer and never says
    /// how to read it: in-game HDR makes it PQ, which libobs would record grey (two users' clips), while many SDR games use
    /// the same 10-bit format (Unreal's default), which reading it as PQ would ruin. The screen copy is Windows's own
    /// conversion to SDR, right in both cases. An SDR clip leaves a game's scRGB (HDR) picture to it too
    /// (<see cref="HdrVideo.LeftToScreen"/>). Looked at once for each hooked process.
    /// </summary>
    bool LeftForHdr(App.FullscreenApp front)
    {
        if (_unhooked)
        {
            // A hook let go (a game turning HDR on makes its picture anew): an SDR look may be out of date, so the next
            // hook is looked at again. One left for HDR stays left (its hook is not taken, so it never comes back).
            _unhooked = false;
            foreach (uint pid in _hdrLooks.Where(p => !p.Value).Select(p => p.Key).ToList())
                _hdrLooks.Remove(pid);
        }
        if (!_hdrLooks.TryGetValue(front.Pid, out bool left))
        {
            // Games and screen records such a game from its own screen (OtherScreen); One app's layer only on the chosen one.
            IntPtr source = _mode == CaptureMode.Screen ? _game : _gameLayerSource;
            if (source == IntPtr.Zero || (_mode != CaptureMode.Screen && !OnCapturedScreen(front)) || Obs.obs_source_get_width(source) == 0
                || !front.Exe.Equals(App.WindowTarget.ExeName(_hookHeld), StringComparison.OrdinalIgnoreCase))
                return false;
            left = TenBitUnderHdr(source, front);
            _hdrLooks[front.Pid] = left;
        }
        return left && !HdrHookAnyway.Contains(front.Exe);
    }

    bool TenBitUnderHdr(IntPtr source, App.FullscreenApp front)
    {
        Obs.obs_enter_graphics();
        try
        {
            bool hdr = HdrForTest ?? Obs.gs_is_monitor_hdr(App.Displays.Monitor(front.Monitor));
            // With these two asked for, only a 10-bit texture read as sRGB answers the first (game-capture.c).
            bool tenBit = Obs.obs_source_get_color_space(source, 2, [ObsConst.ColorSpaceSrgb16F, ObsConst.ColorSpace709Scrgb]) == ObsConst.ColorSpaceSrgb16F;
            // SDR asked for first: only an HDR picture (16-bit scRGB, PQ) still answers scRGB, mapped with the SDR white.
            bool scRgb = !tenBit && Obs.obs_source_get_color_space(source, 2, [ObsConst.ColorSpaceSrgb, ObsConst.ColorSpace709Scrgb]) == ObsConst.ColorSpace709Scrgb;
            ObsLog.Info($"capture: {front.Exe} hooked: Windows HDR {(hdr ? "on" : "off")}, {(tenBit ? "10-bit" : scRgb ? "scRGB" : "SDR")}");
            if (hdr)
                SetSdrWhite(front.Monitor, true); // once a hooked game: a slider moved since the build is taken
            return HdrVideo.LeftToScreen(hdr, tenBit, scRgb, Hdr);
        }
        finally
        {
            Obs.obs_leave_graphics();
        }
    }

    /// <summary>The SDR white libobs maps a game's HDR picture with now (<see cref="SetSdrWhite"/>): the video reset's own.</summary>
    float _sdrWhite = ObsHost.SdrWhite;

    /// <summary>
    /// The white libobs turns a game's HDR picture (scRGB) into the clip's SDR with: under Windows HDR, Windows's own SDR
    /// white on that screen (what the screen copy of a 10-bit game already uses), else OBS's 300 nits. Before, a darker
    /// SDR slider in Windows left HDR games' clips darker than what the player saw. Called inside graphics.
    /// </summary>
    void SetSdrWhite(string? device, bool hdr)
    {
        float white = hdr ? App.Displays.SdrWhiteNits(device) ?? ObsHost.SdrWhite : ObsHost.SdrWhite;
        if (white == _sdrWhite)
            return;
        _sdrWhite = white;
        Obs.obs_set_video_levels(white, ObsHost.HdrPeak);
        ObsLog.Info($"hdr: SDR white {white:F0} nits" + (hdr ? " (Windows's on this screen)" : ""));
    }

    /// <summary>Tests: a game capture gives the picture now (<see cref="GameGivesPicture"/>), or not (no libobs here).</summary>
    internal bool? GivesPictureForTest { get; set; }

    /// <summary>
    /// <paramref name="exe"/>'s screen copy records black (exclusive full screen): back to its hook. True too when its hook
    /// gives the picture already (a later visit's look read the hidden screen copy, not the clip); false when it was not
    /// left for HDR, or when no hook gives its picture (a later process that took none records that black copy).
    /// </summary>
    public bool HookHdrGameAfterAll(string exe)
    {
        if (HdrHookAnyway.Contains(exe))
            return GivesPictureForTest ?? GameGivesPicture;
        if (!_exeOfPid.Any(p => p.Value.Equals(exe, StringComparison.OrdinalIgnoreCase) && _hdrLooks.GetValueOrDefault(p.Key)))
            return false;
        HdrHookAnyway.Add(exe);
        ObsLog.Warn($"capture: {exe}: the screen copy is black: back to its hook");
        return true;
    }

    IntPtr CreateMonitorSource(string monitorId)
    {
        // An SDR clip (NV12, Rec. 709): with Force SDR Windows hands an HDR screen over already in SDR, where the HDR copy
        // recorded black on some HDR monitors (a 4K HDR screen, DXGI, 2026-10-18, before the canvas had its SDR white). An
        // HDR clip takes the screen's own HDR picture.
        using var d = new ObsData().Set("monitor_id", monitorId).Set("method", ScreenMethod).Set("capture_cursor", _s.Capture.CaptureCursor)
            .Set("force_sdr", !Hdr);
        IntPtr source = CreateSource("monitor_capture", "Screen", d);
        _monitorSources.Add(source);
        return source;
    }

    /// <summary>libobs's screen capture method (<see cref="WindowsCaptureFrame.ScreenMethod"/>).</summary>
    long ScreenMethod => WindowsCaptureFrame.ScreenMethod(_screenWgc, WindowsCaptureFrame.Shown, _dxgiCopies);

    /// <summary>
    /// The scene's picture may be the screen's (Games and screen; One app while the screen stands in for its app): what
    /// the black check reads, once no game gives the picture.
    /// </summary>
    public bool ShowsScreen => SceneRules.ScreenIsPicture(BuiltMode, _presence.ShowScreen, gamePicture: false);

    /// <summary>
    /// What a screenshot takes (<see cref="SceneRules.ShotPick"/>): the capture that gives the picture, alone at its own
    /// size; and whether it may be made to show for the shot (a screen or a window capture, never a game's).
    /// </summary>
    public (IntPtr Source, bool MayWarm) ShotSource()
    {
        IntPtr game = _game != IntPtr.Zero ? _game : _gameLayerSource;
        bool gamePicture = _game != IntPtr.Zero ? GameHooked : GameLayerShown && Obs.obs_source_get_width(_gameLayerSource) > 0;
        return SceneRules.ShotPick(game != IntPtr.Zero && Obs.obs_source_showing(game), gamePicture, _window != IntPtr.Zero, _presence.ShowScreen) switch
        {
            ShotFrom.Game => (game, false),
            ShotFrom.Window => (_window, true),
            _ => (ShownScreen, true),
        };
    }

    /// <summary>The screen the scene shows (the chosen one unless another shows), else the chosen one; none without a screen.</summary>
    public IntPtr ShownScreen
    {
        get => _monitorSources.FirstOrDefault(Obs.obs_source_showing, _monitorSources.FirstOrDefault());
    }

    /// <summary>The screen is copied with Windows Graphics Capture now (<see cref="UseWgcForScreen"/>), else Automatic.</summary>
    public bool ScreenWgc => _screenWgc;

    /// <summary>Switches the screen captures to Windows Graphics Capture (or back), with no rebuild: the replay carries on.</summary>
    public void UseWgcForScreen(bool on)
    {
        _screenWgc = on;
        long method = ScreenMethod;
        foreach (IntPtr source in _monitorSources)
            using (var d = new ObsData().Set("method", method))
                Obs.obs_source_update(source, d.Handle);
        ObsLog.Info($"screen capture: method {method switch { 2 => "Windows Graphics Capture", 1 => "DXGI", _ => "Automatic" }}");
    }

    /// <summary>All PC sound together with "game sound only": the game's own sound (<see cref="KeepGameSound"/>) is the system track.</summary>
    bool GameSoundOnly => SceneRules.GameSoundOnly(_s);

    /// <summary>The track names written into the saved files (<see cref="Mp4TrackNames"/>).</summary>
    public IReadOnlyList<string> TrackNames => _plan.Names;

    /// <summary>
    /// Separate sources: a source per row (an app row waits for its process: <see cref="UpdateAudioTargets"/>), each in
    /// the mix and its own or the shared track. Other sounds come and go with their processes. Smart Save with no
    /// Microphone row left keeps a microphone of its own, on no track.
    /// </summary>
    void BuildSeparateAudio()
    {
        foreach (var row in _s.Audio.Sources)
        {
            IntPtr source = row.Kind switch
            {
                AudioSourceKind.Microphone => InputSource(MicId, "Microphone"),
                AudioSourceKind.Input => InputSource(row.Target, TrackPlanner.Name(row)),
                AudioSourceKind.Output => DeviceSource("wasapi_output_capture", row.Target, TrackPlanner.Name(row)), // as Windows sends it, before a mixer's faders
                AudioSourceKind.OtherSounds => IntPtr.Zero,
                _ => ProcessSource(0, TrackPlanner.Name(row)),
            };
            if (source == IntPtr.Zero)
                continue;
            var filters = RowAudio.Filters(row);
            IntPtr recorded = row.Kind == AudioSourceKind.Microphone ? RecordedMic(source, "Microphone", filters) : source;
            if (row.Kind == AudioSourceKind.Input)
                AddVoiceFilters(source, filters); // before Route's gain and limiter: libobs runs them in the order added
            Route(recorded, row);
            _rowSources[row.Id] = recorded;
            if (row.Kind == AudioSourceKind.Microphone)
            {
                if (recorded != source)
                {
                    Obs.obs_source_set_audio_mixers(source, 0); // Smart Save's alone
                    OnFreeChannel(source);
                }
                _micSource = source;
                AttachVoice(source, recorded: true);
            }
        }
        if (RowAudio.NeedsListenOnlyMic(_s.Audio, _voice != null && _s.Voice.Enabled))
        {
            IntPtr mic = InputSource(MicId, "Microphone");
            Obs.obs_source_set_audio_mixers(mic, 0); // Smart Save's alone, on no track
            OnFreeChannel(mic);
            _micSource = mic;
            AttachVoice(mic, recorded: false);
        }
    }

    IntPtr InputSource(string device, string name) => DeviceSource("wasapi_input_capture", device, name);

    IntPtr DeviceSource(string kind, string device, string name)
    {
        using var d = new ObsData().Set("device_id", string.IsNullOrEmpty(device) ? "default" : device);
        return CreateSource(kind, name, d);
    }

    IntPtr ProcessSource(uint pid, string name, bool exclude = false)
    {
        using var d = new ObsData().Set("pid", (long)pid).Set("exclude", exclude);
        return CreateSource(ProcessAudioSource.Id, name, d);
    }

    /// <summary>A row's source into its tracks at the row's volume, mute and delay as they are now, on a free output channel.</summary>
    void Route(IntPtr source, AudioSource row)
    {
        Obs.obs_source_set_audio_mixers(source, MixersOf(row));
        if (row.Kind != AudioSourceKind.Microphone)
            Limit(source);
        var (volume, muted, offsetMs) = _live.For(row.Id);
        SetVolume(source, volume);
        Obs.obs_source_set_muted(source, muted);
        SetDelay(source, row.Id, RowAudio.OffsetNs(offsetMs));
        OnFreeChannel(source);
    }

    /// <summary>Separate sources: <paramref name="source"/> on the first output channel no source has.</summary>
    void OnFreeChannel(IntPtr source)
    {
        for (uint channel = 1; channel < 64; channel++)
            if (!_channels.ContainsValue(channel))
            {
                _channels[source] = channel;
                Obs.obs_set_output_source(channel, source);
                return;
            }
        ObsLog.Warn("audio: no free output channel");
    }

    /// <summary>
    /// Separate sources, every 2 s: the processes each row captures now (<see cref="AudioPartition.Assign"/>). An app row
    /// moves to its new process; Other sounds gains and loses processes. No rebuild: the replay carries on.
    /// </summary>
    /// <param name="heardOn">The named rows heard on a device row instead (<see cref="EngineStatus.AudioRowsHeardOn"/>).</param>
    /// <param name="offDefault">The rows whose app plays on another device than Windows' default one (<see cref="RowFallback.OffDefault"/>).</param>
    /// <param name="otherApps">The apps Other sounds hears and those it leaves out (<see cref="EngineStatus.OtherApps"/>).</param>
    public void UpdateAudioTargets(IReadOnlyDictionary<string, uint[]> assignment, IReadOnlyDictionary<string, string>? heardOn = null,
        IReadOnlySet<string>? offDefault = null, IReadOnlyList<OtherApp>? otherApps = null)
    {
        if (_s.Audio.Layout != AudioLayout.Separate)
            return;
        _otherApps = otherApps;
        if (offDefault != null)
            _rowsOffDefault = offDefault;
        KeepRowFallback();
        foreach (var row in _s.Audio.Sources)
        {
            string? was = _heardOn?.GetValueOrDefault(row.Id), now = heardOn?.GetValueOrDefault(row.Id);
            if (was != now)
                ObsLog.Info(now != null ? $"audio: {row.Id} is heard on the device row {now}" : $"audio: {row.Id} is heard from its own row again");
        }
        _heardOn = heardOn;
        foreach (var row in _s.Audio.Sources)
        {
            if (row.Kind.IsDevice() || row.Kind == AudioSourceKind.OtherSounds
                || !_rowSources.TryGetValue(row.Id, out IntPtr source))
                continue;
            uint pid = assignment.TryGetValue(row.Id, out uint[]? pids) && pids.Length > 0 ? pids[0] : 0;
            _rowPids[row.Id] = pid;
            // Every tick, the same pid included: a capture that failed to start (a game still loading) tries again.
            Retarget(source, pid);
        }

        var other = _s.Audio.Sources.FirstOrDefault(r => r.Kind == AudioSourceKind.OtherSounds);
        var wanted = other != null && assignment.TryGetValue(other.Id, out uint[]? others) ? others.ToHashSet() : [];
        foreach (uint gone in _otherSources.Keys.Where(pid => !wanted.Contains(pid)).ToList())
        {
            DropSource(_otherSources[gone]);
            _otherSources.Remove(gone);
        }
        // Asked every tick, as the named rows are: a capture that stopped (the playback device changed, the audio service
        // started again) is tried again. A process stays here while it runs (AudioPartition.AssignKeeping), so its
        // capture is never made anew for its next sound: nothing else would start it again (review 2026-11-25).
        foreach (var (pid, source) in _otherSources)
            Retarget(source, pid);
        if (other == null)
            return;
        foreach (uint pid in wanted.Where(pid => !_otherSources.ContainsKey(pid)))
        {
            IntPtr source = ProcessSource(pid, "Other sounds");
            Route(source, other);
            _otherSources[pid] = source;
            MeterSource(source, other.Id); // only while the meters run
        }
    }

    /// <summary>Other sounds' sources as libobs has them: volume and mute (the self-test checks a new one takes the live values).</summary>
    public IReadOnlyList<(float Volume, bool Muted)> OtherSourceStates() =>
        [.. _otherSources.Values.Select(s => (Obs.obs_source_get_volume(s), Obs.obs_source_muted(s)))];

    /// <summary>The rows that hear something now: an app row with its process, a device, Other sounds with any process.</summary>
    public IReadOnlyList<string> CapturingRows => SeparateRows(capturing: true);

    /// <summary>The rows this engine captures that hear nothing now (<see cref="EngineStatus.QuietAudioRows"/>).</summary>
    public IReadOnlyList<string> QuietRows => SeparateRows(capturing: false);

    /// <summary>The app rows whose process sound cannot be captured (<see cref="EngineStatus.FailedAudioRows"/>): only they have process sources.</summary>
    public IReadOnlyList<string> FailedRows => [.. _rowSources.Where(r => ProcessAudioSource.Failing(r.Value)).Select(r => r.Key)];

    IReadOnlyDictionary<string, string>? _heardOn;
    IReadOnlyList<OtherApp>? _otherApps;

    List<string> SeparateRows(bool capturing) => _s.Audio.Layout != AudioLayout.Separate ? []
        : _s.Audio.Sources.Where(r => capturing == r.Kind switch
        {
            _ when r.Kind.IsDevice() => _rowSources.ContainsKey(r.Id),
            AudioSourceKind.OtherSounds => _otherSources.Count > 0,
            _ => _rowPids.GetValueOrDefault(r.Id) != 0,
        }).Select(r => r.Id).ToList();

    void BuildAudio()
    {
        var a = _s.Audio;
        bool appOnly = a.SourceAudioOnly && _mode == CaptureMode.Window;
        bool gameOnly = GameSoundOnly;

        if (appOnly)
        {
            // Every chosen app's sound together (the protected games' channels are Games mode's alone).
            var apps = _s.Capture.Apps;
            for (int i = 0; i < apps.Count; i++)
            {
                IntPtr app = CreateAppAudio(apps[i], $"App audio {i + 1}");
                AddSystemSound(app);
                Obs.obs_set_output_source(ChannelExtraSound + (uint)i, app);
            }
        }
        else if (a.System && !gameOnly)
        {
            _desktopWithoutKairos = ProcessAudioSupport.WithoutKairos(a, SpatialNow, CoreAudio.OthersPlayOffDefault);
            IntPtr desktop = _desktopWithoutKairos ? ProcessSource((uint)Environment.ProcessId, "Desktop audio", exclude: true) : DesktopSource();
            AddSystemSound(desktop);
            Obs.obs_set_output_source(ChannelDesktop, desktop);
            _desktop = desktop;
            if (_desktopWithoutKairos)
                ObsLog.Info("system sound: every app but Kairos (nothing muted for the save sound)");
            KeepCalls();
        }

        // Smart Save needs the microphone even when it is not recorded; then it joins no audio track.
        if (a.Mic || (_voice != null && _s.Voice.Enabled))
        {
            IntPtr mic = InputSource(MicId, "Microphone");
            _micSource = mic;
            IntPtr recorded = a.Mic ? RecordedMic(mic, "Microphone", a.NoiseSuppression ? [RowAudio.NoiseSuppress] : []) : mic;
            if (recorded != mic)
            {
                Obs.obs_source_set_audio_mixers(mic, 0); // Smart Save's alone
                Obs.obs_set_output_source(ChannelVoice, mic);
            }
            Obs.obs_source_set_audio_mixers(recorded, _plan.MixersFor("mic"));
            SetVolume(recorded, _live.MicVolume);
            Obs.obs_set_output_source(ChannelMic, recorded);
            AttachVoice(mic, recorded: a.Mic);
        }
    }

    /// <summary>How many sources feed the system-sound track (for the self-test).</summary>
    internal int SystemSoundSources => _systemSources.Count;

    /// <summary>The volume libobs has on the system (or app, or game) sound; -1 without one. For the self-test.</summary>
    internal float SystemSourceVolume => _systemSources.Count == 0 ? -1 : Obs.obs_source_get_volume(_systemSources[0]);

    /// <summary>Sets the volumes (the rows' mutes and delays too) on the sources, when they are built and on a change (no rebuild: the replay is kept).</summary>
    public void ApplyLive(LiveAudio live)
    {
        _live = live;
        if (_s.Audio.Layout == AudioLayout.Separate)
        {
            foreach (var row in live.Rows ?? [])
                foreach (IntPtr source in SourcesOf(row.Id))
                {
                    SetVolume(source, row.Volume);
                    Obs.obs_source_set_muted(source, row.Muted);
                    SetDelay(source, row.Id, RowAudio.OffsetNs(row.OffsetMs));
                }
            KeepRowFallback(relevel: true); // a row muted or turned: what stands in for failing rows follows
            return;
        }
        foreach (IntPtr source in _systemSources)
            SetVolume(source, live.SystemVolume);
        if (_micSource != IntPtr.Zero)
            SetVolume(_cleanMic != IntPtr.Zero ? _cleanMic : _micSource, live.MicVolume);
    }

    /// <summary>A row's source's delay; the Microphone row's is kept for Smart Save, which hears the time before it.</summary>
    void SetDelay(IntPtr source, string rowId, long offsetNs)
    {
        Obs.obs_source_set_sync_offset(source, offsetNs);
        if (_s.Audio.Sources.FirstOrDefault(r => r.Id == rowId)?.Kind == AudioSourceKind.Microphone)
            Volatile.Write(ref _micOffsetNs, offsetNs);
    }

    /// <summary>The recorded Microphone row's delay (0 without one): Smart Save's times move by it (<see cref="RowAudio.Delayed"/>).</summary>
    long _micOffsetNs;

    /// <summary>Separate sources: a row's sources now (Other sounds: one per process).</summary>
    IEnumerable<IntPtr> SourcesOf(string rowId)
    {
        return _s.Audio.Sources.FirstOrDefault(r => r.Id == rowId)?.Kind == AudioSourceKind.OtherSounds ? _otherSources.Values
            : _rowSources.TryGetValue(rowId, out IntPtr one) ? [one] : [];
    }

    /// <param name="recorded">The microphone is in the recording: its first seconds of voice tell whether it is on one input only.</param>
    void AttachVoice(IntPtr mic, bool recorded)
    {
        if (_voice == null)
            return;
        var voice = _voice;
        _micProbe = recorded ? new MicChannels() : null;
        float[] scaled = new float[1024];
        // Muted from the recording (the Microphone row's switch) is not muted for Smart Save: it still listens.
        _micTap = (_, _, audioData, _) =>
        {
            unsafe
            {
                var data = (ObsAudioData*)audioData;
                int n = (int)data->Frames;
                var left = new ReadOnlySpan<float>((void*)data->Data0, n);
                var right = data->Data1 == IntPtr.Zero ? left : new ReadOnlySpan<float>((void*)data->Data1, n);
                if (_micProbe is { } probe && _micVerdict == MicChannels.Verdict.Undecided)
                {
                    var verdict = probe.Add(left, right);
                    if (probe == _micProbe) // not a device switched meanwhile (UseMicDevice)
                        _micVerdict = verdict;
                }
                if (!voice.Listening)
                    return;
                if (scaled.Length < n)
                    scaled = new float[n];
                // The replay's clock, where the recording has the phrase: it is cut from the clip there.
                voice.Feed(MicChannels.Voice(left, right, scaled, _monoForced ? 2f : 1f), RowAudio.Delayed(data->Timestamp, Volatile.Read(ref _micOffsetNs)));
            }
        };
        Obs.obs_source_add_audio_capture_callback(mic, _micTap, IntPtr.Zero);
        voice.SetMicConnected(true);
    }

    /// <summary>The recorded microphone's probe (<see cref="MicChannels.Add"/>) until it decides; null when not recorded.</summary>
    volatile MicChannels? _micProbe;
    volatile MicChannels.Verdict _micVerdict;
    /// <summary>The microphone is recorded in mono: a one-input voice is half as loud in each channel, so Smart Save hears it twice as loud.</summary>
    volatile bool _monoForced;

    /// <summary>
    /// On the engine's 5 s tick: a recorded microphone heard on one input only (a stereo interface with the microphone on
    /// one input) is recorded in mono from then on, in both ears, as OBS's own Mono does.
    /// </summary>
    public void KeepAudio()
    {
        KeepSpatial();
        KeepDesktop();
        KeepCalls(); // after KeepDesktop: a swap to the device's own capture is looked at in the same tick
        if (_micVerdict != MicChannels.Verdict.OneSided || _monoForced || _micSource == IntPtr.Zero)
            return;
        foreach (IntPtr mic in Mics)
            Obs.obs_source_set_flags(mic, Obs.obs_source_get_flags(mic) | Obs.SourceFlagForceMono);
        _monoForced = true;
        ObsLog.Info("microphone: sound on one input only: recorded in mono");
    }

    string? _micDevice;

    /// <summary>The device the microphone opens (<see cref="MicChoice.Opened"/>); null: the one chosen.</summary>
    public string? MicDevice { get => _micDevice; init => _micDevice = value; }

    string MicId => _micDevice ?? _s.Audio.MicDevice;

    /// <summary>
    /// Opens another device in the microphone source (Default's choice changed: a Bluetooth headset came or went). No
    /// rebuild: the replay carries on. The new device is listened to afresh for one input.
    /// </summary>
    public void UseMicDevice(string id)
    {
        if (_micSource == IntPtr.Zero || id == MicId)
            return;
        _micDevice = id;
        foreach (IntPtr mic in Mics)
        {
            using (var d = new ObsData().Set("device_id", string.IsNullOrEmpty(id) ? "default" : id))
                Obs.obs_source_update(mic, d.Handle);
            if (_monoForced)
                Obs.obs_source_set_flags(mic, Obs.obs_source_get_flags(mic) & ~Obs.SourceFlagForceMono);
        }
        _monoForced = false;
        if (_micProbe != null)
            _micProbe = new MicChannels();
        _micVerdict = MicChannels.Verdict.Undecided;
    }

    /// <summary>Whether the pipeline opened a microphone (recorded, or heard by Smart Save only).</summary>
    public bool HasMic => _micSource != IntPtr.Zero;

    /// <summary>Feeds the loudest channel of each libobs meter update into <paramref name="level"/>.</summary>
    void AttachMeter(IntPtr source, LevelMeter level)
    {
        if (NewMeter(source, level) is { } meter)
            _meters.Add(meter);
    }

    /// <summary>A libobs meter on <paramref name="source"/> feeding <paramref name="level"/> (null when libobs has none).</summary>
    static (IntPtr Meter, ObsVolmeterCallback Callback)? NewMeter(IntPtr source, LevelMeter level)
    {
        IntPtr meter = Obs.obs_volmeter_create(1 /* OBS_FADER_IEC */);
        if (meter == IntPtr.Zero)
            return null;
        ObsVolmeterCallback callback = (_, _, peak, _) => level.Add(LoudestChannel(peak));
        Obs.obs_volmeter_add_callback(meter, callback, IntPtr.Zero);
        Obs.obs_volmeter_attach_source(meter, source);
        return (meter, callback);
    }

    static void FreeMeter((IntPtr Meter, ObsVolmeterCallback Callback) m)
    {
        Obs.obs_volmeter_remove_callback(m.Meter, m.Callback, IntPtr.Zero);
        Obs.obs_volmeter_detach_source(m.Meter);
        Obs.obs_volmeter_destroy(m.Meter);
    }

    static unsafe float LoudestChannel(IntPtr peak)
    {
        float* p = (float*)peak;
        return Math.Max(p[0], p[1]);
    }

    /// <summary>A source of the system-sound track: its mixers, limiter and volume, the system meter, and the save-sound mute.</summary>
    void AddSystemSound(IntPtr source)
    {
        Obs.obs_source_set_audio_mixers(source, _plan.MixersFor("system"));
        Limit(source);
        SetVolume(source, _live.SystemVolume);
        if (_meters.Count > 0)
            AttachMeter(source, _systemLevel); // only while the meters run (TakeLevels starts them)
        _systemSources.Add(source);
    }

    /// <summary>One app's own sound (its child processes' too), found by its exe whatever its window's title says.</summary>
    IntPtr CreateAppAudio(string window, string name)
    {
        using var d = new ObsData().Set("window", window).Set("priority", 2L);
        return CreateSource("wasapi_process_output_capture", name, d);
    }

    /// <summary>The filters <see cref="Limit"/> puts on a recorded source.</summary>
    const string GainFilter = "Kairos gain", LimiterFilter = "Kairos limiter";

    /// <summary>
    /// libobs clips its mix at full scale with nothing in between (a 7.1 game folded to stereo reached +9.9 dB, and volumes
    /// go to 200 %): OBS's own limiter at -1 dBFS on the source, after a gain filter that carries the part of its volume
    /// above full (<see cref="SetVolume"/>). Never on the microphone: Smart Save hears it after its filters.
    /// </summary>
    internal static void Limit(IntPtr source)
    {
        if (!ObsHost.LoadFilters())
            return;
        using (var gain = new ObsData().Set("db", 0.0))
            AddFilter(source, "gain_filter", GainFilter, gain);
        using (var limiter = new ObsData().Set("threshold", -1.0).Set("release_time", 60L))
            AddFilter(source, "limiter_filter", LimiterFilter, limiter); // libobs runs a source's filters from the first added
    }

    static void AddFilter(IntPtr source, string id, string name, ObsData settings)
    {
        IntPtr filter = Obs.obs_source_create_private(id, name, settings.Handle);
        if (filter == IntPtr.Zero)
            return;
        Obs.obs_source_filter_add(source, filter);
        Obs.obs_source_release(filter); // the source holds its own reference: its filters go with it
    }

    /// <summary>
    /// A source's volume (0..2): on a limited source the part above full goes to its gain filter (<see cref="LiveAudio.Split"/>),
    /// before the limiter; a source without one (the microphone) takes it whole, as before.
    /// </summary>
    internal static void SetVolume(IntPtr source, double volume)
    {
        IntPtr gain = Obs.obs_source_get_filter_by_name(source, GainFilter);
        if (gain == IntPtr.Zero)
        {
            Obs.obs_source_set_volume(source, (float)LiveAudio.Limit(volume));
            return;
        }
        var (v, db) = LiveAudio.Split(volume);
        Obs.obs_source_set_volume(source, v);
        using (var d = new ObsData().Set("db", db))
            Obs.obs_source_update(gain, d.Handle);
        Obs.obs_source_release(gain);
    }

    /// <summary>MP4 codec tag "hvc1" (big-endian, as obs-ffmpeg-mux expects) so Apple players accept HEVC clips.</summary>
    const long Hvc1Tag = 0x68766331;

    /// <summary>A video encoder of the chosen kind for <paramref name="plan"/> (its picture is set by the caller).</summary>
    IntPtr CreateVideoEncoder(EncoderPlan plan, string name, bool main = true, bool tenBit = false)
    {
        var choice = main ? Choice! : Choice! with { SplitEncode = false }; // the camera's own file is never 4K
        using var d = new ObsData();
        foreach (var (key, value) in EncoderCatalog.Settings(plan, choice, light: Relief >= LagRelief.LightEncoder, tenBit))
        {
            switch (value)
            {
                case string str: d.Set(key, str); break;
                case long n: d.Set(key, n); break;
                case bool b: d.Set(key, b); break;
            }
        }
        if (choice.Codec == VideoCodec.Hevc)
            d.Set("codec_type", Hvc1Tag);
        IntPtr encoder = Obs.obs_video_encoder_create(choice.Id, name, d.Handle, IntPtr.Zero);
        if (encoder == IntPtr.Zero)
            throw new InvalidOperationException($"Could not create encoder {choice.Id}");
        return encoder;
    }

    void BuildEncoders()
    {
        var choice = Choice!;
        Plan = EncoderPresets.Plan(choice.Codec, _video.Quality, Output.W, Output.H, Fps,
            _video.CustomCq, _video.CustomMbps, _video.Preset);
        _videoEncoder = CreateVideoEncoder(Plan, "Kairos video", tenBit: Hdr);
        Obs.obs_encoder_set_video(_videoEncoder, Obs.obs_get_video());

        foreach (var track in _plan.Tracks)
        {
            using var d = new ObsData().Set("bitrate", (long)_s.Audio.BitrateKbps);
            IntPtr enc = Obs.obs_audio_encoder_create("ffmpeg_aac", track.Name, d.Handle, (nuint)track.Mixer, IntPtr.Zero);
            if (enc == IntPtr.Zero)
                throw new InvalidOperationException("Could not create the AAC encoder");
            Obs.obs_encoder_set_audio(enc, Obs.obs_get_audio());
            _audioEncoders.Add(enc);
        }
    }

    IntPtr CreateReplayOutput(string name, string format, int seconds, DiskRing? disk = null, bool main = false)
    {
        IntPtr output = NewReplayHere(name, format, seconds, disk, main);
        AttachEncoders(output);
        return output;
    }

    // ------------------------------------------------------------------ the replay on the disk

    /// <summary>
    /// A ring file for a replay output on the disk: its path and size, and the longest clip asked of it; or none, and the
    /// output takes its clips from <see cref="Share"/>'s ring.
    /// </summary>
    internal sealed record DiskRing(string? Path, long Bytes, double KeepSeconds, string? Share = null);

    /// <summary>The main replay is kept on the disk this run (asked for, the drive had room, its ring was made).</summary>
    public bool ReplayOnDisk => _diskFolder != null;

    /// <summary>The ring files' folder this run, or null (the replay in RAM).</summary>
    public string? DiskFolder => _diskFolder;

    /// <summary>The replay was asked for on the disk but is in RAM this run because its ring could not be made or written.</summary>
    public bool DiskFellBack { get; private set; }

    /// <summary>A ring could not be written while recording: the engine rebuilds with the replay in RAM.</summary>
    public event Action? DiskFailed;

    /// <summary>A clip on the disk could not be written (said at once, not after the write limit).</summary>
    public event Action? SaveFailed;

    /// <summary>A save found nothing to write yet (the replay just started, or no picture has come).</summary>
    public event Action? SaveEmpty;

    string? _diskFolder;
    long _mainRingBytes, _cameraRingBytes;
    double _keepSeconds;
    Action? _onDiskFailed;
    ObsSignalCallback? _onSaveFailed, _onSaveEmpty, _onCameraSaveFailed;

    /// <summary>
    /// The replay on the disk: its folder and ring sizes, when asked for and a fixed drive has room for them and 1 GB more
    /// (the files already there count: they are reused). Otherwise RAM, and <see cref="DiskFellBack"/>.
    /// </summary>
    void PlanDisk(bool cameraFile)
    {
        _diskFolder = null;
        DiskFellBack = false;
        if (!_s.Replay.OnDisk)
            return;
        if (DiskOff)
        {
            DiskFellBack = true;
            return;
        }
        _keepSeconds = DiskReplayPlace.RingSeconds(_s.Replay);
        int seconds = (int)Math.Ceiling(_keepSeconds);
        int soundKbps = _s.Audio.BitrateKbps * Math.Max(1, _audioEncoders.Count);
        _mainRingBytes = DiskReplayPlace.RingBytes(Plan!.MaxBitrateKbps + soundKbps, seconds);
        _cameraRingBytes = cameraFile && _camera!.FileShape(Fps) is var (cw, ch, cfps)
            ? DiskReplayPlace.RingBytes(CameraPlan(cw, ch, cfps).MaxBitrateKbps + _s.Audio.BitrateKbps, seconds) : 0;
        string folder = DiskReplayPlace.Folder(_s.Replay.DiskDrive, ClipsFolder);
        try
        {
            DiskReplayPlace.RemoveShared(folder); // 1.1's rings, open to every account: their room counts for this one
            var drive = new DriveInfo(Path.GetPathRoot(folder)!);
            long reused = DiskReplayPlace.Files.Select(f => Path.Combine(folder, f)).Where(File.Exists).Sum(f => new FileInfo(f).Length);
            long needed = DiskReplayPlace.NeededBytes(_mainRingBytes + _cameraRingBytes);
            if (drive.DriveType != DriveType.Fixed)
                ObsLog.Warn($"replay on the disk: {drive.Name} is not a fixed drive (a USB stick or the network): the replay stays in RAM");
            else if (!drive.IsReady || drive.AvailableFreeSpace + reused < needed)
                ObsLog.Warn($"replay on the disk: {drive.Name} has {drive.AvailableFreeSpace >> 20} MB free, {needed >> 20} MB needed: the replay stays in RAM");
            else
            {
                _diskFolder = folder;
                _onDiskFailed = () => DiskFailed?.Invoke();
                DiskReplayOutput.Failed += _onDiskFailed;
                return;
            }
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException)
        {
            ObsLog.Warn($"replay on the disk: {folder}: {e.Message}: the replay stays in RAM");
        }
        // Too little room or no fixed drive: RAM, said in the log only (the disk is the default: most never chose it).
        // A ring that cannot be made or written is what Status tells (DiskFellBack).
    }

    /// <summary>The camera file's encoder plan (its own size and rate, High).</summary>
    EncoderPlan CameraPlan(int w, int h, int fps) =>
        EncoderPresets.Plan(Choice!.Codec, QualityPreset.High, w, h, fps,
            _video.CustomCq, _video.CustomMbps, _video.Preset);

    /// <summary>This run keeps the replay in RAM whatever the settings say (a ring failed while recording).</summary>
    public bool DiskOff { get; set; }

    /// <summary>
    /// A replay output in the clips folder: on the disk when <paramref name="disk"/> is given and its ring could be made
    /// (or the ring it shares exists), else in RAM. The main replay in RAM takes the camera's and the quick clip's along.
    /// </summary>
    /// <param name="camera">The camera's own replay: nothing in it yet says nothing about the clip being saved.</param>
    IntPtr NewReplayHere(string name, string format, int seconds, DiskRing? disk, bool main = false, bool camera = false)
    {
        if (disk != null)
        {
            using var d = new ObsData().Set("directory", ClipsFolder).Set("format", format).Set("seconds", (long)seconds)
                .Set("ring_path", disk.Path ?? "").Set("ring_bytes", disk.Bytes).Set("keep_seconds", (long)Math.Ceiling(disk.KeepSeconds))
                .Set("share", disk.Share ?? "").Set("recoverable", main ? 1L : 0L).Set("tracks", main ? string.Join('\n', TrackNames) : "");
            IntPtr output = Obs.obs_output_create(DiskReplayOutput.Id, name, d.Handle, IntPtr.Zero);
            if (output != IntPtr.Zero && DiskReplayOutput.HasRing(disk.Share ?? name))
            {
                _onSaveFailed ??= (_, _) =>
                {
                    _saving = false;
                    SaveFailed?.Invoke();
                };
                // The camera's own clip failing is no failure of the clip being saved: it said "Clip not saved" over a clip
                // written a moment later, and let a second press start while the first was still being written (review
                // 2026-11-14). Its failure is only written down.
                _onCameraSaveFailed ??= (_, _) =>
                {
                    _cameraSaves.TryDequeue(out _); // no camera clip comes for that save: its number goes, never onto the next clip's
                    ObsLog.Warn("camera clip: not saved (its replay)");
                };
                Obs.signal_handler_connect(Obs.obs_output_get_signal_handler(output), "save_failed", camera ? _onCameraSaveFailed : _onSaveFailed, IntPtr.Zero);
                _onSaveEmpty ??= (_, _) =>
                {
                    _saving = false;
                    SaveEmpty?.Invoke();
                };
                Obs.signal_handler_connect(Obs.obs_output_get_signal_handler(output), "save_empty", camera ? _onCameraSaveFailed : _onSaveEmpty, IntPtr.Zero);
                return output;
            }
            // libobs makes the output even when its create failed: let it go.
            if (output != IntPtr.Zero)
                Obs.obs_output_release(output);
            ObsLog.Warn($"replay on the disk: {name} could not be made: in RAM");
            if (main)
            {
                _diskFolder = null;
                DiskFellBack = true;
            }
        }
        return NewReplay(name, ClipsFolder, format, seconds, ReplayMb(seconds));
    }

    /// <summary>The memory a replay of <paramref name="seconds"/> may hold at the main encoder's top bitrate, and the RAM free now allows.</summary>
    int ReplayMb(int seconds)
    {
        int estimate = EncoderPresets.EstimateBufferMb(Plan!.MaxBitrateKbps, seconds);
        int mb = BufferBudget.CapMb(estimate, BufferBudget.PhysicalMemoryBytes, BufferBudget.FreeMemoryBytes);
        if (mb < BufferBudget.CapMb(estimate, BufferBudget.PhysicalMemoryBytes))
            ObsLog.Info($"replay in RAM: {mb} MB at most, half the memory free now"); // the log only: never said to the user
        return mb;
    }

    /// <summary>A replay buffer writing "<paramref name="format"/>.mp4" files into <paramref name="folder"/> (its encoders set by the caller).</summary>
    internal static IntPtr NewReplay(string name, string folder, string format, int seconds, int maxMb)
    {
        using var d = new ObsData()
            .Set("directory", folder).Set("format", format).Set("extension", "mp4").Set("allow_spaces", true)
            .Set("max_time_sec", (long)seconds).Set("max_size_mb", (long)maxMb);
        IntPtr output = Obs.obs_output_create("replay_buffer", name, d.Handle, IntPtr.Zero);
        if (output == IntPtr.Zero)
            throw new InvalidOperationException("Could not create the replay buffer");
        return output;
    }

    /// <summary>A recording's muxer: written in fragments, so a recording cut short still plays.</summary>
    internal const string MuxerSettings = "movflags=frag_keyframe+empty_moov+delay_moov";

    /// <summary>The file a replay buffer wrote last, with Windows's separators; null when it says none.</summary>
    internal static string? LastReplayPath(IntPtr output)
    {
        string? path = null;
        var cd = new CallData();
        if (Obs.proc_handler_call(Obs.obs_output_get_proc_handler(output), "get_last_replay", ref cd) &&
            Obs.calldata_get_string(ref cd, "path", out IntPtr p))
            path = Obs.Utf8(p);
        Obs.FreeCallData(ref cd);
        return path?.Replace('/', '\\');
    }

    /// <summary>Asks a replay buffer to write what it holds; false when it would not.</summary>
    internal static bool CallSave(IntPtr output)
    {
        var cd = new CallData();
        using var step = ObsLog.Step("clip: asking the replay to save");
        bool ok = Obs.proc_handler_call(Obs.obs_output_get_proc_handler(output), "save", ref cd);
        Obs.FreeCallData(ref cd);
        return ok;
    }

    void AttachEncoders(IntPtr output)
    {
        Obs.obs_output_set_video_encoder(output, _videoEncoder);
        for (int i = 0; i < _audioEncoders.Count; i++)
            Obs.obs_output_set_audio_encoder(output, _audioEncoders[i], (nuint)i);
    }

    readonly SourceNames _sourceNames = new();

    IntPtr CreateSource(string id, string name, ObsData settings)
    {
        IntPtr source = Obs.obs_source_create(id, _sourceNames.Next(name), settings.Handle, IntPtr.Zero);
        if (source == IntPtr.Zero)
            throw new InvalidOperationException($"Could not create source {id}");
        _sources.Add(source);
        return source;
    }

    IntPtr AddToScene(IntPtr source, int w, int h)
    {
        IntPtr item = Obs.obs_scene_add(_scene, source);
        Obs.obs_sceneitem_set_bounds_type(item, ObsConst.BoundsScaleInner);
        Obs.obs_sceneitem_set_bounds_alignment(item, ObsConst.AlignCenter);
        var bounds = new Vec2(w, h);
        var pos = new Vec2(0, 0);
        if (_gameBand is { } band)
        {
            // 9:16: the picture covers the band under the camera, its middle kept.
            Obs.obs_sceneitem_remove(item);
            item = CameraLayer.AddCovering(_scene, source);
            bounds = new Vec2(band.W, band.H);
            pos = new Vec2(band.X, band.Y);
        }
        Obs.obs_sceneitem_set_bounds(item, ref bounds);
        Obs.obs_sceneitem_set_pos(item, ref pos);
        return item;
    }

    /// <summary>
    /// The captured screen's device ("\\.\DISPLAY1", null when unknown: one screen, any) and its size when the pipeline was
    /// built: the chosen screen, or the main one while it is gone.
    /// </summary>
    string? _screenDevice;
    (int W, int H) _screenSize;

    /// <summary>The picture size each item was last fitted for (<see cref="FitLikeTheScreen"/>): read again only on a change.</summary>
    (int W, int H) _screenSeen, _windowSeen;

    /// <summary>
    /// The chosen screen's picture (its copy, or a window filling it) at <paramref name="size"/>: stretched onto the canvas
    /// while the screen shows it stretched to the canvas's shape (a "stretched resolution" fills the clip as it fills the
    /// screen, <see cref="VideoMath.StretchesOnto"/>), else fitted with bars as before. The panel is read again only when
    /// the picture's size changes (a game's exclusive full screen, the resolution turned on or off). The 9:16 band keeps
    /// its cover. <paramref name="fillsScreen"/> is asked only then (null: it does).
    /// </summary>
    void FitLikeTheScreen(IntPtr item, (int W, int H) size, ref (int W, int H) seen, Func<bool>? fillsScreen = null)
    {
        if (item == IntPtr.Zero || _gameBand != null || size.W <= 0 || size == seen)
            return;
        seen = size;
        bool stretch = (fillsScreen?.Invoke() ?? true) && VideoMath.StretchesOnto(size.W, size.H, Displays.Shown(_screenDevice, size.W, size.H), Base.W, Base.H);
        Obs.obs_sceneitem_set_bounds_type(item, stretch ? ObsConst.BoundsStretch : ObsConst.BoundsScaleInner);
    }

    static (int W, int H) PictureSize(IntPtr source) =>
        source == IntPtr.Zero ? (0, 0) : ((int)Obs.obs_source_get_width(source), (int)Obs.obs_source_get_height(source));

    /// <summary>
    /// A game's picture on the canvas: a full-screen one stretched in its screen's shape (<paramref name="screen"/>: as
    /// that screen shows it), a windowed one fitted with bars. The 9:16 band keeps its cover.
    /// </summary>
    void PlaceGamePicture(IntPtr item, bool fullscreen, (int W, int H) screen)
    {
        if (item == IntPtr.Zero || _gameBand != null)
            return;
        var (x, y, w, h) = fullscreen ? VideoMath.FitBox(Base.W, Base.H, screen.W, screen.H) : (0f, 0f, Base.W, Base.H);
        Obs.obs_sceneitem_set_bounds_type(item, fullscreen ? ObsConst.BoundsStretch : ObsConst.BoundsScaleInner);
        var bounds = new Vec2(w, h);
        var pos = new Vec2(x, y);
        Obs.obs_sceneitem_set_bounds(item, ref bounds);
        Obs.obs_sceneitem_set_pos(item, ref pos);
    }

    /// <summary>
    /// Once a second: a capture drawn larger than its picture (a smaller game or window) is scaled Bicubic, else with no
    /// filter (<see cref="VideoMath.ScaleFilter"/>). libobs is told only of a change; a capture with no picture keeps its own.
    /// </summary>
    void SmoothScaling(IntPtr item, IntPtr source, string name)
    {
        if (item == IntPtr.Zero || source == IntPtr.Zero)
            return;
        int w = (int)Obs.obs_source_get_width(source), h = (int)Obs.obs_source_get_height(source);
        if (w == 0)
            return;
        Obs.obs_sceneitem_get_bounds(item, out var bounds);
        int filter = VideoMath.ScaleFilter(w, h, bounds.X, bounds.Y, Obs.obs_sceneitem_get_bounds_type(item));
        if (filter == Obs.obs_sceneitem_get_scale_filter(item))
            return;
        Obs.obs_sceneitem_set_scale_filter(item, filter);
        ObsLog.Info($"scale: {name} {w}x{h} -> {bounds.X:F0}x{bounds.Y:F0} {filter switch { ObsConst.ScaleBicubic => "bicubic", ObsConst.ScaleArea => "area", _ => "off" }}");
    }

    /// <summary>Games and screen: the game capture's scene item, and how it is placed now (<see cref="PlaceGamePicture"/>).</summary>
    IntPtr _gameItem;
    (bool Fullscreen, string Monitor)? _gamePlace;

    /// <summary>The chosen app's window recorded now ("title:class:exe"), null in the other modes.</summary>
    public string? CapturedWindow => _mode == CaptureMode.Window ? _target : null;

    /// <summary>Whether a window string's app is among <paramref name="open"/> (<see cref="App.WindowTarget.OpenApps"/>).</summary>
    static Func<string, bool> Open(HashSet<string> open) => w => App.WindowTarget.ExeName(w) is { } exe && open.Contains(exe);

    /// <summary>
    /// Apps, once a second: the chosen app in front (<paramref name="frontExe"/>) is recorded, else the one recorded so far
    /// while it is open; the screen shows while none is open or its window gives no picture. A minimized window keeps its
    /// last picture: showing the desktop instead would record other windows.
    /// </summary>
    public void WatchWindow(App.FullscreenApp? front = null, string? frontExe = null)
    {
        if (_mode != CaptureMode.Window)
            return;
        if (!_attached)
            return; // nothing records: the window is not looked at (it gives no picture then), no hook tried
        var isOpen = Open(App.WindowTarget.OpenApps(_s.Capture.Apps)); // one look at the processes and windows a tick
        if (AppTargets.Pick(_s.Capture.Apps, frontExe, isOpen, _target) is { } next && next != _target)
        {
            _target = next;
            using (var d = new ObsData().Set("window", next))
                Obs.obs_source_update(_window, d.Handle);
            ObsLog.Info($"capture: now recording {App.WindowTarget.ExeName(next)}");
        }
        bool open = isOpen(_target);
        bool windowPicture = open && Obs.obs_source_get_width(_window) > 0;
        string? exe = App.WindowTarget.ExeName(_target);
        bool fullscreen = front != null && exe != null && front.Exe.Equals(exe, StringComparison.OrdinalIgnoreCase);
        // As in Screen mode, never a hook into a browser, a player or the shell (window capture shows them), nor into a
        // game that cannot be opened (the window capture records it). A sure game is hooked windowed too: its hook copies
        // at most twice the recording's rate, the window capture every screen refresh.
        var app = fullscreen ? front : ChosenApp(open, exe);
        var kind = app == null ? AppKind.NotGame : GameDetect.Kind(app.Exe, app.Path, app.Class);
        bool layer = app != null && AppTargets.HookWindow(kind, open, fullscreen, windowPicture) && Hookable(app);
        _hookedFront = layer && fullscreen ? app : null; // in a window its picture cannot be told from the whole screen's
        if (layer && _layerPlace != (fullscreen, app!.Monitor))
        {
            _layerPlace = (fullscreen, app.Monitor);
            PlaceGamePicture(_gameLayer, fullscreen, ScreenShape(app.Monitor));
        }
        UpdateGameLayer(layer ? _target : null, app?.Pid ?? 0, GameDetect.HookTries(kind),
            mayTry: exe != null && exe.Equals(frontExe, StringComparison.OrdinalIgnoreCase));
        PlaceWindow(gamePicture: AppTargets.HookGivesPicture(kind, fullscreen) && GameLayerShown);
        SmoothScaling(_gameLayer, _gameLayerSource, "Game layer");
        var windowSize = PictureSize(_window);
        FitLikeTheScreen(_windowItem, windowSize, ref _windowSeen, fillsScreen: () => windowSize == Displays.Current(_screenDevice));
        SmoothScaling(_windowItem, _window, "Window");
        FitLikeTheScreen(_screenLayer, PictureSize(Obs.obs_sceneitem_get_source(_screenLayer)), ref _screenSeen);
        SmoothScaling(_screenLayer, Obs.obs_sceneitem_get_source(_screenLayer), "Screen");
        bool hasPicture = windowPicture || (open && GameLayerShown);
        if (_presence.Update(hasPicture))
        {
            Obs.obs_sceneitem_set_visible(_screenLayer, _presence.ShowScreen);
            ObsLog.Info(_presence.ShowScreen ? "capture: the chosen window gives no picture, recording the screen" : "capture: the chosen window is back");
        }
        CaptureNotice = _presence.Notice(open); // each tick: the app can close, or open, while the screen shows
    }

    /// <summary>One app: how the game layer is placed now (<see cref="PlaceGamePicture"/>), set again only when it changes.</summary>
    (bool Fullscreen, string Monitor)? _layerPlace;

    /// <summary>One app: the chosen app's process, program file and screen (the captured one), looked up once while it stays open.</summary>
    (string? Exe, uint Pid, string? Path, string Monitor) _chosen;

    /// <summary>
    /// One app: the chosen app when it is open and not in front full screen, with its process and program file (to tell
    /// a sure game, <see cref="GameDetect"/>); null when it is closed or known by its name as no game.
    /// </summary>
    App.FullscreenApp? ChosenApp(bool open, string? exe)
    {
        if (!open || exe == null || GameDetect.Kind(exe, null) is AppKind.NotGame or AppKind.Overlay)
        {
            _chosen = default;
            return null;
        }
        if (_chosen.Pid == 0 || !exe.Equals(_chosen.Exe, StringComparison.OrdinalIgnoreCase))
        {
            uint pid = App.ProcessList.IdOf(exe);
            _chosen = (exe, pid, pid != 0 ? App.ForegroundApp.ImagePath((int)pid) : null, _screenDevice ?? App.Displays.For(null)?.Device ?? "");
        }
        return _chosen.Pid == 0 ? null : new App.FullscreenApp(_target, _chosen.Pid, exe, _chosen.Monitor, _chosen.Path);
    }

    /// <summary>What the outputs are asked to do (the scene follows the asks, not libobs's state, which lags a start and a stop).</summary>
    bool _bufferWanted, _recordWanted, _attached;

    /// <summary>
    /// The scene is on the canvas (<see cref="SceneRules.Attached"/>): only while something records. Off it, libobs lets
    /// every capture go (the screen's copy, the window's, the game's hook) and draws nothing of it.
    /// </summary>
    public bool PictureAttached => _attached;

    /// <summary>When the scene last went on or off the canvas (<see cref="Environment.TickCount64"/>).</summary>
    long _attachedTick;

    /// <summary>The scene has been on the canvas long enough for a black check's look to count (<see cref="SceneRules.LookCounts"/>).</summary>
    public bool PictureSettled => SceneRules.LookCounts(_attached, TimeSpan.FromMilliseconds(Environment.TickCount64 - _attachedTick));

    /// <summary>
    /// Puts the scene on the canvas or takes it off, as the outputs' asks say: attached before an output starts or
    /// resumes, with a pre-roll so its first picture is no black frame; let go after they stop.
    /// </summary>
    void UpdateAttached()
    {
        bool attach = SceneRules.Attached(_bufferWanted, _recordWanted);
        if (attach == _attached || _scene == IntPtr.Zero)
            return;
        _attached = attach;
        _attachedTick = Environment.TickCount64;
        Obs.obs_set_output_source(ChannelVideo, attach ? Obs.obs_scene_get_source(_scene) : IntPtr.Zero);
        if (attach)
            PreRoll();
        else if (_gameLayerSource != IntPtr.Zero)
            HoldGameLayer(false); // held showing it would keep its game hooked
        ObsLog.Info(attach ? "capture: recording again" : "capture: nothing records: the captures are let go");
    }

    /// <summary>
    /// Up to 300 ms for a screen or window capture the scene shows to give its first picture again (DXGI and Windows
    /// Graphics Capture start on their next frame): its size, then <see cref="SceneRules.PreRollFrames"/> frames drawn (the
    /// size comes first: drawn in that frame, the canvas is black). None shown, nothing to wait for. A game's hook comes
    /// later, as at any start.
    /// </summary>
    void PreRoll()
    {
        IntPtr[] shown = [.. _monitorSources.Append(_window).Where(s => s != IntPtr.Zero && Obs.obs_source_showing(s))];
        uint? sized = null; // libobs's frame count when a capture had its size
        for (long until = Environment.TickCount64 + 300; shown.Length > 0 && Environment.TickCount64 < until; Thread.Sleep(10))
        {
            sized ??= shown.Any(s => Obs.obs_source_get_width(s) > 0) ? Obs.obs_get_total_frames() : null;
            if (sized is { } at && Obs.obs_get_total_frames() - at >= SceneRules.PreRollFrames)
                return;
        }
    }

    /// <summary>Starts or stops the replay buffer(s). Returns whether the buffer is active afterwards.</summary>
    public bool SetBufferActive(bool on)
    {
        lock (_outputsGate)
            return SetBufferActiveLocked(on);
    }

    bool SetBufferActiveLocked(bool on)
    {
        if (!on)
            BufferError = null; // off, paused or waiting for a game (also after a failed start): not an error any more
        _bufferWanted = on;
        if (on == BufferActive)
        {
            UpdateAttached(); // a replay libobs stopped by itself lets the scene go too
            return on;
        }
        if (!on)
        {
            using var stopping = ObsLog.Step("replay: stopping");
            Obs.obs_output_stop(_replay);
            if (_quick != IntPtr.Zero)
                Obs.obs_output_stop(_quick);
            _camera?.SetBufferActive(false);
            _camera?.SetActive(Recording); // the buffer is still stopping: BufferActive may say true a moment longer
            UpdateAttached();
            return false;
        }

        UpdateAttached(); // before the start: its first picture is no black frame
        using var starting = ObsLog.Step("replay: starting");
        if (FailsForTest() || !Obs.obs_output_start(_replay))
        {
            BufferError = FailsForTest() ? "Simulated encoder failure (self-test)"
                : Obs.Utf8(Obs.obs_output_get_last_error(_replay)) ?? "The replay buffer could not start";
            ObsLog.Error($"replay start failed: {BufferError}");
            _bufferWanted = false;
            UpdateAttached();
            return false;
        }
        if (_quick != IntPtr.Zero && !Obs.obs_output_start(_quick))
            ObsLog.Warn("quick buffer could not start");
        _camera?.SetBufferActive(true);
        _camera?.SetActive(true);
        CpuPriority.RaiseVideoThreadsSoon();
        BufferError = null;
        _bufferStartedMs = Environment.TickCount64;
        _ringBytesAtStart = RingBytes();
        return true;
    }

    /// <summary>Requests a save. False when inactive, too early, or a save is already running.</summary>
    public bool SaveReplay(bool quick) => RequestSave(quick) == SaveWatch.Request.Started;

    /// <summary>What a buffer holds now, about (its bitrate times the seconds filled): how long writing it may take.</summary>
    public long BufferBytes => Plan == null || !BufferActive ? 0
        : (long)EncoderPresets.EstimateBufferMb(Plan.MaxBitrateKbps,
            (int)Math.Min(_s.Replay.Seconds, Since(_bufferStartedMs).TotalSeconds)) * 1024 * 1024;

    /// <summary>The obs-ffmpeg-mux processes Kairos runs now (a recording's).</summary>
    static HashSet<uint> Muxers()
    {
        uint self = (uint)Environment.ProcessId;
        var found = new HashSet<uint>();
        App.ProcessList.Any((pid, parent, name) =>
        {
            if (parent == self && name.Equals("obs-ffmpeg-mux", StringComparison.OrdinalIgnoreCase))
                found.Add(pid);
            return false;
        });
        return found;
    }

    /// <summary>
    /// A clip in RAM is written by libobs's own obs-ffmpeg-mux process, started a moment after the save: it runs below
    /// normal, as the disk's save does (it copies encoded data: nothing in the clip changes). Looked for 3 s at most.
    /// </summary>
    static void MuxerBelowNormal(HashSet<uint> before) => _ = Task.Run(async () =>
    {
        for (int i = 0; i < 30; i++)
        {
            await Task.Delay(100);
            var fresh = Muxers();
            fresh.ExceptWith(before);
            foreach (uint pid in fresh)
            {
                try
                {
                    using var muxer = System.Diagnostics.Process.GetProcessById((int)pid);
                    muxer.PriorityClass = System.Diagnostics.ProcessPriorityClass.BelowNormal;
                }
                catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // done already
                }
            }
            if (fresh.Count > 0)
            {
                ObsLog.Info("save: its muxer runs below normal");
                return;
            }
        }
    });

    /// <summary>
    /// The disk ring's bytes written since it was made (0 in RAM), and their count when the buffer last started: the ring
    /// outlives a stop and start, so only the difference is the buffer's own rate.
    /// </summary>
    long RingBytes() => ReplayOnDisk ? DiskReplayOutput.BytesWritten("Kairos replay") : 0;
    long _ringBytesAtStart;

    /// <summary>About how big the clip a save writes now is (<see cref="SaveWatch.ClipBytes"/>).</summary>
    /// <param name="seconds">A save of another length (on the disk only its last seconds are written); 0: the replay's own.</param>
    long ClipBytes(bool quick, int seconds = 0)
    {
        double age = Since(_bufferStartedMs).TotalSeconds;
        return SaveWatch.ClipBytes(RingBytes() - _ringBytesAtStart, age,
            Math.Min(quick ? _s.Replay.QuickSeconds : seconds > 0 && ReplayOnDisk ? seconds : _s.Replay.Seconds, age), Plan?.MaxBitrateKbps ?? 0);
    }

    /// <summary>
    /// Requests a save and says what happened: started, off, just starting, no room for it, or one is already being written. On the
    /// disk the clip is written straight to <paramref name="target"/> (its app's folder and name) when given.
    /// </summary>
    /// <param name="seconds">A save of another length: on the disk only its last seconds are written (in RAM the whole
    /// replay comes, cut afterwards); no camera file, like the quick clip. 0: the replay's own length.</param>
    public SaveWatch.Request RequestSave(bool quick, string? target = null, int seconds = 0)
    {
        IntPtr output = quick ? _quick : _replay;
        if (output == IntPtr.Zero || !Obs.obs_output_active(output))
            return SaveWatch.Request.Off;
        // In RAM the replay shares the paused recording's encoders: libobs would refuse the save without a word, and every
        // press after it would be "busy" until the wait ran out.
        if (!ReplayOnDisk && RecordingPaused)
            return SaveWatch.Request.Paused;
        if (Since(_bufferStartedMs) < MinBufferBeforeSave)
            return SaveWatch.Request.Starting;
        // The engine's own wait (SaveWatch): a press past it on the disk was refused by the writer, and its failure took
        // the clip still being written for this one (an update then went over it).
        if (_saving && Since(_saveRequestedMs) < SaveWatch.Limit(ReplayOnDisk, BufferBytes))
            return SaveWatch.Request.Busy;
        long clip = ClipBytes(quick, seconds), free = SaveWatch.FreeBytes(target ?? ClipsFolder);
        if (!SaveWatch.Fits(free, clip))
        {
            ObsLog.Warn($"save refused: the clip (about {clip >> 20} MB) does not fit in the {free >> 20} MB left on its disk");
            return SaveWatch.Request.NoRoom;
        }

        _saving = true;
        Interlocked.Increment(ref _saveNumber);
        _saveRequestedMs = Environment.TickCount64;
        if (_folderUntold)
            TellFolder();
        if (target != null)
            DiskReplayOutput.PlaceNext(output, target, seconds);
        var muxers = ReplayOnDisk ? null : Muxers();
        bool ok = CallSave(output);
        if (ok && muxers != null)
            MuxerBelowNormal(muxers);
        if (!ok)
            _saving = false;
        // The camera's own clip, the same moment; not while its last is still written (that save would be refused, and its
        // number would go onto the next camera clip: in RAM a refusal says nothing)
        else if (!quick && seconds == 0 && CameraFree(_cameraSaves, Since(_cameraAskedMs), SaveWatch.Limit(ReplayOnDisk, BufferBytes))
                 && _camera?.Save() == true)
        {
            _cameraSaves.Enqueue(SaveNumber);
            _cameraAskedMs = Environment.TickCount64;
        }
        return ok ? SaveWatch.Request.Started : SaveWatch.Request.Off;
    }

    /// <summary>
    /// "Start fresh after each save" (live: no rebuild): once a clip is written its buffers start empty again, so the next
    /// clip never repeats it; the camera's own buffer once its own clip is written.
    /// </summary>
    public bool FreshAfterSave { get; set; }

    /// <summary>The outputs are started, stopped and let go one at a time: the UI thread, and a fresh start off it.</summary>
    readonly object _outputsGate = new();

    /// <summary>The replay and the quick buffer start empty again, together, off libobs's thread (a stop waits on it).</summary>
    void StartFresh()
    {
        lock (_outputsGate)
        {
            IntPtr[] running = [.. new[] { _replay, _quick }.Where(o => o != IntPtr.Zero && Obs.obs_output_active(o))];
            if (running.Length == 0)
                return;
            Restart(running, "replay");
            _bufferStartedMs = Environment.TickCount64;
            _ringBytesAtStart = RingBytes();
            ObsLog.Info("replay: started fresh after the save");
        }
    }

    /// <summary>Self-tests only: encoders made to fail as the buffer starts ("id", or "id:bframes": only with B-frames).</summary>
    internal static IReadOnlySet<string> FailingEncoders { get; set; } = new HashSet<string>();

    bool FailsForTest() => FailingEncoders.Count > 0 && Choice is { } c
        && (FailingEncoders.Contains(c.Id) || (!c.NoBFrames && Plan?.BFrames > 0 && FailingEncoders.Contains(c.Id + ":bframes")));

    /// <summary>Replay buffers emptied together: all stopped at once (what they held is dropped), then each started again.</summary>
    internal static void Restart(IntPtr[] outputs, string what)
    {
        foreach (IntPtr output in outputs)
            Obs.obs_output_force_stop(output);
        foreach (IntPtr output in outputs)
        {
            WaitInactive(output, 1000);
            if (!Obs.obs_output_start(output))
                ObsLog.Warn($"{what} could not start again: {Obs.Utf8(Obs.obs_output_get_last_error(output))}");
        }
        CpuPriority.RaiseVideoThreadsSoon();
    }

    /// <summary>Waits up to <paramref name="ms"/> for a stopping output to finish.</summary>
    static void WaitInactive(IntPtr output, int ms)
    {
        for (int waited = 0; waited < ms && Obs.obs_output_active(output); waited += 25)
            Thread.Sleep(25);
    }

    void OnSaved(IntPtr output, bool quick)
    {
        string? path = LastReplayPath(output);
        Interlocked.Exchange(ref _savedNumber, SaveNumber); // before a next save can start
        _saving = false;
        if (path != null)
            ReplaySaved?.Invoke(path, quick, TrackNames);
        if (FreshAfterSave)
            Task.Run(StartFresh);
    }

    /// <summary>
    /// Starts a recording into <paramref name="target"/> (Kairos names it like a clip, in the app's folder), or stops the
    /// one running. Returns whether recording is active afterwards.
    /// </summary>
    public bool ToggleRecording(string? target = null)
    {
        lock (_outputsGate)
            return ToggleRecordingLocked(target);
    }

    long _recordStartedTicks, _stopAskedTicks; // UTC ticks, 0 = none; read by the tick without the gate

    /// <summary>When the running recording started.</summary>
    public DateTime? RecordStartedUtc => Volatile.Read(ref _recordStartedTicks) is > 0 and var t ? new DateTime(t, DateTimeKind.Utc) : null;

    /// <summary>When the running recording was asked to stop (null until then, and once its file closed).</summary>
    public DateTime? StopAskedUtc => Volatile.Read(ref _stopAskedTicks) is > 0 and var t ? new DateTime(t, DateTimeKind.Utc) : null;

    /// <summary>A stop whose file will not close (the encoder far behind): ends the output now instead of waiting for it. Called from the 5 s tray tick, so it comes 10-15 s after the stop.</summary>
    public void ForceStopRecording()
    {
        lock (_outputsGate)
        {
            if (!Recording)
                return;
            Volatile.Write(ref _stopAskedTicks, 0);
            ObsLog.Info("recording: the file did not close in 10 s: forced");
            Obs.obs_output_force_stop(_record);
        }
    }

    bool ToggleRecordingLocked(string? target)
    {
        if (Recording)
        {
            if (RecordingStop.IsStopping(StopAskedUtc))
            {
                ObsLog.Info("recording: still stopping: press ignored");
                return false;
            }
            _recordClock.Pause(DateTime.UtcNow); // its length is what was recorded, not the time the file takes to close
            Volatile.Write(ref _stopAskedTicks, DateTime.UtcNow.Ticks);
            using (ObsLog.Step("recording: stopping"))
                Obs.obs_output_stop(_record);
            _camera?.StopRecord();
            _camera?.SetActive(BufferActive);
            _recordWanted = false;
            UpdateAttached();
            return false;
        }

        ReleaseRecordOutput();
        _recordPath = target ?? Path.Combine(ClipsFolder, "Recordings", $"Recording {DateTime.Now:yyyy-MM-dd HH-mm-ss}.mp4");
        Directory.CreateDirectory(Path.GetDirectoryName(_recordPath)!);
        using (var d = new ObsData().Set("path", _recordPath).Set("muxer_settings", MuxerSettings))
            _record = Obs.obs_output_create("ffmpeg_muxer", "Kairos record", d.Handle, IntPtr.Zero);
        AttachEncoders(_record);
        string path = _recordPath;
        var names = TrackNames; // as this recording was made, whatever pipeline exists when it stops
        _onRecordStopped = (_, _) =>
        {
            Volatile.Write(ref _stopAskedTicks, 0);
            RecordingStopped?.Invoke(path, _recordClock.Seconds(DateTime.UtcNow), names);
        };
        Obs.signal_handler_connect(Obs.obs_output_get_signal_handler(_record), "stop", _onRecordStopped, IntPtr.Zero);

        _recordWanted = true;
        UpdateAttached(); // before the start: its first picture is no black frame
        bool started;
        using (ObsLog.Step("recording: starting"))
            started = Obs.obs_output_start(_record);
        if (started)
        {
            RecordError = null;
            Volatile.Write(ref _stopAskedTicks, 0);
            Volatile.Write(ref _recordStartedTicks, DateTime.UtcNow.Ticks);
            _recordClock.Start(DateTime.UtcNow);
            // The camera's recording only beside a main one that started.
            _camera?.SetActive(true);
            _camera?.StartRecord(path, _audioEncoders[0]);
            CpuPriority.RaiseVideoThreadsSoon();
            return true;
        }
        // For the log only: the user is shown a hint in their language (EngineApp.RecordFailedToast).
        RecordError = Obs.Utf8(Obs.obs_output_get_last_error(_record)) ?? "Recording could not start";
        ObsLog.Error($"record start failed: {RecordError}");
        _recordWanted = false;
        UpdateAttached();
        return false;
    }

    /// <summary>
    /// Pauses or resumes the full recording; the file stays one continuous video. The pause sits on the encoders, which
    /// the replay buffer shares, so the buffer takes nothing in while the recording is paused either.
    /// </summary>
    public bool TogglePauseRecording()
    {
        if (!Recording)
            return false;
        bool pause = !Obs.obs_output_paused(_record);
        if (!Obs.obs_output_pause(_record, pause))
        {
            ObsLog.Warn($"record {(pause ? "pause" : "resume")} refused");
            return false;
        }
        if (pause)
            _recordClock.Pause(DateTime.UtcNow);
        else
            _recordClock.Resume(DateTime.UtcNow);
        return true;
    }

    /// <summary>Mutes system/app/game audio capture, so Kairos's own save sound is not recorded into the next clips.</summary>
    public void SetSystemMuted(bool muted)
    {
        _kairosMuted = muted;
        foreach (IntPtr source in _systemSources)
            Obs.obs_source_set_muted(source, muted);
        // The default device in a failing row's place hears the sound too (review 2026-11-14: it went into the next clip).
        if (_rowFallback != IntPtr.Zero)
            Obs.obs_source_set_muted(_rowFallback, muted);
    }

    /// <summary>
    /// Each source's loudest peak (dBFS) since the previous call, for the Audio page's meters: "system" and "mic" in the
    /// together layout, each row's id with separate sources. Both measure only while someone reads: the meters start on
    /// the first read and stop when nobody has read for a while (<see cref="ReleaseIdleMeters"/>).
    /// </summary>
    public IReadOnlyList<(string Id, double Db)> TakeLevels()
    {
        _levelsReadUtc = DateTime.UtcNow;
        if (_s.Audio.Layout != AudioLayout.Separate)
        {
            if (_meters.Count == 0)
                StartTogetherMeters();
            return [("system", _systemLevel.Take()), ("mic", _micLevel.Take())];
        }
        if (_rowLevels.Count == 0)
            StartRowMeters();
        return _rowLevels.Select(r => (r.Key, r.Value.Take())).ToList();
    }

    /// <summary>All PC sound together: the system sound's sources on its meter, the microphone on its own.</summary>
    void StartTogetherMeters()
    {
        foreach (IntPtr source in _systemSources)
            AttachMeter(source, _systemLevel);
        if (_micSource != IntPtr.Zero)
            AttachMeter(_cleanMic != IntPtr.Zero ? _cleanMic : _micSource, _micLevel); // the recorded mic, after its noise filter and at its volume
    }

    /// <summary>Separate sources: each row's meter, while the Audio page reads them (none otherwise).</summary>
    readonly Dictionary<string, LevelMeter> _rowLevels = [];
    readonly Dictionary<IntPtr, (IntPtr Meter, ObsVolmeterCallback Callback)> _sourceMeters = [];
    DateTime _levelsReadUtc;

    /// <summary>The libobs meters running now (the self-test checks none runs before the first read).</summary>
    internal int MetersRunning => _meters.Count + _sourceMeters.Count;

    void StartRowMeters()
    {
        foreach (var row in _s.Audio.Sources)
            _rowLevels[row.Id] = new LevelMeter();
        foreach (var row in _s.Audio.Sources)
            foreach (IntPtr source in SourcesOf(row.Id))
                MeterSource(source, row.Id);
        if (_rowFallback != IntPtr.Zero && _fallbackPlan.Covered.Count > 0)
            MeterSource(_rowFallback, _fallbackPlan.Covered[0]); // started before the Audio page opened: KeepRowFallback meters it only on a change
    }

    void MeterSource(IntPtr source, string rowId)
    {
        if (_rowLevels.TryGetValue(rowId, out var level) && !_sourceMeters.ContainsKey(source) && NewMeter(source, level) is { } meter)
            _sourceMeters[source] = meter;
    }

    void UnmeterSource(IntPtr source)
    {
        if (_sourceMeters.Remove(source, out var meter))
            FreeMeter(meter);
    }

    /// <summary>The engine's 5-second tick: the sources stop measuring once the Audio page stopped reading.</summary>
    public void ReleaseIdleMeters()
    {
        if (_rowLevels.Count == 0 && _meters.Count == 0 || DateTime.UtcNow - _levelsReadUtc < TimeSpan.FromSeconds(5))
            return;
        foreach (IntPtr source in _sourceMeters.Keys.ToList())
            UnmeterSource(source);
        _rowLevels.Clear();
        _meters.ForEach(FreeMeter);
        _meters.Clear();
        ObsLog.Info("audio: meters off");
    }

    public EngineStatus GetStatus()
    {
        IntPtr video = Obs.obs_get_video();
        int target = _s.Replay.Seconds;
        int filled = BufferActive ? (int)Math.Min(target, Since(_bufferStartedMs).TotalSeconds) : 0;
        return new EngineStatus(
            BufferActive, Recording, Obs.obs_get_active_fps(), Obs.obs_get_lagged_frames(),
            video == IntPtr.Zero ? 0 : Obs.video_output_get_skipped_frames(video),
            video == IntPtr.Zero ? 0 : Obs.video_output_get_total_frames(video),
            filled, target, Choice?.Id ?? "", Output.W, Output.H, Environment.WorkingSet / (1024 * 1024),
            Plan == null ? 0 : Math.Min(EncoderPresets.EstimateBufferMb(Plan.MaxBitrateKbps, target),
                BufferBudget.CapMb(EncoderPresets.EstimateBufferMb(Plan.MaxBitrateKbps, target), BufferBudget.PhysicalMemoryBytes)),
            ClipsFolder, FolderFellBack, LastError,
            RecordingPaused,
            Recording ? _recordClock.Seconds(DateTime.UtcNow) : 0,
            Recording ? (long)Obs.obs_output_get_total_bytes(_record) : 0,
            CaptureNotice,
            QuietRows,
            Choice != null && Choice.Codec != _video.Codec && !Hdr && _encoders?.Excluded.Count > 0 ? EncoderCatalog.CodecName(_video.Codec) : null,
            // Only while the system sound is a playback device's capture: an app's own sound (or every app's but Kairos's) opens no device.
            _desktop != IntPtr.Zero && !_desktopWithoutKairos ? ObsLog.AudioDevices.SystemDevice : null,
            Auto,
            CameraOn: CameraOn && CameraHasPicture,
            DiskFellBack: DiskFellBack,
            RenderedFrames: Obs.obs_get_total_frames(),
            AudioRowsHeardOn: _heardOn,
            FailedAudioRows: FailedRows,
            FolderBlocked: FolderBlocked,
            FolderUnusable: FolderUnusable,
            CameraBusy: _camera?.NoPicture(DateTime.UtcNow) == true,
            SpatialSound: _spatial && _oneAppsSound,
            OtherApps: _otherApps,
            EncoderGpu: Gpus.EncoderCard(Choice?.Vendor, ObsHost.AdapterName),
            // Not over the error of a pipeline that could not start (the CPU failed too): that error is the news. A recording that
            // failed for a file reason while the replay or a recording runs on the CPU leaves the card's note.
            CardFailed: (LastError == null || BufferActive || Recording) && EncoderCatalog.CardFailed(Choice, _encoders?.Excluded, LagRelief.OnCpu(Relief)),
            NoHdr: _hdrRefused);
    }

    /// <summary>libobs's frame counters now (what the lag guard and Automatic watch).</summary>
    public FrameCount FrameCounts()
    {
        IntPtr video = Obs.obs_get_video();
        return video == IntPtr.Zero ? default
            : new FrameCount(Obs.obs_get_lagged_frames(), Obs.obs_get_total_frames(), Obs.video_output_get_skipped_frames(video),
                Obs.video_output_get_total_frames(video));
    }

    void ReleaseRecordOutput() => ReleaseRecord(ref _record, _onRecordStopped);

    /// <summary>Callbacks of outputs that never stopped: libobs may still call them.</summary>
    static readonly List<ObsSignalCallback> KeptStopped = [];

    /// <summary>Stops a recording output (waiting up to 5 s for its file to close) and lets it go.</summary>
    internal static void ReleaseRecord(ref IntPtr output, ObsSignalCallback? stopped)
    {
        if (output == IntPtr.Zero)
            return;
        using var step = ObsLog.Step("recording: stopping and letting its output go");
        if (Obs.obs_output_active(output))
        {
            Obs.obs_output_stop(output);
            WaitInactive(output, 5000);
            if (Obs.obs_output_active(output) && GraphicsDevice.Lost())
            {
                // Never finishing (no packet comes on a lost device): obs_output_release would wait for it with no limit, on
                // the window thread. Left as it is, its callback with it: Kairos starts again. On a working device a slow stop
                // (a recording behind real time) is waited for: its file closes.
                ObsLog.Warn("recording: its output did not stop: left as it is");
                if (stopped != null)
                    KeptStopped.Add(stopped);
                output = IntPtr.Zero;
                return;
            }
        }
        if (stopped != null)
            Obs.signal_handler_disconnect(Obs.obs_output_get_signal_handler(output), "stop", stopped, IntPtr.Zero);
        Obs.obs_output_release(output);
        output = IntPtr.Zero;
    }

    internal static void ReleaseReplay(ref IntPtr output, ObsSignalCallback? callback)
    {
        if (output == IntPtr.Zero)
            return;
        using var step = ObsLog.Step("replay: stopping and letting an output go");
        if (Obs.obs_output_active(output))
            Obs.obs_output_force_stop(output);
        if (callback != null)
            Obs.signal_handler_disconnect(Obs.obs_output_get_signal_handler(output), "saved", callback, IntPtr.Zero);
        Obs.obs_output_release(output);
        output = IntPtr.Zero;
    }

    public void Teardown()
    {
        lock (_outputsGate)
            TeardownLocked();
        _gameProcess?.Dispose();
        _gameProcess = null;
    }

    void TeardownLocked()
    {
        using var step = ObsLog.Step("rebuild: taking the pipeline down");
        if (_onUnhooked != null)
        {
            // Returns once a signal under way has ended: none comes after the sources go.
            Obs.signal_handler_disconnect(Obs.obs_source_get_signal_handler(_hookSource), "unhooked", _onUnhooked, IntPtr.Zero);
            _onUnhooked = null;
        }
        lock (_underGate)
            _screenLayer = IntPtr.Zero;
        if (_gameLayerSource != IntPtr.Zero)
            HoldGameLayer(false);
        ReleaseRecordOutput();
        _camera?.Dispose(); // its outputs use the main sound encoder: they go first
        _camera = null;
        lock (_cardGate)
        {
            _card?.Dispose();
            _card = null;
        }
        ReleaseReplay(ref _quick, _onQuickSaved);
        ReleaseReplay(ref _replay, _onReplaySaved);
        if (_onDiskFailed != null)
            DiskReplayOutput.Failed -= _onDiskFailed;

        using (ObsLog.Step("rebuild: letting the encoders go"))
        {
            if (_videoEncoder != IntPtr.Zero)
                Obs.obs_encoder_release(_videoEncoder);
            _videoEncoder = IntPtr.Zero;
            foreach (IntPtr enc in _audioEncoders)
                Obs.obs_encoder_release(enc);
            _audioEncoders.Clear();
        }

        if (_micSource != IntPtr.Zero && _micTap != null)
            Obs.obs_source_remove_audio_capture_callback(_micSource, _micTap, IntPtr.Zero);
        _micSource = IntPtr.Zero;
        Volatile.Write(ref _micOffsetNs, 0L);
        _micProbe = null;
        _micVerdict = MicChannels.Verdict.Undecided;
        _monoForced = false;
        _voice?.SetMicConnected(false);

        foreach (var meter in _meters)
            FreeMeter(meter);
        _meters.Clear();

        using (ObsLog.Step("rebuild: letting the sources go"))
            for (uint channel = ChannelVideo; channel < 64; channel++)
                Obs.obs_set_output_source(channel, IntPtr.Zero);
        _systemSources.Clear();
        _desktop = IntPtr.Zero;
        _desktopWithoutKairos = _oneAppsSound = false;
        _gameSound = _gameFallback = _rowFallback = _calls = IntPtr.Zero;
        _gameSoundFor = _gameSoundRoot = 0;
        _gameSoundFollowed = default;
        _fallbackPlan = FallbackPlan.None;
        _offDefault = _spatialLook = null;
        (_callsLook, _callsId, _defaultNow) = (null, null, null);
        _cleanMic = IntPtr.Zero;
        foreach (IntPtr source in _sourceMeters.Keys.ToList())
            UnmeterSource(source);
        _rowLevels.Clear();
        _rowSources.Clear();
        _rowPids.Clear();
        _otherSources.Clear();
        _channels.Clear();
        foreach (IntPtr source in _sources)
        {
            Obs.obs_source_remove(source);
            Obs.obs_source_release(source);
        }
        _sources.Clear();
        _monitorSources.Clear(); // released with the rest: a late UseWgcForScreen or ApplyCursor touches none
        if (_scene != IntPtr.Zero)
        {
            // libobs 32 registers scenes on the main canvas; only obs_source_remove takes it off the canvas.
            // Without this every rebuild leaked the old scene and its capture source.
            Obs.obs_source_remove(Obs.obs_scene_get_source(_scene));
            Obs.obs_scene_release(_scene);
        }
        _scene = IntPtr.Zero;
        _attached = false;
        _saving = false;
        ObsHost.DrainDestroyQueue();
    }

    public void Dispose() => Teardown();

    /// <summary>Game sound only: the game's own sound (<see cref="KeepGameSound"/>), and the process it is the tree of.</summary>
    IntPtr _gameSound;
    uint _gameSoundFor, _gameSoundRoot, _gameOwnRoot;
    /// <summary>
    /// The game last in front while it runs, and whether it was taken in a window (<see cref="GameSound.Follow"/>): heard
    /// even when its picture cannot be hooked.
    /// </summary>
    (uint Pid, bool Windowed) _gameSoundFollowed;
    long _followedLookAt;
    Task<(uint Own, uint Root)>? _launcherLook;
    long _launcherLookAt;

    /// <summary>
    /// Game sound only, once a second: the game's sound from its whole process tree (<see cref="AudioPartition.GameRoot"/>,
    /// looked up once a game): the hooked game's, else the game in front's (<see cref="GameSound"/>); nothing while there
    /// is neither. Asked every second: a capture that failed is tried again.
    /// </summary>
    void KeepGameSound()
    {
        if (_gameSound == IntPtr.Zero)
            return;
        uint game = GameSound.Pid(GameTargetNow.Length > 0 && _gameProcess is { } p ? (uint)p.Id : 0, _gameSoundFollowed.Pid);
        if (game != _gameSoundFor)
        {
            _gameSoundFor = game;
            var processes = game == 0 ? [] : App.ProcessList.All();
            _gameSoundRoot = _gameOwnRoot = game == 0 ? 0 : AudioPartition.GameRoot(processes, game, App.ProcessList.StartedAt, pid => App.ForegroundApp.ImagePath((int)pid));
            if (_gameSoundRoot != game && processes.FirstOrDefault(q => q.Pid == _gameSoundRoot).Name is { } top)
                ObsLog.Info($"audio: game sound from its process tree under {top}");
            _launcherLookAt = 0;
        }
        // Its launcher's own sound with it (AudioPartition.WithLauncher), looked at off this thread every 10 s: a voice
        // chat joined later starts playing then.
        if (_launcherLook is { IsCompleted: true } look)
        {
            _launcherLook = null;
            if (look.IsCompletedSuccessfully && look.Result.Own == _gameOwnRoot && look.Result.Root != _gameSoundRoot)
            {
                _gameSoundRoot = look.Result.Root;
                if (_gameSoundRoot != _gameOwnRoot)
                    ObsLog.Info($"audio: game sound with its launcher {App.ProcessList.NameOf(_gameSoundRoot)} (it plays sound itself)");
            }
        }
        else if (_launcherLook == null && _gameOwnRoot != 0 && Environment.TickCount64 >= _launcherLookAt)
        {
            _launcherLookAt = Environment.TickCount64 + 10_000;
            uint own = _gameOwnRoot;
            _launcherLook = Task.Run(() => (own, AudioPartition.WithLauncher(App.ProcessList.All(), own, CoreAudio.ProcessesWithSound(),
                App.ProcessList.SelfName, App.ProcessList.StartedAt)));
        }
        Retarget(_gameSound, _gameSoundRoot);
        // Its sound cannot be captured: all the PC's sound meanwhile, silently, while the game's is tried again.
        bool failing = ProcessAudioSource.Failing(_gameSound);
        if (failing && _gameFallback == IntPtr.Zero)
        {
            _gameFallback = DeviceSource("wasapi_output_capture", "", "All PC sound");
            AddSystemSound(_gameFallback);
            Obs.obs_set_output_source(ChannelExtraSound, _gameFallback);
            ObsLog.Info("audio: the game's sound cannot be captured: all the PC's sound meanwhile");
        }
        else if (!failing && _gameFallback != IntPtr.Zero)
        {
            DropSource(_gameFallback, ChannelExtraSound);
            _gameFallback = IntPtr.Zero;
            ObsLog.Info("audio: the game's own sound again");
        }
    }

    /// <summary>All the PC's sound while the game's cannot be captured (<see cref="KeepGameSound"/>).</summary>
    IntPtr _gameFallback;

    /// <summary>
    /// Separate sources: all the PC's sound (the default device's) while app rows' own sound cannot be captured
    /// (<see cref="FailedRows"/>): in their tracks, and in the mix in place of the app rows it holds (none twice), by
    /// <see cref="RowFallback"/>'s rules (never while a row is muted: it would be recorded). Their own captures are tried
    /// again meanwhile; once they all run, each row is its own again.
    /// </summary>
    IntPtr _rowFallback;
    /// <summary>Kairos's save or screenshot sound is playing (<see cref="SetSystemMuted"/>).</summary>
    bool _kairosMuted;
    FallbackPlan _fallbackPlan = FallbackPlan.None;
    /// <summary>The rows whose app plays on another device than the default one (the watcher's look, every 2 s).</summary>
    IReadOnlySet<string> _rowsOffDefault = new HashSet<string>();

    /// <summary>A row's libobs mixers now: a row whose sound is in <see cref="_rowFallback"/> leaves the mix while that runs.</summary>
    uint MixersOf(AudioSource row) =>
        _plan.MixersFor(row.Id) & (_rowFallback != IntPtr.Zero && _fallbackPlan.LeaveMix.Contains(row.Id) ? ~1u : ~0u);

    /// <summary>Separate sources, every 2 s and when a row is muted or turned: <see cref="_rowFallback"/> comes and goes with the failing rows.</summary>
    /// <param name="relevel">A row's volume may have changed: the stand-in's follows.</param>
    void KeepRowFallback(bool relevel = false)
    {
        var failing = FailedRows;
        var plan = RowFallback.Plan([.. _s.Audio.Sources.Where(r => !r.Kind.IsDevice())
            .Select(r => new FallbackRow(r.Id, failing.Contains(r.Id), _live.For(r.Id).Muted, _rowsOffDefault.Contains(r.Id)))]);
        bool same = plan.Same(_fallbackPlan);
        if (same && !(relevel && _rowFallback != IntPtr.Zero))
            return;
        if (!same)
        {
            _fallbackPlan = plan;
            if (_rowFallback != IntPtr.Zero)
                UnmeterSource(_rowFallback);
            if (_rowFallback != IntPtr.Zero && !plan.Use)
            {
                DropSource(_rowFallback);
                _rowFallback = IntPtr.Zero;
                if (plan.Covered.Count == 0)
                    ObsLog.Info("audio: each row's own sound again");
            }
            else if (_rowFallback == IntPtr.Zero && plan.Use)
            {
                _rowFallback = DeviceSource("wasapi_output_capture", "", "All PC sound");
                Limit(_rowFallback);
                OnFreeChannel(_rowFallback);
                ObsLog.Info($"audio: {string.Join(", ", plan.Covered)} cannot be captured: all the PC's sound in their place meanwhile");
            }
            if (!plan.Use && plan.Covered.Count > 0)
                ObsLog.Info($"audio: {string.Join(", ", plan.Covered)} cannot be captured, and all the PC's sound would hold a muted row: nothing in their place");
            foreach (var r in _s.Audio.Sources.Where(r => !r.Kind.IsDevice()))
                foreach (IntPtr source in SourcesOf(r.Id))
                    Obs.obs_source_set_audio_mixers(source, MixersOf(r));
        }
        if (_rowFallback == IntPtr.Zero)
            return;
        uint tracks = 1u;
        foreach (string id in plan.Covered)
            tracks |= _plan.MixersFor(id);
        Obs.obs_source_set_audio_mixers(_rowFallback, tracks);
        // In one row's place: at that row's volume. In several rows' place: as recorded. Never muted by a row: a covered
        // row is not muted, and none is while this runs.
        SetVolume(_rowFallback, plan.Covered.Count == 1 ? _live.For(plan.Covered[0]).Volume : 1);
        Obs.obs_source_set_muted(_rowFallback, _kairosMuted);
        MeterSource(_rowFallback, plan.Covered[0]); // only while the meters run
    }

    /// <summary>The recorded microphone when it is a filtered copy of <see cref="_micSource"/> (Smart Save hears that one).</summary>
    IntPtr _cleanMic;

    /// <summary>The microphone's sources: the one opened, and its filtered copy when there is one.</summary>
    IEnumerable<IntPtr> Mics => new[] { _micSource, _cleanMic }.Where(m => m != IntPtr.Zero);

    /// <summary>The recorded microphone is a filtered copy (for the self-test).</summary>
    internal bool NoiseSuppressedCopy => _cleanMic != IntPtr.Zero;

    const string NoiseFilter = "Kairos noise suppression", GateFilter = "Kairos noise gate";

    /// <summary>
    /// The microphone as it is recorded: through its <paramref name="filters"/> (<see cref="AddVoiceFilters"/>). Smart Save
    /// hears a source after its filters, so while it listens the recorded microphone is a second capture of the same
    /// device and Smart Save keeps the one it always had, untouched.
    /// </summary>
    IntPtr RecordedMic(IntPtr mic, string name, IReadOnlyList<string> filters)
    {
        if (filters.Count == 0 || !ObsHost.LoadFilters())
            return mic;
        IntPtr recorded = _voice == null ? mic : InputSource(MicId, name + " (filtered)");
        AddVoiceFilters(recorded, filters);
        if (recorded != mic)
            _cleanMic = recorded;
        return recorded;
    }

    /// <summary>
    /// <see cref="RowAudio.Filters"/> on a voice: libobs's noise suppression with RNNoise (on the CPU; this libobs build has
    /// no NVIDIA filter), its noise gate opening at -26 dB and closing at -32 dB.
    /// </summary>
    static void AddVoiceFilters(IntPtr source, IReadOnlyList<string> filters)
    {
        if (filters.Count == 0 || !ObsHost.LoadFilters())
            return;
        foreach (string id in filters)
        {
            bool gate = id == RowAudio.NoiseGate;
            using var d = gate ? new ObsData().Set("open_threshold", -26.0).Set("close_threshold", -32.0) : new ObsData().Set("method", "rnnoise");
            AddFilter(source, id, gate ? GateFilter : NoiseFilter, d);
        }
    }

    /// <summary>Takes a sound source out of the recording at once: its output channel, its meters (they start again on the next read), libobs's.</summary>
    void DropSource(IntPtr source, uint channel = 0)
    {
        UnmeterSource(source);
        if (_systemSources.Remove(source))
        {
            _meters.ForEach(FreeMeter);
            _meters.Clear();
        }
        if (_channels.Remove(source, out uint routed))
            channel = routed;
        if (channel != 0)
            Obs.obs_set_output_source(channel, IntPtr.Zero);
        _sources.Remove(source);
        Obs.obs_source_remove(source);
        Obs.obs_source_release(source);
    }

    /// <summary>
    /// The system sound's capture hears Kairos's own save sound, so it is muted while that plays: only a playback
    /// device's own capture does (All PC sound, or the game's fallback). An app's or the game's own sound, and every
    /// app's sound but Kairos's, never hear it.
    /// </summary>
    public bool HearsKairos => _desktop != IntPtr.Zero && !_desktopWithoutKairos || _gameFallback != IntPtr.Zero || _rowFallback != IntPtr.Zero;

    /// <summary>All PC sound together: its source on <see cref="ChannelDesktop"/>, and whether it is every app's sound but Kairos's.</summary>
    IntPtr _desktop;
    bool _desktopWithoutKairos;

    /// <summary>The playback device's own capture (the chosen device, or Windows's default).</summary>
    IntPtr DesktopSource() => DeviceSource("wasapi_output_capture", _s.Audio.SystemDevice, "Desktop audio");

    /// <summary>
    /// The 5 s tick, while All PC sound is every app's but Kairos's: back to the device's own capture, in place, when
    /// Windows does not give that sound (for the rest of this session), an app now plays on another device (the
    /// capture would take it, or a mixer app's copy twice) or spatial sound is now on (the capture would lose a game's
    /// voices); else the capture is asked again (a failed one is retried).
    /// </summary>
    void KeepDesktop()
    {
        if (!_desktopWithoutKairos)
            return;
        if (ProcessAudioSource.Failing(_desktop))
        {
            ProcessAudioSupport.ExcludeFailed = true;
            DesktopFromDevice("Windows did not give the sound without Kairos");
        }
        else if (_offDefault is { IsCompletedSuccessfully: true, Result: true })
            DesktopFromDevice("an app plays on another device");
        else if (_spatial)
            DesktopFromDevice("spatial sound is on");
        else
            Retarget(_desktop, (uint)Environment.ProcessId, exclude: true);
        // The look at every device's sessions runs off the engine's thread (a sleeping Bluetooth device can be slow to answer).
        if (_desktopWithoutKairos && _offDefault is null or { IsCompleted: true })
            _offDefault = Task.Run(CoreAudio.OthersPlayOffDefault);
    }

    /// <summary>The last look at whether an app plays on another device (<see cref="KeepDesktop"/>).</summary>
    Task<bool>? _offDefault;

    /// <summary>
    /// The system sound is one app's own (<see cref="ProcessAudioSupport.OneAppsSound"/>); spatial sound is on for the
    /// default playback device (<see cref="CoreAudio.SpatialSoundOn"/>), and the last look at it (<see cref="KeepSpatial"/>).
    /// </summary>
    bool _oneAppsSound, _spatial;
    Task<bool>? _spatialLook;

    /// <summary>Spatial sound now, asked in the build (about 2 ms), with Windows' raw answer in the log.</summary>
    bool SpatialNow() => _spatial = CoreAudio.SpatialSoundOn(log: true);

    /// <summary>
    /// The 5 s tick, while a process's sound is recorded (every app's but Kairos's, or one app's own): spatial sound looked
    /// at again off the engine's thread, as <see cref="_offDefault"/> is, so a mid-session switch is seen (All PC sound then
    /// goes to the device's own capture; one app's own sound gets the Status page's notice, never all PC sound).
    /// </summary>
    void KeepSpatial()
    {
        if (_spatialLook is { IsCompletedSuccessfully: true, Result: var on } && on != _spatial)
        {
            _spatial = on;
            ObsLog.Info($"audio: spatial sound is now {(on ? "on" : "off")} for the default playback device");
        }
        if ((_desktopWithoutKairos || _oneAppsSound) && _spatialLook is null or { IsCompleted: true })
            _spatialLook = Task.Run(() => CoreAudio.SpatialSoundOn());
    }

    /// <summary>Points a process sound source at <paramref name="pid"/> (asked again: a capture that failed is retried).</summary>
    static void Retarget(IntPtr source, uint pid, bool exclude = false)
    {
        using var d = new ObsData().Set("pid", (long)pid).Set("exclude", exclude);
        Obs.obs_source_update(source, d.Handle);
    }

    /// <summary>Swaps the system sound to the playback device's own capture, with no rebuild: the replay carries on.</summary>
    void DesktopFromDevice(string why)
    {
        IntPtr old = _desktop;
        IntPtr desktop = DesktopSource();
        DropSource(old); // its channel is the new one's next
        AddSystemSound(desktop);
        Obs.obs_set_output_source(ChannelDesktop, desktop);
        _desktop = desktop;
        _desktopWithoutKairos = false;
        ObsLog.Info($"system sound: from the playback device again ({why})");
    }

    /// <summary>
    /// All PC sound from a playback device: Windows' default communications device recorded beside it in the same track
    /// (<see cref="ProcessAudioSupport.CallsToRecord"/>), and the last look at whether it should be; once recorded, its id
    /// and the last look at Windows' default device.
    /// </summary>
    IntPtr _calls;
    Task<(string Id, string? Name)?>? _callsLook;
    string? _callsId;
    Task<string?>? _defaultNow;

    /// <summary>
    /// At the build and on the 5 s tick until it is recorded (a voice chat can start mid-session): whether Windows' default
    /// communications device joins the system sound, looked at off the engine's thread as <see cref="_offDefault"/> is.
    /// Once added it stays until the next build (a voice chat is quiet between words), unless Windows' default device moves
    /// onto it while Default is recorded (<see cref="ProcessAudioSupport.CallsNowRecorded"/>): it leaves, and comes back
    /// once they part. Kairos's save sound plays on Windows' default device, which is this one only once Windows' default
    /// moved onto it beside a chosen device (never added then, but kept): muted with the rest of the system sound then (<see cref="SetSystemMuted"/>), as the desktop's own capture is.
    /// </summary>
    void KeepCalls()
    {
        if (_desktop == IntPtr.Zero)
            return;
        if (_calls != IntPtr.Zero)
        {
            if (_defaultNow is { IsCompletedSuccessfully: true } now && ProcessAudioSupport.CallsNowRecorded(_s.Audio.SystemDevice, _callsId!, now.Result))
            {
                DropSource(_calls, ChannelExtraSound);
                (_calls, _callsId, _callsLook, _defaultNow) = (IntPtr.Zero, null, null, null);
                ObsLog.Info("system sound: - the calls device (Windows' default device now: Default records it)");
            }
            else if (_s.Audio.SystemDevice is "" or "default" && _defaultNow is null or { IsCompleted: true })
                _defaultNow = Task.Run(CoreAudio.DefaultRenderId);
            return;
        }
        if (_callsLook is { IsCompletedSuccessfully: true, Result: { } calls })
        {
            ObsLog.HideDevice(calls.Name); // libobs names the device it opens too
            _callsId = calls.Id;
            _calls = DeviceSource("wasapi_output_capture", calls.Id, "Calls device");
            AddSystemSound(_calls);
            Obs.obs_source_set_muted(_calls, _kairosMuted); // a save sound playing now
            Obs.obs_set_output_source(ChannelExtraSound, _calls);
            ObsLog.Info($"system sound: + the calls device {calls.Name ?? ObsLog.Hidden(calls.Id)} (an app plays there)");
        }
        else if (_callsLook is null or { IsCompleted: true })
        {
            bool fromDevice = !_desktopWithoutKairos; // every app's sound but Kairos's: the rule says no before asking Windows
            string chosen = _s.Audio.SystemDevice;
            _callsLook = !fromDevice ? Task.FromResult<(string Id, string? Name)?>(null) // CallsToRecord's answer then, with no thread started
                : Task.Run<(string Id, string? Name)?>(() => ProcessAudioSupport.CallsToRecord(fromDevice, chosen, CoreAudio.DefaultRenderId,
                CoreAudio.DefaultCallsId, CoreAudio.HandsFree, CoreAudio.DeviceName, CoreAudio.Software, CoreAudio.OthersPlayOn) is { } id ? (id, CoreAudio.DeviceName(id)) : null);
        }
    }
}
