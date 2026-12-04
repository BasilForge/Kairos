using Kairos.Engine.Share;

namespace Kairos.Settings;

/// <summary>
/// Screen: games and the screen (the game wherever it is, else the screen); Window: the chosen apps. Game is read from a
/// file before 1.2 only (Games mode), and becomes Screen (<see cref="AppSettings.Normalize"/>).
/// </summary>
public enum CaptureMode { Screen, Window, Game }

public enum VideoCodec { Av1, Hevc, H264 }

public enum QualityPreset { Ultra, High, Balanced, Light, Custom }

public enum OutputResolution { Native, P2160, P1440, P1080, P720 }

public enum VoiceSensitivity { Strict, Normal, Easy }

/// <summary>Sound: every source on its own row and track, or (Kairos 1.0's way) all the PC's sound together.</summary>
public enum AudioLayout { Together, Separate }

/// <summary>A sound row's kind: <see cref="Output"/> records a playback device (a mixer's channel: GoXLR's Music, RØDECaster's Chat).</summary>
public enum AudioSourceKind { Game, Discord, Microphone, OtherSounds, App, Input, Output }

public static class AudioSourceKinds
{
    /// <summary>A row that records a sound device (the microphone, an added input or playback device), not a process.</summary>
    public static bool IsDevice(this AudioSourceKind kind) => kind is AudioSourceKind.Microphone or AudioSourceKind.Input or AudioSourceKind.Output;
}

public sealed class AppSettings
{
    /// <summary>The settings file's version: 2 since 1.1, 3 since 1.2 (<see cref="Upgrade"/>).</summary>
    public const int CurrentVersion = 5;

    public int Version { get; set; } = CurrentVersion;

    /// <summary>What a newer Kairos wrote that this one does not know: kept as it was, so going back to it loses nothing.</summary>
    [System.Text.Json.Serialization.JsonExtensionData]
    public Dictionary<string, System.Text.Json.JsonElement>? More { get; set; }

    public CaptureSettings Capture { get; set; } = new();
    public VideoSettings Video { get; set; } = new();
    public ReplaySettings Replay { get; set; } = new();
    public AudioSettings Audio { get; set; } = new();
    public HotkeySettings Hotkeys { get; set; } = new();
    public OutputSettings Output { get; set; } = new();
    public GeneralSettings General { get; set; } = new();
    public VoiceSettings Voice { get; set; } = new();
    public ShareSettings Share { get; set; } = new();
    public CameraSettings Camera { get; set; } = new();
    public ColourSettings Colours { get; set; } = new();
    public FilterSettings Filters { get; set; } = new();
    public TrophySettings Trophies { get; set; } = new();
    public AppearanceSettings Appearance { get; set; } = new();

    /// <summary>
    /// Windows' own language when Kairos speaks it: the culture or one it falls back to (zh-CN is zh-Hans, es-MX is
    /// es), else the same language in another region (Portugal's Portuguese is Brazil's), never across scripts
    /// (Traditional Chinese is not Simplified); otherwise English.
    /// </summary>
    public static string DefaultLanguage(System.Globalization.CultureInfo uiCulture)
    {
        for (var culture = uiCulture; culture.Name.Length > 0; culture = culture.Parent)
            if (App.Text.IsSupported(culture.Name))
                return culture.Name;
        var regional = App.Text.Languages.FirstOrDefault(l =>
            l.Code.Split('-') is [var language, { Length: 2 }] && language == uiCulture.TwoLetterISOLanguageName);
        return regional?.Code ?? App.Text.Fallback;
    }

