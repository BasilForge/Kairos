using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Kairos.Settings;

namespace Kairos.App;

/// <summary>
/// The window's loading screen, shown by the engine the moment the tray opens the window: the window's own shape in its
/// place (<see cref="LoadingPlace"/>), its side bar with the name and its Status page's cards empty, the Kairos ring turning
/// in the picture's place, until the window's first frame is drawn over it (<see cref="LoadingPlace.ReadyEvent"/>). The
/// shape is drawn once; each frame redraws only the ring's square. It never takes the focus and goes after a few seconds
/// at most, whatever happens to the window.
/// </summary>
public sealed class LoadingWindow : Form
{
    /// <summary>The window's layout at 100 % (MainWindow.xaml and the Status page, measured on its render): what this draws.</summary>
    const int SideWidth = 220, SideMargin = 12, PageLeft = 244, PageRight = 22, StageTop = 48, StageHeight = 430,
        MetersTop = 490, MetersHeight = 71, CardsTop = 573, CardsHeight = 104, CardGap = 12, RingSize = 56;

    static readonly TimeSpan GiveUp = TimeSpan.FromSeconds(6);
    static LoadingWindow? _showing;

    /// <summary>The ring's turns a second.</summary>
    const double TurnsPerSecond = 1.5;

    readonly LoadingPlace _place;
    readonly DateTime _shownAt = DateTime.UtcNow;
    Bitmap? _shape;
    Rectangle _ring;
    volatile bool _closing;
    int _frameAsked;

    LoadingWindow(LoadingPlace place)
    {
        _place = place;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Bounds = new Rectangle(place.X, place.Y, place.Width, place.Height);
        BackColor = TrayMenu.Rgb(ThemeColors.Background);
        DoubleBuffered = true;
        FormClosing += (_, _) => _closing = true;
    }

    /// <summary>
    /// Turns the ring at the screen's own rate, from a thread that waits a refresh on a high-resolution timer (a WinForms
    /// timer ticks 64 times a second at best, and unevenly: the ring stuttered on a 280 Hz screen). A frame is asked only
    /// when the last one was drawn, so nothing piles up on the engine's thread.
    /// </summary>
    void StartTurning()
    {
        double period = Displays.DwmTiming() is { PeriodMs: >= 2 and <= 34 } timing ? timing.PeriodMs : 1000 / 60.0;
        new Thread(() =>
        {
            IntPtr timer = CreateWaitableTimerExW(IntPtr.Zero, null, 0x2 /* HIGH_RESOLUTION */, 0x1F0003 /* TIMER_ALL_ACCESS */);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            double next = 0;
            try
            {
                while (!_closing)
                {
                    // On a fixed beat: a frame's own drawing time is not added to the wait (4.0 ms apart, not 3.57, before).
                    double now = clock.Elapsed.TotalMilliseconds;
                    next = now - next > period ? now + period : next + period; // fell behind: from now
                    long due = -(long)(Math.Max(0.5, next - now) * 10_000); // relative, in 100 ns
                    if (timer == IntPtr.Zero || !SetWaitableTimer(timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false) || WaitForSingleObject(timer, 100) != 0)
                        Thread.Sleep(Math.Max(1, (int)period));
                    if (_closing || Interlocked.Exchange(ref _frameAsked, 1) == 1)
                        continue;
                    try
                    {
                        BeginInvoke(NextFrame);
                    }
                    catch (Exception e) when (e is InvalidOperationException or ObjectDisposedException)
                    {
                        return; // closed meanwhile
                    }
                }
            }
            finally
            {
                if (timer != IntPtr.Zero)
                    CloseHandle(timer);
            }
        }) { IsBackground = true, Name = "Kairos loading ring" }.Start();
    }

