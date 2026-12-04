using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Kairos.Native;
using Kairos.Settings;

namespace Kairos.Engine;

public sealed record VideoConfig(int BaseW, int BaseH, int OutW, int OutH, int Fps);

/// <summary>What a DXGI copy of a screen gives: it copies, it is refused (the lock screen), or the screen is out of reach.</summary>
public enum DxgiProbe { Copies, Refused, Unreachable }

public sealed record MonitorInfo(string Id, string Name, int Width, int Height, bool Primary, int Hz = 0);

/// <summary>Owns the process-wide libobs instance.</summary>
public static partial class ObsHost
{
    static readonly string[] Modules = ["win-capture", "win-wasapi", "obs-nvenc", "obs-ffmpeg", "obs-x264"];

    /// <summary>
    /// Intel's encoder plugin takes over half a second to start (it probes the Intel driver), while the recording
    /// usually runs on NVIDIA or AMD. It loads only where libobs draws on an Intel chip (<see cref="WantsQsv"/>), once the
    /// replay buffer is up, unless the wanted codec has no other hardware encoder (then it is loaded with the rest, since
    /// it could be the pick). It has no post-load step.
    /// </summary>
    static readonly string[] Later = ["obs-qsv11"];
    static bool _laterLoaded;
    static readonly IntPtr GraphicsModule = Marshal.StringToCoTaskMemUTF8("libobs-d3d11");

    public static bool Started { get; private set; }
    public static List<string> FailedModules { get; } = [];

    /// <summary>The adapter libobs draws on (<see cref="GpuAdapters.Pick"/>), in DXGI's order.</summary>
    static int _adapter;

    /// <summary>The graphics card libobs draws and encodes on (DXGI's name for it); null before libobs starts.</summary>
    public static string? AdapterName { get; private set; }

    /// <summary>
    /// Where libobs starts: it looks for its own files only as ../../data/libobs/ from the working directory, so in the
    /// one-folder program that is data\libobs itself.
    /// </summary>
    internal static string LibobsWorkingDirectory(string appFolder) => Path.Combine(appFolder, "data", "libobs");

    /// <summary>A plugin's DLL and its data folder in the program folder.</summary>
    internal static (string Bin, string Data) ModulePaths(string appFolder, string name) =>
        (Path.Combine(appFolder, "obs-plugins", "64bit", name + ".dll"),
         Path.Combine(appFolder, "data", "obs-plugins", name) + Path.DirectorySeparatorChar);

    /// <summary>Hands work to the engine's own thread (libobs's UI tasks: <see cref="UiTasks"/>); null in a self-test.</summary>
    public static Action<Action>? UiPost { get; set; }

    /// <summary>Whether the caller is that thread; null with no <see cref="UiPost"/>.</summary>
    public static Func<bool>? OnUiThread { get; set; }

    /// <summary>Kept for the whole run: libobs holds its pointer.</summary>
    static readonly ObsTaskHandler UiTaskHandler = OnUiTask;

    static unsafe void OnUiTask(IntPtr task, IntPtr param, bool wait)
    {
        try
        {
            UiTasks.Run(UiPost, () => ((delegate* unmanaged[Cdecl]<IntPtr, void>)task)(param), wait, OnUiThread?.Invoke() ?? true);
        }
        catch (Exception e)
        {
            ObsLog.Warn("ui task: " + e.Message); // never an exception into libobs
        }
    }