    /// <summary>
    /// Brings a file an older Kairos wrote up to date, once: 1.0.1's own quality, never changed (AV1, 1440p, Ultra, 60),
    /// turns Automatic, which records what the PC does best; anything the user chose stays. <paramref name="autoInFile"/>:
    /// the file already holds Automatic (a 1.1 build's, before its version was raised), so it is a choice, left as it is.
    /// <paramref name="modeInFile"/>: the capture mode the file says (its loading has already made Games into Games and screen).
    /// 1.2 (3): the pause key an older Kairos wrote in for the user goes back to following the recording key.
    /// 1.2 (4): Automatic is gone (owner, 2026-11-26: nobody used it); a file on it records what it picked on a graphics
    /// card, as choices: H.264 at High, 1440p at most, 60 fps (a CPU or a weaker card is made lighter as before).
    /// </summary>
    public void Upgrade(bool autoInFile, CaptureMode modeInFile)
    {
        if (Version < 2 && !autoInFile && Video is { Auto: false, Codec: VideoCodec.Av1, Fps: 60, Resolution: OutputResolution.P1440, Quality: QualityPreset.Ultra,
                CustomCq: 22, CustomMbps: 40, Preset: "p5" })
            Video.Auto = true;
        if (Version < 3)
        {
            // 1.1 wrote the derived pause key into the file once (the recording key plus Shift), so it stayed behind when the
            // recording key changed: 1.0's Alt+F9 left Alt+Shift+F9, in OBS's F9 keys. Derived again (null); a chosen one stays.
            if (Hotkeys?.PauseRecord is { Length: > 0 } pause // a file's "hotkeys": null is filled in by Normalize, after this
                && (pause == App.HotkeyParser.WithShift(Hotkeys.Record) || (pause == "Alt+Shift+F9" && Hotkeys.Record != "Alt+F9")))
                Hotkeys.PauseRecord = null;
            // Full screen before 1.2 never read "only the app or game sound" (its switch hidden), so a value left from Apps
            // stayed unseen; 1.2's Games and screen would keep only the game's sound. A Games file keeps it (the game's there too).
            if (modeInFile == CaptureMode.Screen && Audio != null) // "audio": null is filled in by Normalize, after this
                Audio.SourceAudioOnly = false;
        }
        if (Version < 4 && Video is { Auto: true } v) // "video": null is filled in by Normalize, after this
            (v.Auto, v.Codec, v.Quality, v.Resolution, v.Fps) = (false, VideoCodec.H264, QualityPreset.High, OutputResolution.P1440, 60);
        // 1.3 (5): noise suppression is a row's own; the global flag stays for the together layout.
        if (Version < 5 && Audio is { NoiseSuppression: true, Sources: { } rows } && rows.FirstOrDefault(r => r?.Kind == AudioSourceKind.Microphone) is { } mic)
            mic.NoiseSuppression = true;
        // A newer Kairos's file keeps its number (going back to it must not run its steps again on it)
        Version = Math.Max(Version, CurrentVersion);
    }

