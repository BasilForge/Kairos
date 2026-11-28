using Kairos.App;
using Kairos.Engine;

namespace Kairos;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        string mode = args.Length > 0 ? args[0] : "";
        if (mode == "--settings")
            QuickerJit("window");
        // Velopack's install, update and uninstall steps run Kairos with arguments of their own; the helpers Kairos starts
        // itself (the settings window, auto captions, --send, the Steam helpers) skip its start-up work.
        Resilience.InstallHandlers();
        if (mode is not ("--settings" or "--captions" or "--send" or "--trophies" or "--achievements"))
            RunInstallSteps();
        System.Windows.Forms.Application.SetHighDpiMode(System.Windows.Forms.HighDpiMode.PerMonitorV2);

#if DEV_TOOLS
        if (NeedsOwnData(mode) && !Settings.SettingsStore.OwnDataFolder)
        {
            Console.WriteLine($"{mode} needs a data folder of its own (KAIROS_DATA): it never runs on the installed Kairos's settings");
            return 2;
        }
#else
        // Without this, a development mode would fall through to starting an engine or opening the user's window.
        if (DevelopmentMode(mode))
        {
            Console.WriteLine($"{mode} is in development builds of Kairos only");
            return 2;
        }
#endif

        switch (mode)
        {
#if DEV_TOOLS
            case "--selftest-host":
                return SelfTest.Host(Console.Out);
            case "--selftest":
                return SelfTest.Tidy(SelfTest.Pipeline(args, Console.Out));
            case "--selftest-record":
                return SelfTest.Tidy(SelfTest.Recording(Console.Out));
            case "--selftest-screenshot":
                return SelfTest.Tidy(SelfTest.Screenshot(Console.Out));
            case "--selftest-disk-rebuild":
                return SelfTest.Tidy(SelfTest.DiskRebuild(Console.Out));
            case "--selftest-blackbox":
                return SelfTest.Tidy(SelfTest.BlackBox(Console.Out));
            case "--selftest-scene":
                return SelfTest.Tidy(SelfTest.Scene(args, Console.Out));
            case "--selftest-process-audio":
                return SelfTest.Tidy(SelfTest.ProcessAudio(Console.Out));
            case "--selftest-exclude-audio":
                return SelfTest.Tidy(SelfTest.ExcludeAudio(Console.Out));
            case "--selftest-limiter":
                return SelfTest.Tidy(SelfTest.Limiter(Console.Out));
            case "--selftest-crash":
                return SelfTest.Crash(args, Console.Out);
            case "--tone":
                return SelfTest.Tone(args); // the hidden helper of --selftest-process-audio
#endif
            case "--settings":
                return Ui.SettingsApp.Run();
#if DEV_TOOLS
            case "--selftest-reload":
                return Ui.SettingsApp.SelfTestReload(Console.Out);
            case "--render-loading":
                // --render-loading <png> [ar|en] [scale]: the window's loading screen as it is drawn, a quarter turn in (no window).
                LoadingWindow.Render(args[1], args.Length > 2 && args[2] == "ar", args.Length > 3 ? double.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture) : 1.5);
                return 0;
            case "--render-toast":
                Text.Language = args.Length > 2 ? args[2] : "ar";
                // --render-toast <png> [ar|en] [not-saved|paused-key|behind|disk-full|starting|low-disk|low-disk-bin|record-failed|replay-failed|update|update-important|updated|borderless|recovered|other-recorder|protected|waiting-desktop]
                string state = args.Length > 3 ? args[3] : "";
                string next = AppInfo.Display("1.2.0");
                var message = state == "not-saved" ? EngineApp.NotSavedToast("toast.notSaved.paused")
                    : state == "paused-key" ? EngineApp.NotSavedToast("toast.notSaved.paused", new Settings.HotkeySettings())
                    : state == "behind" ? EngineApp.NotSavedToast("toast.notSaved.behind")
                    : state == "protected" ? EngineApp.NotSavedToast("toast.notSaved.protected", new Settings.HotkeySettings())
                    : state == "disk-full" ? EngineApp.NotSavedToast("toast.notSaved.disk")
                    : state == "starting" ? EngineApp.NotSavedToast("toast.notSaved.starting")
                    : state == "record-failed" ? EngineApp.RecordFailedToast()
                    : state == "replay-failed" ? EngineApp.NotSavedToast("toast.notSaved.failed")
                    : state == "low-disk" ? (Title: Text.Get("toast.lowDisk"), Detail: Text.Format("toast.lowDiskBody", Text.Ltr("8.2 GB"), Text.Ltr("C:")))
                    : state == "low-disk-bin" ? EngineApp.LowDiskToast(8_800_000_000, "C:", 47_000_000_000)
                    : state == "recovered" ? (Title: Text.Get("toast.recovered"), Detail: EngineApp.RecoveredDetail("ELDEN RING™", 118))
                    : state == "update" ? (Title: Text.Format("toast.update", next), Detail: Text.Get("toast.updateDetail"))
                    : state == "update-important" ? (Title: Text.Format("toast.updateImportant", next), Detail: Text.Get("toast.updateImportantDetail"))
                    : state == "updated" ? (Title: Text.Format("toast.updated", next), Detail: Text.Get("toast.updatedDetail"))
                    : state == "borderless" ? EngineApp.BorderlessToast("Wuthering Waves")
                    : state == "other-recorder" ? EngineApp.OtherRecorderToast("SteelSeries Moments")
                    : state == "waiting-desktop" ? EngineApp.DesktopOffer()
                    : default;
                var icon = state is "update" or "update-important" ? ToastIcon.Update : state is "updated" or "recovered" ? ToastIcon.Saved
                    : state is "borderless" or "other-recorder" or "waiting-desktop" ? ToastIcon.Tip : ToastIcon.Warning;
                using (var card = message.Title != null
                           ? SaveToast.Paint(message.Title, message.Detail, Text.IsRightToLeft, 1.5f, icon, action: state == "waiting-desktop")
                           : SaveToast.Paint(Text.Get("toast.saved"), "ELDEN RING™ • 5:00", Text.IsRightToLeft, 1.5f))
                    card.Save(args[1], System.Drawing.Imaging.ImageFormat.Png);
                return 0;
            case "--render-trophy":
                // --render-trophy <png> [ar|en] [bronze|silver|gold|platinum] [icon.png]: the trophy card as drawn, at 1.5x.
                Text.Language = args.Length > 2 ? args[2] : "ar";
                var tier = Enum.TryParse(args.Length > 3 ? args[3] : "", ignoreCase: true, out Engine.Trophies.TrophyTier asked) ? asked : Engine.Trophies.TrophyTier.Gold;
                (int, int, byte[])? trophyIcon = args.Length > 4 ? Rgba(args[4]) : null;
                bool platinum = tier == Engine.Trophies.TrophyTier.Platinum;
                using (var card = TrophyCard.Paint(Text.Get(platinum ? "trophy.platinum" : "trophy.earned"), platinum ? "ELDEN RING™" : Text.Get("trophies.sample"),
                           tier, trophyIcon, Text.IsRightToLeft, 1.5f))
                    card.Save(args[1], System.Drawing.Imaging.ImageFormat.Png);
                return 0;
            case "--render-ps5":
                return RenderPs5(args);
            case "--render-tray":
                // --render-tray <png> [ar|en] [active|paused|recording|...]: the tray menu as drawn (made-up keys) and every tooltip.
                Text.Language = args.Length > 2 ? args[2] : "ar";
                return RenderTray(args[1], Enum.TryParse(args.Length > 3 ? args[3] : "", ignoreCase: true, out TrayState shown) ? shown : TrayState.Active);
            case "--selftest-toast":
                using (var toast = new SaveToast { TestPosition = new System.Drawing.Point(-32000, -32000) })
                {
                    static void Pump(double seconds)
                    {
                        var until = DateTime.UtcNow.AddSeconds(seconds);
                        while (DateTime.UtcNow < until)
                        {
                            System.Windows.Forms.Application.DoEvents();
                            Thread.Sleep(5);
                        }
                    }
                    const int Transparent = 0x20, NoActivate = 0x08000000;
                    toast.Show("test", "test", false);
                    bool plainThrough = (toast.StyleNow & Transparent) != 0;
                    Pump(SaveToast.Total + 0.3);
                    Console.WriteLine($"toast frames={toast.Frames} lastOk={toast.LastFrameOk} excludedFromCapture={toast.ExcludedFromCapture} clickThrough={plainThrough}");
                    bool plain = toast.Frames > 20 && toast.LastFrameOk && toast.ExcludedFromCapture && plainThrough;
                    // A card with a click (off screen, on the self-test's own desktop): it takes the pointer, never the focus.
                    int clicks = 0;
                    bool canAct = SaveToast.CanActNow;
                    toast.Show("test", "click", false, action: new ToastAction.Click(() => clicks++));
                    int style = toast.StyleNow;
                    PostMessage(toast.Handle, 0x201 /* WM_LBUTTONDOWN */, 1, 0);
                    PostMessage(toast.Handle, 0x202 /* WM_LBUTTONUP */, 0, 0);
                    Pump(0.3);
                    bool focused = GetForegroundWindow() == toast.Handle;
                    Pump(ToastTiming.Usual.FadeOut + 0.3);
                    bool throughAfter = (toast.StyleNow & Transparent) != 0;
                    Console.WriteLine($"click canAct={canAct} takesPointer={(style & Transparent) == 0} noActivate={(style & NoActivate) != 0} clicks={clicks} focused={focused} clickThroughAfter={throughAfter}");
                    bool click = !canAct || ((style & Transparent) == 0 && (style & NoActivate) != 0 && clicks == 1 && !focused && throughAfter);
                    return plain && click ? 0 : 1;
                }
            case "--render":
                return Ui.SettingsApp.Render(args[1], args[2], args.Length > 3 ? args[3] : null, args.Length > 4 ? args[4] : null);
            case "--write-icon":
                // Kairos.exe --write-icon <app.ico>: app.ico from the same drawing the window uses.
                File.WriteAllBytes(args[1], AppIconArt.Ico());
                Console.WriteLine($"wrote {args[1]}");
                return 0;
            case "--perf":
                return Ui.SettingsApp.Perf(args);
            case "--voice-info":
                return VoiceInfo();
            case "--selftest-picture-look":
                return SelfTestPictureLook(args);