    /// <summary>Starts libobs. <paramref name="appFolder"/> is the program folder (obs.dll, data\, obs-plugins\).</summary>
    /// <param name="wanted">The codec the settings ask for (which encoder plugins must be in before the first pick).</param>
    public static void Start(string appFolder, string configDir, string logDir, VideoConfig video, VideoCodec wanted = VideoCodec.Av1)
    {
        if (Started)
            throw new InvalidOperationException("libobs already started");

        Directory.SetCurrentDirectory(LibobsWorkingDirectory(appFolder));
        ObsLog.Open(logDir);
        ObsLog.HookLibobs();

        var clock = System.Diagnostics.Stopwatch.StartNew();
        string moduleConfig = Path.Combine(configDir, "plugin_config") + Path.DirectorySeparatorChar;
        if (!Obs.obs_startup("en-US", moduleConfig, IntPtr.Zero))
            throw new InvalidOperationException("obs_startup failed");
        Started = true;
        Obs.obs_set_ui_task_handler(UiTaskHandler);
        long core = clock.ElapsedMilliseconds;

        var audio = new ObsAudioInfo { SamplesPerSec = 48000, Speakers = ObsConst.SpeakersStereo };
        if (!Obs.obs_reset_audio(ref audio))
            throw new InvalidOperationException("obs_reset_audio failed");
        var adapters = GpuAdapters.List();
        bool battery = App.Displays.HasBattery(); // a desktop never asks Windows for its high-performance card
        _adapter = GpuAdapters.Pick(adapters, battery ? GpuAdapters.HighPerformanceLuid() : null, battery);
        AdapterName = _adapter < adapters.Count ? adapters[_adapter].Name : null;
        if (_adapter != 0)
            ObsLog.Info($"graphics: adapter {_adapter}: {AdapterName} (a laptop's own graphics card; its screen is on {adapters[0].Name})");
        bool reset = ResetVideo(video);
        if (!reset && _adapter != 0)
        {
            ObsLog.Warn($"graphics: adapter {_adapter} did not start: the first one");
            (_adapter, AdapterName) = (0, adapters[0].Name);
            reset = ResetVideo(video); // libobs freed the failed device: it starts on this one
        }
        if (!reset)
            throw new InvalidOperationException("obs_reset_video failed");
        ObsLog.Info($"gpu priority: {GpuPriority.Raise()}");
        ObsLog.Info($"cpu priority: {CpuPriority.RaiseProcess()}");
        long graphics = clock.ElapsedMilliseconds;

        _root = appFolder;
        FailedModules.Clear();
        _laterLoaded = false;
        OnDemand.Clear();
        var took = new List<string>();
        foreach (string name in Modules)
            took.Add(LoadModule(name));
        if (WantsQsv(AdapterName) && !EncoderCatalog.HasHardware(wanted, EncoderIds()))
            LoadLater(took);
        long modules = clock.ElapsedMilliseconds;
        Obs.obs_post_load_modules();
        Audio.ProcessAudioSource.Register(); // Kairos's own source: an app's sound by process id
        CardLayer.Register(); // and a card on screen copied into the video
        Replay.DiskReplayOutput.Register(); // Kairos's own output: the replay on the disk
        Obs.obs_log_loaded_modules();
        ObsLog.Info($"libobs up in {clock.ElapsedMilliseconds} ms: core {core}, graphics {graphics - core}, modules {modules - graphics} " +
            $"({string.Join(", ", took)}), post-load {clock.ElapsedMilliseconds - modules}");
    }

    static string _root = "";