    static List<string> CleanExes(List<string>? exes) =>
        [.. (exes ?? []).Where(e => !string.IsNullOrWhiteSpace(e)).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>Clamps every value into its supported range and replaces missing sections.</summary>
    public void Normalize()
    {
        Capture ??= new();
        Video ??= new();
        Replay ??= new();
        Audio ??= new();
        // A Windows 10 before 2004 gives no app's own sound: all the PC's sound together, no game- or app-only sound.
        if (!Engine.Audio.ProcessAudioSupport.Available)
        {
            Audio.Layout = AudioLayout.Together;
            Audio.SourceAudioOnly = false;
        }
        Hotkeys ??= new();
        Output ??= new();
        General ??= new();
        Voice ??= new();
        Share ??= new();
        Camera ??= new();
        Camera.Device ??= "";
        Camera.X = double.IsFinite(Camera.X) ? Math.Clamp(Camera.X, 0, 1) : 1;
        Camera.Y = double.IsFinite(Camera.Y) ? Math.Clamp(Camera.Y, 0, 1) : 1;
        Camera.Size = double.IsFinite(Camera.Size) ? Math.Clamp(Camera.Size, CameraSettings.MinSize, CameraSettings.MaxSize) : 0.24;
        if (!Enum.IsDefined(Camera.Layout)) Camera.Layout = CameraLayout.Corner;
        if (!Enum.IsDefined(Camera.Shape)) Camera.Shape = CameraShape.Square;

        Capture.MonitorId ??= "";
        Capture.Window ??= "";
        Capture.Apps = [.. (Capture.Apps ?? [])
            .Where(a => !string.IsNullOrWhiteSpace(a))
            .DistinctBy(App.WindowTarget.AppKey, StringComparer.OrdinalIgnoreCase)
            .Take(CaptureSettings.MaxApps)];
        Capture.Window = Capture.Apps.FirstOrDefault() ?? "";
        // 1.2: Games joined Full screen (the game wherever it is, else the screen); its "Show the screen when no game
        // runs" off means "Only record while gaming" on. Read once: written back as on.
        if (Capture.Mode == CaptureMode.Game)
        {
            General.OnlyWhenGaming = !Capture.GameFallbackToScreen;
            Capture.Mode = CaptureMode.Screen;
        }
        Capture.GameFallbackToScreen = true;

        Video.Fps = Math.Clamp(Video.Fps, 10, 240);
        Video.CustomCq = Math.Clamp(Video.CustomCq, 1, 63);
        Video.CustomMbps = Math.Clamp(Video.CustomMbps, 2, 300);
        Video.Preset = VideoSettings.Capped(Video.Preset);

        Replay.Seconds = Math.Clamp(Replay.Seconds, 15, 1200);
        Replay.QuickSeconds = Math.Clamp(Replay.QuickSeconds, 5, 120);

        Audio.SystemVolume = Math.Clamp(Audio.SystemVolume, 0, 2);
        Audio.MicVolume = Math.Clamp(Audio.MicVolume, 0, 2);
        Audio.BitrateKbps = Math.Clamp(Audio.BitrateKbps, 64, 320);
        if (string.IsNullOrWhiteSpace(Audio.SystemDevice)) Audio.SystemDevice = "default";
        if (string.IsNullOrWhiteSpace(Audio.MicDevice)) Audio.MicDevice = "default";
        if (!Enum.IsDefined(Audio.Layout)) Audio.Layout = AudioLayout.Together;
        Audio.MixersSetUp ??= [];
        Audio.OtherLeftOut = CleanExes(Audio.OtherLeftOut);
        Audio.OtherKeptIn = CleanExes(Audio.OtherKeptIn);
        Audio.Sources = (Audio.Sources ?? []).Where(r => r != null && Enum.IsDefined(r.Kind) && !string.IsNullOrWhiteSpace(r.Id))
            .DistinctBy(r => r.Id).ToList();
        foreach (var row in Audio.Sources)
        {
            row.Target ??= "";
            // An added app whose name a 1.2 beta's hidden game list wiped: its id still holds it ("app:" + the exe, lower case).
            if (row.Kind == AudioSourceKind.App && row.Target.Length == 0 && row.Id.StartsWith("app:", StringComparison.Ordinal))
                row.Target = row.Id["app:".Length..];
            row.Label ??= "";
            row.Volume = double.IsFinite(row.Volume) ? Math.Clamp(row.Volume, 0, 2) : 1;
            row.Name = row.Name?.Trim() ?? "";
            if (row.Track is < 0 or > AudioSettings.OwnTracks + 1) row.Track = 0;
            row.OffsetMs = AudioSource.ClampOffset(row.OffsetMs);
            if (row.Kind == AudioSourceKind.Game)
                row.Target = ""; // an app pinned before 1.2.0-beta.68: the row has no such choice now, it follows the game
        }
        if (Audio.Layout == AudioLayout.Separate)
        {
            // Built-in rows only into an empty list (the first time): a row the user removed stays removed. Each row in
            // its place: an older file had the game first and Other sounds above the added apps.
            if (Audio.Sources.Count == 0)
            {
                Audio.Sources.AddRange(AudioSettings.BuiltInSources());
                // The together layout's noise suppression is the microphone's: its row keeps it.
                Audio.Sources.First(r => r.Kind == AudioSourceKind.Microphone).NoiseSuppression = Audio.NoiseSuppression;
            }
            Audio.Sources = [.. Audio.Sources.OrderBy(r => AudioSettings.Place(r.Kind))];
        }

        Hotkeys.Save ??= "";
        Hotkeys.Quick ??= "";
        Hotkeys.ToggleBuffer ??= "";
        Hotkeys.Record ??= "";
        Hotkeys.Mark ??= "";
        Hotkeys.Lengths = [.. (Hotkeys.Lengths ?? []).Where(l => l != null).Take(HotkeySettings.MaxLengths)];
        foreach (var length in Hotkeys.Lengths)
        {
            length.Key ??= "";
            length.Seconds = Math.Clamp(length.Seconds, 15, 1200);
        }

        // A relative folder would resolve inside the program folder and be lost when the app is replaced.
        if (string.IsNullOrWhiteSpace(Output.Folder) || !Path.IsPathFullyQualified(Output.Folder)) Output.Folder = OutputSettings.DefaultFolder;
        Output.MaxFolderGb = Math.Clamp(Output.MaxFolderGb, 0, 100_000);

        if (!App.Text.IsSupported(General.Language)) General.Language = App.Text.Fallback;
        if (!Enum.IsDefined(Voice.Sensitivity)) Voice.Sensitivity = VoiceSensitivity.Normal;

        Share.CropPosition = double.IsFinite(Share.CropPosition) ? Math.Clamp(Share.CropPosition, 0, 1) : 0.5;
        Share.Tags ??= "";
        Share.PreviewVolume = double.IsFinite(Share.PreviewVolume) && Share.PreviewVolume is >= 0 and <= 1 ? Share.PreviewVolume : 1;
        Share.VerticalFor = (Share.VerticalFor ?? []).Where(p => Enum.IsDefined(p)).Distinct().ToList();
        if (Share.CopyMb == 10) Share.CopyMb = 20; // Discord's free limit: 10 MB until 2026-08-13
        if (!SharePlanner.CopySizes.Contains(Share.CopyMb)) Share.CopyMb = 0;

        Colours ??= new();
        Colours.Games = [.. (Colours.Games ?? []).Where(g => g != null && !string.IsNullOrWhiteSpace(g.Exe))
            .DistinctBy(g => g.Exe, StringComparer.OrdinalIgnoreCase)];
        foreach (var game in Colours.Games)
        {
            game.Label ??= "";
            game.Level = Math.Clamp(game.Level, ColourSettings.Off, ColourSettings.Max);
        }

        Filters ??= new();
        Filters.Games = [.. (Filters.Games ?? []).Where(g => g != null && !string.IsNullOrWhiteSpace(g.Exe))
            .DistinctBy(g => g.Exe, StringComparer.OrdinalIgnoreCase)];
        Filters.Leftovers = [.. (Filters.Leftovers ?? []).Where(e => !string.IsNullOrWhiteSpace(e))]; // "leftovers": null ended every start
        foreach (var game in Filters.Games)
        {
            game.Label ??= "";
            game.Strength = Math.Clamp(game.Strength, 0, 100);
            if (!Enum.IsDefined(game.Look))
                game.Look = Engine.Filters.FilterValues.Start;
        }
        if (Filters.ToggleKey is < 1 or > 254 or 0x78 or 0x79 or 0x7A) // never F9-F11 (keys OBS users often bind)
            Filters.ToggleKey = FilterSettings.ScrollLock;

        Trophies ??= new();
        Appearance ??= new();
    }

    /// <summary>Each action's key as the engine watches it: <see cref="HotkeySettings.ByAction"/>, the quick clip's only while it is on.</summary>
    public (string Id, string Key)[] WatchedHotkeys() =>
        [.. Hotkeys.ByAction().Select(k => k.Id == "quick" && !Replay.QuickEnabled ? (k.Id, "") : k)];
}

public sealed class CaptureSettings
{
    public CaptureMode Mode { get; set; } = CaptureMode.Screen;
    /// <summary>libobs monitor id; empty means the primary monitor.</summary>
    public string MonitorId { get; set; } = "";
    /// <summary>
    /// Before 1.1, Window mode's one app: read once from such a file into <see cref="Apps"/> (SettingsStore), and written
    /// as the first app so an older Kairos still finds one. Nothing else reads it.
    /// </summary>
    public string Window { get; set; } = "";
    /// <summary>Window mode's apps, libobs window strings "title:class:exe", five at most: the one in front is recorded.</summary>
    public List<string> Apps { get; set; } = [];
    public const int MaxApps = 5;
    /// <summary>Before 1.2, Games mode's "Show the screen when no game runs": read once (<see cref="AppSettings.Normalize"/>).</summary>
    public bool GameFallbackToScreen { get; set; } = true;
    public bool CaptureCursor { get; set; } = true;
}

public sealed record VideoSettings
{
    /// <summary>Kairos picks the encoder, size, frame rate and quality from the hardware (<see cref="Engine.SmartSetup"/>).</summary>
    public bool Auto { get; set; }
    public VideoCodec Codec { get; set; } = VideoCodec.H264;
    /// <summary>
    /// HDR clips: under Windows HDR the clip records HDR10 (<see cref="Engine.HdrVideo.TenBit"/>). Off (the default, and a
    /// file from before it): SDR in <see cref="Codec"/>, made by Windows as the screen shows it; most players, chats and
    /// phones show HDR10 washed out.
    /// </summary>
    public bool Hdr { get; set; }
    public int Fps { get; set; } = 60;
    public OutputResolution Resolution { get; set; } = OutputResolution.P1440;
    public QualityPreset Quality { get; set; } = QualityPreset.Ultra;
    public int CustomCq { get; set; } = 22;
    public int CustomMbps { get; set; } = 40;
    public string Preset { get; set; } = DefaultPreset;

