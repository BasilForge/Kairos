using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Kairos.App;
using Kairos.Engine.Share;
using Kairos.Settings;

namespace Kairos.Ui;

/// <summary>
/// The window drawn and checked without being seen (Kairos.exe --render, --selftest-reload): every page and state as a
/// PNG, on made-up or repository files, never the user's.
/// </summary>
public static partial class SettingsApp
{
    /// <summary>A popup's content drawn on its own, in the flyout's frame.</summary>
    static FrameworkElement Standalone(FrameworkElement content)
    {
        var resources = System.Windows.Application.Current.Resources;
        var flyout = new System.Windows.Controls.Border
        {
            Background = (Brush)resources["FlyoutBackground"],
            BorderBrush = (Brush)resources["FlyoutBorderBrush"],
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12),
            Child = content,
        };
        flyout.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "TextPrimary");
        return new System.Windows.Controls.Border
        {
            Padding = new Thickness(24),
            Child = flyout,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
        };
    }

    /// <summary>A made-up screen (hues across, darker down, a few flat blocks) with the eyedropper's loupe aimed at the middle of one block.</summary>
    static FrameworkElement DropperPicture()
    {
        const int W = 420, H = 240;
        var pixels = new byte[W * H * 4];
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                var c = (Color)ColorConverter.ConvertFromString(Edit.ColourMath.ToHex(x * 360.0 / W, 0.75, 1 - 0.7 * y / H));
                bool block = x is >= 150 and < 280 && y is >= 80 and < 170;
                if (block)
                    c = x < 215 ? Color.FromRgb(0xF4, 0x8B, 0xA4) : Color.FromRgb(0x2E, 0x27, 0x26);
                int i = (y * W + x) * 4;
                pixels[i] = c.B;
                pixels[i + 1] = c.G;
                pixels[i + 2] = c.R;
            }
        var picture = BitmapSource.Create(W, H, 96, 96, PixelFormats.Bgr32, null, pixels, W * 4);
        picture.Freeze();
        var loupe = new Edit.Loupe();
        loupe.Aim(picture, 213, 120); // the edge of two blocks: the loupe shows both
        System.Windows.Controls.Canvas.SetLeft(loupe, 235);
        System.Windows.Controls.Canvas.SetTop(loupe, 142);
        var canvas = new System.Windows.Controls.Canvas { Width = W, Height = H, Children = { new System.Windows.Controls.Image { Source = picture, Width = W, Height = H }, loupe } };
        return new System.Windows.Controls.Border { Padding = new Thickness(24), Child = canvas, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    }

    /// <summary>The text tool's fonts as its list shows them: each name in its own font, the current one marked.</summary>
    static FrameworkElement FontList()
    {
        var list = new System.Windows.Controls.StackPanel { Width = 220 };
        foreach (var font in Edit.TextFonts.ForLanguage(Text.Language))
            list.Children.Add(new System.Windows.Controls.Border
            {
                Background = font.Key == Edit.TextFonts.DefaultFor(Text.Language) ? (Brush)System.Windows.Application.Current.Resources["ComboBoxItemBackgroundSelected"] : Brushes.Transparent,
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 7, 10, 7),
                Child = new System.Windows.Controls.TextBlock { Text = font.Label, FontFamily = font.Family, FontWeight = font.Weight, FontSize = 13 },
            });
        return list;
    }

    /// <summary>
    /// A voice-over for the render states: 1.6 s into a take (as long as the bar the recording state shows: begun at 0.4 s,
    /// the playhead at 2.0 s) at a steady level. No microphone opens, nothing is written.
    /// </summary>
    sealed class RenderMic : Engine.Audio.IMicRecorder
    {
        public double Seconds => 1.6;
        public float Level => 0.6f;
        public bool Ended => false;

        public void Start(string file)
        {
        }

        public string? Stop() => null;
    }

    /// <summary>
    /// Auto captions for the render states: made-up lines, or still listening, or the model not downloaded yet. With
    /// <paramref name="tracks"/> the lines come from the five-track test clip's microphone (14) and game (9, and 2 taken
    /// for its characters).
    /// </summary>
    sealed class RenderCaptionMaker(bool present, bool listening, bool tracks = false) : Edit.ICaptionMaker
    {
        /// <summary>The five-track test clip's game and microphone streams, and its length.</summary>
        const int GameStream = 1, MicStream = 3;
        const double Seconds = 3;

        public bool Ready(string language) => present;

        public long DownloadBytes(string language) => present ? 0 : Engine.Captions.CaptionModel.Bytes + Engine.Captions.CaptionRuntime.Bytes;

        public Task Download(string language, IProgress<double> progress, CancellationToken ct) => Task.CompletedTask;

        public Task<IReadOnlyList<Engine.Captions.Caption>> Listen(string clip, IReadOnlyList<int> streams, string language, IProgress<double> progress,
            CancellationToken ct)
        {
            if (listening)
            {
                progress.Report(0.42);
                return new TaskCompletionSource<IReadOnlyList<Engine.Captions.Caption>>().Task;
            }
            IReadOnlyList<Engine.Captions.Caption> lines = Text.IsArabic
                ? [new(0, 2.5, "يلا ادفعوا يسار، ادفعوا يسار"), new(2.5, 4, "باقي له طلقة وحدة"), new(4, 6, "حلو حلو حلو")]
                : [new(0, 2.5, "Okay push left, push left"), new(2.5, 4, "He is one shot"), new(4, 6, "Nice nice nice")];
            if (tracks)
            {
                var said = lines;
                IEnumerable<Engine.Captions.Caption> From(int stream, string source, int count) => streams.Contains(stream)
                    ? Enumerable.Range(0, count).Select(i => new Engine.Captions.Caption(i * Seconds / count, (i + 1) * Seconds / count, said[i % said.Count].Text) { Source = source })
                    : [];
                lines = [.. From(MicStream, "Microphone", 14).Concat(From(GameStream, "Game", 9))
                    .Concat(From(GameStream, Engine.Captions.CaptionSource.Characters, 2)).OrderBy(line => line.Start)];
            }
            return Task.FromResult(lines);
        }
    }

    /// <summary>
    /// The editor's sample edit (made up, on the repository's test clip): a title, two captions, two lines of different
    /// colours, an arrow, a circle and a blur box; a part cut out and a faster, louder part; the playhead on the first part.
    /// </summary>
    static (Engine.Edit.TextItem Title, Engine.Edit.StrokeItem Line, Engine.Edit.ShapeItem Arrow) AddSampleItems(Edit.EditorViewModel vm)
    {
        var p = vm.Project;
        double end = Math.Max(0, p.Duration);
        var title = new Engine.Edit.TextItem(Guid.NewGuid(), 0, end, Text.IsArabic ? "أقوى لقطة" : "GG WP", new Rect(0.06, 0.08, 0.3, 0.1), "#FFFFFF", 0.06,
            Engine.Edit.TextEffect.Box);
        var group = Guid.NewGuid();
        double half = end / 2;
        var cap1 = new Engine.Edit.TextItem(Guid.NewGuid(), 0.2, Math.Max(0.4, half - 0.2), Text.IsArabic ? "يلا ادفعوا يسار" : "Okay push left",
            new Rect(0.3, 0.8, 0.4, 0.09), "#FFD54A", 0.06, Engine.Edit.TextEffect.Outline, "segoe", group);
        var cap2 = cap1 with { Id = Guid.NewGuid(), Start = half, End = end, Text = Text.IsArabic ? "باقي له طلقة وحدة" : "He is one shot" };
        var arrow = new Engine.Edit.ShapeItem(Guid.NewGuid(), 0, end, Engine.Edit.ShapeKind.Arrow, new Point(0.42, 0.62), new Point(0.6, 0.45), "#F48BA4", 0.008);
        var ring = new Engine.Edit.ShapeItem(Guid.NewGuid(), half, end, Engine.Edit.ShapeKind.Ellipse, new Point(0.62, 0.3), new Point(0.78, 0.55), "#FFD54A", 0.007);
        var blur = new Engine.Edit.BlurItem(Guid.NewGuid(), 0, half, new Rect(0.72, 0.72, 0.22, 0.16));
        var green = new Engine.Edit.StrokeItem(Guid.NewGuid(), 0, half,
            [[new Point(0.1, 0.8), new Point(0.15, 0.74), new Point(0.2, 0.79), new Point(0.25, 0.73), new Point(0.3, 0.78)]], "#3DDC84", 0.007);
        var blue = new Engine.Edit.StrokeItem(Guid.NewGuid(), half, end,
            [[new Point(0.12, 0.3), new Point(0.2, 0.26), new Point(0.28, 0.32)]], "#4FC3F7", 0.007);
        var sample = p.With(title).With(arrow).With(ring).With(blur).With(green).With(blue);
        vm.Apply(p.Duration > 0 ? sample.With(cap1).With(cap2) : sample); // a screenshot has no captions
        if (p.Duration > 3)
        {
            // A cut out part and a faster, louder one.
            var cut = vm.Project.SplitAt(2).SplitAt(3);
            var edited = cut.WithoutParts([cut.PartAt(2.5)]).WithParts([0], k => k with { Speed = 2 });
            edited = edited.WithParts([0], k => k with { Levels = k.Levels.With(0, 1.4) });
            vm.Apply(edited);
            vm.PlayheadOutput = 0.6;
        }
        return (title, green, arrow);
    }

    /// <summary>
    /// Kairos's mouse pointers side by side (as at 200%), on the app's dark background and on a bright picture, each named
    /// (for --render cursors).
    /// </summary>
    static int RenderCursors(System.Windows.Application app, string outPng)
    {
        var shapes = Enum.GetValues<ThemeCursors.Shape>();
        string[] names = ["Arrow", "Text", "Cross", "Move", "Stretch", "Up-down", "Corner", "Corner", "Pen", "Shapes", "Blur", "Crop"];
        var root = new System.Windows.Controls.StackPanel { Background = (Brush)app.Resources["Bg"] };
        foreach (bool bright in new[] { false, true })
        {
            var row = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(24, 18, 24, 6) };
            row.Background = bright
                ? new LinearGradientBrush(Color.FromRgb(0xFF, 0xE8, 0xC8), Color.FromRgb(0x9F, 0xD8, 0xF7), 0)
                : (Brush)app.Resources["Surface"];
            for (int i = 0; i < shapes.Length; i++)
            {
                // At their real size, and twice as big beside it.
                var p = ThemeCursors.Picture(shapes[i]) ?? ThemeCursors.SystemPicture(shapes[i])!;
                var picture = BitmapSource.Create(p.Width, p.Height, 96, 96, PixelFormats.Bgra32, null, p.Bgra, p.Width * 4);
                var cell = new System.Windows.Controls.StackPanel { Margin = new Thickness(10, 12, 10, 10) };
                var both = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
                both.Children.Add(new System.Windows.Controls.Image { Source = picture, Width = p.Width, Height = p.Height, VerticalAlignment = VerticalAlignment.Top });
                var big = new System.Windows.Controls.Image { Source = picture, Width = p.Width * 2, Height = p.Height * 2, Margin = new Thickness(6, 0, 0, 0) };
                RenderOptions.SetBitmapScalingMode(big, BitmapScalingMode.NearestNeighbor);
                both.Children.Add(big);
                cell.Children.Add(both);
                cell.Children.Add(new System.Windows.Controls.TextBlock
                {
                    Text = names[i],
                    FontSize = 12,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Foreground = bright ? Brushes.Black : (Brush)app.Resources["TextSecondary"],
                    Margin = new Thickness(0, 6, 0, 0),
                });
                row.Children.Add(cell);
            }
            root.Children.Add(row);
        }
        root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        root.Arrange(new Rect(root.DesiredSize));
        root.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight + 6, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPng))!);
        using var file = File.Create(outPng);
        encoder.Save(file);
        return 0;
    }

    /// <summary>
    /// site-google: the site window as it signs in, its bar saying Google refuses the sign-in there; site-popup: a page's
    /// popup (a "Continue with Google" window) in Kairos's window, saying the same. No browser starts and no page loads:
    /// the page's area stays empty.
    /// </summary>
    static int RenderSiteWindow(System.Windows.Application app, string page, string outPng)
    {
        ThemeAccent.Apply(app.Resources);
        Window window;
        Size size;
        if (page == "site-popup")
        {
            var popup = new SitePopup(onScreen: false, null, null);
            popup.ShowHint("share.site.googleBlocked");
            (window, size) = (popup, new Size(popup.Width, popup.Height));
        }
        else
        {
            // site-google-youtube: YouTube's posting window (its file tile shown), where Google refuses the sign-in.
            bool youTube = page == "site-google-youtube";
            var site = new ShareSiteWindow(youTube ? SharePlatform.YouTube : SharePlatform.X);
            if (!youTube)
                site.FileTile.Visibility = site.ShowButton.Visibility = Visibility.Collapsed;
            site.ShowStatus(youTube ? "share.site.googleBlockedYouTube" : "share.site.googleBlocked");
            (window, size) = (site, new Size(site.Width, 360)); // the bar and the top of the page
        }
        var root = (FrameworkElement)window.Content;
        window.Content = null;
        var border = new System.Windows.Controls.Border { Background = (Brush)app.Resources["Bg"], Child = root, FlowDirection = window.FlowDirection };
        TextOptions.SetTextFormattingMode(border, TextFormattingMode.Ideal);
        System.Windows.Documents.TextElement.SetFontFamily(border, (FontFamily)app.Resources["UiFont"]);
        System.Windows.Documents.TextElement.SetFontSize(border, 13); // the window's own (MainWindow.xaml)
        System.Windows.Documents.TextElement.SetForeground(border, (Brush)app.Resources["TextPrimary"]);
        for (int i = 0; i < 4; i++)
        {
            border.Measure(size);
            border.Arrange(new Rect(size));
            border.UpdateLayout();
            Pump();
        }
        const double scale = 1.5;
        var bitmap = new RenderTargetBitmap((int)(size.Width * scale), (int)(size.Height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(border);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPng))!);
        using (var file = File.Create(outPng))
            encoder.Save(file);
        window.Close();
        return 0;
    }

    /// <summary>FFmpeg for the editor's and the player's renders: Kairos's own, else (a development build has none) OBS's.</summary>
    static void LoadRenderFfmpeg()
    {
        foreach (string folder in new[] { Engine.Share.ClipTranscoder.DefaultFolder, @"C:\Program Files\obs-studio\bin\64bit" })
            if (File.Exists(Path.Combine(folder, "avcodec-62.dll")))
            {
                Engine.Share.ClipTranscoder.Load(folder);
                return;
            }
    }

    /// <summary>The repository's test clip (renders run from the build folder inside it), or KAIROS_RENDER_CLIP, or null.</summary>
    static string? SampleClip()
    {
        if (Environment.GetEnvironmentVariable("KAIROS_RENDER_CLIP") is { } given && File.Exists(given))
            return given;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "tests", "Kairos.Tests", "Fixtures", "Share", "clip-h264.mp4");
            if (File.Exists(candidate))
                return candidate;
        }
        return null;
    }

    /// <summary>editor…-1080, -990, -900, -720 or -600: the editor on a screen of 1920×1080, 1760×990 (its own window), 1600×900, 1280×720 or 1024×600 DIPs (null: no size asked).</summary>
    static Size? EditorScreen(string page) => page.Contains("-1080", StringComparison.Ordinal) ? new Size(1920, 1080)
        : page.Contains("-990", StringComparison.Ordinal) ? new Size(EditorWindow.Width, EditorWindow.Height)
        : page.Contains("-900", StringComparison.Ordinal) ? new Size(1600, 900)
        : page.Contains("-720", StringComparison.Ordinal) ? new Size(1280, 720)
        : page.Contains("-600", StringComparison.Ordinal) ? new Size(1024, 600) : null;

    /// <summary>
    /// Dev only: KAIROS_RENDER_THEME is custom:#FIRST[,#SECOND]; unset or anything else is Kairos's look.
    /// Never reads the saved settings.
    /// </summary>
    static AppearanceSettings RenderTheme()
    {
        var choice = new AppearanceSettings();
        string spec = Environment.GetEnvironmentVariable("KAIROS_RENDER_THEME") ?? "";
        if (spec.StartsWith("custom:", StringComparison.Ordinal))
        {
            var colours = spec[7..].Split(',');
            choice.Theme = "custom";
            choice.First = colours[0];
            choice.Second = colours.Length > 1 ? colours[1] : null;
        }
        return choice;
    }

    /// <summary>
    /// Draws one page to a PNG without creating a visible window (no focus change, nothing on screen).
    /// Usage: --render &lt;page&gt; &lt;out.png&gt; [ar|en] [theme color id] [enrolling|testing]
    /// The last argument shows a Smart Save state that otherwise needs the engine to be in that mode.
    /// </summary>
    public static int Render(string page, string outPng, string? language, string? voiceState = null)
    {
        // A pipe no engine holds, before anything reads Ipc.PipeName: the running engine's status (its clips folder, its last
        // clip) never reaches a picture; the figures are made up.
        if (Environment.GetEnvironmentVariable("KAIROS_PIPE") is not { Length: > 0 })
            Environment.SetEnvironmentVariable("KAIROS_PIPE", $"KairosRender{Environment.ProcessId}");
        // The editor and the share panel clear their work folders and write drafts (the oldest beyond 20 go): never in the
        // installed Kairos's data, where the user's own drafts and an edit under way are.
        if ((page.StartsWith("editor", StringComparison.Ordinal) || page.StartsWith("share", StringComparison.Ordinal)) && !SettingsStore.OwnDataFolder)
        {
            Console.WriteLine($"--render {page} needs a data folder of its own (KAIROS_DATA): it never runs on the installed Kairos's data");
            return 2;
        }
        Spring.Immediate = true;
        Engine.Gpu.GpuDevice.Disabled = true; // the picture of a window is taken in software: a shared surface would be blank
        Text.Language = language ?? SettingsStore.Load(SettingsStore.DefaultPath).General.Language;
        var app = CreateApplication();
        if (page == "cursors")
            return RenderCursors(app, outPng);
        if (page.StartsWith("site-", StringComparison.Ordinal))
            return RenderSiteWindow(app, page, outPng);
        var vm = new SettingsViewModel();
        // A change is written and applied at once: never into this PC's settings, never to a running engine.
        vm.SettingsPath = Path.Combine(Path.GetTempPath(), $"kairos-render-{Guid.NewGuid():N}.json");
        vm.Send = (_, _) => null;
        // The page shows the theme worn: the settings say it too (only when KAIROS_RENDER_THEME is set; later seeded states replace them).
        var renderTheme = RenderTheme();
        if (Environment.GetEnvironmentVariable("KAIROS_RENDER_THEME") is { Length: > 0 })
        {
            var worn = new AppSettings { Appearance = renderTheme };
            worn.Normalize();
            vm.SeedSettings(worn);
        }

        StatusDto? status = null;
        CapsDto? caps = null;
        try
        {
            if (PipeClient.Send("status", 800) is { } s)
                status = JsonSerializer.Deserialize<StatusDto>(s, Ipc.Json);
            if (PipeClient.Send("caps", 3000) is { } c)
                caps = JsonSerializer.Deserialize<CapsDto>(c, Ipc.Json);
        }
        catch (JsonException) { }
        if (voiceState != null)
            status = (status ?? new StatusDto(null, null, null, false, false, "")) with
            {
                Voice = voiceState == "testing"
                    ? new Engine.Voice.VoiceStatus(true, true, "testing", 0, null, 0.031, true, 0.06)
                    : new Engine.Voice.VoiceStatus(true, false, "enrolling", 1, "voice.err.different", null, false, 0.06),
            };
        // status idle|recording|record-paused|ready: before a recording, during one, paused, or instant replay off;
        // notice-noapp|notice-gone|notice-nopicture|notice-nvidia|notice-camera: idle, saying why the full screen is recorded, the
        // driver is old or the camera gives no picture (made-up figures); encoder-amd|encoder-cpu: an AMD card encodes, or its
        // encoder could not start and the CPU records.
        string? notice = voiceState switch
        {
            "notice-noapp" => "status.captureNoApp",
            "notice-gone" => "status.captureGone",
            "notice-nopicture" => "status.captureNoPicture",
            _ => null,
        };
        if (voiceState is "recording" or "record-paused" or "ready" or "idle" or "notice-nvidia" or "notice-camera" or "encoder-amd" or "encoder-cpu" || notice != null)
        {
            bool recording = voiceState is "recording" or "record-paused";
            var (encoderId, w, h, fps) = voiceState switch
            {
                "encoder-amd" => ("h264_texture_amf", 1920, 1080, 60),
                "encoder-cpu" => (Engine.EncoderCatalog.X264, 1920, 1080, 30),
                _ => ("obs_nvenc_av1_tex", 2560, 1440, 60),
            };
            var engine = new Engine.EngineStatus(voiceState != "ready", recording, fps, 0, 0, 1000, 300, 300,
                encoderId, w, h, 729, 600, @"D:\Clips", false, null,
                voiceState == "record-paused", 754, 1_300_000_000, notice, NvidiaNote: voiceState == "notice-nvidia" ? "status.nvidiaDriver" : null,
                CameraBusy: voiceState == "notice-camera",
                EncoderGpu: voiceState == "encoder-cpu" ? null : voiceState == "encoder-amd" ? "AMD Radeon RX 6750 XT" : "NVIDIA GeForce RTX 4070",
                CardFailed: voiceState == "encoder-cpu");
            if (voiceState is "encoder-amd" or "encoder-cpu")
                caps = new CapsDto([], [], [], [], ["h264_texture_amf", "h265_texture_amf", "obs_x264"], "32.2.2", RefreshHz: 60);
            status = new StatusDto(engine, @"D:\Clips\Desktop\Desktop 2026-10-14 20-37-26.mp4", null, false, false, AppInfo.Version);
            if (voiceState == "ready")
                vm.SeedReplay(false);
        }
        // status folder-blocked|folder-none: a security app keeps Kairos out of the chosen folder (clips in the third one),
        // or no folder takes clips (made-up folders).
        if (page == "status" && voiceState is "folder-blocked" or "folder-none")
        {
            var made = new AppSettings();
            made.Output.Folder = @"C:\Users\Sam\Videos\Kairos";
            made.Normalize();
            vm.SeedSettings(made);
            bool none = voiceState == "folder-none";
            status = new StatusDto(new Engine.EngineStatus(true, false, 60, 0, 0, 1000, 300, 300, "obs_nvenc_av1_tex", 2560, 1440, 729, 600,
                none ? made.Output.Folder : @"C:\Users\Sam\Kairos", !none, null, FolderBlocked: true, FolderUnusable: none),
                null, null, false, false, AppInfo.Version);
        }
        // status error: instant replay could not start (made up): the card offers Restart Kairos and Save a report.
        if (page == "status" && voiceState == "error")
            status = new StatusDto(null, null, "made up", false, false, AppInfo.Version);
        // clips-pictures | viewer: the Clips page over made-up screenshots in a temp folder, and one of them in the viewer.
        // status-latest: the Status page with the made-up clip and screenshot as the latest ones.
        bool live = page == "status" && voiceState?.StartsWith("live", StringComparison.Ordinal) == true;
        string? samples = page.Replace("-min", "") is "clips" or "clips-pictures" or "clips-chosen" or "clips-confirm" or "clips-preparing" or "clips-rename" or "viewer" or "status-latest" or "video-viewer" or "video-viewer-speed" or "video-viewer-full" or "video-viewer-tip" or "clips-hover" or "clips-card-actions" or "clips-card-menu"
            || page.StartsWith("clips-phone", StringComparison.Ordinal)
            || page.StartsWith("editor", StringComparison.Ordinal)
            || page.StartsWith("share", StringComparison.Ordinal)
            || live
            ? SamplePictures() : null;
        if (samples != null)
        {
            string? Newest(string pattern) => Directory.GetFiles(samples, pattern, SearchOption.AllDirectories).OrderByDescending(File.GetLastWriteTime).FirstOrDefault();
            status = new StatusDto(new Engine.EngineStatus(true, false, 60, 0, 0, 1000, 300, 300, "obs_nvenc_av1_tex", 2560, 1440,
                700, 600, samples, false, null), Newest("*.mp4"), null, false, false, AppInfo.Version, LastShot: Newest("*.png"));
        }
        // status live|live-lost|live-off: the live picture behind the page's head and the meters with made-up figures and a
        // drawn sample picture (no engine measured, no stream opened); live-lost: frames lost lately (the warning colour);
        // live-off: the scene let go, so no picture, and no new frames (idle).
        if (live)
        {
            SettingsViewModel.PreviewFactory = () => null;
            vm.SeedLoad(new LoadReading(0.4, voiceState == "live-off" ? null : 18, 520L << 20));
            if (voiceState != "live-off")
            {
                vm.ShowPreview(SamplePreview(samples!));
                for (uint t = 0; t <= 60; t++)
                    vm.FrameHistory.Add(new Engine.FrameCount(0, t * 60, voiceState == "live-lost" && t > 50 ? (t - 50) * 2 : 0, t * 60 - (t % 7 == 3 ? 2u : 0)), t);
            }
        }
        // status welcome-ready: a new install's card (made-up settings) with the sample clip saved after it.
        if (page == "status" && voiceState == "welcome-ready")
        {
            var made = new AppSettings();
            made.General.WelcomeSince = DateTime.UtcNow.AddDays(-1);
            made.Normalize();
            vm.SeedSettings(made);
            string? clip = Directory.GetFiles(SamplePictures(), "*.mp4", SearchOption.AllDirectories).FirstOrDefault();
            status = new StatusDto(new Engine.EngineStatus(true, false, 60, 0, 0, 1000, 300, 300, "obs_nvenc_av1_tex", 2560, 1440, 729, 600,
                @"D:\Clips", false, null), clip, null, false, false, AppInfo.Version);
        }
        // <page> update-available|update-important: the update's card over the page (made-up lines; important says so);
        // update-downloading|update-waiting|update-failed: the update bar over the page, once Update was pressed.
        if (voiceState?.StartsWith("update-", StringComparison.Ordinal) == true)
        {
            var state = voiceState switch
            {
                "update-downloading" => Engine.Updates.UpdateState.Downloading,
                "update-waiting" => Engine.Updates.UpdateState.WaitingForRecording,
                "update-window" => Engine.Updates.UpdateState.WaitingForWindow,
                "update-failed" => Engine.Updates.UpdateState.Failed,
                _ => Engine.Updates.UpdateState.Available,
            };
            status = (status ?? new StatusDto(null, null, null, false, false, AppInfo.Version)) with
            {
                Update = new Engine.Updates.UpdateStatus("1.0.1", state, 40, Engine.Updates.UpdateRules.NotesUrl("1.0.1", localSource: false),
                    Important: voiceState == "update-important",
                    Summary: Text.Language == "ar" ? ["إصلاح الشاشة السوداء في بعض الألعاب", "التسجيل أخف على الجهاز"] : ["Black screen fix in some games", "Lighter recording"]),
            };
        }
        // audio separate|separate-full|together: the Audio page over made-up settings, devices and apps (Discord not
        // running); separate-full adds an app, the five sources there can be (separate-full-add: with "+ Add source" open,
        // which says to remove one); separate-new adds Spotify unsaved;
        // together-sonar has SteelSeries Sonar on (Default is its Gaming device, one pair of headphones); together-goxlr and
        // separate-goxlr have a GoXLR, Default on its System device and the microphone on its Broadcast Stream Mix;
        // separate-add has a GoXLR Mini (named as a user's) with Chat Mic as the microphone and "+ Add source" open;
        // separate-rode is a user's RØDECaster Duo with Main Stereo (Windows's default) added as a row (the fifth source),
        // the game heard on it; separate-rode-add has the same devices, no device row, and "+ Add source" open;
        // separate-failed has the game's sound failing to be captured (its row says so and offers all PC sound together);
        // together-bluetooth and separate-bluetooth have a Bluetooth headset's call microphone as the only one (the line under it);
        // together-arctis and together-astro have a headset whose Chat device takes Discord, Default on its Game device.
        bool audioState = page == "audio" && voiceState is "separate" or "separate-full" or "separate-full-add" or "separate-new" or "together" or "together-sonar"
            or "together-goxlr" or "separate-goxlr" or "separate-add" or "separate-rode" or "separate-rode-add" or "separate-failed"
            or "together-bluetooth" or "separate-bluetooth" or "together-arctis" or "together-astro" or "separate-mixer" or "separate-mixer-add";
        if (audioState)
        {
            // separate-mixer: a Wave Link 3 user's eight rows (the microphone's More open, a whole-mix input, the default playback
            // device, a shared Track 4, a mixer app, Other sounds with its apps); separate-mixer-add: the same minus the
            // microphone and the output row, "+ Add source" open.
            bool mixer = voiceState is "separate-mixer" or "separate-mixer-add";
            bool goxlr = voiceState is "together-goxlr" or "separate-goxlr";
            bool rode = voiceState is "separate-rode" or "separate-rode-add";
            var made = new AppSettings();
            made.Audio.Layout = voiceState is "together" or "together-sonar" or "together-goxlr" or "together-bluetooth" or "together-arctis" or "together-astro"
                ? AudioLayout.Together : AudioLayout.Separate;
            made.Normalize();
            if (voiceState is "separate-full" or "separate-full-add")
                made.Audio.Sources.Add(new AudioSource { Id = "app:spotify", Kind = AudioSourceKind.App, Target = "Spotify", Label = "Spotify", Volume = 0.6, Muted = true });
            if (goxlr)
                made.Audio.SelectMic("goxlr-mix");
            if (mixer)
            {
                made.Audio.SelectMic("wave3");
                made.Audio.Sources =
                [
                    new() { Id = "mic", Kind = AudioSourceKind.Microphone, NoiseSuppression = true, NoiseGate = true, OffsetMs = -120 },
                    new() { Id = "game", Kind = AudioSourceKind.Game },
                    new() { Id = "discord", Kind = AudioSourceKind.Discord, Track = 4 },
                    new() { Id = "input:wl-mix", Kind = AudioSourceKind.Input, Target = "wl-mix", Label = "Stream Mix (Elgato Virtual Audio)" },
                    new() { Id = "output:realtek", Kind = AudioSourceKind.Output, Target = "realtek", Label = "Speakers (Realtek(R) Audio)" },
                    new() { Id = "app:spotify", Kind = AudioSourceKind.App, Target = "Spotify", Label = "Spotify", Track = 4 },
                    new() { Id = "app:wavelink", Kind = AudioSourceKind.App, Target = "WaveLink", Label = "WaveLink" },
                    new() { Id = "other", Kind = AudioSourceKind.OtherSounds },
                ];
                if (voiceState == "separate-mixer-add")
                    made.Audio.Sources.RemoveAll(r => r.Kind is AudioSourceKind.Microphone or AudioSourceKind.Output);
                SettingsViewModel.OpenApps = () => [new("Chatterino", "chatterino"), new("Elgato Wave Link", "Elgato Wave Link"), new("Steam", "steam")];
            }
            if (voiceState == "separate-add")
            {
                made.Audio.SelectMic("mini-chatmic");
                SettingsViewModel.OpenApps = () => [new("Chatterino", "chatterino"), new("Google Chrome", "chrome"), new("Steam", "steam")];
            }
            if (rode)
            {
                made.Audio.SelectMic("rode-chatmic");
                SettingsViewModel.OpenApps = () => [new("Call of Duty®", "cod"), new("YouTube Music", "YouTube Music"), new("Steam", "steam")];
                if (voiceState == "separate-rode")
                    made.Audio.Sources.Add(new AudioSource { Id = "output:main", Kind = AudioSourceKind.Output, Target = "rode-main", Label = "Speakers (RODECaster Duo Main Stereo)" });
            }
            made.Normalize(); // the added rows in their place (above Other sounds), as a saved file has them
            vm.SeedSettings(made);
            if (voiceState == "separate-new")
                vm.AddAudioAppCommand.Execute(new NameValue("Spotify", "Spotify"));
            caps = new CapsDto([], [], [new("Default", "default"), new("Microphone (Shure MV7)", "mv7")], [new("Default", "default")], [], "32.2.2");
            if (voiceState == "together-sonar")
                caps = caps with
                {
                    Speakers = [new("Default", "default"), new("Headphones (Arctis Nova Pro Wireless)", "arctis"),
                        new("SteelSeries Sonar - Gaming (SteelSeries Sonar Virtual Audio Device)", "sonar-game"),
                        new("SteelSeries Sonar - Chat (SteelSeries Sonar Virtual Audio Device)", "sonar-chat")],
                    DefaultSpeaker = "sonar-game",
                };
            if (goxlr)
                caps = caps with
                {
                    Mics = [new("Default", "default"), new("Broadcast Stream Mix (TC-Helicon GoXLR)", "goxlr-mix"), new("Chat Mic (TC-Helicon GoXLR)", "goxlr-voice")],
                    Speakers = [new("Default", "default"), new("System (TC-Helicon GoXLR)", "goxlr-system"), new("Game (TC-Helicon GoXLR)", "goxlr-game"),
                        new("Chat (TC-Helicon GoXLR)", "goxlr-chat"), new("Music (TC-Helicon GoXLR)", "goxlr-music")],
                    DefaultSpeaker = "goxlr-system",
                };
            if (voiceState == "separate-add")
                caps = caps with
                {
                    Mics = [new("Default", "default"), new("Chat Mic (2- TC-HELICON GoXLR Mini)", "mini-chatmic"), new("Microphone (DroidCam Audio)", "droidcam"),
                        new("VOD (2- TC-HELICON GoXLR Mini)", "mini-vod"), new("Broadcast Stream Mix (2- TC-HELICON GoXLR Mini)", "mini-mix")],
                    Speakers = [new("Default", "default"), new("System (2- TC-HELICON GoXLR Mini)", "mini-system"), new("Game (2- TC-HELICON GoXLR Mini)", "mini-game"),
                        new("Chat (2- TC-HELICON GoXLR Mini)", "mini-chat"), new("Music (2- TC-HELICON GoXLR Mini)", "mini-music"),
                        new("Sample (2- TC-HELICON GoXLR Mini)", "mini-sample")],
                    DefaultSpeaker = "mini-system",
                };
            if (rode)
                caps = caps with
                {
                    Mics = [new("Default", "default"), new("Microphone (RODECaster Duo Chat)", "rode-chatmic"), new("Microphone (RODECaster Duo Main Stereo)", "rode-mainmic")],
                    Speakers = [new("Default", "default"), new("Speakers (RODECaster Duo Main Stereo)", "rode-main"), new("Speakers (RODECaster Duo Chat)", "rode-chat"),
                        new("Monitor 1 (NVIDIA High Definition Audio)", "monitor1"), new("Monitor 2 (NVIDIA High Definition Audio)", "monitor2")],
                    DefaultSpeaker = "rode-main",
                };
            if (mixer)
                caps = caps with
                {
                    Mics = [new("Default", "default"), new("Microphone (Elgato Wave:3)", "wave3"), new("Stream Mix (Elgato Virtual Audio)", "wl-mix"),
                        new("Microphone (DroidCam Audio)", "droidcam")],
                    Speakers = [new("Default", "default"), new("Speakers (Realtek(R) Audio)", "realtek"), new("Headphones (Elgato Wave:3)", "wave3-out"),
                        new("Monitor 1 (NVIDIA High Definition Audio)", "monitor1")],
                    DefaultSpeaker = "realtek",
                };
            if (voiceState is "together-bluetooth" or "separate-bluetooth")
                caps = caps with
                {
                    Mics = [new("Default", "default"), new("Headset (Bluetooth Headset)", "bt")],
                    MicFacts = new(CommsDefault: "bt", ConsoleDefault: "bt", HandsFree: ["bt"], Real: ["bt"]),
                };
            if (voiceState == "together-arctis")
                caps = caps with
                {
                    Speakers = [new("Default", "default"), new("Headphones (SteelSeries Arctis 7 Game)", "arctis-game"),
                        new("Headset Earphone (SteelSeries Arctis 7 Chat)", "arctis-chat")],
                    DefaultSpeaker = "arctis-game",
                };
            if (voiceState == "together-astro")
                caps = caps with
                {
                    Speakers = [new("Default", "default"), new("Speakers (ASTRO A50 Game)", "astro-game"), new("Speakers (ASTRO A50 Voice)", "astro-voice")],
                    DefaultSpeaker = "astro-game",
                };
            status = new StatusDto(new Engine.EngineStatus(true, false, 60, 0, 0, 1000, 300, 300, "obs_nvenc_av1_tex", 2560, 1440,
                700, 600, @"D:\Clips", false, null, QuietAudioRows: voiceState == "separate-rode" ? ["game", "discord", "other"] : ["discord", "app:brave"],
                AudioRowsHeardOn: voiceState == "separate-rode" ? new Dictionary<string, string> { ["game"] = "rode-main", ["discord"] = "rode-chat" } : null,
                FailedAudioRows: voiceState == "separate-failed" ? ["game"] : null,
                // "Elgato Wave Link", not "WaveLink": the app row of that name takes it out of Other sounds' list
                OtherApps: mixer ? [new("brave", true), new("chrome", true), new("Elgato Wave Link", false)] : null), null, null, false, false, AppInfo.Version);
        }
        // capture camera: the Camera card on, a round camera in a corner, its own file kept (made-up camera list).
        if (page == "capture" && voiceState == "camera")
        {
            var made = new AppSettings();
            made.Camera.Enabled = true;
            made.Camera.Shape = CameraShape.Round;
            made.Camera.X = 0.72;
            made.Camera.Y = 0.55;
            made.Camera.SeparateFile = true;
            made.Camera.GreenScreen = true; // its colour list shows
            made.Normalize();
            vm.SeedSettings(made);
        }
        // capture apps: Apps mode with two chosen apps (one closed), more open to add, and Start fresh after each save on.
        // capture disk: the replay on the disk, its drive this PC's first hard disk when it has one (its line shows).
        if (page == "capture" && voiceState == "disk")
        {
            var made = new AppSettings();
            made.Replay.OnDisk = true;
            made.Replay.DiskDrive = App.DriveKinds.Fixed().FirstOrDefault(d => d.Hdd == true)?.Name;
            made.Normalize();
            vm.SeedSettings(made);
        }
        // capture apps[-win10]: Apps with two chosen apps; -win10: as on Windows 10 (its yellow-frame line shows).
        if (page == "capture" && voiceState is "apps" or "apps-win10")
        {
            Engine.WindowsCaptureFrame.Shown = voiceState == "apps-win10";
            var made = new AppSettings();
            made.Capture.Mode = CaptureMode.Window;
            made.Capture.Apps = ["Roblox:WINDOWSCLIENT:RobloxPlayerBeta.exe", "Minecraft* 1.21:GLFW30:javaw.exe"];
            made.Replay.FreshAfterSave = true;
            made.Normalize();
            vm.SeedSettings(made);
            caps = new CapsDto([], [new("Roblox", "Roblox:WINDOWSCLIENT:RobloxPlayerBeta.exe"), new("Discord", "Discord:Chrome_WidgetWin_1:Discord.exe"),
                new("Spotify Premium", "Spotify Premium:Chrome_WidgetWin_1:Spotify.exe")], [], [], [], "32.2.2");
        }
        // looks colours: Game colours with two listed Steam games (their art shows when on this PC; made-up levels) and the same colours in clips on.
        if (page is "capture" or "looks" && voiceState == "colours")
        {
            SettingsViewModel.ColourCards = () => true;
            var made = new AppSettings();
            made.Colours.Games = [new() { Exe = "r5apex_dx12", Label = "Apex Legends", Level = 85 }, new() { Exe = "nightreign", Label = "ELDEN RING NIGHTREIGN", Level = 100 }];
            made.Colours.OnRecording = true;
            made.Normalize();
            vm.SeedSettings(made);
        }
        // looks filters: Game looks with one screen-colours game and three filter games: one on (its looks on a picture from
        // inside it, KAIROS_RENDER_PICTURE, else the made-up scene; Film picked, so its Cinematic tab open), one with an anti-cheat
        // waiting for its warning, one with another ReShade in the way (made-up programs).
        if (page == "looks" && voiceState == "filters")
        {
            SettingsViewModel.ColourCards = () => true;
            var made = new AppSettings();
            made.Colours.Games = [new() { Exe = "Cyberpunk2077", Label = "Cyberpunk 2077", Level = 80 }];
            made.Filters.Games =
            [
                new() { Exe = @"D:\Games\Hollow Knight Silksong\Hollow Knight Silksong.exe", Label = "Hollow Knight: Silksong", Confirmed = true, On = true, Look = Engine.Filters.FilterLook.Film },
                new() { Exe = @"D:\Games\ELDEN RING\Game\eldenring.exe", Label = "ELDEN RING" },
                new() { Exe = @"D:\Games\Blasphemous\Blasphemous.exe", Label = "Blasphemous", Confirmed = true },
            ];
            foreach (var game in made.Filters.Games) // its Steam art when it is on this PC, as a game added from Steam keeps
                game.Picture = Engine.Filters.GameLibrary.SteamPictureFor(Path.GetFileNameWithoutExtension(game.Exe));
            made.Normalize();
            FilterGameRow.ForRender = g => g.Label switch
            {
                "Hollow Knight: Silksong" => (FilterRowState.On, Engine.Filters.GameGuard.Free),
                "ELDEN RING" => (FilterRowState.Confirm, Engine.Filters.GameGuard.AntiCheat),
                _ => (FilterRowState.Taken, Engine.Filters.GameGuard.Free),
            };
            if (Environment.GetEnvironmentVariable("KAIROS_RENDER_PICTURE") is { } shot && File.Exists(shot))
            {
                var picture = new FormatConvertedBitmap(new BitmapImage(new Uri(Path.GetFullPath(shot))), PixelFormats.Bgra32, null, 0);
                var pixels = new byte[picture.PixelWidth * picture.PixelHeight * 4];
                picture.CopyPixels(pixels, picture.PixelWidth * 4, 0);
                FilterGameRow.ForRenderPicture = (pixels, picture.PixelWidth, picture.PixelHeight, Engine.Filters.PictureFrom.Clip);
            }
            else
                FilterGameRow.ForRenderPicture = (Engine.Filters.FilterPreview.Sample(960, 540), 960, 540, Engine.Filters.PictureFrom.None);
            vm.SeedSettings(made);
        }
        // looks trophies: Trophy notifications on (a clip of each), no game listed above it.
        if (page == "looks" && voiceState == "trophies")
        {
            var made = new AppSettings();
            made.Trophies.On = true;
            made.Trophies.SaveClip = true;
            made.Normalize();
            vm.SeedSettings(made);
        }
        // looks achievements: the Steam achievements card with a made-up game, as if Steam had answered (no Steam, no
        // helper): two unlocked (one rare, its stat linked), one locked, one hidden, one protected; the game running.
        if (page == "looks" && voiceState == "achievements")
        {
            var made = new AppSettings();
            made.Trophies.On = true;
            made.Normalize();
            vm.SeedSettings(made);
            SettingsViewModel.AchievementsForRender = MadeUpAchievements;
        }
        // general cloud: the clips folder in the first cloud folder on this PC (its buttons and Free local copies show).
        // general no-cloud: a PC with no cloud app (the line saying how to get one).
        // general theme-two: two colours picked (as the dice may give), on the squares and worn by the window.
        if (page == "general" && voiceState == "no-cloud")
            SettingsViewModel.Clouds = () => [];
        if (page == "general" && voiceState == "theme-two")
        {
            vm.ThemeFirst = "#4B3BC4";
            vm.ThemeSecond = "#D9467C";
        }
        if (page == "general" && voiceState == "cloud" && App.CloudFolders.OnThisPc() is [var cloud, ..])
        {
            var made = new AppSettings();
            made.Output.Folder = Path.Combine(cloud.Path, AppInfo.Name);
            made.Output.FreeLocalCopies = true;
            made.Normalize();
            vm.SeedSettings(made);
        }
        // quality manual: a made-up RTX 3060 (no AV1: its card greyed) with 144 fps on a 60 Hz screen.
        if (page == "quality" && voiceState == "manual")
        {
            var made = new AppSettings();
            made.Video.Fps = 144;
            made.Normalize();
            vm.SeedSettings(made);
            caps = new CapsDto([], [], [], [], ["obs_nvenc_hevc_tex", "obs_nvenc_h264_tex", "obs_x264"], "32.2.2", RefreshHz: 60);
            status = new StatusDto(new Engine.EngineStatus(true, false, 60, 0, 0, 1000, 300, 300, "obs_nvenc_h264_tex", 2560, 1440,
                700, 600, @"D:\Clips", false, null), null, null, false, false, AppInfo.Version);
        }
        // quality av1-note: AV1 chosen (a made-up RTX 4070) on a Windows without the AV1 extension.
        if (page == "quality" && voiceState == "av1-note")
        {
            var made = new AppSettings();
            made.Video.Codec = VideoCodec.Av1;
            made.Normalize();
            vm.SeedSettings(made);
            SettingsViewModel.Plays = c => c != VideoCodec.Av1;
            caps = new CapsDto([], [], [], [], ["obs_nvenc_av1_tex", "obs_nvenc_hevc_tex", "obs_nvenc_h264_tex", "obs_x264"], "32.2.2", RefreshHz: 144);
            status = new StatusDto(new Engine.EngineStatus(true, false, 60, 0, 0, 1000, 300, 300, "obs_nvenc_av1_tex", 2560, 1440,
                700, 600, @"D:\Clips", false, null), null, null, false, false, AppInfo.Version);
        }
        // general check-idle|check-checking|check-uptodate|check-failed: the update row's Check now (never sent to an engine).
        if (page == "general" && voiceState is "check-idle" or "check-checking" or "check-uptodate" or "check-failed")
            status = new StatusDto(null, null, null, false, false, AppInfo.Version, Look: new Engine.Updates.UpdateLook(true, false, 1, Engine.Updates.LookResult.None));
        // voice <state>: the line naming the microphone Smart Save hears (a made-up one when no engine answered).
        if (page == "voice")
            caps ??= new CapsDto([], [], [new("Default", "default"), new("Microphone (USB Audio)", "usb")], [new("Default", "default")], [], "32.2.2", DefaultMic: "usb");
        // hotkeys warnings: Screenshot on Save's key and a bare W to pause instant replay (made up): the lines under the boxes.
        // hotkeys pad: Save on a pad combo, the pause on a single pad button, and the recording's box waiting for a press.
        if (page == "hotkeys" && voiceState is "warnings" or "pad")
        {
            var made = new AppSettings();
            if (voiceState == "warnings")
                (made.Hotkeys.Screenshot, made.Hotkeys.ToggleBuffer) = ("Alt+F8", "W");
            else
                (made.Hotkeys.Save, made.Hotkeys.ToggleBuffer) = ("Pad+View+RB", "Pad+Y");
            made.Normalize();
            vm.SeedSettings(made);
        }
        // hotkeys lengths: the mark key and two save lengths (made up), the second on the first one's key: its line names it.
        if (page == "hotkeys" && voiceState == "lengths")
        {
            var made = new AppSettings();
            made.Hotkeys.Mark = "Alt+F2";
            made.Hotkeys.Lengths = [new() { Seconds = 30, Key = "Alt+F3" }, new() { Seconds = 120, Key = "Alt+F3" }];
            made.Normalize();
            vm.SeedSettings(made);
        }
        vm.Seed(status, caps);
        // <page> applied: a change that built the recorder again applied by itself, the bar's short line saying so.
        // <page> after-recording: the same while a recording runs (it applies once the recording ends).
        if (voiceState is "applied" or "after-recording")
            vm.SayApplied(answered: true, recording: voiceState == "after-recording", replay: true);
        if (page == "general" && voiceState is "check-checking" or "check-uptodate" or "check-failed")
        {
            SettingsViewModel.PipeSend = _ => null;
            vm.CheckUpdatesNowCommand.Execute(null);
            if (voiceState != "check-checking")
                vm.Seed(status! with { Look = new Engine.Updates.UpdateLook(true, false, 2,
                    voiceState == "check-failed" ? Engine.Updates.LookResult.Failed : Engine.Updates.LookResult.UpToDate) }, caps);
        }
        ThemeAccent.Apply(app.Resources, ThemeChoice.Resolve(renderTheme));

        // share[-x|-tiktok|-instagram|-copy|-all|-picture|-working|-done|-failed|-posting|-posted|-post-failed|-all-posting|-all-done|-x-press|-all-x-press]: the share
        // panel over the Clips page (-copy: the whole clip copied, -done: a link made); -copysizes: Copy's sizes open under it,
        // -copy-toolong: a cut too long for 20 MB, -copying: converting to it; -opening-cloud: a clip kept online only, being read.
        bool share = page.StartsWith("share", StringComparison.Ordinal);
        var shareHost = share ? new RenderShareHost(page) : null;
        var window = new MainWindow(vm, shareHost, new RenderAccountsHost(page == "connections-again"));
        // A video over the picture is read on a thread of its own. The editor's canvas draws again when its picture comes
        // only once it is in a window (it listens from Loaded on); here it is in none, so the coming is noted for the wait below.
        bool overArrived = false;
        Edit.OverVideo.Arrived += () => overArrived = true;
        if (page == "connections-again")
            page = "connections";
        if (share)
            {
            var shown = window.ShowShare(page == "share-picture" ? RenderShareHost.Shot : RenderShareHost.Clip);
            shareHost!.Show(shown);
            if (page.StartsWith("share-phone", StringComparison.Ordinal))
                shown.ShowPhoneForRender(page["share-".Length..]); // phone[-opened|-saving|-saved|-expired|-preparing|-link]
        }
        else if (page is "status-latest" or "status-990" or "status-720") // status-990|-720: in a 1760×990 or 1280×720 window
            window.ShowPage("status");
        else if (page.StartsWith("editor", StringComparison.Ordinal))
        {
            // editor[-picture][-<state>][-share][-min][-simple|-advanced][-1080|-990|-900|-720|-600] on the test clip or a sample screenshot
            // (never the user's files): states empty (nothing added), part, speed, trim, long, sound, text, place, captions[-ask|-listening|-sources|-sources-made],
            // line, draw, shape, mixed, crop, zoom, zoomed, colors, music, addmedia, playbar, vertical-playbar, save, leave, add-nospace, and Advanced's
            // lib-<tab> (media, sound, text, captions, stickers, effects, transitions, colour, draw), keys, effect, over, flip, markers, many,
            // recording, export. The look is Advanced unless -simple; a
            // size suffix is the screen's (DIPs). In Advanced: nothing chosen shows the Add page; part the first part on its Video page's
            // Speed tab (the first); colors and sound the first part on its Colour or Sound tab; text the sample title on its Text tab,
            // place on its Place tab.
            window.FullScreenAllowed = false; // the editor's picture is of the page at its render size, never the screen
            string? clip = SampleClip();
            LoadRenderFfmpeg();
            window.ShowPage("clips");
            bool picture = page.Contains("-picture", StringComparison.Ordinal);
            string state = page.Replace("editor", "").Replace("-picture", "").Replace("-share", "").Replace("-min", "").Replace("-simple", "").Replace("-advanced", "")
                .Replace("-1080", "").Replace("-990", "").Replace("-900", "").Replace("-720", "").Replace("-600", "").Trim('-');
            string? source = picture && samples != null
                ? Directory.GetFiles(samples, "*.png", SearchOption.AllDirectories).OrderByDescending(File.GetLastWriteTime).FirstOrDefault()
                : clip;
            // No draft an earlier render left in its own data folder asks to be continued.
            if (SettingsStore.OwnDataFolder && Directory.Exists(Engine.Edit.EditDraft.DefaultFolder))
                Directory.Delete(Engine.Edit.EditDraft.DefaultFolder, recursive: true);
            // Auto captions with a stand-in (no model, no process, no download).
            var captions = new RenderCaptionMaker(present: state != "captions-ask", listening: state == "captions-listening", tracks: state.StartsWith("captions-sources", StringComparison.Ordinal));
            if (state.StartsWith("captions-sources", StringComparison.Ordinal) && clip != null)
                // the test clip with Kairos's own tracks: game, Discord, microphone, other sounds (KAIROS_RENDER_TRACKS: another such clip)
                source = Environment.GetEnvironmentVariable("KAIROS_RENDER_TRACKS") is { } tracks && File.Exists(tracks) ? tracks
                    : Path.Combine(Path.GetDirectoryName(clip)!, "clip-h264-5tracks.mp4");
            if (state == "vertical-camera" && clip != null)
            {
                // The test clip in a folder of its own with the upright test clip as its camera file (never the user's files).
                string folder = Path.Combine(Path.GetTempPath(), "Kairos", "render-camera");
                Directory.CreateDirectory(folder);
                source = Path.Combine(folder, "clip.mp4");
                File.Copy(clip, source, overwrite: true);
                File.Copy(Path.Combine(Path.GetDirectoryName(clip)!, "clip-vertical.mp4"), Engine.ClipLibrary.CameraOf(source), overwrite: true);
            }
            if (source != null && window.OpenEditor(source, picture, page.Contains("-share", StringComparison.Ordinal) ? Edit.EditorMode.Share : Edit.EditorMode.Library,
                    captions, new RenderMic()) is { } editor)
            {
                var m = editor.Model;
                m.EditorLayout = page.Contains("-simple", StringComparison.Ordinal) ? Edit.EditorLook.Simple : Edit.EditorLook.Advanced;
                var sample = state is "empty" or "nocuts" or "captions-ask" or "captions-intro" or "captions-listening" or "captions" or "captions-sources" or "captions-sources-made" or "recaption" or "addsound" or "music" or "addmedia" or "export-trim" or "draft" or "ramp" ? default : AddSampleItems(m);
                switch (state)
                {
                    case "part":
                        m.SelectPart(0);
                        break;
                    case "allparts":
                        // The video's name pressed: every part chosen (its name and each part show it), the panel on All parts; its
                        // tracks open under it when the clip has them (KAIROS_RENDER_CLIP).
                        m.SelectRow(Edit.TimelineRow.Video);
                        m.VideoOpen = m.HasSeparateTracks;
                        System.Threading.Thread.Sleep(800);
                        break;
                    case "speed":
                        // Part 2 at 2× chosen (part 1 back at 1×), with Speed open.
                        if (m.Project.Kept.Count < 2)
                            throw new InvalidOperationException("editor…speed: the clip has no second part (the sample splits only clips over 3 s)");
                        m.Apply(m.Project.WithParts([0], k => k with { Speed = 1 }).WithParts([1], k => k with { Speed = 2 }));
                        m.SelectPart(1);
                        if (m.IsSimple && m.SimpleTool != Edit.SimpleTool.Speed)
                            m.OpenToolCommand.Execute(Edit.SimpleTool.Speed);
                        System.Threading.Thread.Sleep(800);
                        break;
                    case "trim":
                        // The first part's end dragged a third of it in: its handles, the playhead on its new last moment.
                        m.SelectPart(0);
                        m.Apply(Edit.TimelineMath.WithPartEdge(m.Project, 0, start: false, -Edit.TimelineMath.PartEdgeOutput(m.Project, 0, start: false) / 3));
                        m.PlayheadOutput = Edit.TimelineMath.PartEdgeOutput(m.Project, 0, start: false) - Engine.Edit.EditProject.MinPiece;
                        System.Threading.Thread.Sleep(800);
                        break;
                    case "long":
                        // Zoomed in all the way mid-clip: each moment's picture, the frame ticks and the thin side scrollbar
                        // (once the timeline has its width, so it scrolls to the playhead).
                        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                        {
                            m.TimelineZoom = m.MaxZoom;
                            m.PlayheadOutput = m.Project.OutputDuration / 2;
                        });
                        break;
                    case "export":
                        editor.ShowExport();
                        break;
                    case "export-high" or "export-bitrate":
                        // A step of quality (its rate beside its name), or the rate picked by hand (its slider, the size following it).
                        editor.ShowExport();
                        m.ExportQualityLevel = (int)(state == "export-high" ? Engine.Edit.ExportQuality.High : Engine.Edit.ExportQuality.Custom);
                        break;
                    case "export-trim":
                        // A trim alone (KAIROS_RENDER_CLIP: an AV1 clip): the page opens on the clip's own format.
                        m.Apply(m.Project with { Kept = [new Engine.Edit.ClipSpan(0, m.Project.Duration / 2)] });
                        editor.ShowExport();
                        break;
                    case "transitions":
                        m.Apply(m.Project.SplitAt(m.Project.OutputDuration / 3).SplitAt(m.Project.OutputDuration * 2 / 3).WithTransition(0, Engine.Edit.TransitionKind.Fade));
                        m.EditMode = Edit.EditMode.Transitions;
                        System.Threading.Thread.Sleep(800);
                        break;
                    case "colours" or "colors":
                        m.Apply(m.Project with { Adjust = m.IsSimple ? new Engine.Edit.ColourAdjust(0.2, 0.3, -0.2) : new Engine.Edit.ColourAdjust(0.2, 0.3, -0.2, Temperature: 0.3, Shadows: 0.25) });
                        if (m.IsSimple)
                            m.OpenToolCommand.Execute(Edit.SimpleTool.Colors);
                        else
                        {
                            m.SelectPart(0); // Advanced's colours are on the Video page (nothing chosen is the Add page)
                            m.Tab = Edit.InspectorTab.Colour;
                        }
                        System.Threading.Thread.Sleep(800);
                        break;
                    case "freeze":
                        m.Apply(m.Project.FreezeAt(m.Project.OutputDuration / 2, 2, 0.05));
                        m.SelectPart(1);
                        System.Threading.Thread.Sleep(800);
                        break;
                    case "addsound" or "music":
                        // A made-up three-second tune added at the playhead, on through the cut and the faster part, chosen; music:
                        // nothing chosen, the Sound sheet open on the clip's sound and the added tune (Simple).
                        var parts = m.Project.SplitAt(2).SplitAt(3);
                        m.Apply(parts.WithoutParts([parts.PartAt(2.5)]).WithParts([0], k => k with { Speed = 2 }));
                        m.PlayheadOutput = 0.6;
                        var tune = new double[48000 * 3];
                        for (int i = 0; i < tune.Length; i++)
                            tune[i] = Math.Sin(2 * Math.PI * 220 * i / 48000.0) * (0.3 + 0.7 * Math.Abs(Math.Sin(Math.PI * 1.5 * i / 48000.0)));
                        string tuneFile = Path.Combine(Path.GetTempPath(), "Kairos", Text.IsArabic ? "موسيقى.wav" : "Music.wav");
                        Directory.CreateDirectory(Path.GetDirectoryName(tuneFile)!);
                        File.WriteAllBytes(tuneFile, Chime.ToWav(tune, 48000, 0.3));
                        m.AddSounds([tuneFile]);
                        m.Select(m.Project.Items.OfType<Engine.Edit.SoundItem>().Last());
                        if (state == "music")
                        {
                            m.ClearChoice();
                            if (m.IsSimple && m.SimpleTool != Edit.SimpleTool.Sound)
                                m.OpenToolCommand.Execute(Edit.SimpleTool.Sound);
                        }
                        System.Threading.Thread.Sleep(1500);
                        break;
                    case "freeze-zoom":
                        // The still zoomed into the right of the picture, the playhead a second into it.
                        m.Apply(m.Project.FreezeAt(m.Project.OutputDuration / 2, 2, 0.05));
                        int held = m.Project.Kept.ToList().FindIndex(k => k.Hold > 0);
                        m.SelectPart(held);
                        m.EditMode = Edit.EditMode.Zoom;
                        m.ZoomTo(new Rect(0.5, 0.25, 0.42, 0.42));
                        m.EditMode = Edit.EditMode.None;
                        m.PlayheadOutput = m.Project.ToOutput(m.Project.Kept[held].Start) + 1;
                        System.Threading.Thread.Sleep(800);
                        break;
                    case "picker" or "picker-details" or "picker-games" or "picker-home" or "picker-thispc":
                    {
                        // Windows' Open window over the editor: a made-up Videos folder (SamplePickerVideos, never the user's files)
                        // in a game's folder with two clips chosen (Large icons, or Details), in Kairos's folder of games, or this
                        // PC's own Home and This PC.
                        string game = state is "picker-home" or "picker-thispc" ? "" : Path.Combine(SamplePickerVideos(), "Kairos", "Valorant");
                        var picker = editor.OpenPicker(Edit.PickKind.Video, state switch
                        {
                            "picker-games" => Path.GetDirectoryName(game), "picker-home" => Edit.PickerSpot.Home, "picker-thispc" => Edit.PickerSpot.ThisPc, _ => game,
                        });
                        picker.UseDetails(state == "picker-details");
                        WaitUntil(() => picker.Settled, 20);
                        if (state is "picker" or "picker-details")
                            picker.Choose(Directory.GetFiles(game, "*.mp4").OrderByDescending(File.GetLastWriteTime).Skip(1).Take(2));
                        WaitUntil(() => picker.Settled, 20);
                        break;
                    }
                    case "tracks" when m.ClipTracks.Count > 1:
                        m.VideoOpen = true;
                        m.Apply(m.Project.SplitTrack(1, 1).SplitTrack(1, 2).WithTrackPieceLevel(1, 1, 2, 0));
                        m.ChooseTrack(1, 2.5);
                        System.Threading.Thread.Sleep(1500);
                        break;
                    case "sound":
                        // A clip's own tracks (KAIROS_RENDER_CLIP: a clip with them): the second muted, the first quieter; in Advanced
                        // the first part on its Sound tab.
                        if (m.ClipTracks.Count > 1)
                        {
                            m.ClipTracks[1].On = false;
                            m.ClipTracks[0].Level = 0.6;
                        }
                        if (m.IsAdvanced)
                        {
                            m.SelectPart(0);
                            m.Tab = Edit.InspectorTab.Sound;
                        }
                        break;
                    case "text":
                        m.Select(sample.Title);
                        break;
                    case "place":
                        m.Select(sample.Title);
                        m.Tab = Edit.InspectorTab.Place;
                        break;
                    case "captions" or "captions-ask" or "captions-intro" or "captions-listening" or "recaption":
                        m.CaptionsCommand.Execute(null);
                        if (state is "captions" or "captions-listening" or "recaption")
                            m.IntroStartCommand.Execute(null); // the explainer every press shows, answered
                        if (state is "captions" or "recaption")
                            m.DismissCaptionsNote();
                        if (state == "recaption")
                        {
                            m.CaptionsCommand.Execute(null); // pressed again: the panel, then "make them again?"
                            m.MakeAgainCommand.Execute(null);
                        }
                        break;
                    case "captions-sources": // the panel before anything is heard: the clip's voices, the browser's track off
                        m.CaptionsCommand.Execute(null);
                        break;
                    case "captions-sources-made": // the panel with captions made: each voice's count of lines, one not heard yet
                        m.CaptionsCommand.Execute(null);
                        m.IntroStartCommand.Execute(null);
                        m.DismissCaptionsNote();
                        m.CaptionsCommand.Execute(null);
                        break;
                    case "saving":
                        m.BeginSaving(replace: false, cancel: () => { });
                        m.ReportSaving(0.62);
                        break;
                    case "saved":
                        m.BeginSaving(replace: true, cancel: () => { });
                        m.FinishSaving();
                        break;
                    case "ramp":
                        // Three parts at 1× / 0.25× / 1×, the middle one chosen with its speed easing in and out.
                        double third = m.Project.Duration / 3;
                        var thirds = m.Project.SplitAt(third).SplitAt(2 * third);
                        m.Apply(thirds.WithParts([1], k => k with { Speed = 0.25, Ramp = true }));
                        m.SelectPart(1);
                        System.Threading.Thread.Sleep(800);
                        break;
                    case "recording":
                        // A voice-over a moment in, mid-edit (the picture shows a frame), on the Sound tab: the chip over the picture,
                        // the bar growing on the timeline.
                        m.LibraryTab = Edit.LibraryTab.Sound;
                        m.ShowRecording(Math.Min(0.4, m.Project.OutputDuration * 0.1), Math.Min(2.0, m.Project.OutputDuration * 0.6));
                        System.Threading.Thread.Sleep(800);
                        break;
                    case "over":
                        // The test clip again as a video over the picture, in a circle, chosen: its page with the colour removed, the mask and the blend.
                        if (clip != null)
                            m.AddOverVideos([clip]);
                        if (m.SelectedItem is Engine.Edit.VideoItem over)
                            m.Apply(m.Project.With(over with { Mask = Engine.Edit.MaskKind.Circle }));
                        System.Threading.Thread.Sleep(800);
                        break;
                    case "flip":
                        // The clip mirrored: the Video page's Zoom tab with the picture's flip and turn under the zoom.
                        m.FlipCommand.Execute("h");
                        m.SelectPart(0);
                        m.Tab = Edit.InspectorTab.Zoom;
                        System.Threading.Thread.Sleep(800);
                        break;
                    case "markers":
                        // Three flags on the ruler, the middle one chosen (the playhead goes to it).
                        double edit = m.Project.OutputDuration;
                        foreach (double at in new[] { 0.2, 0.5, 0.8 })
                        {
                            m.PlayheadOutput = edit * at;
                            m.AddMarkerCommand.Execute(null);
                        }
                        if (m.Project.Markers.Count > 1)
                            m.ChooseMarker(m.Project.Markers[1]);
                        System.Threading.Thread.Sleep(800);
                        break;
                    case "draft":
                        // This clip's draft found on opening: the question after the title.
                        m.OfferDraft(m.Project.SplitAt(1));
                        break;
                    case "add-nospace":
                        // Adding a clip with too little room on the clips' drive (made-up numbers).
                        m.BeginSaving(replace: false, cancel: () => { });
                        m.FailSaving(Edit.EditorViewModel.NoSpace("D:", 3_400_000_000), whole: true);
                        break;
                    case "reset":
                        m.ResetCommand.Execute(null); // "reset the clip?" over the edits
                        break;
                    case "shortcuts":
                        m.ShortcutsCommand.Execute(null);
                        break;
                    case "partlook":
                        m.SelectPart(1);
                        m.PartLooks.Single(l => l.Look == Engine.Edit.ColourLook.Mono).IsSelected = true;
                        m.SelectPart(0);
                        m.SelectPartRange(1);
                        break;
                    case "keys":
                        // A text that grows and turns between keys: chosen, its Place tab open, the playhead on its middle key.
                        var keyed = (Engine.Edit.EditItem)sample.Title;
                        double span = keyed.End - keyed.Start;
                        keyed = keyed.WithKey(new(span * 0.15, Engine.Edit.KeyProp.Scale, 1)).WithKey(new(span * 0.5, Engine.Edit.KeyProp.Scale, 1.3, 0, Engine.Edit.Ease.EaseOut))
                            .WithKey(new(span * 0.5, Engine.Edit.KeyProp.Rotation, -4)).WithKey(new(span * 0.85, Engine.Edit.KeyProp.Rotation, 3));
                        m.Apply(m.Project.With(keyed));
                        m.Select(keyed);
                        m.Tab = m.PageTabs[^1];
                        m.ChooseKey(span * 0.5);
                        break;
                    case "many":
                        m.SetChoice(m.Project.Items.Where(i => i is Engine.Edit.TextItem));
                        break;
                    case "effect":
                        // A tape look over the picture and a glitch on a track above it, the glitch chosen: its strength and speed.
                        m.AddEffectCommand.Execute(Engine.Edit.EffectKind.Vhs);
                        m.AddEffectCommand.Execute(Engine.Edit.EffectKind.Glitch);
                        break;
                    case "busy":
                        // Many things at once: lines of three colours and texts of two, drawn at the same moment.
                        double half = Math.Max(1, m.Project.Duration / 2);
                        var busy = m.Project;
                        foreach (var (hex, y) in new[] { ("#F48BA4", 0.2), ("#3DDC84", 0.3), ("#FFD54A", 0.4) })
                            busy = busy.With(new Engine.Edit.StrokeItem(Guid.NewGuid(), 0.5, half + 1,
                                [[new Point(0.5, y), new Point(0.6, y + 0.05), new Point(0.7, y)]], hex, 0.007));
                        busy = busy.With(sample.Title with { Id = Guid.NewGuid(), Text = Text.IsArabic ? "يا سلام" : "Clutch", ColorHex = "#3DDC84",
                            Start = 1, End = half + 2, Box = new Rect(0.55, 0.1, 0.3, 0.1) });
                        m.Apply(busy);
                        break;
                    case "line":
                        m.Select(sample.Line);
                        break;
                    case "draw":
                        m.EditMode = Edit.EditMode.Draw;
                        break;
                    case "shape":
                        m.Select(sample.Arrow);
                        break;
                    case "mixed":
                        m.Select(sample.Title);
                        m.Select(sample.Arrow, add: true);
                        break;
                    case "crop":
                        m.EditMode = Edit.EditMode.Crop;
                        break;
                    case "zoom-follow":
                        // A made-up pointer moving left to right: the zoomed part's page offers to follow it (switched on).
                        m.Apply(m.Project with { Pointer = new Engine.Edit.PointerTrail([.. Enumerable.Range(0, 60).Select(i => (i * 0.1, 0.2 + i * 0.01, 0.4))], m.Aspect) });
                        m.PlayheadOutput = m.Project.OutputDuration / 2;
                        m.SelectPart(m.Project.PartAt(m.PlayheadOutput));
                        m.EditMode = Edit.EditMode.Zoom;
                        m.ZoomTo(new Rect(0.3, 0.2, 0.42, 0.42));
                        m.EditMode = Edit.EditMode.None;
                        m.PartFollows = true;
                        System.Threading.Thread.Sleep(800);
                        break;
                    case "zoom" or "zoomed":
                        // The part playing zoomed into the right of the picture: the tool on (its box over the whole
                        // picture), or off (the preview zoomed, the part's Remove zoom).
                        m.PlayheadOutput = m.Project.OutputDuration / 2;
                        m.SelectPart(m.Project.PartAt(m.PlayheadOutput));
                        if (m.IsSimple && state == "zoom")
                            m.OpenToolCommand.Execute(Edit.SimpleTool.Zoom); // its sheet: how close, how to draw
                        m.EditMode = Edit.EditMode.Zoom;
                        m.ZoomTo(new Rect(0.5, 0.25, 0.42, 0.42));
                        if (state == "zoomed")
                            m.EditMode = Edit.EditMode.None;
                        break;
                    case "save":
                        m.PrimaryCommand.Execute(null); // "how to save it?"
                        break;
                    case "words":
                        // A caption word by word, its second word being said, chosen (the style tiles show the new one).
                        var said = new Engine.Edit.TextItem(Guid.NewGuid(), 0.2, 3.2, Text.IsArabic ? "يلا ادفعوا يسار" : "Okay push left", new Rect(0.25, 0.62, 0.5, 0.11),
                            "#FFFFFF", 0.07, Engine.Edit.TextEffect.Words, "segoe", Guid.NewGuid()) { WordStarts = [0, 0.6, 1.4] };
                        m.Apply(m.Project.With(said));
                        m.PlayheadOutput = m.Project.ToOutput(1.0);
                        m.Select(said);
                        System.Threading.Thread.Sleep(800);
                        break;
                    case "picker-image":
                    {
                        // The same game's folder for a picture: only its screenshots.
                        var picker = editor.OpenPicker(Edit.PickKind.Image, Path.Combine(SamplePickerVideos(), "Kairos", "Valorant"));
                        picker.UseDetails(false);
                        WaitUntil(() => picker.Settled, 20);
                        break;
                    }
                    case "image":
                        // A made-up round logo (drawn here into a temp folder, never the user's) over the clip, chosen.
                        string logoFile = Path.Combine(Path.GetTempPath(), "Kairos", "render-logo.png");
                        Directory.CreateDirectory(Path.GetDirectoryName(logoFile)!);
                        var logo = new DrawingVisual();
                        using (var dc = logo.RenderOpen())
                        {
                            dc.DrawEllipse((Brush)window.FindResource("Accent"), null, new Point(128, 128), 120, 120);
                            dc.DrawEllipse((Brush)window.FindResource("Bg"), null, new Point(128, 128), 60, 60);
                        }
                        var logoBitmap = new RenderTargetBitmap(256, 256, 96, 96, PixelFormats.Pbgra32);
                        logoBitmap.Render(logo);
                        var logoPng = new PngBitmapEncoder();
                        logoPng.Frames.Add(BitmapFrame.Create(logoBitmap));
                        using (var logoOut = File.Create(logoFile))
                            logoPng.Save(logoOut);
                        m.AddImages([logoFile]);
                        System.Threading.Thread.Sleep(800);
                        break;
                    case "vertical" or "vertical-blur" or "vertical-camera" or "vertical-playbar":
                        // The clip made 9:16: cropped (window a little to the left), over its blurred copy, or under its camera;
                        // vertical-playbar: cropped, with Simple's play bar over the narrow picture.
                        m.ShapeKey = state switch { "vertical-blur" => "blur", "vertical-camera" => "camera", _ => "fill" };
                        m.ShapePosition = 0.3;
                        m.PlayheadOutput = Math.Max(0, m.Project.OutputDuration - 1);
                        if (state == "vertical-playbar")
                            editor.ShowPlayBarForPicture();
                        System.Threading.Thread.Sleep(1500);
                        break;
                    case "leave":
                        m.CloseCommand.Execute(null); // "leave without saving?"
                        break;
                    case "playbar":
                        editor.ShowPlayBarForPicture(); // Simple's play bar over the picture, as the mouse on it shows it
                        break;
                    case "nocuts":
                        m.LibraryTab = Edit.LibraryTab.Transitions; // the clip whole, in one part: the pane says a cut comes first
                        break;
                    case var tab when tab.StartsWith("lib-", StringComparison.Ordinal) && Enum.TryParse<Edit.LibraryTab>(tab[4..], ignoreCase: true, out var open):
                        // Advanced's library on that tab; where its pane has no room beside the rail, flown out over the picture.
                        m.LibraryTab = open;
                        editor.UpdateLayout();
                        if (editor.Library is { Flies: true } library)
                            library.Tabs[Edit.LibraryTabs.For(m.IsPicture).ToList().IndexOf(open)].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                        break;
                    case "" or "empty" or "tracks" or "fontlist" or "colour" or "addmedia":
                        break; // the editor as it opens (a clip with one track has no tracks to show; the font list, colour picker and Add media's menu come after)
                    default:
                        // A misspelt state would render the plain editor and pass for it.
                        Console.Error.WriteLine($"no editor state '{state}' in '{page}'");
                        return 2;
                }
            }
        }
        else if (page is "video-viewer" or "video-viewer-speed" or "video-viewer-full" or "video-viewer-tip")
        {
            // A test clip from the repository (never the user's), in Kairos's own player with OBS's FFmpeg for its frames.
            if (SampleClip() is { } clip)
            {
                LoadRenderFfmpeg();
                window.ShowPage("clips");
                window.Library.Refresh();
                window.ShowVideo(new ClipItem
                {
                    Path = clip, Name = "Desktop 2026-10-16 18-20-05", App = "Desktop",
                    Time = new DateTime(2026, 10, 16, 18, 20, 5), Size = new FileInfo(clip).Length,
                });
                WaitUntil(() => window.VideoLayer.Ready, 10); // the clip opens on its own thread
                window.VideoLayer.ShowControlsForPicture();
                if (page == "video-viewer-full")
                    window.VideoLayer.ShowFullForRender(); // its top strip over the picture, with the controls
            }
        }
        else if (samples != null && !live)
        {
            window.ShowPage("clips");
            window.Library.Refresh(); // here, not off the window's thread: the picture is taken next
            // clips-chosen | clips-confirm: two cards chosen, with the floating bar (asking to delete for good).
            // clips-phone[-preparing|-saving|-saved]: five chosen files' card to the phone over the Library (no server).
            if (page is "clips-chosen" or "clips-confirm" || page.StartsWith("clips-phone", StringComparison.Ordinal))
            {
                foreach (var card in window.Library.Items.Take(2))
                    card.IsSelected = true;
                if (page == "clips-confirm")
                    window.Library.AskPermanentCommand.Execute(null);
                if (page.StartsWith("clips-phone", StringComparison.Ordinal))
                    window.ShowPhoneForRender(page.Replace("clips-phone", "phone-many"));
            }
            // clips-preparing: the first card's H.264 copy being made for a drag (an HEVC clip), 37 % done.
            if (page == "clips-preparing" && window.Library.Items.FirstOrDefault() is { } first)
            {
                first.Preparing = true;
                first.PrepareProgress = 0.37;
            }
            // clips-pictures: the second card kept with the star (shown only, its list untouched). clips-rename: the first
            // card's title being typed over, the second saying its last rename failed.
            if (page.Replace("-min", "") is "clips-pictures" or "clips-rename" && window.Library.Items.Skip(1).FirstOrDefault() is { } second)
                second.IsKept = true;
            if (page == "clips-rename" && window.Library.Items.Count > 1)
            {
                window.Library.Items[0].IsRenaming = true;
                window.Library.Items[1].RenameError = Text.Get("clips.renameFailed");
            }
            // clips-hover: the first video card playing its clip, as when the mouse rests on it (muted).
            if (page == "clips-hover")
                LoadRenderFfmpeg(); // the card plays once the page is laid out, below
            if (page == "viewer")
            {
                // The newest picture, as the Library lists it (so its arrows know what is before and after it).
                window.ShowPicture(Directory.GetFiles(samples, "*.png", SearchOption.AllDirectories).OrderByDescending(File.GetLastWriteTime).First());
                WaitUntil(() => window.PictureLayer.Ready, 10); // the full picture is read on its own thread
            }
        }
        else
            window.ShowPage(page == "dropper" ? "general" : page.EndsWith("-min", StringComparison.Ordinal) ? page[..^4] : page); // <page>-min: at the smallest size; dropper: drawn on its own below
        // looks: the hub; looks colours|filters|trophies|achievements: that feature's own page.
        if (page.StartsWith("looks", StringComparison.Ordinal) && Enum.TryParse<GamingView>(voiceState, ignoreCase: true, out var gaming))
            vm.GamingView = gaming;
        var root = (FrameworkElement)window.Content;
        window.Content = null;
        // share-emoji: the caption's emoji picker on its own (it opens in a popup, outside the window's picture).
        if (page == "share-emoji")
        {
            var picker = window.TakeEmojiPicker();
            picker.DataContext = vm;
            root = new System.Windows.Controls.Border { Padding = new Thickness(24), Child = picker, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        }
        // editor-fontlist / editor-colour: the text tool's font list and colour picker on their own (they open in popups).
        if (page == "editor-fontlist")
            root = Standalone(FontList());
        else if (page == "editor-colour")
            root = Standalone(new Edit.ColourPicker { Colour = "#F48BA4" });
        // dropper: the eyedropper's loupe over a fixed picture (no screen is copied, no window opens).
        else if (page == "dropper")
            root = DropperPicture();
        // share-copysizes: Copy's sizes as they open under it; audio separate-add: "+ Add source" open (popups: drawn over
        // the page here, once it is laid out).
        bool addSource = page == "audio" && voiceState is "separate-add" or "separate-rode-add" or "separate-full-add" or "separate-mixer-add";
        bool addMedia = page.StartsWith("editor", StringComparison.Ordinal) && page.Contains("-addmedia", StringComparison.Ordinal); // Simple's Add media open
        // general[-min] theme-first|theme-second: the Theme card's first or second circle with its picker open under it.
        bool themePicker = page.Replace("-min", "") == "general" && voiceState is "theme-first" or "theme-second";
        var sizesLayer = page is "share-copysizes" or "video-viewer-speed" or "video-viewer-tip" or "clips-card-menu" || addSource || addMedia || themePicker ? new System.Windows.Controls.Canvas() : null;
        if (sizesLayer != null)
            root = new System.Windows.Controls.Grid { Children = { root, sizesLayer } };
        root.DataContext = vm;
        root.FlowDirection = window.FlowDirection;
        TextOptions.SetTextFormattingMode(root, TextFormattingMode.Ideal);
        var border = new System.Windows.Controls.Border
        {
            Background = (Brush)app.Resources["Bg"],
            Child = root,
            FlowDirection = window.FlowDirection,
        };
        border.SetResourceReference(System.Windows.Controls.Control.FontFamilyProperty, "UiFont");
        System.Windows.Documents.TextElement.SetFontFamily(border, (FontFamily)app.Resources["UiFont"]);
        System.Windows.Documents.TextElement.SetFontSize(border, 13); // the window's own (MainWindow.xaml)
        System.Windows.Documents.TextElement.SetForeground(border, (Brush)app.Resources["TextPrimary"]);

        // The window's own default size, or (…-min) the smallest it can be made, or (editor…-1080|-720|-600) that screen's size.
        // The audio states are as tall as their whole page, so every row shows; <page> tall: any page's whole length.
        var size = (page.StartsWith("editor", StringComparison.Ordinal) || page is "status-990" or "status-720") && EditorScreen(page) is { } screen ? screen
            : page.EndsWith("-min", StringComparison.Ordinal) ? new Size(window.MinWidth, Environment.GetEnvironmentVariable("KAIROS_RENDER_TALL") == "1" ? 1500 : window.MinHeight) // TALL: the smallest width, the page's whole length
            : new Size(window.Width, audioState ? (voiceState is "separate-mixer" or "separate-mixer-add" ? 2600 : 1240) : voiceState is "tall" or "cloud" or "camera" or "apps" or "apps-win10" or "disk" or "colours" ? 1500
                : voiceState == "filters" ? 2100 : voiceState == "achievements" ? 2000 : window.Height);
        for (int i = 0; i < 12; i++)
        {
            border.Measure(size);
            border.Arrange(new Rect(size));
            border.UpdateLayout();
            Pump();
            Thread.Sleep(150);
        }
        // audio separate-mixer: the microphone row's More open (the Expander is the page's own, nothing binds its state).
        if (page == "audio" && voiceState == "separate-mixer" && FindChild<System.Windows.Controls.Expander>(root) is { } more)
        {
            more.IsExpanded = true;
            for (int i = 0; i < 4; i++)
            {
                border.Measure(size);
                border.Arrange(new Rect(size));
                border.UpdateLayout();
                Pump();
            }
        }
        // The picture of a video over the picture, asked for by the first drawing above: waited for (two seconds at most), then drawn.
        if ((overArrived || Edit.OverVideo.Open > 0) && FindChild<Edit.EditCanvas>(root) is { } overCanvas)
        {
            WaitUntil(() => overArrived, 2);
            overCanvas.InvalidateVisual();
            border.UpdateLayout();
        }
        // hotkeys pad: the recording's box as it waits for a press (nothing takes focus off screen).
        if (page == "hotkeys" && voiceState == "pad" && FindChild<HotkeyBox>(root, b => b.Hotkey == vm.HkRecord) is { } waiting)
        {
            waiting.ShowPrompt();
            border.UpdateLayout();
        }
        // clips-hover: the first video card's clip playing, a little way in.
        if (page == "clips-hover" && FindChild<Pages.ClipsPage>(root) is { } clipsPage && window.Library.Items.FirstOrDefault(i => !i.IsPicture) is { } video
            && clipsPage.PictureOf(video) is Fitted { Child: System.Windows.Controls.Grid cardPicture })
        {
            clipsPage.PlayCard(cardPicture);
            WaitUntil(() => clipsPage.CardPlaying, 10);
            WaitUntil(() => false, 1.5);
            border.UpdateLayout();
        }

        // clips-card-actions / clips-card-menu: the first video card as the mouse leaves it: its Edit and Share over the
        // picture and its actions (as a hover sets them), or its right-click menu (drawn below, at the picture's middle).
        Pages.ClipsPage? cardPage = null;
        ClipItem? cardClip = null;
        System.Windows.Controls.Grid? cardPicture2 = null;
        if (page is "clips-card-actions" or "clips-card-menu" && FindChild<Pages.ClipsPage>(root) is { } clipsPage2
            && window.Library.Items.FirstOrDefault(i => !i.IsPicture) is { } video2 && clipsPage2.PictureOf(video2) is Fitted { Child: System.Windows.Controls.Grid picture2 })
        {
            (cardPage, cardClip, cardPicture2) = (clipsPage2, video2, picture2);
            var clipCard = clipsPage2.FindResource("ClipCard");
            if (page == "clips-card-actions" && FindAncestor<System.Windows.Controls.ContentPresenter>(picture2, p => ReferenceEquals(p.ContentTemplate, clipCard)) is { ContentTemplate: { } cardTemplate } presenter)
            {
                ((System.Windows.Controls.ContentControl)cardTemplate.FindName("ShareSlot", presenter)).ContentTemplate = (DataTemplate)clipsPage2.FindResource("CardShare");
                ((System.Windows.Controls.ContentControl)cardTemplate.FindName("ActionsSlot", presenter)).ContentTemplate = (DataTemplate)clipsPage2.FindResource("CardActions");
                ((System.Windows.Controls.Border)cardTemplate.FindName("Card", presenter)).Background = (Brush)clipsPage2.FindResource("CardHover");
                border.UpdateLayout();
            }
        }

        const double scale = 1.5;
        if (sizesLayer != null)
        {
            // The menu drawn on its own (a ContextMenu takes no parent), then put where it opens: under its tile.
            // video-viewer-tip: the Share button's tooltip, with its key, drawn the same way under the button.
            FrameworkElement menu;
            FrameworkElement tile;
            bool above = false;
            if (page == "video-viewer-tip")
                (menu, tile) = (new System.Windows.Controls.ToolTip { Content = window.VideoLayer.ShareButton.ToolTip }, window.VideoLayer.ShareButton);
            else if (page == "clips-card-menu" && cardPage != null)
                (menu, tile) = (cardPage.CardMenu(cardClip!, cardPicture2!), cardPicture2!);
            else if (themePicker)
            {
                (menu, tile) = FindChild<ThemeSquare>(root)!.TakePicker(second: voiceState == "theme-second");
                menu.DataContext = vm; // out of its pop-up: the page's model no longer reaches it
                Pump(); // its bindings take the model
            }
            else
            {
                var popup = addSource ? Pages.AudioPage.AddSourceMenu(vm, FindChild<Pages.AudioPage>(root)!.AddSourceButton)
                    : addMedia ? window.EditorNow!.AddMediaMenu!
                    : page == "video-viewer-speed" ? window.VideoLayer.SpeedMenu() : window.CopySizes();
                (menu, tile, above) = (popup, (FrameworkElement)popup.PlacementTarget, popup.Placement == System.Windows.Controls.Primitives.PlacementMode.Top);
            }
            menu.FlowDirection = window.FlowDirection;
            menu.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            menu.Arrange(new Rect(menu.DesiredSize));
            menu.UpdateLayout();
            var drawn = new RenderTargetBitmap((int)Math.Ceiling(menu.ActualWidth * scale), (int)Math.Ceiling(menu.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            drawn.Render(menu);
            var image = new System.Windows.Controls.Image { Source = drawn, Width = menu.ActualWidth, Height = menu.ActualHeight };
            // Under its tile, or (the player's menus) over it; a card's menu at the mouse, here the picture's middle.
            bool atMiddle = page == "clips-card-menu";
            var at = tile.TranslatePoint(atMiddle ? new Point(tile.ActualWidth / 2, tile.ActualHeight / 2) : new Point(0, above ? -menu.ActualHeight : tile.ActualHeight + (page == "video-viewer-tip" ? 6 : 0)), sizesLayer);
            // From the tile's far edge across it (in a right-to-left layout both count from the right): a menu wider than
            // its button opens over the page, as Windows keeps it on the screen. A tooltip, Add media's menu (its tile mid-row)
            // and a Theme circle's picker start at their button's start.
            System.Windows.Controls.Canvas.SetLeft(image, atMiddle || page == "video-viewer-tip" || addMedia || themePicker ? at.X : at.X + tile.ActualWidth - menu.ActualWidth);
            System.Windows.Controls.Canvas.SetTop(image, at.Y + (themePicker ? 6 : 0)); // the pop-up's VerticalOffset
            sizesLayer.Children.Add(image);
            border.Measure(size);
            border.Arrange(new Rect(size));
            border.UpdateLayout();
        }
        var bitmap = new RenderTargetBitmap((int)(size.Width * scale), (int)(size.Height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(border);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPng))!);
        using (var file = File.Create(outPng))
            encoder.Save(file);
        window.Close();
        // The made-up temp folder goes; a folder given in KAIROS_RENDER_SAMPLES is kept.
        if (samples != null && Environment.GetEnvironmentVariable("KAIROS_RENDER_SAMPLES") != samples)
            try
            {
                Directory.Delete(samples, recursive: true);
            }
            catch (IOException)
            {
            }
        return 0;
    }

    /// <summary>A drawn sample screenshot as the live preview gets it: 640 wide, BGRA.</summary>
    static Engine.ScreenshotFrame SamplePreview(string folder)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.UriSource = new Uri(Directory.GetFiles(folder, "*.png", SearchOption.AllDirectories).Order().First());
        image.DecodePixelWidth = PreviewWire.MaxWidth;
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.EndInit();
        var pixels = new FormatConvertedBitmap(image, PixelFormats.Bgr32, null, 0);
        var bytes = new byte[pixels.PixelWidth * pixels.PixelHeight * 4];
        pixels.CopyPixels(bytes, pixels.PixelWidth * 4, 0);
        return new Engine.ScreenshotFrame(bytes, pixels.PixelWidth, pixels.PixelHeight);
    }

    /// <summary>Made-up clips and screenshots in a temp folder, or the folder KAIROS_RENDER_SAMPLES names.</summary>
    static string SamplePictures()
    {
        if (Environment.GetEnvironmentVariable("KAIROS_RENDER_SAMPLES") is { } given && Directory.Exists(given))
            return given;
        string root = Path.Combine(Path.GetTempPath(), "kairos-render-pictures-" + Guid.NewGuid().ToString("N"));
        var start = DateTime.Now.AddHours(-1);
        void Picture(string folder, string name, System.Drawing.Color top, System.Drawing.Color bottom, int minutes)
        {
            string path = Path.Combine(root, folder, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var bmp = new System.Drawing.Bitmap(1280, 720))
            using (var g = System.Drawing.Graphics.FromImage(bmp))
            {
                using var sky = new System.Drawing.Drawing2D.LinearGradientBrush(new System.Drawing.Rectangle(0, 0, 1280, 720), top, bottom, 90f);
                g.FillRectangle(sky, 0, 0, 1280, 720);
                using var sun = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(230, 255, 214, 160));
                g.FillEllipse(sun, 860, 140, 180, 180);
                using var hills = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(255, 40, 30, 38));
                g.FillPolygon(hills, [new(0, 720), new(0, 520), new(260, 430), new(520, 540), new(820, 440), new(1280, 560), new(1280, 720)]);
                bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
            File.SetLastWriteTime(path, start.AddMinutes(minutes));
        }
        // Today, yesterday and earlier this week, so the Library shows its day headings.
        Picture("Elden Ring", "Elden Ring 2026-10-15 21-30-00.png", System.Drawing.Color.FromArgb(255, 244, 139, 164), System.Drawing.Color.FromArgb(255, 72, 52, 54), 30);
        Picture("Elden Ring", "Elden Ring 2026-10-14 21-12-00.png", System.Drawing.Color.FromArgb(255, 120, 150, 220), System.Drawing.Color.FromArgb(255, 46, 39, 38), -24 * 60);
        Picture("Desktop", "Desktop 2026-10-12 20-50-00.png", System.Drawing.Color.FromArgb(255, 255, 201, 60), System.Drawing.Color.FromArgb(255, 60, 40, 30), -3 * 24 * 60);
        Picture("Apex Legends", "Apex Legends 2026-10-14 18-05-00.png", System.Drawing.Color.FromArgb(255, 90, 200, 170), System.Drawing.Color.FromArgb(255, 40, 46, 44), -27 * 60);
        string video = Path.Combine(root, "Elden Ring", "Elden Ring 2026-10-15 21-20-00.mp4");
        // The repository's test clip, so its card shows its picture and length (or a blank file when it is not there).
        if (SampleClip() is { } clip)
            File.Copy(clip, video);
        else
            File.WriteAllBytes(video, new byte[64 * 1024]);
        File.SetLastWriteTime(video, start.AddMinutes(20));
        return root;
    }

    /// <summary>
    /// A made-up Videos folder in temp for the picker's renders (never the user's): Kairos's game folders with copies of the
    /// repository's test clips and drawn screenshots, dated over the last days; the picker takes it as the Videos folder.
    /// </summary>
    static string SamplePickerVideos()
    {
        string videos = Path.Combine(Path.GetTempPath(), "Kairos", "render-picker", "Videos");
        if (Directory.Exists(videos))
            Directory.Delete(videos, recursive: true);
        var clips = new List<string>();
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null && clips.Count == 0; dir = dir.Parent)
            clips.AddRange(new[] { "clip-h264.mp4", "clip-h264-5tracks.mp4", "clip-av1-2tracks.mp4" }
                .Select(name => Path.Combine(dir.FullName, "tests", "Kairos.Tests", "Fixtures", "Share", name)).Where(File.Exists));
        if (clips.Count == 0 && SampleClip() is { } one)
            clips.Add(one);
        var now = DateTime.Now;
        int made = 0;
        void Clip(string game, double hoursAgo)
        {
            var when = now.AddHours(-hoursAgo);
            string path = Path.Combine(videos, "Kairos", game, $"{game} {when:yyyy-MM-dd HH-mm-ss}.mp4");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (clips.Count > 0)
                File.Copy(clips[made++ % clips.Count], path);
            else
                File.WriteAllBytes(path, []);
            File.SetLastWriteTime(path, when);
        }
        void Shot(string game, double hoursAgo, System.Drawing.Color top, System.Drawing.Color bottom)
        {
            var when = now.AddHours(-hoursAgo);
            string path = Path.Combine(videos, "Kairos", game, $"{game} {when:yyyy-MM-dd HH-mm-ss}.png");
            using (var bmp = new System.Drawing.Bitmap(1280, 720))
            using (var g = System.Drawing.Graphics.FromImage(bmp))
            {
                using var sky = new System.Drawing.Drawing2D.LinearGradientBrush(new System.Drawing.Rectangle(0, 0, 1280, 720), top, bottom, 90f);
                g.FillRectangle(sky, 0, 0, 1280, 720);
                using var hills = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(255, 40, 30, 38));
                g.FillPolygon(hills, [new(0, 720), new(0, 520), new(300, 440), new(620, 540), new(900, 430), new(1280, 560), new(1280, 720)]);
                bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
            File.SetLastWriteTime(path, when);
        }
        foreach (double hours in new[] { 0.5, 1.2, 3, 26, 27.5, 50, 74 })
            Clip("Valorant", hours);
        foreach (double hours in new[] { 5, 29, 100 })
            Clip("Apex Legends", hours);
        foreach (double hours in new[] { 8, 30, 54, 120 })
            Clip("Elden Ring", hours);
        foreach (double hours in new[] { 2, 75 })
            Clip("Desktop", hours);
        Shot("Valorant", 0.8, System.Drawing.Color.FromArgb(255, 244, 139, 164), System.Drawing.Color.FromArgb(255, 72, 52, 54));
        Shot("Valorant", 4, System.Drawing.Color.FromArgb(255, 120, 150, 220), System.Drawing.Color.FromArgb(255, 46, 39, 38));
        Shot("Valorant", 28, System.Drawing.Color.FromArgb(255, 255, 201, 60), System.Drawing.Color.FromArgb(255, 60, 40, 30));
        // Each game's folder dated by its newest clip, as recording leaves it.
        foreach (string game in Directory.GetDirectories(Path.Combine(videos, "Kairos")))
            Directory.SetLastWriteTime(game, Directory.GetFiles(game).Max(File.GetLastWriteTime));
        Edit.PickerRules.SampleVideos = videos;
        return videos;
    }

    /// <summary>
    /// Checks that an open settings window picks up an outside change to settings.json instead of keeping
    /// (and later saving) a stale copy. The file is restored afterwards.
    /// </summary>
    public static int SelfTestReload(TextWriter output)
    {
        string path = SettingsStore.DefaultPath;
        string backup = File.ReadAllText(path);
        try
        {
            CreateApplication();
            var vm = new SettingsViewModel();
            vm.Start();
            bool before = vm.Mic;
            var changed = SettingsStore.Load(path);
            changed.Audio.Mic = !before;
            SettingsStore.Save(path, changed);
            for (int i = 0; i < 30 && vm.Mic == before; i++)
            {
                Pump();
                Thread.Sleep(100);
            }
            bool reloaded = vm.Mic != before;
            vm.Stop();
            output.WriteLine($"reload: before={before} after={vm.Mic} reloaded={reloaded}");
            return reloaded ? 0 : 1;
        }
        finally
        {
            File.WriteAllText(path, backup);
        }
    }

    /// <summary>The nearest element above <paramref name="child"/> of type <typeparamref name="T"/> that <paramref name="which"/> accepts.</summary>
    static T? FindAncestor<T>(DependencyObject child, Func<T, bool> which) where T : DependencyObject
    {
        for (var at = VisualTreeHelper.GetParent(child); at != null; at = VisualTreeHelper.GetParent(at))
            if (at is T found && which(found))
                return found;
        return null;
    }

    static T? FindChild<T>(DependencyObject parent, Func<T, bool>? which = null) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T found && (which == null || which(found)))
                return found;
            if (FindChild(child, which) is { } deeper)
                return deeper;
        }
        return null;
    }

    /// <summary>
    /// Made-up sign-ins for the Connections page (X and TikTok connected; connections-again: X's page asked to sign in
    /// again during a post); nothing is read or changed.
    /// </summary>
    sealed class RenderAccountsHost(bool xAskedAgain = false) : IAccountsHost
    {
        public bool AskedToSignInAgain(SharePlatform platform) => xAskedAgain && platform == SharePlatform.X;
        public bool Available => true;
        public Task<IReadOnlyDictionary<SharePlatform, bool>> SignedIn() => Task.FromResult<IReadOnlyDictionary<SharePlatform, bool>>(
            new Dictionary<SharePlatform, bool> { [SharePlatform.X] = true, [SharePlatform.TikTok] = true, [SharePlatform.Instagram] = false });
        public Task<bool> SignIn(SharePlatform platform) => Task.FromResult(false);
        public Task SignOut(SharePlatform platform) => Task.CompletedTask;
        public Task SignOutAll() => Task.CompletedTask;
        public IReadOnlyDictionary<SharePlatform, bool>? LastKnown() => null;
        public void Remember(IReadOnlyDictionary<SharePlatform, bool> state) { }
    }

    /// <summary>A share panel with a made-up 5:00 1440p60 H.264 clip; nothing is converted, copied or opened.</summary>
    sealed class RenderShareHost(string page) : IShareHost
    {
        public string SharedFolder => @"D:\Clips\Shared";
        public const string Clip = @"D:\Clips\ELDEN RING\ELDEN RING 2026-10-12 21-04-55.mp4";
        public const string Shot = @"D:\Clips\ELDEN RING\ELDEN RING 2026-10-15 21-30-00.png";
        readonly string _state = page.Contains('-') ? page[(page.IndexOf('-') + 1)..] : "";

        public MediaInfo Probe(string clip) => _state == "failed"
            ? throw new Engine.Share.ShareException("No H.264 encoder could be started.", "share.err.encoder")
            : new MediaInfo(300, 2560, 1440, 60, "h264", "aac", 192_000, 3, Bytes: 333_000_000);

        public ShareResult Transcode(string source, string target, SharePlan plan, long maxBytes, IProgress<double> progress, CancellationToken ct)
        {
            if (_state == "copying")
            {
                // Caught part way: the ring shows 37 % (this thread never ends; the render exits).
                progress.Report(0.37);
                Thread.Sleep(Timeout.Infinite);
            }
            return new(target, 18_240_000, "h264_nvenc");
        }

        public ShareResult Cut(string source, string target, double start, double end, IProgress<double> progress, CancellationToken ct) =>
            new(target, 33_000_000, "copy");
        public bool CopyToClipboard(string? file, string? text) => true;
        // share-picture: a drawn picture (no game in it) in the share panel.
        public SharePicture? ReadPicture(string path)
        {
            if (_state != "picture")
                return null;
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(0xF4, 0x8B, 0xA4), Color.FromRgb(0x48, 0x34, 0x36), 90), null, new Rect(0, 0, 1280, 720));
                dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0xFF, 0xD6, 0xA0)), null, new Point(950, 230), 90, 90);
                var hills = new StreamGeometry();
                using (var g = hills.Open())
                {
                    g.BeginFigure(new Point(0, 720), true, true);
                    g.PolyLineTo([new Point(0, 520), new Point(260, 430), new Point(520, 540), new Point(820, 440), new Point(1280, 560), new Point(1280, 720)], true, false);
                }
                dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(0x28, 0x1E, 0x26)), null, hills);
            }
            var bitmap = new RenderTargetBitmap(1280, 720, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            bitmap.Freeze();
            return new SharePicture(bitmap, 2560, 1440, 2_400_000);
        }
        public ShareResult MakeJpeg(string source, string target, long maxBytes) => new(target, maxBytes, "jpeg");
        public bool CopyPicture(string path) => true;
        public void Launch(string target) { }
        public Task<PublishOutcome> Publish(SharePlatform platform, string file, string caption, Action<string> status, CancellationToken ct)
        {
            // all-posting: X done, TikTok uploading, Instagram posting; all-done: Instagram needs the user; x-press: X's
            // window up for the user to press Post; all-x-press: that, with TikTok uploading and Instagram posting.
            if (_state == "post-failed" || (_state == "all-failed" && platform == SharePlatform.TikTok)) // share-post-failed: the clip was ready, the site could not be reached
                return Task.FromException<PublishOutcome>(new System.Net.Http.HttpRequestException("made up"));
            if (_state == "youtube-press") // share-youtube-press: Studio has the file and the title; the user picks and presses Publish
            {
                status("share.pub.pressPublish");
                return new TaskCompletionSource<PublishOutcome>().Task;
            }
            // share-line: the panel closed while TikTok uploads; -done: closed while X posted, then it finished.
            if (_state is "line" or "line-done")
            {
                status("share.pub.uploading");
                _vm?.Close();
                return _state == "line" ? new TaskCompletionSource<PublishOutcome>().Task
                    : Task.FromResult(new PublishOutcome(PublishResult.Posted, "https://x.com/kairos/status/1"));
            }
            bool pending = _state is "posting" or "x-press" or "all-x-press" || (_state == "all-posting" && platform != SharePlatform.X);
            status(_state == "x-press" || (_state == "all-x-press" && platform == SharePlatform.X) ? "share.pub.pressPost"
                : _state == "posting" || (pending && platform == SharePlatform.TikTok) ? "share.pub.uploading" : "share.pub.posting");
            if (pending)
                return new TaskCompletionSource<PublishOutcome>().Task;
            return Task.FromResult(_state == "all-done" && platform == SharePlatform.Instagram
                ? new PublishOutcome(PublishResult.NeedsUser, Detail: "share")
                : new PublishOutcome(PublishResult.Posted, "https://x.com/kairos/status/1"));
        }
        public void RevealSite(SharePlatform platform) { }
        /// <summary>Every frame is the render thumbnail (KAIROS_RENDER_THUMB), so the trim bar has pictures.</summary>
        public void GrabFrames(string clip, double[] times, int width, bool exact, Action<int, BitmapSource?> done)
        {
            if (Environment.GetEnvironmentVariable("KAIROS_RENDER_THUMB") is not { } png || !File.Exists(png))
                return;
            var image = new BitmapImage(new Uri(Path.GetFullPath(png)));
            image.Freeze();
            for (int i = 0; i < times.Length; i++)
                done(i, image);
        }
        public void ReleaseFrames() { }
        public BitmapSource? Play(string clip, double from, double to, int width, int height, Action<double> position, Action<string?> ended) => null;
        public void StopPlaying() { }
        public void SetPlaybackVolume(double volume) { }
        public void After(TimeSpan delay, Action action) { }
        public void ShowInFolder(string path) { }
        public void Remember(Settings.ShareSettings prefs) { }
        readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
        public void Post(Action action)
        {
            if (_ui.CheckAccess())
                action();
            else
                _ui.BeginInvoke(action);
        }
        public void Run(Action work)
        {
            if (_state == "copying")
                new Thread(() => work()) { IsBackground = true }.Start();
            else if (_state is not ("working" or "opening-cloud"))
                work();
        }

        public string Folder => Path.GetTempPath();

        ShareViewModel? _vm;

        public void Show(ShareViewModel vm)
        {
            _vm = vm;
            if (Environment.GetEnvironmentVariable("KAIROS_RENDER_THUMB") is { } png && File.Exists(png))
                vm.Thumbnail = new BitmapImage(new Uri(Path.GetFullPath(png)));
            // share: nothing picked yet, as the panel opens.
            vm.Platform = _state switch
            {
                "x" or "picture" => SharePlatform.X,
                "tiktok" or "tiktok-blur" or "working" or "line" => SharePlatform.TikTok,
                "posting" or "posted" or "post-failed" or "x-press" or "line-done" => SharePlatform.X,
                "instagram" => SharePlatform.Instagram,
                "youtube" or "youtube-press" => SharePlatform.YouTube,
                "link" or "done" => SharePlatform.Streamable,
                "all" or "all-posting" or "all-done" or "all-x-press" or "all-failed" => SharePlatform.All,
                _ => null,
            };
            if (_state.StartsWith("all", StringComparison.Ordinal))
                vm.Caption = "#clutch #gaming";
            if (_state is "tiktok" or "tiktok-blur" or "working")
                (vm.Vertical, vm.VerticalCrop, vm.VerticalBackground) = (true, _state != "tiktok-blur", _state == "tiktok-blur");
            if (_state == "x")
                vm.TrimStart = 0;
            if (_state is "working" or "done" or "posting" or "posted" or "post-failed" or "all-posting" or "all-done" or "x-press" or "all-x-press"
                or "line" or "line-done" or "all-failed" or "youtube-press")
                vm.PrepareCommand.Execute(null);
            if (_state == "copying")
                vm.TrimStart = 270;
            if (_state is "copy-toolong" or "copying")
                vm.CopyAtCommand.Execute(20);
            if (_state == "copy")
                vm.CopyAtCommand.Execute(0); // the whole clip as it is: the tile says it is copied
        }

        public PhoneServer? StartPhone(IReadOnlyList<PhoneFile> files, string title, string saveWord, string saveAllWord, TimeSpan life) => null;
        // share-opening-cloud: a clip kept online only, still being read (its reading never ends here).
        public bool IsLocal(string path) => _state != "opening-cloud";
        // share-link-saved: the clip has a live link to 4:30–5:00, made a few hours ago.
        public IReadOnlyList<SharedLink> ReadLinks() => _state == "link-saved"
            ? [new SharedLink(ShareLinks.KeyOf(Clip), 270, 300, "https://streamable.com/abc123", DateTime.UtcNow + ShareLinks.GuestLife - TimeSpan.FromHours(5))]
            : [];
        public void SaveLinks(IReadOnlyList<SharedLink> links) { }
        public bool StartsOnKeyFrame(string clip, double start, double fps) => false;
    }

    static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
        Dispatcher.PushFrame(frame);
    }

    /// <summary>The achievements card for <c>looks achievements</c>: a made-up game and five made-up achievements, drawn colours for pictures.</summary>
    static AchievementsCard MadeUpAchievements()
    {
        static string Icon(Color from, Color to, bool grey)
        {
            const int size = 64;
            var pixels = new byte[size * size * 4];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    double t = (x + y) / (2.0 * size);
                    double r = from.R + (to.R - from.R) * t, g = from.G + (to.G - from.G) * t, b = from.B + (to.B - from.B) * t;
                    if (grey)
                        r = g = b = (0.3 * r + 0.59 * g + 0.11 * b) * 0.55; // Steam's locked icon: grey and dark
                    int i = (y * size + x) * 4;
                    (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = ((byte)r, (byte)g, (byte)b, 255);
                }
            return Convert.ToBase64String(pixels);
        }
        static uint Day(int day) => (uint)new DateTimeOffset(2026, 11, day, 18, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        Engine.Trophies.AchievementLine Row(string api, string name, string description, float percent, uint unlocked, Color from, Color to,
            bool hidden = false, bool locked = false, bool linked = false) => new()
        {
            Api = api, Name = name, Description = description, Percent = percent, Achieved = unlocked != 0, Time = unlocked, Hidden = hidden,
            Protected = locked, Linked = linked, IconWidth = 64, IconHeight = 64, Icon = Icon(from, to, unlocked == 0),
        };
        var art = new DrawingImage(new GeometryDrawing(new LinearGradientBrush(new GradientStopCollection
        {
            new(Color.FromRgb(0x5B, 0x3B, 0x6E), 0), new(Color.FromRgb(0xC0, 0x6C, 0x4A), 0.6), new(Color.FromRgb(0xE8, 0xB4, 0x5A), 1),
        }, 30), null, new RectangleGeometry(new Rect(0, 0, 184, 86))));
        art.Freeze();
        var card = new AchievementsCard(_ => { }, _ => { }, games: () => [], running: _ => true, steamUp: () => false);
        card.SeedForRender(new AchievementGameItem(new Engine.Trophies.AchievementGame(480, "Hollow Valley", 5, null), art),
        [
            Row("FIRST", "First Steps", "Finish the opening chapter.", 68.2f, Day(18), Color.FromRgb(0x3F, 0x7B, 0xD0), Color.FromRgb(0x8F, 0xD3, 0xFF)),
            Row("SHARP", "Sharp Eye", "Land 50 perfect shots.", 4.3f, Day(21), Color.FromRgb(0xC0, 0x57, 0x3F), Color.FromRgb(0xF2, 0xB3, 0x5A), linked: true),
            Row("RELICS", "Collector", "Find every hidden relic.", 11.7f, 0, Color.FromRgb(0x4C, 0x8A, 0x52), Color.FromRgb(0xB9, 0xE0, 0x7A)),
            Row("SECRET", "Last Light", "Reach the lighthouse.", 2.1f, 0, Color.FromRgb(0x55, 0x50, 0x6E), Color.FromRgb(0x9A, 0x8F, 0xC7), hidden: true),
            Row("SEASON", "Season Champion", "Top the season's board.", 0.8f, 0, Color.FromRgb(0x7A, 0x6A, 0x3A), Color.FromRgb(0xD8, 0xC2, 0x7A), locked: true),
        ], running: true);
        return card;
    }
}