    void NextFrame()
    {
        if (_closing || IsDisposed)
            return;
        if (DateTime.UtcNow - _shownAt > GiveUp)
        {
            Close(); // the window never said it was drawn (it failed to start): nothing stays on screen
            return;
        }
        Invalidate(_ring);
        Update(); // drawn now, so the next frame is asked only after this one
        Volatile.Write(ref _frameAsked, 0);
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            // NOACTIVATE, TOOLWINDOW (no Alt+Tab entry), TOPMOST: over the window while it shows but has not drawn yet (about
            // 300 ms measured: it would show empty), gone the moment it has.
            p.ExStyle |= 0x08000000 | 0x80 | 0x8;
            return p;
        }
    }

    /// <summary>
    /// Shows the loading screen where the window last was, and closes it when the window is drawn (or after a few seconds).
    /// Nothing when the window never closed before (no place yet) or that place is off every screen now (it opens elsewhere).
    /// </summary>
    public static void ShowFor(Control ui)
    {
        if (_showing != null || LoadingPlace.Load() is not { } place || !OnScreen(place))
            return; // one at a time (a second click while the window starts)
        var ready = new EventWaitHandle(false, EventResetMode.ManualReset, LoadingPlace.ReadyEvent);
        ready.Reset(); // one set by a window long gone does not close this one
        var screen = _showing = new LoadingWindow(place);
        screen.FormClosed += (_, _) =>
        {
            ready.Dispose();
            _showing = null;
        };
        ThreadPool.RegisterWaitForSingleObject(ready, (_, _) => ui.BeginInvoke(() =>
        {
            if (!screen.IsDisposed)
                screen.Close();
        }), null, GiveUp, executeOnlyOnce: true);
        screen.Show();
    }

#if DEV_TOOLS
    /// <summary>The loading screen as it draws, into a picture (--render-loading): no window is shown.</summary>
    internal static void Render(string png, bool rtl, double scale)
    {
        var place = new LoadingPlace(0, 0, (int)Math.Round(1100 * scale), (int)Math.Round(700 * scale), scale, rtl);
        using var screen = new LoadingWindow(place);
        using var bmp = new Bitmap(place.Width, place.Height);
        using (var g = Graphics.FromImage(bmp))
        {
            screen._shape = screen.DrawShape();
            g.DrawImageUnscaled(screen._shape, 0, 0);
            screen.DrawRing(g, 90);
        }
        bmp.Save(png, System.Drawing.Imaging.ImageFormat.Png);
    }

    System.Diagnostics.Stopwatch? _measuring;
    readonly List<double> _paints = [];

    /// <summary>
    /// --perf loading: the loading screen on the second screen (else the first) for <paramref name="seconds"/>, never
    /// activated; prints how often and how evenly its ring was drawn.
    /// </summary>
    internal static int Measure(double seconds)
    {
        var screen = Screen.AllScreens.FirstOrDefault(s => !s.Primary) ?? Screen.PrimaryScreen!;
        var place = new LoadingPlace(screen.Bounds.X + 40, screen.Bounds.Y + 40, 1100, 700, 1, false);
        using var window = new LoadingWindow(place) { _measuring = System.Diagnostics.Stopwatch.StartNew() };
        using var stop = new System.Windows.Forms.Timer { Interval = (int)(seconds * 1000) };
        stop.Tick += (_, _) =>
        {
            stop.Stop();
            window.Close();
        };
        window.Shown += (_, _) => stop.Start();
        Application.Run(window);
        var p = window._paints.Skip(5).ToList(); // after the first frames (the shape drawn once)
        var gaps = p.Zip(p.Skip(1), (a, b) => b - a).Order().ToList();
        double At(double q) => gaps.Count == 0 ? 0 : gaps[(int)Math.Min(gaps.Count - 1, q * gaps.Count)];
        double span = p.Count > 1 ? p[^1] - p[0] : 1;
        Console.WriteLine(FormattableString.Invariant(
            $"PERF loading frames={p.Count} fps={(p.Count - 1) * 1000 / span:F0} gap median={At(0.5):F2} p95={At(0.95):F2} max={At(1):F2} ms screen period={Displays.DwmTiming()?.PeriodMs:F2} ms"));
        return 0;
    }