    /// <summary>
    /// NVIDIA's slowest preset without look-ahead: its p6 and p7 turn look-ahead on (libobs keeps the preset's), which
    /// a game holding the graphics card starves (RTX 30 cards skipped 55-86 % of the frames, frozen clips; a user's
    /// report, 1.1.0). The encoder speed goes from p1 to this.
    /// </summary>
    public const string DefaultPreset = "p5";
    public const int MaxPreset = 5;

    /// <summary><paramref name="preset"/> ("p1" to "p7") as recorded with: p5 at most; anything else p5.</summary>
    public static string Capped(string? preset) =>
        int.TryParse(preset?.TrimStart('p', 'P'), out int n) && n >= 1 ? $"p{Math.Min(n, MaxPreset)}" : DefaultPreset;

    /// <summary><paramref name="preset"/>'s number as recorded with (<see cref="Capped"/>): 1 to <see cref="MaxPreset"/>.</summary>
    public static int Level(string? preset) => int.Parse(Capped(preset).AsSpan(1));
}

public sealed class ReplaySettings
{
    public bool Enabled { get; set; } = true;
    public int Seconds { get; set; } = 300;
    public bool QuickEnabled { get; set; }
    public int QuickSeconds { get; set; } = 30;
    /// <summary>After each save the buffers start empty, so the next clip never repeats this one.</summary>
    public bool FreshAfterSave { get; set; }
    /// <summary>
    /// The replay is kept in a ring file on a drive instead of RAM (<see cref="Engine.Replay.ReplayRing"/>). On by default,
    /// for new installs and for settings from before 1.1 (they have no such key).
    /// </summary>
    public bool OnDisk { get; set; } = true;
    /// <summary>The drive for <see cref="OnDisk"/> ("D:"); null: the clips folder's drive.</summary>
    public string? DiskDrive { get; set; }
}

public sealed class AudioSettings
{
    public bool System { get; set; } = true;
    public string SystemDevice { get; set; } = "default";
    public double SystemVolume { get; set; } = 1.0;
    public bool Mic { get; set; } = true;
    public string MicDevice { get; set; } = "default";
    public double MicVolume { get; set; } = 1.0;
    public bool SeparateTracks { get; set; } = true;
    /// <summary>Window mode: only the captured app's audio. Games and screen: only the game's (<see cref="Engine.SceneRules.GameSoundOnly"/>).</summary>
    public bool SourceAudioOnly { get; set; }
    public int BitrateKbps { get; set; } = 192;
    /// <summary>Missing in a settings file from before 1.1: Together, as it was. A new install starts Separate (SettingsStore).</summary>
    public AudioLayout Layout { get; set; } = AudioLayout.Together;
    /// <summary>Separate sources: one row each, in <see cref="Place"/>'s order (the page's and the tracks'), as many as the user adds.</summary>
    public List<AudioSource> Sources { get; set; } = [];