#endif
            case "--captions":
                // A hidden helper started by the editor: auto captions in a process of their own.
                return Engine.Captions.CaptionProcess.Helper(args);
#if DEV_TOOLS
            case "--selftest-share":
                return SelfTestShare(args);
            case "--selftest-share-site":
                return SelfTestShareSite(args.Length > 1 ? args[1] : null);
            case "--selftest-accounts":
                return SelfTestAccounts();
            case "--selftest-preview":
                return SelfTestPreview(args.Length > 1 ? args[1] : null,
                    args.Length > 2 && double.TryParse(args[2], System.Globalization.CultureInfo.InvariantCulture, out double secs) ? secs : 4,
                    args.Length > 3 && double.TryParse(args[3], System.Globalization.CultureInfo.InvariantCulture, out double start) && start >= 0 ? start : null,
                    args.Length > 4 && int.TryParse(args[4], out int track) ? track : 0);
#endif
            case "--send":
                Console.WriteLine(PipeClient.Send(args.Length > 1 ? args[1] : "status") ?? "(engine not running)");
                return 0;
            case "--trophies":
                // The engine's trophy helper beside a Steam game (TrophyWatcher): its lines go to the engine
                try
                {
                    return Engine.Trophies.TrophyHelper.Run(args, Console.Out);
                }
                catch (IOException)
                {
                    return 0; // the engine went: nobody reads the lines
                }
            case "--achievements":
                // The settings window's achievement helper for one Steam game (AchievementSession)
                try
                {
                    // UTF-8 both ways whatever the console's code page: names in every language
                    using (var input = new StreamReader(Console.OpenStandardInput(), new System.Text.UTF8Encoding(false)))
                    using (var output = new StreamWriter(Console.OpenStandardOutput(), new System.Text.UTF8Encoding(false)))
                        return Engine.Trophies.AchievementHelper.Run(args, input, output);
                }
                catch (IOException)
                {
                    return 0; // the window went
                }
        }

        EngineRestart.WaitForOld(args); // starting again after the graphics card was lost: the old engine lets go first
        Mutex lockMutex;
        bool first;
        try
        {
            lockMutex = new Mutex(true, AppInfo.EngineLock(Environment.GetEnvironmentVariable("KAIROS_PIPE")), out first);
        }
        catch (UnauthorizedAccessException)
        {
            return 0; // a Kairos run as administrator holds the lock (this one may not even open it): that one runs
        }
        using var mutex = lockMutex;
        if (!first && EngineRestart.AfterPid(args) != null)
        {
            first = EngineRestart.TakeOver(mutex); // the old engine is still letting go: wait for it, never leave none
            if (!first)
            {
                EngineRestart.EndOld(args); // hung past every wait: it would keep the lock until the PC restarted
                first = EngineRestart.TakeOver(mutex, TimeSpan.FromSeconds(10));
            }
        }
        if (!first)
        {
            // Already running: a plain launch means "show me the settings".
            if (mode != "--background")
                PipeClient.Send("open-settings", 30_000); // an engine still starting (up to ~20 s) answers once it listens
            return 0;
        }

        // An important update downloaded earlier goes in now, before anything records; Kairos then starts again into it.
        // Not on a restart after the graphics card was lost: mid-session, it waits for the next real start.
        if (EngineRestart.AfterPid(args) == null && Engine.Updates.UpdateService.ApplyPendingImportant(Settings.SettingsStore.AppDataDir, mode == "--background" ? ["--background"] : []))
            return 0;

        System.Windows.Forms.Application.EnableVisualStyles();
        System.Windows.Forms.Application.SetCompatibleTextRenderingDefault(false);
        System.Windows.Forms.Application.Run(new EngineApp(openSettings: mode != "--background", background: mode == "--background",
            paused: EngineRestart.Paused(args), restarted: EngineRestart.AfterPid(args) != null, tries: EngineRestart.Tries(args),
            picturesStopped: EngineRestart.PicturesStopped(args)));
        GC.KeepAlive(mutex);
        return 0;
    }