#endif

    static bool OnScreen(LoadingPlace place)
    {
        var window = new Rectangle(place.X, place.Y, place.Width, place.Height);
        return Screen.AllScreens.Any(s => Rectangle.Intersect(s.Bounds, window) is { Width: >= 100, Height: >= 100 });
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int round = 2; // DWMWCP_ROUND: Windows 11's own corners, as the window has
        DwmSetWindowAttribute(Handle, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref round, sizeof(int));
        int still = 1; // on and off at once: no Windows fade in or out (it is on screen for under a second)
        DwmSetWindowAttribute(Handle, 3 /* DWMWA_TRANSITIONS_FORCEDISABLED */, ref still, sizeof(int));
        Ui.WindowFrame.UseDark(Handle, !ThemeColors.Current.IsLight); // its edge, as the window's that follows
        ScreenCapture.Exclude(Handle, true); // never in a clip or a stream: it is gone within a second
        StartTurning();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
#if DEV_TOOLS
        if (_measuring != null)
            _paints.Add(_measuring.Elapsed.TotalMilliseconds);
#endif
        _shape ??= DrawShape();
        e.Graphics.DrawImageUnscaled(_shape, 0, 0);
        DrawRing(e.Graphics, (float)((DateTime.UtcNow - _shownAt).TotalSeconds * TurnsPerSecond * 360 % 360));
    }

    /// <summary>The Kairos ring in the picture's place, turned by <paramref name="angle"/> degrees.</summary>
    void DrawRing(Graphics g, float angle)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float scale = (float)_place.Scale, size = RingSize * scale, thick = 3.5f * scale;
        var state = g.Save();
        g.TranslateTransform(_ring.X + _ring.Width / 2f, _ring.Y + _ring.Height / 2f);
        g.RotateTransform(angle);
        // In the picture's dark place: the accent for a picture.
        using var pen = new Pen(TrayMenu.Rgb(ThemeColors.OnVideoAccent), thick) { DashPattern = [6f, 1.4f] };
        float r = (size - thick) / 2;
        g.DrawEllipse(pen, -r, -r, 2 * r, 2 * r);
        using var dot = new SolidBrush(TrayMenu.Rgb(ThemeColors.OnVideoAccent));
        float d = 11 * scale / 2;
        g.FillEllipse(dot, -d, -d, 2 * d, 2 * d);
        g.Restore(state);
    }

    /// <summary>The window's shape at its scale and reading side, drawn once: the side bar with the name, the Status page's cards.</summary>
    Bitmap DrawShape()
    {
        float s = (float)_place.Scale;
        var bmp = new Bitmap(Width, Height);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.Clear(TrayMenu.Rgb(ThemeColors.Background));
        float logicalWidth = Width / s;
        // A place at 100 % (from the left in English), mirrored for a right-to-left window.
        RectangleF At(float x, float y, float w, float h) =>
            new((_place.RightToLeft ? logicalWidth - x - w : x) * s, y * s, w * s, h * s);

        using var surface = new SolidBrush(TrayMenu.Rgb(ThemeColors.Surface));
        using var hero = new SolidBrush(TrayMenu.Rgb(ThemeColors.Rgb("Hero")));
        using var panel = new SolidBrush(TrayMenu.Rgb(ThemeColors.Rgb("Panel")));
        using var stroke = new Pen(TrayMenu.Rgb(ThemeColors.Rgb("Stroke")), s);
        Round(g, surface, null, At(SideMargin, SideMargin, SideWidth - 2 * SideMargin, Height / s - 2 * SideMargin), 24 * s);
        float pageWidth = logicalWidth - PageLeft - PageRight;
        var stage = At(PageLeft, StageTop, pageWidth, StageHeight);
        Round(g, hero, null, stage, 28 * s); // the picture's place: dark in every theme
        Round(g, panel, stroke, At(PageLeft, MetersTop, pageWidth, MetersHeight), 24 * s); // the counters, as Status draws them
        float card = (pageWidth - CardGap) / 2;
        Round(g, surface, null, At(PageLeft, CardsTop, card, CardsHeight), 24 * s);
        Round(g, surface, null, At(PageLeft + card + CardGap, CardsTop, card, CardsHeight), 24 * s);

        // The name as the side bar shows it: the small ring and the wordmark (Arabic's in an Arabic window).
        var brand = At(SideMargin + 20, SideMargin + 16, 22, 22);
        using (var pen = new Pen(TrayMenu.Rgb(ThemeColors.AccentText), 2.2f * s) { DashPattern = [6f, 1.4f] })
            g.DrawEllipse(pen, brand.X + 2 * s, brand.Y + 2 * s, 18 * s, 18 * s);
        using (var dot = new SolidBrush(TrayMenu.Rgb(ThemeColors.AccentText)))
            g.FillEllipse(dot, brand.X + 8 * s, brand.Y + 8 * s, 6 * s, 6 * s);
        if (Wordmark(_place.RightToLeft) is { } mark)
            using (mark)
            {
                float h = (_place.RightToLeft ? 28 : 22) * s, w = mark.Width * h / mark.Height;
                float x = _place.RightToLeft ? brand.X - 6 * s - w : brand.Right + 6 * s;
                g.DrawImage(mark, x, brand.Y + (brand.Height - h) / 2, w, h);
            }

        int ring = (int)Math.Ceiling(RingSize * s) + 4;
        _ring = new Rectangle((int)(stage.X + stage.Width / 2 - ring / 2f), (int)(stage.Y + stage.Height / 2 - ring / 2f), ring, ring);
        return bmp;
    }

    static void Round(Graphics g, Brush fill, Pen? edge, RectangleF r, float radius)
    {
        using var path = GdiShapes.Rounded(r, radius);
        g.FillPath(fill, path);
        if (edge != null)
            g.DrawPath(edge, path);
    }

    /// <summary>
    /// The window's wordmark picture, read from the program's own resources, its rose letters in the theme's accent as the
    /// side bar's (null when missing).
    /// </summary>
    static Bitmap? Wordmark(bool arabic)
    {
        try
        {
            var assembly = typeof(LoadingWindow).Assembly;
            using var resources = assembly.GetManifestResourceStream(assembly.GetName().Name + ".g.resources");
            if (resources == null)
                return null;
            using var reader = new System.Resources.ResourceReader(resources);
            string key = arabic ? "ui/assets/wordmark-ar.png" : "ui/assets/wordmark-en.png";
            foreach (System.Collections.DictionaryEntry entry in reader)
                if (entry.Key is string name && name == key && entry.Value is Stream stream)
                {
                    var mark = new Bitmap(stream);
                    uint text = ThemeColors.Rgb("TextPrimary"), accent = ThemeColors.AccentText;
                    if (!Ui.WordmarkArt.AsDrawn(text, accent)) // Kairos's own look stays the picture as drawn
                    {
                        var bits = mark.LockBits(new Rectangle(0, 0, mark.Width, mark.Height), System.Drawing.Imaging.ImageLockMode.ReadWrite,
                            System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                        var pixels = new byte[bits.Stride * bits.Height];
                        Marshal.Copy(bits.Scan0, pixels, 0, pixels.Length);
                        Ui.WordmarkArt.Recolour(pixels, text, accent);
                        Marshal.Copy(pixels, 0, bits.Scan0, pixels.Length);
                        mark.UnlockBits(bits);
                    }
                    return mark;
                }
        }
        catch (Exception e) when (e is IOException or ArgumentException or InvalidOperationException)
        {
        }
        return null;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _closing = true;
            _shape?.Dispose();
        }
        base.Dispose(disposing);
    }

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr CreateWaitableTimerExW(IntPtr attributes, string? name, uint flags, uint access);
    [DllImport("kernel32.dll")]
    static extern bool SetWaitableTimer(IntPtr timer, ref long dueTime, int period, IntPtr completion, IntPtr argument, bool resume);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
}