    /// <summary>libobs records six tracks and the first is all the sound: five rows can each have a track of their own.</summary>
    public const int OwnTracks = 5;
    /// <summary>Apps (exe names, no ".exe") Other sounds does not record, besides the mixer apps it leaves out by default.</summary>
    public List<string> OtherLeftOut { get; set; } = [];
    /// <summary>Mixer apps the user put back into Other sounds.</summary>
    public List<string> OtherKeptIn { get; set; } = [];

    /// <summary>Whether Other sounds leaves this app out: the user's choice, else a known mixer app until put back.</summary>
    public bool LeavesOut(string exe) =>
        OtherLeftOut.Contains(exe, StringComparer.OrdinalIgnoreCase)
        || (Engine.Audio.VirtualAudio.IsMixerApp(exe) && !OtherKeptIn.Contains(exe, StringComparer.OrdinalIgnoreCase));
    /// <summary>The sound mixers (SteelSeries Sonar, GoXLR) whose sound Kairos has set up, once each (MixerSetup).</summary>
    public List<string> MixersSetUp { get; set; } = [];
    /// <summary>The recorded microphone without background noise (libobs's RNNoise filter); Smart Save hears it as before.</summary>
    public bool NoiseSuppression { get; set; }

    /// <summary>The built-in rows, in their order: each on its own track.</summary>
    public static List<AudioSource> BuiltInSources() =>
    [
        new() { Id = "mic", Kind = AudioSourceKind.Microphone },
        new() { Id = "game", Kind = AudioSourceKind.Game },
        new() { Id = "discord", Kind = AudioSourceKind.Discord },
        new() { Id = "other", Kind = AudioSourceKind.OtherSounds },
    ];

    /// <summary>
    /// A row's place among the sources (the owner's order): the microphone, the game, Discord, then the added apps and
    /// devices in the order added, Other sounds always last.
    /// </summary>
    public static int Place(AudioSourceKind kind) => kind switch
    {
        AudioSourceKind.Microphone => 0,
        AudioSourceKind.Game => 1,
        AudioSourceKind.Discord => 2,
        AudioSourceKind.OtherSounds => 4,
        _ => 3,
    };