#if DEV_TOOLS
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd, int msg, nint wParam, nint lParam);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
#endif

    /// <summary>
    /// The window's start compiles on other cores what its last start compiled (.NET's multi-core JIT profile, one per
    /// version: a profile of another build is no use), instead of one method at a time as the window first needs them.
    /// </summary>
    internal static void QuickerJit(string name)
    {
        try
        {
            string folder = Path.Combine(Settings.SettingsStore.LocalDataDir, "jit"), file = $"{name}-{AppInfo.Version}.jitprofile";
            Directory.CreateDirectory(folder);
            System.Runtime.ProfileOptimization.SetProfileRoot(folder);
            System.Runtime.ProfileOptimization.StartProfile(file);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    foreach (string old in Directory.EnumerateFiles(folder, name + "-*.jitprofile"))
                        if (!Path.GetFileName(old).Equals(file, StringComparison.OrdinalIgnoreCase))
                            File.Delete(old); // an older version's
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // left for the next start
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Started as before, one method at a time.
        }
    }

    /// <summary>
    /// Velopack's install, update and uninstall steps. One that fails is written where the wizard looks (the engine's log
    /// is not open in these runs): beside Velopack's own setup log.
    /// </summary>
    static void RunInstallSteps()
    {
        try
        {
            InstallPaths.VelopackHooks().Run();
        }
        catch (Exception e)
        {
            try
            {
                File.AppendAllText(Path.Combine(Path.GetTempPath(), AppInfo.Name + "-setup-app.log"),
                    $"{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} UTC {AppInfo.Version} {string.Join(' ', Environment.GetCommandLineArgs().Skip(1))}{Environment.NewLine}{e}{Environment.NewLine}");
            }
            catch (Exception io) when (io is IOException or UnauthorizedAccessException)
            {
                // nowhere to write it: the failure itself still shows
            }
            throw;
        }
    }

    /// <summary>The modes of development builds only (DEV_TOOLS): a published Kairos refuses them.</summary>
    internal static bool DevelopmentMode(string mode) =>
        mode.StartsWith("--selftest", StringComparison.Ordinal) || mode.StartsWith("--render", StringComparison.Ordinal)
        || mode is "--perf" or "--write-icon" or "--tone" or "--voice-info";

