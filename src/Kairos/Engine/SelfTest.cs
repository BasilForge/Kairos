using System.Diagnostics;
using Kairos.Settings;

namespace Kairos.Engine;

/// <summary>Headless probes used from the command line during development and verification.</summary>
public static partial class SelfTest
{
    static string LogDir => Path.Combine(SettingsStore.AppDataDir, "logs");

    /// <summary>
    /// A run with a data folder of its own (KAIROS_DATA) leaves no ring file behind: each is gigabytes (a test campaign
    /// once filled the drive with them), and the next run makes its own. Never the real replay's (no KAIROS_DATA).
    /// </summary>
    public static int Tidy(int exit)
    {
        if (Environment.GetEnvironmentVariable("KAIROS_DATA") is { Length: > 0 } data)
            Replay.DiskReplayPlace.Remove(Replay.DiskReplayPlace.Folder(null, data));
        return exit;
    }

    /// <summary>
    /// Crashes this process on purpose, outside managed code, to check <see cref="App.CrashGuard"/>: "thread" (the
    /// default) on a thread of its own that no .NET code ever ran on, as libobs's threads are; "call" inside a native
    /// function called from this thread. The crash file lands in this run's own logs folder; no new engine is started
    /// ("restart": a harmless process of this self-test's own instead, which leaves started-again.txt there).
    /// </summary>
    public static int Crash(string[] args, TextWriter output)
    {
        Directory.CreateDirectory(LogDir);
        string started = Path.Combine(LogDir, "started-again.txt");
        if (args.Contains("child")) // the process a crash started ("restart"): it only says it ran
        {
            File.WriteAllText(started, "started");
            return 0;
        }
        App.CrashGuard.RestartAtOnceForTest = args.Contains("restart");
        App.CrashGuard.Arm(LogDir, () => args.Contains("restart") ? "--selftest-crash child" : null, earlyEnds: 0, ownErrorFile: true);
        output.WriteLine($"logs: {LogDir}");
        output.Flush();
        if (args.Contains("call"))
            memset((IntPtr)1, 0, 16);
        else
        {
            // strlen(1) as the thread's whole work (a start address that is no function is stopped by Windows before any handler)
            IntPtr strlen = System.Runtime.InteropServices.NativeLibrary.GetExport(System.Runtime.InteropServices.NativeLibrary.Load("msvcrt.dll"), "strlen");
            WaitForSingleObject(CreateThread(IntPtr.Zero, 0, strlen, (IntPtr)1, 0, out _), 10_000);
        }
        output.WriteLine("still running: the crash did not end the process");
        return 1;
    }

    [System.Runtime.InteropServices.DllImport("msvcrt.dll", CallingConvention = System.Runtime.InteropServices.CallingConvention.Cdecl)]
    static extern IntPtr memset(IntPtr to, int value, nuint count);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern IntPtr CreateThread(IntPtr security, nuint stack, IntPtr start, IntPtr parameter, uint flags, out uint id);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    public static int Host(TextWriter output)
    {
        ObsHost.Start(AppContext.BaseDirectory, SettingsStore.AppDataDir, LogDir, new VideoConfig(1920, 1080, 1920, 1080, 30));
        ObsHost.LoadLater(); // the self-tests try every encoder
        try
        {
            output.WriteLine($"log: {ObsLog.CurrentPath}");
            output.WriteLine($"failed modules: {string.Join(", ", ObsHost.FailedModules)}");
            output.WriteLine(GpuMemory.Read() is { } memory ? App.LogLines.GpuMemory(memory.Used, memory.Budget, memory.InSystem) : "gpu memory: unknown");
            output.WriteLine("encoders: " + string.Join(", ", ObsHost.EncoderIds()));
            foreach (var m in ObsHost.Monitors())
                output.WriteLine($"monitor: {m.Width}x{m.Height} primary={m.Primary} dxgi={ObsHost.ProbeDxgi(App.Displays.Monitor(App.Displays.For(m.Id)?.Device))} {m.Name}");
            output.WriteLine($"mic devices: {ObsHost.ListProperty("wasapi_input_capture", "device_id").Count}");
            foreach (var (name, value) in ObsHost.Cameras())
            {
                var (_, sizes, mjpeg, rates) = ObsHost.Camera(value);
                output.WriteLine($"camera: {name}: {string.Join(" ", sizes)} -> " +
                    string.Join(" ", CameraMath.SizeLadder(sizes).Select(s => s == null ? "its own default" : mjpeg.Contains(s) ? s + " (MJPEG)" : s)) +
                    $" at {string.Join("/", rates)} fps");
            }
            foreach (var (name, value) in ObsHost.ListProperty("window_capture", "window"))
                output.WriteLine($"window: {name} => {value}");
            return ObsHost.FailedModules.Count == 0 ? 0 : 1;
        }
        finally
        {
            ObsHost.Shutdown();
        }
    }

    /// <summary>
    /// The replay on the disk through quick rebuilds (settings saved again and again): each new pipeline opens the ring
    /// the last one is still closing, and must stay on the disk, its buffer running.
    /// </summary>
    public static int DiskRebuild(TextWriter output)
    {
        var s = new AppSettings();
        s.Output.Folder = Path.Combine(Path.GetTempPath(), "kairos-selftest-rebuild");
        s.Replay.OnDisk = true;
        s.Normalize();
        ObsHost.Start(AppContext.BaseDirectory, SettingsStore.AppDataDir, LogDir, new VideoConfig(1920, 1080, 1920, 1080, 60));
        int onDisk = 0, rounds = 8;
        for (int i = 0; i < rounds; i++)
        {
            var pipeline = new CapturePipeline(s);
            try
            {
                pipeline.Build();
                pipeline.SetBufferActive(true);
                Thread.Sleep(i % 2 == 0 ? 1500 : 300); // sometimes at once, as a user clicking through settings
                bool ok = pipeline.ReplayOnDisk && pipeline.BufferActive;
                output.WriteLine($"rebuild {i + 1}: on the disk {pipeline.ReplayOnDisk}, running {pipeline.BufferActive}");
                if (ok)
                    onDisk++;
            }
            finally
            {
                pipeline.Dispose();
            }
        }
        ObsHost.Shutdown();
        output.WriteLine(onDisk == rounds ? "disk rebuild ok" : $"disk rebuild: FAIL {rounds - onDisk} of {rounds} not on the disk");
        return onDisk == rounds ? 0 : 1;
    }

#if DEV_TOOLS
    /// <summary>
    /// The black box: a replay on the disk recorded 18 s with a game "in front", left as the restart after a lost graphics
    /// card leaves it, then taken and recovered as a new start does: a clip of about the replay's 15 s with every track,
    /// and nothing left of the old ring.
    /// </summary>
    public static int BlackBox(TextWriter output)
    {
        var s = new AppSettings();
        s.Output.Folder = Path.Combine(Path.GetTempPath(), "kairos-selftest-blackbox");
        s.Replay.OnDisk = true;
        s.Replay.Seconds = 15;
        s.Normalize();
        ObsHost.Start(AppContext.BaseDirectory, SettingsStore.AppDataDir, LogDir, new VideoConfig(1920, 1080, 1920, 1080, 60));
        string? folder;
        int tracks;
        var pipeline = new CapturePipeline(s);
        try
        {
            pipeline.Build();
            pipeline.SetBufferActive(true);
            folder = pipeline.DiskFolder;
            tracks = pipeline.TrackNames.Count;
            Replay.RingRecovery.NoteGame("Test game");
            for (int i = 0; i < 18; i++)
            {
                Replay.RingRecovery.GameInFront(DateTime.UtcNow);
                Thread.Sleep(1000);
            }
            Replay.ReplayRing.KeepLeftovers = true;
        }
        finally
        {
            pipeline.Dispose();
            ObsHost.Shutdown();
            Replay.ReplayRing.KeepLeftovers = false;
        }
        if (folder == null)
        {
            output.WriteLine("blackbox: FAIL the replay was not on the disk");
            return 1;
        }
        string? recover = Replay.RingRecovery.TakeLeftovers(folder);
        var clip = recover == null ? null : Replay.RingRecovery.Recover(recover, s.Output.Folder, perAppFolders: true);
        if (clip == null)
        {
            output.WriteLine($"blackbox: FAIL nothing recovered (taken: {recover != null})");
            return 1;
        }
        var info = Share.ClipTranscoder.Probe(clip.Path);
        bool ok = info.Duration is > 10 and < 17 && info.AudioStreams == tracks && clip.Game == "Test game" && !Directory.Exists(recover)
                  && clip.Path.StartsWith(Path.Combine(s.Output.Folder, "Test game"), StringComparison.OrdinalIgnoreCase);
        output.WriteLine($"blackbox: recovered {info.Duration:F1} s ({clip.Seconds:F1} s said), {info.AudioStreams} of {tracks} sound tracks, " +
                         $"{info.VideoCodec} {info.Width}x{info.Height}, game {clip.Game}, leftovers gone {!Directory.Exists(recover)}");
        Directory.Delete(s.Output.Folder, recursive: true);
        output.WriteLine(ok ? "blackbox ok" : "blackbox: FAIL");
        return ok ? 0 : 1;
    }
#endif