    /// <summary>Picking a microphone means the user wants it recorded.</summary>
    public void SelectMic(string deviceId)
    {
        MicDevice = deviceId;
        Mic = true;
    }
}

/// <summary>
/// The keys Kairos watches (<see cref="App.HotkeyWatcher"/>). New installs take keys NVIDIA and OBS do not use: Kairos
/// takes no key from another app, so a shared one would make both act.
/// </summary>
public sealed class HotkeySettings
{
    public string Save { get; set; } = "Alt+F8";
    public string Quick { get; set; } = "";
    public string ToggleBuffer { get; set; } = "Alt+F6";
    public string Record { get; set; } = "Alt+F7";
    /// <summary>Pauses and resumes a full recording; "" for none. Null (new installs, Restore default keys): the recording's
    /// keys plus Shift, following them when they change (<see cref="EffectivePause"/>).</summary>
    public string? PauseRecord { get; set; }
    /// <summary>Takes a screenshot. Alt+F12: free of OBS's F9–F11 and RTSS's Ctrl+F12.</summary>
    public string Screenshot { get; set; } = "Alt+F12";
    /// <summary>Marks the moment in the replay (and a recording): ticks on the player's bar. No key until one is chosen.</summary>
    public string Mark { get; set; } = "";
    /// <summary>Saves of other lengths from the same replay, each on its own key (none by default): "length1" to "length3".</summary>
    public List<SaveLength> Lengths { get; set; } = [];
    public const int MaxLengths = 3;

    /// <summary>Each action's key by the engine's action names ("" for none).</summary>
    public (string Id, string Key)[] ByAction() =>
        [("save", Save), ("quick", Quick), ("toggle", ToggleBuffer), ("record", Record), ("pauseRecord", EffectivePause()), ("screenshot", Screenshot),
            ("mark", Mark), .. Lengths.Select((l, i) => (LengthId(i), l.Key))];

    /// <summary>The engine's action name of the <paramref name="index"/>th save length ("length1").</summary>
    public static string LengthId(int index) => "length" + (index + 1);

    /// <summary>The save length an action name stands for ("length2": the second), or null.</summary>
    public SaveLength? LengthFor(string id) =>
        id.StartsWith("length", StringComparison.Ordinal) && int.TryParse(id.AsSpan(6), out int n) && n >= 1 && n <= Lengths.Count ? Lengths[n - 1] : null;

    /// <summary>The pause key in use: the one chosen, else the recording's keys plus Shift (a method, so the file keeps only the choice).</summary>
    public string EffectivePause() => PauseRecord ?? App.HotkeyParser.WithShift(Record);
}

/// <summary>A save of the last <see cref="Seconds"/> of the replay (at most what it holds), on its own <see cref="Key"/>.</summary>
public sealed class SaveLength
{
    public int Seconds { get; set; } = 60;
    public string Key { get; set; } = "";
}

public enum CameraLayout { Corner, Vertical }
public enum CameraShape { Square, Round }

/// <summary>The colour a green screen behind the camera has (libobs's chroma key's own choices).</summary>
public enum CameraKey { Green, Blue, Magenta }

/// <summary>
/// A camera (a webcam, a phone acting as one) over the recording: off until turned on. Corner: a box over the game, its
/// place and size applied live. Vertical: a 9:16 picture, the camera on top and the game below (a rebuild).
/// </summary>
public sealed record CameraSettings
{
    public const double MinSize = 0.1, MaxSize = 0.5;

    public bool Enabled { get; set; }
    /// <summary>libobs's id for the camera (win-dshow's "name:path"); empty: the first one.</summary>
    public string Device { get; set; } = "";
    public CameraLayout Layout { get; set; } = CameraLayout.Corner;
    /// <summary>Corner only: the camera's own shape, or a circle.</summary>
    public CameraShape Shape { get; set; } = CameraShape.Square;
    /// <summary>Corner: the box's left and top, 0..1 of the picture (kept inside it), and its width as a share of the picture's.</summary>
    public double X { get; set; } = 1;
    public double Y { get; set; } = 1;
    public double Size { get; set; } = 0.24;
    /// <summary>The camera also saved on its own, beside each clip ("…camera.mp4").</summary>
    public bool SeparateFile { get; set; }
    /// <summary>The background behind the person (<see cref="KeyColor"/>) is taken out of the camera's picture; applied live.</summary>
    public bool GreenScreen { get; set; }
    public CameraKey KeyColor { get; set; } = CameraKey.Green;
}

public sealed class OutputSettings
{
    public static readonly string DefaultFolder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), AppInfo.Name);

    public string Folder { get; set; } = DefaultFolder;
    public bool PerAppFolders { get; set; } = true;
    /// <summary>0 disables the clean-up of old clips.</summary>
    public int MaxFolderGb { get; set; }
    /// <summary>In a OneDrive or Dropbox folder: each saved file is kept online only once uploaded (new installs: on).</summary>
    public bool FreeLocalCopies { get; set; }
}