    /// <summary>Opens and starts one plugin; "name ms" for the log.</summary>
    static string LoadModule(string name)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var (bin, data) = ModulePaths(_root, name);
        int rc = Obs.obs_open_module(out IntPtr module, bin, data);
        if (rc != ObsConst.ModuleSuccess || !Obs.obs_init_module(module))
        {
            FailedModules.Add(name);
            ObsLog.Warn($"module {name} failed to load (code {rc})");
        }
        return $"{name} {clock.ElapsedMilliseconds}";
    }

    /// <summary>
    /// Quick Sync can record here: libobs draws on an Intel chip newer than Haswell. Elsewhere libobs takes Intel's old
    /// encoder, which fails on many PCs (<see cref="SmartSetup.Usable"/>), and its plugin is never loaded (0.5 s saved).
    /// </summary>
    internal static bool WantsQsv(string? adapter) =>
        adapter?.Contains("Intel", StringComparison.OrdinalIgnoreCase) == true && !Gpus.IsOldIntel(adapter);

    /// <summary>The plugins left for later, if not in yet and of use here: before encoders are listed or picked again.</summary>
    public static void LoadLater()
    {
        if (!Started || _laterLoaded || !WantsQsv(AdapterName))
            return;
        var took = new List<string>();
        LoadLater(took);
        ObsLog.Info($"later modules in: {string.Join(", ", took)} ms");
    }

    static void LoadLater(List<string> took)
    {
        _laterLoaded = true;
        foreach (string name in Later)
            took.Add(LoadModule(name));
    }

    /// <summary>The plugins loaded on first use (the camera's), since libobs started.</summary>
    static readonly HashSet<string> OnDemand = [];

    /// <summary>win-dshow (cameras) and, for a round camera, obs-filters (its mask): loaded on first use, never with the camera off.</summary>
    public static void LoadCamera(bool filters)
    {
        if (!Started)
            return;
        foreach (string name in filters ? new[] { "win-dshow", "obs-filters" } : ["win-dshow"])
            if (OnDemand.Add(name))
                ObsLog.Info($"camera module in: {LoadModule(name)} ms");
    }

    /// <summary>
    /// obs-filters, for the sound's gain and limiter (<see cref="CapturePipeline.Limit"/>): loaded on first use, once per
    /// run (the round camera's mask shares it). False when it is not in.
    /// </summary>
    public static bool LoadFilters()
    {
        if (Started && OnDemand.Add("obs-filters"))
            ObsLog.Info($"filters module in: {LoadModule("obs-filters")} ms");
        return Started && !FailedModules.Contains("obs-filters");
    }

    /// <summary>The cameras Windows has (webcams, phones acting as one): their names and libobs ids.</summary>
    public static List<(string Name, string Value)> Cameras()
    {
        LoadCamera(filters: false);
        lock (CameraSizesSeen)
            CameraSizesSeen.Clear(); // listed again (the camera page): their sizes are read afresh
        return [.. ListProperty("dshow_input", "video_device_id").Where(c => c.Value.Length > 0)];
    }

    /// <summary>Each camera's sizes as read: a scan of the devices takes tens of ms, seconds with some virtual cameras.</summary>
    static readonly Dictionary<string, (List<string> Sizes, HashSet<string> Mjpeg, List<int> Rates)> CameraSizesSeen = [];

    /// <summary>
    /// The camera to open (<paramref name="wanted"/>, else the first), the sizes it gives ("1920x1080"), those of its
    /// smaller tries (<see cref="CameraMath.SizeLadder"/>) it gives as MJPEG and the frame rates of its first, read without
    /// opening it in one scan of the devices, and kept until the cameras are listed again. An empty device: none.
    /// </summary>
    public static (string Device, List<string> Sizes, HashSet<string> Mjpeg, List<int> Rates) Camera(string wanted)
    {
        lock (CameraSizesSeen)
            if (wanted.Length > 0 && CameraSizesSeen.TryGetValue(wanted, out var seen))
                return (wanted, seen.Sizes, seen.Mjpeg, seen.Rates);
        LoadCamera(filters: false);
        IntPtr props = Obs.obs_get_source_properties("dshow_input");
        if (props == IntPtr.Zero)
            return (wanted, [], [], []);
        try
        {
            string device = wanted.Length > 0 ? wanted
                : Items(props, "video_device_id").Select(c => c.Value).FirstOrDefault(v => v.Length > 0) ?? "";
            if (device.Length == 0)
                return ("", [], [], []);
            using var settings = new ObsData().Set("video_device_id", device);
            Obs.obs_properties_apply_settings(props, settings.Handle); // win-dshow fills in the device's sizes
            List<string> sizes = [.. Items(props, "resolution").Select(r => r.Value).Where(v => v.Length > 0)];
            var mjpeg = new HashSet<string>();
            List<int> rates = [];
            var ladder = CameraMath.SizeLadder(sizes);
            foreach (var (size, i) in ladder.OfType<string>().Select((s, i) => (s, i)))
            {
                using var at = new ObsData().Set("video_device_id", device).Set("res_type", ObsConst.DshowResTypeCustom).Set("resolution", size);
                Obs.obs_properties_apply_settings(props, at.Handle); // win-dshow lists the formats and rates the camera gives at that size
                if (i == 0)
                    rates = Rates(props);
                else if (Formats(props).Contains(ObsConst.DshowFormatMjpeg))
                    mjpeg.Add(size);
            }
            lock (CameraSizesSeen)
                CameraSizesSeen[device] = (sizes, mjpeg, rates);
            return (device, sizes, mjpeg, rates);
        }
        finally
        {
            Obs.obs_properties_destroy(props);
        }
    }

    /// <summary>The video formats win-dshow lists as given (one it keeps for the choice made but the camera lacks is disabled).</summary>
    static HashSet<long> Formats(IntPtr props)
    {
        var formats = new HashSet<long>();
        IntPtr p = Obs.obs_properties_get(props, "video_format");
        if (p == IntPtr.Zero)
            return formats;
        nuint count = Obs.obs_property_list_item_count(p);
        for (nuint i = 0; i < count; i++)
            if (!Obs.obs_property_list_item_disabled(p, i))
                formats.Add(Obs.obs_property_list_item_int(p, i));
        return formats;
    }

    /// <summary>The frame rates win-dshow lists for the size applied (its intervals in 100 ns; -1 and 0 are "match" and "highest").</summary>
    static List<int> Rates(IntPtr props)
    {
        var rates = new List<int>();
        IntPtr p = Obs.obs_properties_get(props, "frame_interval");
        nuint count = p == IntPtr.Zero ? 0 : Obs.obs_property_list_item_count(p);
        for (nuint i = 0; i < count; i++)
            if (Obs.obs_property_list_item_int(p, i) is > 0 and var interval)
                rates.Add((int)Math.Round(10_000_000.0 / interval));
        return rates;
    }

    /// <summary>Resets the video pipeline (<paramref name="hdr"/>: an HDR10 canvas). Every output must be stopped first.</summary>
    public static bool ResetVideo(VideoConfig v, bool hdr = false)
    {
        var ovi = VideoInfo(v, hdr);
        int rc;
        using (ObsLog.Step("libobs: resetting the video"))
            rc = Obs.obs_reset_video(ref ovi);
        if (rc != ObsConst.VideoSuccess)
            ObsLog.Error($"obs_reset_video returned {rc} for {v}");
        else
            Obs.obs_set_video_levels(SdrWhite, HdrPeak); // left at 0, a game's scRGB picture is divided by zero: black
        return rc == ObsConst.VideoSuccess;
    }

    /// <summary>OBS's defaults for the SDR white and HDR peak in nits (a pipeline sets Windows's SDR white under HDR).</summary>
    public const float SdrWhite = 300, HdrPeak = 1000;

    /// <summary>libobs's video settings for a canvas and output size (the main picture's, or a view's); <paramref name="hdr"/>: P010, Rec. 2100 PQ.</summary>
    public static ObsVideoInfo VideoInfo(VideoConfig v, bool hdr = false)
    {
        bool downscale = v.OutW < v.BaseW || v.OutH < v.BaseH;
        return new ObsVideoInfo
        {
            GraphicsModule = GraphicsModule,
            FpsNum = (uint)v.Fps,
            FpsDen = 1,
            BaseWidth = (uint)v.BaseW,
            BaseHeight = (uint)v.BaseH,
            OutputWidth = (uint)v.OutW,
            OutputHeight = (uint)v.OutH,
            OutputFormat = hdr ? ObsConst.VideoFormatP010 : ObsConst.VideoFormatNv12,
            Adapter = (uint)_adapter,
            GpuConversion = 1,
            Colorspace = hdr ? ObsConst.VideoCs2100Pq : ObsConst.VideoCs709,
            Range = ObsConst.VideoRangePartial,
            ScaleType = downscale ? ObsConst.ScaleArea : ObsConst.ScaleBicubic,
        };
    }

    /// <summary>
    /// libobs frees released sources on a background queue. Draining it (as OBS Studio does) before a rebuild
    /// or shutdown keeps obs_shutdown from freeing the same sources a second time.
    /// </summary>
    public static void DrainDestroyQueue()
    {
        if (!Started)
            return;
        for (int i = 0; i < 10 && Obs.obs_wait_for_destroy_queue(); i++)
        {
        }
    }

    public static void Shutdown()
    {
        if (!Started)
            return;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        DrainDestroyQueue();
        using (ObsLog.Step("libobs: shutting down"))
            Obs.obs_shutdown();
        Started = false;
        ObsLog.Info($"libobs shut down in {clock.ElapsedMilliseconds} ms");
    }

    /// <summary>Public sources and scenes libobs still holds, as "name (type)". Empty after a clean teardown.</summary>
    public static List<string> AliveSources()
    {
        var alive = new List<string>();
        Obs.ObsEnumProc collect = (_, s) =>
        {
            alive.Add($"{Obs.Utf8(Obs.obs_source_get_name(s))} ({Obs.Utf8(Obs.obs_source_get_id(s))})");
            return true;
        };
        Obs.obs_enum_sources(collect, IntPtr.Zero);
        Obs.obs_enum_scenes(collect, IntPtr.Zero);
        GC.KeepAlive(collect);
        return alive;
    }

    public static IReadOnlyList<string> EncoderIds()
    {
        var ids = new List<string>();
        for (nuint i = 0; Obs.obs_enum_encoder_types(i, out IntPtr id); i++)
            if (Obs.Utf8(id) is { } s)
                ids.Add(s);
        return ids;
    }

    /// <summary>Items of a list property of a source type, e.g. ("monitor_capture", "monitor_id").</summary>
    public static List<(string Name, string Value)> ListProperty(string sourceId, string property)
    {
        IntPtr props = Obs.obs_get_source_properties(sourceId);
        if (props == IntPtr.Zero)
            return [];
        try
        {
            var items = Items(props, property);
            // Every window and device listed is masked in the logs from now on (a title or a device can name its owner).
            foreach (var (name, value) in items)
                if (property == "window")
                    ObsLog.HideWindow(value);
                else if (property.EndsWith("device_id", StringComparison.Ordinal) && value is not ("" or "default"))
                    ObsLog.HideDevice(name);
            return items;
        }
        finally
        {
            Obs.obs_properties_destroy(props);
        }
    }

    static List<(string Name, string Value)> Items(IntPtr props, string property)
    {
        var items = new List<(string, string)>();
        IntPtr p = Obs.obs_properties_get(props, property);
        if (p == IntPtr.Zero)
            return items;
        nuint count = Obs.obs_property_list_item_count(p);
        for (nuint i = 0; i < count; i++)
            items.Add((Obs.Utf8(Obs.obs_property_list_item_name(p, i)) ?? "",
                       Obs.Utf8(Obs.obs_property_list_item_string(p, i)) ?? ""));
        return items;
    }

    /// <summary>
    /// Whether DXGI copies this screen (an HMONITOR) on libobs's graphics card: libobs's own copy of it is made and let go.
    /// Its "is the screen on this card" test alone is not enough: a laptop's screen shows on whichever card an app runs on,
    /// where DXGI then fails (OBS's reason to take WGC on laptops).
    /// </summary>
    public static DxgiProbe ProbeDxgi(IntPtr monitor)
    {
        if (monitor == IntPtr.Zero)
            return DxgiProbe.Unreachable;
        Obs.obs_enter_graphics();
        try
        {
            int index = Obs.gs_duplicator_get_monitor_index(monitor);
            if (index < 0)
                return DxgiProbe.Unreachable;
            IntPtr copy = Obs.gs_duplicator_create(index);
            if (copy == IntPtr.Zero)
                return DxgiProbe.Refused;
            Obs.gs_duplicator_destroy(copy);
            return DxgiProbe.Copies;
        }
        finally
        {
            Obs.obs_leave_graphics();
        }
    }

    /// <summary>Monitors as libobs names them ("Name: 2560x1440 @ 0,0 (Primary Monitor)").</summary>
    public static List<MonitorInfo> Monitors()
    {
        var list = new List<MonitorInfo>();
        foreach (var (name, id) in ListProperty("monitor_capture", "monitor_id"))
        {
            var m = SizePattern().Match(name);
            if (!m.Success || string.IsNullOrEmpty(id))
                continue;
            list.Add(new MonitorInfo(id, name, int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value),
                name.Contains("Primary", StringComparison.OrdinalIgnoreCase)));
        }
        return list;
    }

    [GeneratedRegex(@"(\d{3,5})x(\d{3,5})")]
    private static partial Regex SizePattern();
}