    /// <summary>
    /// A screenshot as the engine takes it (the screen capture alone, <see cref="CapturePipeline.ShotSource"/>): the PNG
    /// must have the screen's size and its real content, and a second press while the first is under way must be ignored.
    /// Into the temp folder (deleted); nothing shows or plays.
    /// </summary>
    public static int Screenshot(TextWriter output)
    {
        var s = new AppSettings();
        s.Output.Folder = Path.Combine(Path.GetTempPath(), "kairos-selftest-shot");
        s.Normalize();
        ObsHost.Start(AppContext.BaseDirectory, SettingsStore.AppDataDir, LogDir, new VideoConfig(1920, 1080, 1920, 1080, 30));
        ObsHost.LoadLater(); // the self-tests try every encoder
        var pipeline = new CapturePipeline(s);
        try
        {
            pipeline.Build();
            Thread.Sleep(1000);
            var (w, h) = pipeline.Base;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var (source, mayWarm) = pipeline.ShotSource();
            var first = ScreenshotGrabber.GrabSource(source, mayWarm, TimeSpan.FromSeconds(2));
            var second = ScreenshotGrabber.GrabSource(source, mayWarm, TimeSpan.FromSeconds(2));
            var frame = first.GetAwaiter().GetResult();
            long grabMs = clock.ElapsedMilliseconds;
            bool secondIgnored = second.IsCompleted && second.Result == null;
            if (frame == null)
            {
                output.WriteLine("screenshot: FAIL no frame");
                return 2;
            }
            clock.Restart();
            string path = ScreenshotWriter.Write(ClipOrganizer.TargetPath(s.Output.Folder, "Desktop", DateTime.Now, true, ".png"), frame);
            long writeMs = clock.ElapsedMilliseconds;
            int colours;
            (int W, int H) size;
            double same, flipped, swapped;
            using (var png = new System.Drawing.Bitmap(path))
            {
                size = (png.Width, png.Height);
                colours = SampledColours(png);
                // The same monitor copied by Windows: the picture must match it, not its upside-down or its red/blue swap.
                using var screen = new System.Drawing.Bitmap(png.Width, png.Height);
                var bounds = System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
                using (var g = System.Drawing.Graphics.FromImage(screen))
                    g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, screen.Size);
                (same, flipped, swapped) = Compare(png, screen);
            }
            // The shot above came with nothing recording (the screen made to show for it); the black check reads the canvas,
            // there only while something records.
            bool letGo = !pipeline.PictureAttached && !pipeline.ScreenCopied;
            pipeline.SetBufferActive(true);
            // The black check's small look, with Automatic and with Windows Graphics Capture (switched with no rebuild).
            bool? Black() => ScreenCheck.LookIsBlack(w, h).GetAwaiter().GetResult();
            bool? blackAuto = Black();
            pipeline.UseWgcForScreen(true);
            Thread.Sleep(2500);
            bool? blackWgc = Black();
            pipeline.UseWgcForScreen(false);
            Thread.Sleep(1500);
            bool? blackBack = Black();
            output.WriteLine($"screen check: black with Automatic {blackAuto}, with Windows Graphics Capture {blackWgc}, back to Automatic {blackBack}");
            bool checkOk = blackAuto == false && blackWgc == false && blackBack == false;
            var (shown, _) = pipeline.ShotSource();
            bool again = ScreenshotGrabber.GrabSource(shown, mayWarm: false, TimeSpan.FromSeconds(2)).GetAwaiter().GetResult() is { } recorded
                         && (recorded.Width, recorded.Height) == size; // while recording: the screen as it shows, nothing made to show
            output.WriteLine($"screenshot: {size.W}x{size.H} (canvas {w}x{h}), {colours} colours sampled, grab {grabMs} ms, png {writeMs} ms, " +
                             $"{new FileInfo(path).Length / 1024} KB; second press ignored {secondIgnored}; another while recording {again}; " +
                             $"the scene let go before the replay ran {letGo}");
            output.WriteLine($"screenshot vs the screen (mean difference of 32x18 blocks): as is {same:F1}, upside down {flipped:F1}, red/blue swapped {swapped:F1}");
            bool ok = size == (w, h) && colours > 1 && secondIgnored && again && letGo && same < flipped && same < swapped && same < 12 && checkOk;
            output.WriteLine(ok ? "screenshot ok" : "screenshot: FAIL");
            return ok ? 0 : 1;
        }
        catch (Exception e)
        {
            output.WriteLine($"FAIL {e.GetType().Name}: {e.Message}");
            return 4;
        }
        finally
        {
            pipeline.Dispose();
            ObsHost.Shutdown();
            try
            {
                Directory.Delete(s.Output.Folder, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>How many colours a coarse grid of the picture has: 1 for a black (or blank) canvas.</summary>
    static int SampledColours(System.Drawing.Bitmap png)
    {
        var seen = new HashSet<int>();
        for (int y = 0; y < png.Height; y += 37)
            for (int x = 0; x < png.Width; x += 41)
                seen.Add(png.GetPixel(x, y).ToArgb());
        return seen.Count;
    }

    /// <summary>
    /// What the canvas shows when the chosen capture has no picture (into the temp folder, deleted; nothing shows):
    /// window, One app whose app is not open; window-empty, One app with no app chosen. Both must record the screen.
    /// Every scene but screen-paused (the scene let go while nothing records, <see cref="PausedScene"/>) runs with the
    /// replay on, as the engine records.
    /// </summary>
    public static int Scene(string[] args, TextWriter output)
    {
        string kind = args.Length > 1 ? args[1] : "window";
        string? window = args.Length > 2 && !args[2].StartsWith("--") ? args[2] : null; // the *-game scenes: the test game
        int compare = Array.IndexOf(args, "--compare-copy") is var at and >= 0 && at + 1 < args.Length ? int.Parse(args[at + 1]) : 0;
        var s = new AppSettings();
        s.Output.Folder = Path.Combine(Path.GetTempPath(), "kairos-selftest-scene");
        switch (kind)
        {
            case "window":
                s.Capture.Mode = CaptureMode.Window;
                s.Capture.Apps = ["Kairos selftest:none:kairos-missing.exe"];
                break;
            case "window-empty":
                s.Capture.Mode = CaptureMode.Window;
                s.Capture.Apps = [];
                break;
            case "card": // a trophy's card copied into the video, over the screen
                s.Capture.Mode = CaptureMode.Screen;
                break;
            // Games and screen (games-* are the names from before 1.2, when Games was a mode of its own).
            case "screen-game":
            case "screen-paused":
            case "games-game":
            case "games-refused":
            case "screen-refused":
            case "screen-hdr":
            case "screen-hdr-8bit":
            case "screen-hdr-real":
            case "screen-hdr-8bit-real":
            case "screen-unhookable":
            case "games-unhookable":
                s.Capture.Mode = CaptureMode.Screen;
                break;
            case "apps-game":
                s.Capture.Mode = CaptureMode.Window; // the test game is the chosen app
                s.Capture.Apps = [window ?? ""];
                break;
            case "apps":
                s.Capture.Mode = CaptureMode.Window;
                s.Capture.Apps = [.. (args.Length > 2 ? args[2] : "").Split('|', StringSplitOptions.RemoveEmptyEntries)];
                break;
            default:
                output.WriteLine($"scene: FAIL unknown scene {kind}");
                return 2;
        }
        s.Normalize();
        // The refusing window and One app's test game count as sure games (three tries; hooked windowed); --unknown leaves
        // the refusing one unknown (one try). The screen-game window stays unknown: its one try hooks it.
        bool unknown = args.Contains("--unknown");
        if (kind is "games-refused" or "screen-refused" or "apps-game" && !unknown && App.WindowTarget.ExeName(window) is { } testGame)
            GameDetect.ForTest = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { testGame };
        ObsHost.Start(AppContext.BaseDirectory, SettingsStore.AppDataDir, LogDir, new VideoConfig(1920, 1080, 1920, 1080, 30));
        if (args.Contains("--hdr"))
            AsUnderHdr(s); // the scene on an HDR10 canvas, as under Windows HDR
        var pipeline = new CapturePipeline(s);
        try
        {
            pipeline.Build();
            if (pipeline.Hdr)
                output.WriteLine($"scene on an HDR10 canvas with {pipeline.Choice?.Id}");
            if (kind == "screen-paused")
                return PausedScene(pipeline, s.Output.Folder, output);
            pipeline.SetBufferActive(true); // the scene is on the canvas only while something records
            if (kind is "screen-game" or "games-game")
                return window != null ? GamesGameScene(pipeline, s.Output.Folder, output, window, compare)
                    : ScreenGameScene(pipeline, s.Output.Folder, output);
            if (kind is "games-refused" or "screen-refused")
                return GamesRefusedScene(pipeline, s.Output.Folder, output, window, unknown ? 1 : HookAttempts.MaxTries);
            if (kind.StartsWith("screen-hdr", StringComparison.Ordinal))
                return ScreenHdrScene(pipeline, output, window, tenBit: !kind.Contains("8bit"), realHdr: kind.EndsWith("-real", StringComparison.Ordinal));
            if (kind is "screen-unhookable" or "games-unhookable")
                return UnhookableScene(pipeline, s.Output.Folder, output);
            if (kind == "apps-game")
                return AppsGameScene(pipeline, s.Output.Folder, output, window, compare);
            if (kind == "apps")
                return AppsScene(pipeline, s.Capture.Apps, s.Output.Folder, output);
            if (kind == "card")
                return CardScene(pipeline, output);
            string expected = kind == "window" ? "status.captureGone" : "status.captureNoApp";
            Thread.Sleep(1000);
            int first = CanvasColours(pipeline, s.Output.Folder); // before any check: never black at the start
            for (int i = 0; i < 3; i++)
            {
                Thread.Sleep(1000);
                pipeline.WatchWindow(); // the engine's once-a-second look
            }
            int colours = CanvasColours(pipeline, s.Output.Folder);
            string? notice = pipeline.CaptureNotice;
            output.WriteLine($"scene {kind}: {first} colours at the start, {colours} after the checks, notice {notice ?? "none"}");
            string? why = first <= 1 ? "black at the start" : colours <= 1 ? "the canvas is one colour (black)"
                : notice != expected ? $"notice {notice ?? "none"}, expected {expected}" : null;
            output.WriteLine(why == null ? "scene ok" : $"scene: FAIL {why}");
            return why == null ? 0 : 1;
        }
        catch (Exception e)
        {
            output.WriteLine($"FAIL {e.GetType().Name}: {e.Message}");
            return 4;
        }
        finally
        {
            pipeline.Dispose();
            var leaked = ObsHost.AliveSources();
            output.WriteLine($"leaked sources after teardown: {(leaked.Count == 0 ? "none" : string.Join(", ", leaked))}");
            ObsHost.Shutdown();
            try
            {
                Directory.Delete(s.Output.Folder, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>
    /// Games and screen with a game in front that gives no picture (a window that does not exist): the screen is copied
    /// before, with and after it, and nothing is hooked. A real game window is <see cref="GamesGameScene"/>.
    /// </summary>
    static int ScreenGameScene(CapturePipeline pipeline, string folder, TextWriter output)
    {
        var game = new App.FullscreenApp("Kairos test game:KairosTestGame:kairos-test-game.exe", GamePid(null), "kairos-test-game",
            pipeline.CaptureDevice ?? "");
        Thread.Sleep(1000);
        bool copiedAlone = pipeline.ScreenCopied;
        for (int i = 0; i < 10; i++)
        {
            pipeline.WatchGame(game); // the engine's once-a-second look with the game in front
            Thread.Sleep(1000);
        }
        int colours = CanvasColours(pipeline, folder);
        bool copiedNoPicture = pipeline.ScreenCopied, hooked = pipeline.GameHooked;
        pipeline.WatchGame(null);
        Thread.Sleep(1000);
        output.WriteLine($"scene screen-game: {colours} colours, the game hooked {hooked}, the screen copied before the game {copiedAlone}, " +
                         $"with it {copiedNoPicture}, after it {pipeline.ScreenCopied}");
        string? why = colours <= 1 ? "the canvas is black"
            : !copiedAlone ? "no game: the screen is not copied"
            : hooked ? "a game that gives no picture is hooked"
            : !copiedNoPicture ? "a game that gives no picture: the screen is not copied"
            : !pipeline.ScreenCopied ? "no game in front: the screen is not copied" : null;
        output.WriteLine(why == null ? "scene ok" : $"scene: FAIL {why}");
        return why == null ? 0 : 1;
    }

    /// <summary>
    /// Apps with two chosen windows ("a|b", from tools/check-all.ps1: a test pattern and a plain red picture, parked
    /// off-screen): the one in front is recorded, and another app in front keeps the last one.
    /// </summary>
    static int AppsScene(CapturePipeline pipeline, IReadOnlyList<string> apps, string folder, TextWriter output)
    {
        if (apps.Count < 2)
        {
            output.WriteLine("scene: FAIL two apps needed");
            return 2;
        }
        string a = apps[0], b = apps[1];
        string Watch(string? front)
        {
            for (int i = 0; i < 3; i++)
            {
                pipeline.WatchWindow(null, front);
                Thread.Sleep(1000);
            }
            return pipeline.CapturedWindow ?? "";
        }
        string Exe(string w) => App.WindowTarget.AppKey(w);
        string onB = Watch(Exe(b));
        int coloursB = CanvasColours(pipeline, folder);
        string onA = Watch(Exe(a));
        int coloursA = CanvasColours(pipeline, folder);
        string stays = Watch("explorer");
        string? notice = pipeline.CaptureNotice;
        output.WriteLine($"scene apps: {Exe(b)} in front -> {Exe(onB)} ({coloursB} colours), {Exe(a)} in front -> {Exe(onA)} ({coloursA} colours), " +
                         $"another app in front -> {Exe(stays)}, notice {notice ?? "none"}");
        string? why = onB != b ? $"{Exe(b)} in front was not recorded"
            : onA != a ? $"{Exe(a)} in front was not recorded"
            : stays != a ? "another app in front changed what is recorded"
            : notice != null ? $"notice {notice}: the window gave no picture"
            : coloursA <= coloursB ? "the picture did not follow the app" : null;
        output.WriteLine(why == null ? "scene ok" : $"scene: FAIL {why}");
        return why == null ? 0 : 1;
    }

    /// <summary>
    /// Full screen with nothing recording (the replay paused, or waiting for a game): the scene is let go, so the screen
    /// is not copied. The replay on copies it again (no black canvas), off lets it go within a second; a full recording
    /// alone takes it again, and its stop lets it go.
    /// </summary>
    static int PausedScene(CapturePipeline pipeline, string folder, TextWriter output)
    {
        static bool Within(Func<bool> holds)
        {
            for (int i = 0; i < 40 && !holds(); i++)
                Thread.Sleep(25);
            return holds();
        }
        Thread.Sleep(1000);
        bool letGoAtFirst = !pipeline.PictureAttached && !pipeline.ScreenCopied;
        bool started = pipeline.SetBufferActive(true);
        bool copied = Within(() => pipeline.ScreenCopied);
        Thread.Sleep(500);
        int colours = CanvasColours(pipeline, folder);
        // K4's live preview while it records: the canvas small, taken from the tap, with light in it, and live.
        var (pw, ph) = App.PreviewWire.Size(pipeline.Base.W, pipeline.Base.H);
        ScreenshotFrame? back = null;
        int previewRate = 0;
        PreviewTap.Open();
        try
        {
            PreviewTap.Want((pw, ph, pipeline.Base.W, pipeline.Base.H));
            long seen = 0;
            byte[]? buffer = null, rateBuffer = null;
            Within(() => (back ??= PreviewTap.Take(ref seen, ref buffer)) != null);
            // Live: the pictures that come in one second, as the pipe would take them.
            var second = System.Diagnostics.Stopwatch.StartNew();
            while (second.ElapsedMilliseconds < 1000)
            {
                if (PreviewTap.Take(ref seen, ref rateBuffer) != null)
                    previewRate++;
                Thread.Sleep(5);
            }
        }
        finally
        {
            PreviewTap.Close();
        }
        double previewLit = back == null ? 0 : ScreenCheck.LitShare(back);
        // The same picture shared on the card, opened on another device as the Status page does: pictures handed over in a second.
        int cardRate = 0;
        string? cardWhy = null;
        PreviewShare.Open();
        try
        {
            var (cw, ch) = App.PreviewWire.Size(pipeline.Base.W, pipeline.Base.H, PreviewShare.MaxWidth, PreviewShare.MaxHeight);
            PreviewShare.Want((cw, ch, pipeline.Base.W, pipeline.Base.H));
            (int Width, int Height, uint Handle)? shared = null;
            Within(() => (shared ??= PreviewShare.Shared) != null || PreviewShare.Refused);
            using var gpu = Gpu.GpuDevice.Acquire();
            if (shared is not { } s || gpu == null)
                cardWhy = PreviewShare.Refused ? "the card would not share it" : gpu == null ? "no device to open it on" : "no shared texture";
            else
            {
                using var picture = Gpu.SharedPicture.Open(gpu, s.Width, s.Height, s.Handle);
                using var copy = Gpu.FrameTexture.Bgra(gpu, s.Width, s.Height);
                var second = System.Diagnostics.Stopwatch.StartNew();
                while (second.ElapsedMilliseconds < 1000)
                {
                    if (picture.TakeInto(copy))
                        cardRate++;
                    Thread.Sleep(2);
                }
            }
        }
        catch (Exception e)
        {
            cardWhy = e.GetType().Name + ": " + e.Message;
        }
        finally
        {
            PreviewShare.Close();
        }
        pipeline.SetBufferActive(false);
        bool letGo = Within(() => !pipeline.ScreenCopied);
        bool previewNone = !pipeline.PictureAttached; // the preview's rule: let go, it sends none (and never attaches)
        bool recording = pipeline.ToggleRecording(Path.Combine(folder, "paused.mp4"));
        bool copiedRecording = Within(() => pipeline.ScreenCopied);
        pipeline.ToggleRecording();
        bool letGoAfter = Within(() => !pipeline.ScreenCopied);
        output.WriteLine($"scene screen-paused: let go at first {letGoAtFirst}; replay on: copied {copied} ({colours} colours), preview {back?.Width}x{back?.Height} lit {previewLit:P0} at {previewRate}/s, on the card at {cardRate}/s{(cardWhy == null ? "" : $" ({cardWhy})")}; " +
                         $"off: let go {letGo}, no preview {previewNone}; a recording alone: copied {copiedRecording}; stopped: let go {letGoAfter}");
        string? why = !letGoAtFirst ? "built with nothing recording, the screen is copied"
            : !started || !copied ? $"the replay on, the screen is not copied ({pipeline.LastError})"
            : colours <= 1 ? "the replay on, the canvas is black"
            : back == null || back.Width != pw || ScreenCheck.IsBlack(previewLit) ? "the replay on, no live preview picture"
            : previewRate < PreviewTap.Rate * 2 / 3 ? $"the live preview is not live ({previewRate} pictures a second)"
            : cardWhy != null || cardRate < 40 ? $"the live preview on the card is not live ({cardRate} pictures a second{(cardWhy == null ? "" : ", " + cardWhy)})"
            : !previewNone ? "the replay off, the scene is still attached (a preview would show it)"
            : !letGo ? "the replay off, the screen is still copied"
            : !recording || !copiedRecording ? "a recording alone, the screen is not copied"
            : !letGoAfter ? "the recording stopped, the screen is still copied" : null;
        output.WriteLine(why == null ? "scene ok" : $"scene: FAIL {why}");
        return why == null ? 0 : 1;
    }

    /// <summary>
    /// A card shown on a 1920x1080 screen in its top-right corner (left half magenta, right half see-through) is in the
    /// video at the same place, its clear half showing the screen under it, half seen at half opacity, and gone once hidden.
    /// Only three pixels of the canvas are read; no picture is kept.
    /// </summary>
    static int CardScene(CapturePipeline pipeline, TextWriter output)
    {
        var (w, h) = pipeline.Base;
        using var card = new System.Drawing.Bitmap(200, 100, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = System.Drawing.Graphics.FromImage(card))
            g.FillRectangle(System.Drawing.Brushes.Magenta, 0, 0, 100, 100);
        var monitor = new System.Drawing.Rectangle(0, 0, w, h);
        var onScreen = new System.Drawing.Rectangle(w - 220, 20, 200, 100);
        (int R, int G, int B) Pixel(int x, int y)
        {
            Thread.Sleep(400);
            var frame = ScreenshotGrabber.Grab(w, h, TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
            if (frame == null)
                return (-1, -1, -1);
            int i = (y * frame.Width + x) * 4;
            return (frame.Bgra[i + 2], frame.Bgra[i + 1], frame.Bgra[i]);
        }
        static bool Magenta((int R, int G, int B) c) => c.R > 220 && c.G < 40 && c.B > 220;
        Thread.Sleep(1000);
        var under = Pixel(w - 170, 70);
        pipeline.ShowCard(card, onScreen, 255, monitor);
        var full = Pixel(w - 170, 70);
        var clear = Pixel(w - 70, 70);
        pipeline.ShowCard(card, onScreen, 128, monitor);
        var half = Pixel(w - 170, 70);
        pipeline.HideCard();
        var gone = Pixel(w - 170, 70);
        output.WriteLine($"scene card: under {under}, shown {full}, its clear half {clear}, at half {half}, hidden {gone}");
        bool between = half.G < under.G - 30 || half.R + half.B > under.R + under.B + 60; // nearer magenta than the screen under it
        string? why = full.R < 0 ? "no picture of the canvas"
            : Magenta(under) ? "the screen under the card is magenta: nothing to tell it from"
            : !Magenta(full) ? "the card is not in the video"
            : Magenta(clear) ? "the card's clear half is drawn"
            : Magenta(half) || !between ? "the card's opacity is not kept"
            : Magenta(gone) ? "the card stays after it is hidden" : null;
        output.WriteLine(why == null ? "scene ok" : $"scene: FAIL {why}");
        return why == null ? 0 : 1;
    }

    /// <summary>A picture of the canvas now, as a screenshot takes it, and its <see cref="SampledColours"/>; 0 without one.</summary>
    static int CanvasColours(CapturePipeline pipeline, string folder)
    {
        var (w, h) = pipeline.Base;
        var frame = ScreenshotGrabber.Grab(w, h, TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
        if (frame == null)
            return 0;
        string path = ScreenshotWriter.Write(ClipOrganizer.TargetPath(folder, "Desktop", DateTime.Now, true, ".png"), frame);
        using var png = new System.Drawing.Bitmap(path);
        return SampledColours(png);
    }

    /// <summary>Mean colour difference of 32x18 block averages: as is, upside down, and with red and blue swapped.</summary>
    static (double Same, double Flipped, double Swapped) Compare(System.Drawing.Bitmap a, System.Drawing.Bitmap b)
    {
        const int Cols = 32, Rows = 18;
        static (double R, double G, double B)[,] Blocks(System.Drawing.Bitmap bmp)
        {
            var sums = new (double R, double G, double B)[Cols, Rows];
            for (int y = 0; y < bmp.Height; y += 4)
                for (int x = 0; x < bmp.Width; x += 4)
                {
                    var c = bmp.GetPixel(x, y);
                    int bx = x * Cols / bmp.Width, by = y * Rows / bmp.Height;
                    var s = sums[bx, by];
                    sums[bx, by] = (s.R + c.R, s.G + c.G, s.B + c.B);
                }
            double n = (bmp.Width / 4.0 / Cols) * (bmp.Height / 4.0 / Rows);
            for (int i = 0; i < Cols; i++)
                for (int j = 0; j < Rows; j++)
                    sums[i, j] = (sums[i, j].R / n, sums[i, j].G / n, sums[i, j].B / n);
            return sums;
        }
        var pa = Blocks(a);
        var pb = Blocks(b);
        double same = 0, flipped = 0, swapped = 0;
        for (int i = 0; i < Cols; i++)
            for (int j = 0; j < Rows; j++)
            {
                var x = pa[i, j];
                var y = pb[i, j];
                var f = pb[i, Rows - 1 - j];
                same += Math.Abs(x.R - y.R) + Math.Abs(x.G - y.G) + Math.Abs(x.B - y.B);
                flipped += Math.Abs(x.R - f.R) + Math.Abs(x.G - f.G) + Math.Abs(x.B - f.B);
                swapped += Math.Abs(x.R - y.B) + Math.Abs(x.G - y.G) + Math.Abs(x.B - y.R);
            }
        double count = Cols * Rows * 3;
        return (same / count, flipped / count, swapped / count);
    }

    /// <summary>
    /// A full recording paused in the middle while the replay buffer runs (they share the encoders): 3 s, a 1 s pause,
    /// 2 s. The file must be one 5 s video, the clock must leave the pause out, and the buffer must still save afterwards.
    /// Screen capture into the temp folder: nothing shows, nothing plays, and the files are deleted.
    /// </summary>
    public static int Recording(TextWriter output)
    {
        var s = new AppSettings();
        s.Output.Folder = Path.Combine(Path.GetTempPath(), "kairos-selftest-record");
        s.Normalize();
        ObsHost.Start(AppContext.BaseDirectory, SettingsStore.AppDataDir, LogDir, new VideoConfig(1920, 1080, 1920, 1080, 30));
        ObsHost.LoadLater(); // the self-tests try every encoder
        var pipeline = new CapturePipeline(s);
        try
        {
            pipeline.Build();
            string? path = null;
            double clockSeconds = 0;
            using var stopped = new SemaphoreSlim(0);
            pipeline.RecordingStopped += (p, secs, _) => { path = p; clockSeconds = secs; stopped.Release(); };
            string? clip = null;
            using var saved = new SemaphoreSlim(0);
            pipeline.ReplaySaved += (p, _, _) => { clip = p; saved.Release(); };

            string target = ClipOrganizer.TargetPath(s.Output.Folder, "Desktop", DateTime.Now, perAppFolders: true);
            if (!pipeline.SetBufferActive(true) || !pipeline.ToggleRecording(target))
            {
                output.WriteLine($"FAIL start: {pipeline.LastError}");
                return 2;
            }
            Thread.Sleep(3000);
            bool paused = pipeline.TogglePauseRecording() && pipeline.RecordingPaused;
            double atPause = pipeline.GetStatus().RecordingSeconds;
            Thread.Sleep(1000);
            double afterPause = pipeline.GetStatus().RecordingSeconds;
            bool resumed = pipeline.TogglePauseRecording() && !pipeline.RecordingPaused;
            Thread.Sleep(2000);
            long bytes = pipeline.GetStatus().RecordingBytes;
            pipeline.ToggleRecording();
            stopped.Wait(TimeSpan.FromSeconds(15));

            double fileSeconds = path != null && File.Exists(path) ? Share.ClipTranscoder.Probe(path).Duration : 0;
            bool bufferSaves = pipeline.SaveReplay(false) && saved.Wait(TimeSpan.FromSeconds(30));
            output.WriteLine($"record: paused={paused} resumed={resumed} clock at pause {atPause:F2} s, a second later {afterPause:F2} s");
            output.WriteLine($"record: clock {clockSeconds:F2} s, file {fileSeconds:F2} s, {bytes / 1024} KB while recording, {path}");
            output.WriteLine($"buffer after the pause: saved={bufferSaves} {clip}");
            bool inAppFolder = path == target;
            output.WriteLine($"record: in the app's folder like a clip: {inAppFolder}");
            bool ok = inAppFolder && paused && resumed && Math.Abs(afterPause - atPause) < 0.05 && Math.Abs(clockSeconds - 5) < 0.4
                      && Math.Abs(fileSeconds - 5) < 0.7 && bytes > 0 && bufferSaves;
            output.WriteLine(ok ? "record: ok" : "record: FAIL");
            return ok ? 0 : 1;
        }
        catch (Exception e)
        {
            output.WriteLine($"FAIL {e.GetType().Name}: {e.Message}");
            return 4;
        }
        finally
        {
            pipeline.Dispose();
            ObsHost.Shutdown();
            try
            {
                Directory.Delete(s.Output.Folder, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>--hdr: HDR clips on, the captured screen counted as in Windows HDR: an HDR10 clip on any screen.</summary>
    internal static void AsUnderHdr(AppSettings s)
    {
        s.Video.Hdr = true;
        CapturePipeline.HdrScreenForTest = true;
    }

    /// <summary>
    /// --hdr: the saved clip is HDR10 (10-bit, PQ, BT.2020, mastering levels) on a 10-bit encoder; its share copy is SDR
    /// (BT.709) and looks as the player shows the clip (the share's lut3d and the player's own curve agree). The problem, or null.
    /// </summary>
    static unsafe string? HdrClip(CapturePipeline pipeline, string? clip, TextWriter output)
    {
        output.WriteLine($"hdr: pipeline {(pipeline.Hdr ? "HDR10" : "SDR")} with {pipeline.Choice?.Id}");
        if (!pipeline.Hdr)
            return "the pipeline did not record HDR";
        if (clip == null || !File.Exists(clip))
            return "no clip saved";
        FFmpeg.AutoGen.AVFormatContext* input = null;
        Share.ClipTranscoder.Check(Share.ClipTranscoder.OpenInput(&input, clip), "Opening the clip");
        string tags;
        bool right;
        try
        {
            Share.ClipTranscoder.Check(Share.ClipTranscoder.ReadStreams(input), "Reading the clip");
            var par = input->streams[0]->codecpar;
            bool mastering = FFmpeg.AutoGen.ffmpeg.av_packet_side_data_get(par->coded_side_data, par->nb_coded_side_data,
                FFmpeg.AutoGen.AVPacketSideDataType.AV_PKT_DATA_MASTERING_DISPLAY_METADATA) != null;
            string format = FFmpeg.AutoGen.ffmpeg.av_get_pix_fmt_name((FFmpeg.AutoGen.AVPixelFormat)par->format) ?? "?";
            tags = $"{FFmpeg.AutoGen.ffmpeg.avcodec_get_name(par->codec_id)} {format} trc={par->color_trc} primaries={par->color_primaries} mastering={mastering}";
            right = format.Contains("10", StringComparison.Ordinal) && HdrVideo.IsPq(par->color_trc)
                    && par->color_primaries == FFmpeg.AutoGen.AVColorPrimaries.AVCOL_PRI_BT2020 && mastering;
        }
        finally
        {
            FFmpeg.AutoGen.ffmpeg.avformat_close_input(&input);
        }
        output.WriteLine($"hdr: clip {tags}");
        if (!right)
            return "the clip is not tagged HDR10";
        var info = Share.ClipTranscoder.Probe(clip);
        string copy = Path.Combine(Path.GetDirectoryName(clip)!, "hdr-share-copy.mp4");
        var made = Share.ClipTranscoder.Transcode(clip, copy, Share.SharePlanner.CopyPlan(0, info, 0, Math.Min(4, info.Duration)), long.MaxValue, null, CancellationToken.None);
        var shared = Share.ClipTranscoder.Probe(made.Path);
        double at = Math.Min(2, shared.Duration / 2);
        Share.GrabbedFrame? Grab(string path)
        {
            using var grabber = new Share.FrameGrabber(path);
            return grabber.Grab(Math.Min(at, info.Duration / 2), 320, exact: true);
        }
        var seen = Grab(clip);
        var sent = Grab(made.Path);
        static double Mean(Share.GrabbedFrame f) => f.Bgra.Where((_, i) => i % 4 != 3).Average(b => b);
        double played = seen == null ? -1 : Mean(seen), uploaded = sent == null ? -1 : Mean(sent);
        output.WriteLine(FormattableString.Invariant($"hdr: share copy {shared.VideoCodec} hdr={shared.Hdr} with {made.Encoder}; mean level shown {played:F1}, shared {uploaded:F1}"));
        File.Delete(made.Path);
        if (shared.Hdr)
            return "the share copy is still HDR";
        return seen == null || sent == null ? "no picture to compare" : Math.Abs(played - uploaded) > 12 ? "the share copy looks unlike the clip shown" : null;
    }

    /// <summary>
    /// Builds the pipeline with default settings (plus overrides), buffers for <c>seconds</c>, saves once,
    /// and prints the file and resource figures. Options: --mode, --codec, --res, --fps, --quality, --mic,
    /// --window "title:class:exe", --quick, --record, --folder, --auto (Automatic quality), --voice (Smart Save listener in enroll mode, temp folder),
    /// --move-folder (the clips folder changed while the buffer runs, as a saved settings change does: the clips must land there),
    /// --hdr (the clip in HDR10 as under Windows HDR, and its SDR share copy).
    /// </summary>
    public static int Pipeline(string[] args, TextWriter output)
    {
        int seconds = args.Length > 1 && int.TryParse(args[1], out int n) ? n : 20;
        var s = new AppSettings();
        s.Output.Folder = Path.Combine(Path.GetTempPath(), "kairos-selftest");
        bool record = false, voiceTest = false, separate = false;
        int relief = 0;
        double? liveVolume = null;
        string? only = null, cameraClip = null, placeApp = null, moveFolder = null, previewShot = null, cameraName = null;
        var fallback = new EncoderFallback(); // --no-encoder: these could not start, the next one records
        for (int i = 2; i < args.Length; i++)
        {
            string next = i + 1 < args.Length ? args[i + 1] : "";
            switch (args[i])
            {
                case "--mode": s.Capture.Mode = Enum.Parse<CaptureMode>(next, true); i++; break;
                case "--codec": s.Video.Codec = Enum.Parse<VideoCodec>(next, true); i++; break;
                case "--res": s.Video.Resolution = Enum.Parse<OutputResolution>(next, true); i++; break;
                case "--fps": s.Video.Fps = int.Parse(next); i++; break;
                case "--quality": s.Video.Quality = Enum.Parse<QualityPreset>(next, true); i++; break;
                case "--preset": s.Video.Preset = next; i++; break;
                case "--auto": s.Video.Auto = true; break;
                case "--relief": relief = int.Parse(next); i++; break;
                case "--window": s.Capture.Apps = [next]; i++; break;
                case "--folder": s.Output.Folder = next; i++; break;
                case "--mic": s.Audio.Mic = true; break;
                case "--mic-device": s.Audio.SelectMic(next); i++; break;
                case "--source-audio": s.Audio.SourceAudioOnly = true; break;
                case "--noise": s.Audio.NoiseSuppression = true; break;
                case "--quick": s.Replay.QuickEnabled = true; s.Replay.QuickSeconds = 5; break;
                case "--record": record = true; break;
                case "--fresh": s.Replay.FreshAfterSave = true; break;
                case "--replay": s.Replay.OnDisk = next == "disk"; s.Replay.DiskDrive = null; i++; break;
                case "--disk-drive": s.Replay.DiskDrive = next; i++; break;
                case "--place": placeApp = next; i++; break;
                case "--buffer": s.Replay.Seconds = int.Parse(next); i++; break;
                case "--only": only = next; i++; break;
                case "--no-encoder": foreach (string id in next.Split(',')) fallback.Failed(id); i++; break;
                case "--fail-start": CapturePipeline.FailingEncoders = next.Split(',').ToHashSet(); i++; break;
                case "--voice": voiceTest = true; s.Voice.Enabled = true; break;
                case "--audio": separate = next == "separate"; s.Audio.Layout = separate ? AudioLayout.Separate : AudioLayout.Together; i++; break;
                case "--output-row": // the default playback device as a row of its own (the tone plays there)
                    AddOutputRow(s, Audio.CoreAudio.DefaultRenderId() ?? "");
                    break;
                case "--output-device": AddOutputRow(s, next); i++; break; // any playback device as a row of its own
                case "--tone-device": ToneDevice = next; i++; break; // the separate-sources tone plays there
                case "--volume": liveVolume = double.Parse(next, System.Globalization.CultureInfo.InvariantCulture); i++; break;
                // --camera corner|round|vertical: the camera (OBS's virtual camera here: no light, no real device) over the picture.
                case "--camera":
                    s.Camera.Enabled = true;
                    s.Camera.Layout = next == "vertical" ? CameraLayout.Vertical : CameraLayout.Corner;
                    s.Camera.Shape = next == "round" ? CameraShape.Round : CameraShape.Square;
                    i++;
                    break;
                case "--camera-file": s.Camera.SeparateFile = true; break;
                case "--green-screen": s.Camera.GreenScreen = true; break;
                case "--camera-clip": cameraClip = next; i++; break;
                // --camera-at 0,0: the camera's corner (0 left/top, 1 right/bottom), as the Capture page places it.
                case "--camera-at":
                    s.Camera.X = double.Parse(next.Split(',')[0], System.Globalization.CultureInfo.InvariantCulture);
                    s.Camera.Y = double.Parse(next.Split(',')[1], System.Globalization.CultureInfo.InvariantCulture);
                    i++;
                    break;
                case "--preview-shot": previewShot = next; i++; break; // the Status page's live picture, saved as a PNG
                case "--camera-name": cameraName = next; i++; break; // the camera whose name has this (else OBS's virtual camera)
                case "--move-folder": moveFolder = next; i++; break;
                case "--hdr": AsUnderHdr(s); break; // the clip in HDR10, as under Windows HDR
            }
        }
        s.Normalize();
        foreach (var mic in s.Audio.Sources.Where(r => r.Kind == AudioSourceKind.Microphone))
            mic.NoiseSuppression = s.Audio.NoiseSuppression; // --noise with separate sources: the Microphone row's own switch

        ObsHost.Start(AppContext.BaseDirectory, SettingsStore.AppDataDir, LogDir, new VideoConfig(1920, 1080, 1920, 1080, 30));
        ObsHost.LoadLater(); // the self-tests try every encoder
        if (s.Camera.Enabled)
        {
            var cameras = ObsHost.Cameras();
            output.WriteLine($"cameras: {string.Join(", ", cameras.Select(c => c.Name))}");
            s.Camera.Device = cameras.FirstOrDefault(c => c.Name.Contains(cameraName ?? "OBS Virtual Camera", StringComparison.OrdinalIgnoreCase)).Value ?? "";
        }
        string voiceDir = Path.Combine(Path.GetTempPath(), "kairos-selftest-voice");
        using var voice = voiceTest ? new Voice.VoiceTrigger(Voice.SpeechModels.DefaultDirectory, voiceDir) : null;
        Func<IReadOnlyList<string>, IReadOnlyList<string>>? filter = only == null ? null : ids => ids.Where(id => id.Contains(only) || id.Contains("aac")).ToList();
        // --fail-start: the chosen encoders fail as the buffer starts; each failure is handed to the fallback and the
        // pipeline built again, as the engine does (EngineApp.TryNextEncoder), until one starts.
        for (int attempt = 0; CapturePipeline.FailingEncoders.Count > 0 && attempt < 8; attempt++)
        {
            var trial = new CapturePipeline(s, filter, null, fallback);
            trial.Build();
            var choice = trial.Choice!;
            bool bframes = EncoderCatalog.RetriesLighter(choice, trial.Plan);
            bool started = trial.SetBufferActive(true);
            string error = trial.BufferError ?? "";
            trial.SetBufferActive(false);
            trial.Dispose();
            if (started)
            {
                output.WriteLine($"fallback: started with {choice.Id}{(choice.NoBFrames ? " lighter" : "")} after {attempt} failure(s)");
                break;
            }
            bool again = fallback.Failed(choice.Id, bframes);
            output.WriteLine($"fallback: {choice.Id}{(bframes ? " (a lighter try next)" : "")} could not start ({error}): {(again ? "trying again" : "nothing left")}");
            if (!again)
                return 5;
        }
        var pipeline = new CapturePipeline(s, filter, voice, fallback)
        {
            CameraClip = cameraClip,
            Relief = relief,
        };
        try
        {
            pipeline.Build();
            var saved = new List<string>();
            using var savedSignal = new SemaphoreSlim(0);
            pipeline.ReplaySaved += (path, quick, _) => { lock (saved) saved.Add((quick ? "quick " : "main ") + path); savedSignal.Release(); };
            string? cameraFile = null;
            pipeline.CameraSaved += (path, _) => cameraFile = path;
            string? recordingPath = null;
            var recordSignal = new SemaphoreSlim(0); // not disposed: the recording's stop may come as the pipeline goes
            pipeline.RecordingStopped += (path, _, _) => { recordingPath = path; recordSignal.Release(); };

            if (!pipeline.SetBufferActive(true))
            {
                output.WriteLine($"FAIL start: {pipeline.LastError}");
                return 2;
            }
            output.WriteLine($"early save accepted: {pipeline.SaveReplay(false)} (expected False)");
            string? audioProblem = separate ? SeparateAudio(pipeline, s, output) : null;
            if (record)
                output.WriteLine($"recording: {pipeline.ToggleRecording()}");
            voice?.StartEnroll();

            var proc = Process.GetCurrentProcess();
            Thread.Sleep(3000);
            pipeline.WatchGame(); // the engine's once-a-second look (it sets each capture's scale filter)
            pipeline.WatchWindow();
            if (previewShot != null)
            {
                // The Status page's live picture as its memory path draws it (the card path shows the same canvas texture).
                PreviewTap.Open();
                PreviewTap.Want((960, 960 * pipeline.Base.H / Math.Max(1, pipeline.Base.W), pipeline.Base.W, pipeline.Base.H));
                ScreenshotFrame? shot = null;
                long seen = 0;
                byte[]? into = null;
                for (int wait = 0; wait < 40 && shot == null; wait++)
                {
                    Thread.Sleep(100);
                    shot = PreviewTap.Take(ref seen, ref into);
                }
                PreviewTap.Close();
                output.WriteLine(shot == null ? "preview shot: none" : $"preview shot: {ScreenshotWriter.Write(previewShot, shot)} ({shot.Width}x{shot.Height})");
            }
            if (liveVolume is { } volume)
            {
                // A volume set on the running sources, as a saved settings change does (no rebuild).
                pipeline.ApplyLive(new LiveAudio(volume, s.Audio.MicVolume, []));
                output.WriteLine(FormattableString.Invariant($"volume: system={pipeline.SystemSourceVolume:0.##} active={pipeline.BufferActive}"));
            }
            proc.Refresh();
            TimeSpan cpu0 = proc.TotalProcessorTime;
            var sw = Stopwatch.StartNew();
            Thread.Sleep(Math.Max(1, seconds - 3) * 1000);
            proc.Refresh();
            double cpuCore = (proc.TotalProcessorTime - cpu0).TotalMilliseconds / sw.Elapsed.TotalMilliseconds * 100;

            int idleMeters = pipeline.MetersRunning;
            for (int i = 0; i < 3; i++)
            {
                Thread.Sleep(700);
                output.WriteLine("levels: " + string.Join(" ", pipeline.TakeLevels().Select(l => FormattableString.Invariant($"{l.Id}={l.Db:F1} dB"))));
            }
            output.WriteLine($"meters: {idleMeters} before the first read, {pipeline.MetersRunning} while read");
            if (voice != null)
            {
                var vs = voice.Status();
                output.WriteLine($"voice: available={vs.Available} mode={vs.Mode} blocks={voice.BlocksReceived} analysed={voice.ChunksAnalysed} chunks " +
                                 $"({voice.ChunksAnalysed * 0.032:F1} s of audio)");
                voice.Cancel();
                try { Directory.Delete(voiceDir, true); } catch (IOException) { }
            }
            var st = pipeline.GetStatus();
            output.WriteLine($"encoder: {st.Encoder} ({pipeline.Choice?.Vendor}) {st.Width}x{st.Height} fps={st.Fps:F1} lagged={st.LaggedFrames} skipped={st.SkippedFrames}/{st.TotalFrames}");
            output.WriteLine(FormattableString.Invariant($"render: {Native.Obs.obs_get_average_frame_time_ns() / 1e6:F3} ms a frame, canvas {pipeline.Base.W}x{pipeline.Base.H}"));
            output.WriteLine($"pictures taken by the replay: {pipeline.PicturesTaken?.ToString() ?? "none (not running)"}");
            if (st.Auto is { } auto)
                output.WriteLine($"automatic: {auto}");
            if (st.EncoderFallback != null)
                output.WriteLine($"encoder fallback: chose {st.EncoderFallback}, recording with {st.Encoder}: {Ui.StatusLogic.CaptureWarning(st)}");
            output.WriteLine($"cpu: {cpuCore:F1}% of one core ({cpuCore / Environment.ProcessorCount:F2}% total), ram: {proc.WorkingSet64 / (1024 * 1024)} MB private: {proc.PrivateMemorySize64 / (1024 * 1024)} MB");
            output.WriteLine($"folder: {st.ClipsFolder} fellBack={st.FolderFellBack} estimate={st.EstimatedBufferMb} MB");
            output.WriteLine($"system sound sources: {pipeline.SystemSoundSources}, muted for the save sound: {(pipeline.HearsKairos ? "yes" : "no")}");
            if (s.Audio.NoiseSuppression)
                output.WriteLine($"noise suppression: {(pipeline.NoiseSuppressedCopy ? "a copy of the microphone (Smart Save hears its own)" : "on the microphone")}");
            if (s.Replay.OnDisk)
                output.WriteLine($"replay on the disk: {pipeline.ReplayOnDisk} fellBack={pipeline.DiskFellBack} " +
                                 $"written {Replay.DiskReplayOutput.BytesWritten("Kairos replay") / 1024} KB");
            if (moveFolder != null && pipeline.ApplyFolder(moveFolder))
                output.WriteLine($"folder: moved live (active={pipeline.BufferActive}, folder={pipeline.ClipsFolder})");

            // --place <app>: saved as the engine saves it (into the app's folder and name); on the disk written straight there.
            bool first = placeApp == null ? pipeline.SaveReplay(false)
                : pipeline.RequestSave(false, ClipOrganizer.TargetPath(pipeline.ClipsFolder, placeApp, DateTime.Now, true)) == SaveWatch.Request.Started;
            bool second = pipeline.SaveReplay(false);
            output.WriteLine($"save accepted: {first}, immediate second accepted: {second} (expected True, False)");
            if (s.Replay.QuickEnabled)
            {
                savedSignal.Wait(TimeSpan.FromSeconds(30));
                output.WriteLine($"quick save accepted: {pipeline.SaveReplay(true)}");
            }
            int expectedSaves = s.Replay.QuickEnabled ? 2 : 1;
            for (int i = saved.Count; i < expectedSaves; i++)
                savedSignal.Wait(TimeSpan.FromSeconds(30));
            Thread.Sleep(1500);
            lock (saved)
                foreach (string line in saved)
                {
                    string path = line[(line.IndexOf(' ') + 1)..];
                    output.WriteLine($"saved {line} ({new FileInfo(path).Length / 1024} KB)");
                    Audio.Mp4TrackNames.Write(path, pipeline.TrackNames); // as the engine does after a save
                    output.WriteLine($"track names: {string.Join(", ", Audio.Mp4TrackNames.Read(path))}");
                    if (moveFolder != null && !App.InstallPaths.IsInside(moveFolder, path))
                    {
                        output.WriteLine("folder: FAIL the clip is not in the folder it was moved to");
                        return 11;
                    }
                }
            if (CapturePipeline.HdrScreenForTest == true)
            {
                string? clip;
                lock (saved)
                    clip = saved.Select(l => l[(l.IndexOf(' ') + 1)..]).FirstOrDefault();
                if (HdrClip(pipeline, clip, output) is var problem and not null)
                {
                    output.WriteLine($"hdr: FAIL {problem}");
                    return 12;
                }
            }

            if (s.Replay.FreshAfterSave)
            {
                // "Start fresh after each save": the buffer started empty once the clip was written, so a save a few
                // seconds later holds those seconds, not the minutes before.
                Thread.Sleep(4000);
                int before;
                lock (saved)
                    before = saved.Count;
                bool again = pipeline.SaveReplay(false);
                savedSignal.Wait(TimeSpan.FromSeconds(30));
                string? last = null;
                lock (saved)
                    if (saved.Count > before)
                        last = saved[^1][(saved[^1].IndexOf(' ') + 1)..];
                double length = last != null ? Share.ClipTranscoder.Probe(last).Duration : 0;
                for (int i = 0; i < 40 && !pipeline.BufferActive; i++)
                    Thread.Sleep(50); // it starts empty again right after that save
                output.WriteLine(FormattableString.Invariant($"fresh: active={pipeline.BufferActive} saved again={again} length={length:F1} s (a few, the buffer held {seconds} s before)"));
                if (!pipeline.BufferActive || last == null || length > 10)
                    return 9;
                expectedSaves++;
            }
            if (record)
            {
                pipeline.ToggleRecording();
                recordSignal.Wait(TimeSpan.FromSeconds(15));
                output.WriteLine($"recording saved: {recordingPath} ({(recordingPath != null && File.Exists(recordingPath) ? new FileInfo(recordingPath).Length / 1024 : 0)} KB)");
                if (recordingPath != null)
                {
                    // Named as the engine names it once it stops (its muxer may still hold the file a moment).
                    bool named = false;
                    Audio.TrackNaming.Name(recordingPath, pipeline.TrackNames, (delay, retry) => { Thread.Sleep(delay); retry(); });
                    var read = Audio.Mp4TrackNames.Read(recordingPath);
                    named = read.SequenceEqual(pipeline.TrackNames);
                    output.WriteLine($"recording track names: {string.Join(", ", read)}{(named ? "" : " (FAIL: not named)")}");
                    if (!named)
                        return 10;
                }
            }
            if (s.Camera.Enabled)
            {
                output.WriteLine($"camera: picture={pipeline.CameraHasPicture} on={pipeline.CameraOn} canvas={pipeline.Base.W}x{pipeline.Base.H}");
                if (!pipeline.CameraHasPicture)
                    return 8;
                if (s.Camera.SeparateFile)
                {
                    for (int wait = 0; wait < 30 && cameraFile == null; wait++)
                        Thread.Sleep(500);
                    output.WriteLine($"camera file: {cameraFile} ({(cameraFile != null && File.Exists(cameraFile) ? new FileInfo(cameraFile).Length / 1024 : 0)} KB)");
                    if (cameraFile == null)
                        return 7;
                }
            }
            if (audioProblem != null)
            {
                output.WriteLine($"audio: FAIL {audioProblem}");
                return 6;
            }
            return saved.Count == expectedSaves ? 0 : 3;
        }
        catch (Exception e)
        {
            output.WriteLine($"FAIL {e.GetType().Name}: {e.Message}");
            return 4;
        }
        finally
        {
            pipeline.Dispose();
            var leaked = ObsHost.AliveSources();
            output.WriteLine($"leaked sources after teardown: {(leaked.Count == 0 ? "none" : string.Join(", ", leaked))}");
            ObsHost.Shutdown();
            if (leaked.Count > 0)
                Environment.Exit(5);
        }
    }
}