public sealed class GeneralSettings
{
    public bool StartWithWindows { get; set; } = true;
    public bool SoundOnSave { get; set; } = true;
    public bool ToastOnSave { get; set; } = true;
    /// <summary>Games and screen only: <see cref="Engine.SceneRules.PausesWithoutGame"/>.</summary>
    public bool OnlyWhenGaming { get; set; }
    public string Language { get; set; } = "ar";
    /// <summary>Look for a newer Kairos once a day (off: Kairos never connects for it).</summary>
    public bool CheckUpdates { get; set; } = true;
    /// <summary>A new install waits for its first clip from this moment (UTC), for the Status page's "first clip ready" card; null: none (an older file, or it came).</summary>
    public DateTime? WelcomeSince { get; set; }
}

/// <summary>One row of the Separate sources layout.</summary>
public sealed class AudioSource
{
    public string Id { get; set; } = "";
    public AudioSourceKind Kind { get; set; }
    /// <summary>An added app's exe name (no ".exe"), or an added input device's id.</summary>
    public string Target { get; set; } = "";
    /// <summary>What an added app or device is called on its row and its track (the built-in rows have their own names).</summary>
    public string Label { get; set; } = "";
    public double Volume { get; set; } = 1.0;
    public bool Muted { get; set; }
    /// <summary>The user's name for the row, and its track's name in the file; "" keeps the automatic one.</summary>
    public string Name { get; set; } = "";
    /// <summary>0 Automatic, 1 only in the full mix, 2 to 6 that track (shared with any other row on it).</summary>
    public int Track { get; set; }
    public bool NoiseSuppression { get; set; }
    public bool NoiseGate { get; set; }
    /// <summary>Sync offset in ms (<see cref="MinOffsetMs"/> to <see cref="MaxOffsetMs"/>); set live, no rebuild.</summary>
    public int OffsetMs { get; set; }

    public const int MinOffsetMs = -950, MaxOffsetMs = 2000;

    /// <summary>A sync offset as a row takes it (<see cref="MinOffsetMs"/> to <see cref="MaxOffsetMs"/>).</summary>
    public static int ClampOffset(int offsetMs) => Math.Clamp(offsetMs, MinOffsetMs, MaxOffsetMs);
}

/// <summary>Smart Save: save the replay when the user says their recorded phrase.</summary>
public sealed class VoiceSettings
{
    public bool Enabled { get; set; }
    public VoiceSensitivity Sensitivity { get; set; } = VoiceSensitivity.Normal;

    /// <summary>
    /// Normal talk scored 0.114 and up against a real user's phrase while their attempts scored 0.05-0.08,
    /// so no threshold goes past 0.100, keeping a margin against saving on ordinary conversation.
    /// </summary>
    public const double MaxThreshold = 0.100;

    /// <summary>
    /// Highest phrase-matching cost that still counts as the phrase. <paramref name="spread"/> is how far the
    /// user's own samples are from each other (<see cref="Engine.Voice.VoicePhrase.Spread"/>): a real voice varies
    /// more than the synthetic voices the floors came from, so the threshold grows with it.
    /// </summary>
    public static double Threshold(VoiceSensitivity s, double spread = 0)
    {
        (double floor, double factor) = s switch
        {
            VoiceSensitivity.Strict => (0.052, 1.5),
            VoiceSensitivity.Easy => (0.066, 2.1),
            _ => (0.060, 1.8),
        };
        return Math.Min(MaxThreshold, Math.Max(floor, factor * spread));
    }
}

/// <summary>
/// Game colours: the listed games' screen gets livelier colours (the graphics driver's digital vibrance or saturation)
/// while the game is in front, and its own level back afterwards (<see cref="App.GameColours"/>). None listed: off.
/// </summary>
public sealed class ColourSettings
{
    /// <summary>A level in percent: 50 is the screen's own colours, 100 the driver's most.</summary>
    public const int Off = 50, Max = 100, Start = 75;

    public List<GameColour> Games { get; set; } = [];
    /// <summary>While a game's colours are up, clips get the same look (libobs's colour filter on the capture).</summary>
    public bool OnRecording { get; set; }
}

/// <summary>A game (its exe without ".exe"), the name shown for it, and its level (<see cref="ColourSettings"/>).</summary>
public sealed class GameColour
{
    public string Exe { get; set; } = "";
    public string Label { get; set; } = "";
    public int Level { get; set; } = ColourSettings.Start;
}