#if DEV_TOOLS
    /// <summary>A picture file's pixels as RGBA: a trophy icon for the renders.</summary>
    static (int, int, byte[]) Rgba(string path)
    {
        using var picture = new System.Drawing.Bitmap(path);
        var rgba = new byte[picture.Width * picture.Height * 4];
        for (int y = 0, i = 0; y < picture.Height; y++)
            for (int x = 0; x < picture.Width; x++, i += 4)
                (rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]) = (picture.GetPixel(x, y).R, picture.GetPixel(x, y).G, picture.GetPixel(x, y).B, picture.GetPixel(x, y).A);
        return (picture.Width, picture.Height, rgba);
    }

    /// <summary>
    /// --render-ps5 &lt;png&gt; &lt;theme folder&gt; [bronze|silver|gold|platinum] [name] [seconds|bench] [scale] [icon.png]: the PS5
    /// trophy card that moment, over a dark page where Steam Achievement Notifier's window puts it (the theme taken into
    /// that folder from this PC's notifier first). "bench" times every frame of a showing instead.
    /// </summary>
    static int RenderPs5(string[] args)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        string folder = args[2];
        if (!TrophyTheme.Ready(folder))
            Console.WriteLine($"theme: {(TrophyTheme.Import(folder: folder) ? "taken" : "none")}");
        using var theme = TrophyTheme.Load(folder);
        if (theme == null)
            return 1;
        var tier = Enum.TryParse(args.Length > 3 ? args[3] : "", ignoreCase: true, out Engine.Trophies.TrophyTier asked) ? asked : Engine.Trophies.TrophyTier.Bronze;
        string name = args.Length > 4 ? args[4] : "A sample trophy";
        string when = args.Length > 5 ? args[5] : "2.5";
        float scale = args.Length > 6 ? float.Parse(args[6], inv) : 1f;
        (int, int, byte[])? icon = args.Length > 7 ? Rgba(args[7]) : null;
        long made = System.Diagnostics.Stopwatch.GetTimestamp();
        using var card = new Ps5Card(theme, new TrophyShown("", name, tier, icon), scale);
        if (when == "bench")
        {
            Console.WriteLine($"made in {System.Diagnostics.Stopwatch.GetElapsedTime(made).TotalMilliseconds:0} ms");
            var times = new List<double>();
            for (double t = 0; t < card.Seconds; t += 0.015)
            {
                long start = System.Diagnostics.Stopwatch.GetTimestamp();
                card.Frame(t, out _);
                times.Add(System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            }
            Console.WriteLine($"{times.Count} frames: average {times.Average():0.00} ms, slowest {times.Max():0.00} ms");
            return 0;
        }
        var frame = card.Frame(double.Parse(when, inv), out byte alpha);
        using var page = new System.Drawing.Bitmap((int)Math.Round(805 * scale), (int)Math.Round(230 * scale));
        using (var g = System.Drawing.Graphics.FromImage(page))
        using (var faded = new System.Drawing.Imaging.ImageAttributes())
        {
            g.Clear(System.Drawing.Color.FromArgb(18, 18, 18));
            faded.SetColorMatrix(new System.Drawing.Imaging.ColorMatrix { Matrix33 = alpha / 255f });
            int at = (int)Math.Round(57.5 * scale);
            g.DrawImage(frame, new System.Drawing.Rectangle(at, at, frame.Width, frame.Height), 0, 0, frame.Width, frame.Height, System.Drawing.GraphicsUnit.Pixel, faded);
        }
        page.Save(args[1], System.Drawing.Imaging.ImageFormat.Png);
        return 0;
    }

    /// <summary>
    /// The measures and the self-tests that run an engine or write settings: only with a data folder of their own
    /// (KAIROS_DATA, as tools\check-all.ps1 gives each), never on the installed Kairos's settings, clips and replay.
    /// </summary>
    internal static bool NeedsOwnData(string mode) => mode is "--perf" or "--selftest" or "--selftest-host" or "--selftest-record"
        or "--selftest-screenshot" or "--selftest-disk-rebuild" or "--selftest-scene" or "--selftest-process-audio" or "--selftest-exclude-audio"
        or "--selftest-reload" or "--selftest-blackbox" or "--selftest-crash";

    /// <summary>
    /// Plays the end of a clip in the share panel's player, off screen and silent (it plays silence, the volume is left
    /// alone), and checks it kept time with the pictures shown (exit 0).
    /// </summary>
    /// <param name="start">Where the cut starts (seconds); none = near the end of the clip.</param>
    static int SelfTestPreview(string? clip, double seconds, double? start = null, int track = 0)
    {
        if (clip == null || !File.Exists(clip))
        {
            Console.WriteLine("usage: --selftest-preview <clip.mp4> [seconds]");
            return 2;
        }
        var info = Engine.Share.ClipTranscoder.Probe(clip);
        seconds = Math.Min(seconds, info.Duration);
        double from = start is { } s0 ? Math.Clamp(s0, 0, Math.Max(0, info.Duration - seconds)) : Math.Max(0, info.Duration - seconds - 0.5), to = from + seconds;
        string result = "running";
        double last = from;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        using var player = new Ui.PreviewPlayer(clip, from, to, Ui.ShareViewModel.PreviewPixels,
            (int)Math.Round(Ui.ShareViewModel.PreviewPixels * info.Height / (double)info.Width) & ~1, mute: true,
            t => last = t, failure => result = failure ?? "ended", mix: track > 0 ? new Engine.Share.TrackMix([track], [1.0]) : null);
        // Ticks stand in for screen refreshes: a precise timer, or Windows stretches each 4 ms sleep to 15.6 ms.
        timeBeginPeriod(1);
        while (result == "running" && watch.Elapsed.TotalSeconds < seconds + 5)
        {
            player.Tick();
            Thread.Sleep(4);
        }
        timeEndPeriod(1);
        double took = watch.Elapsed.TotalSeconds;
        double expected = seconds * info.Fps;
        Console.WriteLine($"preview: {result} after {took:F2}s for {seconds:F1}s of {info.VideoCodec} {info.Width}x{info.Height}, " +
            $"shown {player.Shown}/{expected:F0}, skipped {player.Skipped} ({player.SkipReasons}), reached {last - from:F2}s");
        Console.WriteLine($"preview: from {from:F1}s, sound track {player.HasAudio}, sound {player.SoundSeconds:F2}s peak {player.SoundPeak}, " +
            $"longest wait between pictures {player.LongestGapMs:F0} ms, waits over 50 ms {player.LongGaps}");
        return result == "ended" && Math.Abs(took - seconds) < 0.6 && player.Shown >= expected * 0.9 ? 0 : 1;
    }

    /// <summary>
    /// --selftest-share &lt;clip&gt; [short side, 2160 = 4K] [--mb N]: Copy's conversion of the clip's last 30 s (10 s at a
    /// given size), or with --mb the whole clip made to fit N MB (Discord's sizes), with the FFmpeg next to Kairos into
    /// the temp folder; prints the result. Nothing is copied, opened or shown. Checks that a packaged build can share.
    /// </summary>
    static int SelfTestShare(string[] args)
    {
        string? clip = args.Length > 1 ? args[1] : null;
        int? shortSide = args.Length > 2 && int.TryParse(args[2], out int s) ? s : null;
        int mbAt = Array.IndexOf(args, "--mb");
        int mb = mbAt > 0 && mbAt + 1 < args.Length && int.TryParse(args[mbAt + 1], out int m) ? m : 0;
        if (clip == null || !File.Exists(clip))
        {
            Console.WriteLine("usage: --selftest-share <clip.mp4> [short side, e.g. 2160] [--mb 10]");
            return 2;
        }
        var info = Engine.Share.ClipTranscoder.Probe(clip);
        var spec = Engine.Share.SharePlanner.CopySpec(mb);
        double end = info.Duration, start = mb > 0 ? 0 : Math.Max(0, end - (shortSide == null ? 30 : 10));
        int side = shortSide ?? Engine.Share.SharePlanner.DefaultSize(spec, end - start, info.Width, info.Height, info.Fps, info.AudioBitrate, false).ShortSide;
        var plan = Engine.Share.SharePlanner.Plan(spec, start, end - start, info.Width, info.Height, info.Fps, info.AudioBitrate,
            vertical: false, cropPosition: 0.5, shortSide: side);
        string target = Path.Combine(Path.GetTempPath(), "kairos-selftest-share.mp4");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = Engine.Share.ClipTranscoder.Transcode(clip, target, plan, spec.MaxBytes, null, CancellationToken.None);
        var output = Engine.Share.ClipTranscoder.Probe(target);
        Console.WriteLine($"share: {info.VideoCodec} {info.Width}x{info.Height} -> {output.VideoCodec}/{output.AudioCodec} " +
            $"{output.Width}x{output.Height} {output.Duration:F1}s {result.Bytes / 1e6:F1} MB via {result.Encoder} in {watch.Elapsed.TotalSeconds:F1}s, " +
            $"{result.Passes} pass(es), cpu {System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime.TotalSeconds:F1} s");
        File.Delete(target);
        if (mb > 0)
            Console.WriteLine($"share: {result.Bytes / 1e6:F1} MB <= {mb:F1} MB: {result.Bytes <= spec.MaxBytes}, sound {output.AudioBitrate / 1000} kb/s");
        bool ok = output.VideoCodec == "h264" && output.AudioCodec is "aac" or null && result.Bytes <= spec.MaxBytes;
        return ok ? 0 : 1;
    }

    [System.Runtime.InteropServices.DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint milliseconds);
    [System.Runtime.InteropServices.DllImport("winmm.dll")] static extern uint timeEndPeriod(uint milliseconds);

    /// <summary>
    /// Reads which sites are signed in, in Kairos's real site profile, with an invisible browser. Read only: it prints
    /// true/false per site, never a cookie, and changes nothing.
    /// </summary>
    static int SelfTestAccounts()
    {
        if (!Ui.ShareSites.Available)
        {
            Console.WriteLine("accounts: WebView2 not installed");
            return 1;
        }
        string result = "timed out";
        var thread = new Thread(() =>
        {
            var window = Ui.WindowPlacement.OffScreen(new System.Windows.Window { Width = 300, Height = 200, WindowStyle = System.Windows.WindowStyle.None });
            window.Loaded += async (_, _) =>
            {
                try
                {
                    var host = new System.Windows.Interop.WindowInteropHelper(window).Handle;
                    var state = await Ui.ShareSites.SignedIn(host);
                    result = string.Join(" ", state.Select(p => $"{p.Key}:{(p.Value ? "signed in" : "signed out")}"));
                    // Kept as the Connections page keeps it, and read back as the page shows it before checking.
                    Ui.ShareSites.Remember(state);
                    var known = Ui.ShareSites.LastKnown();
                    bool same = known != null && state.All(p => known.TryGetValue(p.Key, out bool on) && on == p.Value);
                    result += same ? ", remembered" : ", NOT remembered";
                }
                catch (Exception e)
                {
                    result = e.GetType().Name + ": " + e.Message;
                }
                window.Close();
            };
            window.Closed += (_, _) => System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvokeShutdown(System.Windows.Threading.DispatcherPriority.Background);
            window.Show();
            System.Windows.Threading.Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join(TimeSpan.FromSeconds(30));
        Console.WriteLine("accounts: " + result);
        return result.EndsWith(", remembered") ? 0 : 1;
    }

    /// <summary>
    /// Publishes a clip on hidden local pages shaped like X, TikTok and Instagram (no network, nothing on screen,
    /// throwaway browser profiles). Checks that a packaged build has a working WebView2 and publishing steps.
    /// </summary>
    static int SelfTestShareSite(string? clip)
    {
        if (clip == null || !File.Exists(clip))
        {
            Console.WriteLine("usage: --selftest-share-site <clip.mp4>");
            return 2;
        }
        int failures = 0;
        foreach (string mode in new[] { "x", "tiktok", "instagram", "youtube", "login", "stuck", "check" })
        {
            string data = Path.Combine(Path.GetTempPath(), "kairos-selftest-webview-" + mode);
            string? problem = Ui.PublishRunner.SelfTest(mode, Path.GetFullPath(clip), "Kairos #gaming", data);
            try { Directory.Delete(data, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            Console.WriteLine($"publish {mode}: {problem ?? "ok"}");
            if (problem != null)
                failures++;
        }
        return failures;
    }

    /// <summary>
    /// Kairos.exe --selftest-picture-look &lt;picture&gt; &lt;out.png&gt;: saves the picture with the Vivid look as the editor
    /// does, nothing shown. Checks that FFmpeg loads by itself when a picture is the first thing edited.
    /// </summary>
    static int SelfTestPictureLook(string[] args)
    {
        if (args.Length < 3 || !File.Exists(args[1]))
        {
            Console.WriteLine("usage: --selftest-picture-look <picture> <out.png>");
            return 2;
        }
        try
        {
            var p = Engine.Edit.EditProject.For(args[1], 0) with { Look = Engine.Edit.ColourLook.Vivid, LookStrength = 1 };
            Ui.Edit.PictureComposer.Save(args[1], p, args[2]);
            Console.WriteLine("picture look: saved");
            return 0;
        }
        catch (Exception e)
        {
            Console.WriteLine("picture look: " + e.Message);
            return 1;
        }
    }

    /// <summary>
    /// The tray menu for <paramref name="state"/> drawn into <paramref name="png"/> through the menu's own code (no tray icon is
    /// made), with Kairos's default keys, and every state's tooltip printed.
    /// </summary>
    static int RenderTray(string png, TrayState state)
    {
        var keys = new Settings.HotkeySettings().ByAction().Where(k => k.Key.Length > 0).ToDictionary(k => k.Id, k => k.Key);
        bool recording = state == TrayState.Recording;
        using var menu = TrayController.Menu(null, quickEnabled: false, 30, paused: state == TrayState.Paused, recording, canUndo: true,
            canShare: true, recordingPaused: false, lastIsShot: false, update: null, keys);
        menu.CreateControl();
        menu.PerformLayout();
        var size = menu.GetPreferredSize(System.Drawing.Size.Empty);
        menu.Size = size;
        menu.PerformLayout();
        using (var picture = new System.Drawing.Bitmap(size.Width, size.Height))
        {
            menu.DrawToBitmap(picture, new System.Drawing.Rectangle(System.Drawing.Point.Empty, size));
            picture.Save(png, System.Drawing.Imaging.ImageFormat.Png);
        }
        // The tooltips also beside the picture, in UTF-8 (a console's code page loses Arabic).
        string[] tips = [.. Enum.GetValues<TrayState>().Select(s => $"tip {s}: {TrayController.Tip(s, replayOff: false, 300, keys)}"),
            $"tip Paused (instant replay off): {TrayController.Tip(TrayState.Paused, replayOff: true, 300, keys)}"];
        File.WriteAllLines(Path.ChangeExtension(png, ".txt"), tips);
        foreach (string tip in tips)
            Console.WriteLine(tip);
        return 0;
    }

    /// <summary>Prints how the recorded Smart Save phrase varies and the thresholds that follow (no audio is played).</summary>
    static int VoiceInfo()
    {
        string dir = Path.Combine(Settings.SettingsStore.AppDataDir, "voice");
        var samples = Engine.Voice.VoicePhrase.LoadSamples(dir);
        if (samples.Count != 3)
        {
            Console.WriteLine("no phrase recorded");
            return 1;
        }
        using var models = new Engine.Voice.SpeechModels(Engine.Voice.SpeechModels.DefaultDirectory);
        var phrase = Engine.Voice.VoicePhrase.Build(models, samples);
        Console.WriteLine($"samples: {string.Join(", ", samples.Select(x => $"{x.Length / 16000.0:F2} s"))}");
        Console.WriteLine($"spread: {phrase.Spread:F3}");
        foreach (var s in Enum.GetValues<Settings.VoiceSensitivity>())
            Console.WriteLine($"{s}: {Settings.VoiceSettings.Threshold(s, phrase.Spread):F3}");
        return 0;
    }
#endif
}