/// <summary>
/// Game filters (a ReShade inside Kairos, <see cref="Engine.Filters.FilterFiles"/>): the games that have them, each
/// with its look, and the key that turns them off and on in the game. None listed: nothing of Kairos in any game folder.
/// </summary>
public sealed class FilterSettings
{
    public const int ScrollLock = 0x91;

    public List<FilteredGame> Games { get; set; } = [];
    /// <summary>A Windows key code the filters read in the game (never F9-F11, keys OBS users often bind).</summary>
    public int ToggleKey { get; set; } = ScrollLock;
    /// <summary>
    /// Games taken off the list while they ran (their programs, full paths): the DLL the game held is still beside it,
    /// taken off at Kairos's next start (<see cref="App.GameFilters.Repair"/>). Nothing else lists them any more.
    /// </summary>
    public List<string> Leftovers { get; set; } = [];
}

/// <summary>A game with filters: its program, the name shown, whether they are on (the warning confirmed), and its look.</summary>
public sealed class FilteredGame
{
    /// <summary>The game's program, full path: the filters sit beside it.</summary>
    public string Exe { get; set; } = "";
    public string Label { get; set; } = "";
    /// <summary>The steam header or another picture, when one is known.</summary>
    public string? Picture { get; set; }
    /// <summary>The user read the warning and turned the filters on once (it is not asked again).</summary>
    public bool Confirmed { get; set; }
    /// <summary>The filters are in place (the switch); off takes the files away.</summary>
    public bool On { get; set; }
    /// <summary>Another ReShade or mod was in the way and the user let Kairos manage it (moved aside, put back afterwards).</summary>
    public bool TakeOver { get; set; }
    public Engine.Filters.FilterLook Look { get; set; } = Engine.Filters.FilterValues.Start;
    /// <summary>The strength bar, 0..100 (<see cref="Engine.Filters.FilterValues.Middle"/>: the look as made).</summary>
    public int Strength { get; set; } = Engine.Filters.FilterValues.Middle;
    public bool Edges { get; set; }
    /// <summary>When the filters first went in (UTC): pictures of the game from before it show it as it draws itself.</summary>
    public DateTime? FirstOn { get; set; }

    /// <summary>What the effect gets for the look, strength and Smooth edges.</summary>
    public Engine.Filters.FilterValues Values() => Engine.Filters.FilterValues.Of(Look, Strength, Edges);
}

/// <summary>Trophy notifications: a card and a sound when a Steam game's achievement unlocks (<see cref="App.TrophyWatcher"/>).</summary>
public sealed class TrophySettings
{
    public bool On { get; set; }
    /// <summary>A clip of the moment is saved too (from the instant replay, when it runs).</summary>
    public bool SaveClip { get; set; }
}

/// <summary>The colour theme: "kairos" or "custom" (the colours below, run through Discord's rules). Any other id reads as Kairos. See <see cref="ThemeChoice"/>.</summary>
public sealed class AppearanceSettings
{
    public string Theme { get; set; } = "kairos";
    /// <summary>The custom theme's colours as #RRGGBB; a bad one reads as its default.</summary>
    public string First { get; set; } = "#F48BA4";
    public string? Second { get; set; }
}

/// <summary>The share window's last choices, so the next share starts where the user left off.</summary>
public sealed class ShareSettings
{
    /// <summary>The signed-in X account has Premium (seen on its page while posting); null until known.</summary>
    public bool? XPremium { get; set; }
    /// <summary>Platforms the 9:16 cut is on for (TikTok and Instagram on a new install; whoever changed it keeps it).</summary>
    public List<SharePlatform> VerticalFor { get; set; } = [];
    /// <summary>Where the 9:16 window sits: 0 = left edge, 1 = right edge.</summary>
    public double CropPosition { get; set; } = 0.5;
    /// <summary>9:16 keeps the whole picture over a blurred copy of it, instead of cutting it.</summary>
    public bool VerticalBackground { get; set; }
    /// <summary>The user's own hashtags, added after the game's tag.</summary>
    public string Tags { get; set; } = "#gaming";
    /// <summary>Loudness of Kairos's players, the share panel's preview and the Library's (0..1); the shared clip keeps its own sound.</summary>
    public double PreviewVolume { get; set; } = 1;
    public bool PreviewMuted { get; set; }
    /// <summary>Copy made to fit this many MB (Discord's 20, 50 or 500); 0 copies the clip at its own size.</summary>
    public int CopyMb { get; set; }

    public ShareSettings Copy()
    {
        var copy = (ShareSettings)MemberwiseClone();
        copy.VerticalFor = [.. VerticalFor];
        return copy;
    }
}
