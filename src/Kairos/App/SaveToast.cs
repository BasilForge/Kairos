using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Kairos.App;

/// <summary>
/// The "clip saved" card in the top-right corner. A click-through layered window that never takes focus;
/// it fades in, holds, and fades out. Not shown over exclusive-fullscreen games or presentations.
/// </summary>
/// <summary>
/// The toast's mark: saved (a green check), something that did not work (an amber "!"), an update (a rose arrow), a tip
/// (a rose screen: something the user may change, nothing wrong).
/// </summary>
public enum ToastIcon { Saved, Warning, Update, Tip }

/// <summary>
/// A card that moves while it shows (a picture per frame, as another app's notification animates): the toast asks it for
/// each frame and puts the window where it says. On the engine's thread only.
/// </summary>
public abstract class ToastFilm : IDisposable
{
    /// <summary>How long it shows, start to gone.</summary>
    public abstract double Seconds { get; }

    /// <summary>The window's place and size on a monitor (its whole area, in pixels).</summary>
    public abstract Rectangle Place(Rectangle monitor);

    /// <summary>The window's picture <paramref name="t"/> seconds in (kept by the film), and its opacity 0..255.</summary>
    public abstract Bitmap Frame(double t, out byte alpha);

    /// <summary>The last <see cref="Frame"/> drew a new picture (false: the one before, held).</summary>
    public bool Changed { get; protected set; } = true;

    public abstract void Dispose();
}

/// <summary>
/// How a card comes and goes (seconds, and how far it slides in at 100 %): <see cref="Usual"/> for what Kairos just did,
/// <see cref="Calm"/> for a tip shown over a game, which comes in slower and from further so it never startles, and
/// stays long enough to read two lines.
/// </summary>
public sealed record ToastTiming(double FadeIn, double Hold, double FadeOut, int SlidePx)
{
    public static readonly ToastTiming Usual = new(SaveToast.FadeIn, SaveToast.Hold, SaveToast.FadeOut, 14);
    public static readonly ToastTiming Calm = new(0.45, 7, 0.6, 28);

    public double Total => FadeIn + Hold + FadeOut;
}

/// <summary>
/// What a card lets the user do with the pointer, away from games: <see cref="Click"/> runs an action once,
/// <see cref="Drag"/> drags its file out (into Discord, a folder). The card never takes the focus either way.
/// </summary>
public abstract record ToastAction
{
    public sealed record Click(Action Run) : ToastAction;
    public sealed record Drag(string Path) : ToastAction;
}

public sealed class SaveToast : NativeWindow, IDisposable
{
    public const double FadeIn = 0.18, Hold = 2.2, FadeOut = 0.35;
    public const double Total = FadeIn + Hold + FadeOut;
    public const int BaseWidth = 300, MaxWidth = 360;
    const int BaseHeight = 64, BaseMargin = 16;

    readonly System.Windows.Forms.Timer _timer = new() { Interval = 15 };
    Bitmap? _image;
    Point _pos;
    float _scale = 1;
    DateTime _shownAt;
    ToastTiming _timing = ToastTiming.Usual;
    /// <summary>What this showing lets the pointer do (null: the mouse goes through it), where the button went down, a drag running.</summary>
    ToastAction? _action;
    Point? _down;
    bool _dragging;

    /// <summary>The user drags the card's file out: the engine runs the drag (its UI thread is STA).</summary>
    public event Action<string>? DragOut;

    /// <summary>Each picture the window shows: the picture, where on screen, its opacity (0..255) and its monitor's whole area.</summary>
    public event Action<Bitmap, Rectangle, byte, Rectangle>? Presented;

    /// <summary>The card has gone.</summary>
    public event Action? Hidden;

    /// <summary>The monitor the card shows on now (its whole area).</summary>
    Rectangle _monitor;

    /// <summary>Self-test hook: draw here (off-screen) instead of the top-right corner.</summary>
    public Point? TestPosition { get; set; }

    public bool ExcludedFromCapture { get; }

    /// <summary>Frames presented since the last Show, and whether the last one succeeded.</summary>
    public int Frames { get; private set; }
    public bool LastFrameOk { get; private set; }

    public SaveToast()
    {
        CreateHandle(new CreateParams
        {
            Style = unchecked((int)0x80000000),                      // WS_POPUP
            ExStyle = ExStyle(interactive: false),
        });
        // Seen on screen only: kept out of Kairos's own clips and recordings, and out of streams and screenshots.
        ExcludedFromCapture = ScreenCapture.Exclude(Handle, true);
        _timer.Tick += (_, _) => Animate();
    }

    /// <summary>Where a card of <paramref name="size"/> sits: the top-right corner of the work area.</summary>
    public static Point Place(Rectangle workArea, Size size, int margin) => new(workArea.Right - size.Width - margin, workArea.Top + margin);

    /// <summary>A moving card showing (its frames instead of <see cref="_image"/>).</summary>
    ToastFilm? _film;
    int _filmAlpha = -1; // the opacity the window last got from the film

    /// <summary>
    /// Shows a card drawn elsewhere (<paramref name="paint"/> at the monitor's scale) in the top-right corner of the
    /// foreground window's monitor, over a full-screen game too, never taking the pointer or the focus. False when nothing
    /// showed (presentation mode).
    /// </summary>
    public bool ShowCard(Func<float, Bitmap> paint, ToastTiming timing, string said)
    {
        if (Monitor(said) is not { } monitor)
            return false;
        _image = paint(_scale);
        // Full screen: the monitor's whole area (a game covers the taskbar); else its work area
        var area = FullScreenGame ? monitor.Whole : monitor.Work;
        _pos = TestPosition ?? Place(area, _image.Size, (int)(BaseMargin * 1.5f * _scale));
        _timing = timing;
        Start();
        return true;
    }

    /// <summary>
    /// Shows a moving card (<paramref name="make"/> at the monitor's scale) where it says on the foreground window's
    /// monitor, as <see cref="ShowCard"/> does. The toast disposes it.
    /// </summary>
    public bool ShowFilm(Func<float, ToastFilm> make, string said)
    {
        if (Monitor(said) is not { } monitor)
            return false;
        _film = make(_scale);
        _filmAlpha = -1;
        var place = _film.Place(monitor.Whole);
        _pos = TestPosition ?? place.Location;
        _timing = new ToastTiming(0, _film.Seconds, 0, 0);
        Start();
        return true;
    }

    /// <summary>
    /// The foreground window's monitor (its whole and work areas) for a card about to show, the scale set and the card
    /// before cleared; null in presentation mode. <paramref name="kind"/> starts its line in the log.
    /// </summary>
    (Rectangle Whole, Rectangle Work)? Monitor(string said, string kind = "card")
    {
        if (NotificationState() == 4)
        {
            Engine.ObsLog.Info($"{kind} (not shown: presentation mode): {said}");
            return null;
        }
        Engine.ObsLog.Info($"{kind}: {said}");
        IntPtr monitor = MonitorFromWindow(GetForegroundWindow(), 1 /* MONITOR_DEFAULTTOPRIMARY */);
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfo(monitor, ref info);
        _scale = GetDpiForMonitor(monitor, 0, out uint dpi, out _) == 0 ? dpi / 96f : 1f;
        Clear();
        _action = null;
        _down = null;
        _monitor = Rectangle.FromLTRB(info.rcMonitor.Left, info.rcMonitor.Top, info.rcMonitor.Right, info.rcMonitor.Bottom);
        return (_monitor, Rectangle.FromLTRB(info.rcWork.Left, info.rcWork.Top, info.rcWork.Right, info.rcWork.Bottom));
    }

    /// <summary>The card before (still or moving) let go.</summary>
    void Clear()
    {
        _image?.Dispose();
        _image = null;
        _film?.Dispose();
        _film = null;
    }

    /// <summary>Shows the card made: on top, never activated, click-through unless it takes a click or a drag.</summary>
    void Start(bool interactive = false)
    {
        _shownAt = DateTime.UtcNow;
        Frames = 0;
        SetWindowLongPtr(Handle, -20 /* GWL_EXSTYLE */, ExStyle(interactive));
        Animate();
        ShowWindow(Handle, 4 /* SW_SHOWNOACTIVATE */);
        SetWindowPos(Handle, new IntPtr(-1) /* HWND_TOPMOST */, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 /* NOSIZE NOMOVE NOACTIVATE */);
        _timer.Start();
    }

    /// <summary>Opacity 0..1 at <paramref name="t"/> seconds after showing.</summary>
    public static double Opacity(double t) => Opacity(t, ToastTiming.Usual);

    /// <summary>Opacity 0..1 at <paramref name="t"/> seconds after showing, eased in and out as <paramref name="timing"/> says.</summary>
    public static double Opacity(double t, ToastTiming timing)
    {
        if (t <= 0 || t >= timing.Total)
            return 0;
        if (t < timing.FadeIn)
            return 1 - Math.Pow(1 - t / timing.FadeIn, 3);
        if (t < timing.FadeIn + timing.Hold)
            return 1;
        double k = (t - timing.FadeIn - timing.Hold) / timing.FadeOut;
        return 1 - k * k * k;
    }

    /// <summary>Windows says a game holds the screen in full screen (QUNS_RUNNING_D3D_FULL_SCREEN).</summary>
    public static bool FullScreenGame => NotificationState() == 3;

    /// <summary>An exclusive full-screen game or presentation mode: Windows asks apps to show no card now.</summary>
    public static bool FullScreenBusy => NotificationState() is 3 or 4;

    static int NotificationState() => SHQueryUserNotificationState(out int state) == 0 ? state : 0;

    /// <summary>Shows (or restarts) the card on the monitor of the foreground window.</summary>
    /// <param name="icon">The green check (saved), an amber "!" (something did not work), a rose arrow (an update) or a rose screen (a tip).</param>
    /// <param name="timing"><see cref="ToastTiming.Usual"/> when null.</param>
    /// <param name="overGame">
    /// Shown over a full-screen game too (what the player just did there, a tip they must see before a clip is lost): the
    /// card never takes focus, and Windows composes it over the game. Never over presentation mode. False: a note that
    /// waits for the game to be left.
    /// </param>
    /// <param name="action">
    /// A click or a drag the card takes, only when <see cref="CanActNow"/> (no game in front, nothing full screen): else it
    /// stays click-through, as every card was.
    /// </param>
    /// <returns>False when nothing showed (an exclusive-fullscreen game or presentation mode).</returns>
    public bool Show(string title, string subtitle, bool rtl, ToastIcon icon = ToastIcon.Saved, ToastTiming? timing = null, bool overGame = true,
        ToastAction? action = null)
    {
        // What the user was told, in the log (someone saying "nothing happened" may have been told why).
        string said = subtitle.Length > 0 ? $"{title} | {subtitle}" : title;
        if (NotificationState() == 3 && !overGame)
        {
            Engine.ObsLog.Info($"toast (not shown: a full-screen game): {said}");
            return false;
        }
        var taken = action != null && CanActNow ? action : null;
        if (Monitor(said, taken switch { ToastAction.Click => "toast (click)", ToastAction.Drag => "toast (drag)", _ => "toast" }) is not { } monitor)
            return false; // presentation mode
        _action = taken;
        _image = Paint(title, subtitle, rtl, _scale, icon, _action is ToastAction.Click);
        _pos = TestPosition ?? Place(monitor.Work, _image.Size, (int)(BaseMargin * _scale));
        _timing = timing ?? ToastTiming.Usual;
        Start(_action != null);
        return true;
    }

    void Animate()
    {
        if (_dragging || _down != null)
            HoldOn(); // a press or a drag on the card keeps it
        double t = (DateTime.UtcNow - _shownAt).TotalSeconds;
        double opacity = Opacity(t, _timing);
        if (t >= _timing.Total || (_image == null && _film == null))
        {
            _timer.Stop();
            ShowWindow(Handle, 0 /* SW_HIDE */);
            _action = null;
            SetWindowLongPtr(Handle, -20 /* GWL_EXSTYLE */, ExStyle(interactive: false));
            Clear();
            Hidden?.Invoke();
            return;
        }
        if (_film != null)
        {
            var frame = _film.Frame(t, out byte alpha);
            if (_film.Changed || alpha != _filmAlpha) // held: the window already shows it
            {
                _filmAlpha = alpha;
                Present(frame, _pos, alpha);
            }
            return;
        }
        int slide = t < _timing.FadeIn ? (int)((1 - opacity) * _timing.SlidePx * _scale) : 0;
        Present(_image!, new Point(_pos.X + slide, _pos.Y), (byte)Math.Round(opacity * 255));
    }

    /// <summary>
    /// The window's extended style: layered, a tool window that never activates, on top; transparent to the mouse
    /// unless the card takes a click or a drag (<paramref name="interactive"/>).
    /// </summary>
    public static int ExStyle(bool interactive) =>
        0x80000 | 0x80 | 0x08000000 | 0x8 | (interactive ? 0 : 0x20); // LAYERED, TOOLWINDOW, NOACTIVATE, TOPMOST, TRANSPARENT

    /// <summary>
    /// A card takes the pointer only away from games: never over a full-screen game or presentation, never with a game in
    /// front (a click on the card's place belongs to the game).
    /// </summary>
    public static bool CanAct(bool fullScreenBusy, bool gameInFront) => !fullScreenBusy && !gameInFront;

    public static bool CanActNow => CanAct(FullScreenBusy, GameWatcher.ForegroundIsGame());

    /// <summary>
    /// Seconds into a showing once the pointer is on the card: back to the start of its hold (fully seen again), so it
    /// fades a whole hold after the pointer last moved; still fading in, it goes on.
    /// </summary>
    public static double Held(double t, ToastTiming timing) => Math.Min(t, timing.FadeIn);

    void HoldOn() =>
        _shownAt = DateTime.UtcNow - TimeSpan.FromSeconds(Held((DateTime.UtcNow - _shownAt).TotalSeconds, _timing));

    /// <summary>The pointer on the card: a click, a drag, the hand (only while it takes them); never the focus.</summary>
    protected override void WndProc(ref Message m)
    {
        const int MouseActivate = 0x21, SetCursorMsg = 0x20, MouseMove = 0x200, ButtonDown = 0x201, ButtonUp = 0x202, CaptureChanged = 0x215;
        switch (m.Msg)
        {
            case MouseActivate:
                m.Result = 3; // MA_NOACTIVATE: the window behind keeps the focus
                return;
            case SetCursorMsg when _action != null:
                SetCursor(LoadCursor(IntPtr.Zero, 32649 /* IDC_HAND */));
                m.Result = 1;
                return;
            case ButtonDown when _action != null:
                _down = Cursor.Position;
                SetCapture(Handle);
                HoldOn();
                return;
            case MouseMove when _action != null:
                HoldOn();
                if (_down is { } start && _action is ToastAction.Drag drag && DragStarted(start, Cursor.Position, SystemInformation.DragSize))
                {
                    _down = null;
                    ReleaseCapture();
                    _dragging = true;
                    try { DragOut?.Invoke(drag.Path); }
                    finally { _dragging = false; HoldOn(); }
                }
                return;
            case ButtonUp when _action != null:
                bool pressed = _down != null; // null: a drag took it, or the press began elsewhere
                _down = null;
                ReleaseCapture();
                if (pressed && _action is ToastAction.Click click)
                {
                    _action = null; // once
                    SetWindowLongPtr(Handle, -20 /* GWL_EXSTYLE */, ExStyle(interactive: false));
                    _shownAt = DateTime.UtcNow - TimeSpan.FromSeconds(_timing.FadeIn + _timing.Hold); // and it fades out
                    click.Run();
                }
                return;
            case CaptureChanged:
                _down = null;
                break;
        }
        base.WndProc(ref m);
    }

    /// <summary>The pointer went further than Windows' drag distance from where the button went down.</summary>
    public static bool DragStarted(Point from, Point to, Size dragSize) =>
        Math.Abs(to.X - from.X) > dragSize.Width / 2 || Math.Abs(to.Y - from.Y) > dragSize.Height / 2;

    /// <summary>The window's extended style now, for the self-test.</summary>
    internal int StyleNow => (int)GetWindowLongPtr(Handle, -20);

    /// <summary>The card's edge padding, its icon's size and the gap between icon and text, at 100 %.</summary>
    const float Pad = 16, IconSize = 30, IconGap = 12;

    static float TextWidth(int cardWidth, float scale) => cardWidth - (Pad * 2 + IconSize + IconGap) * scale;
    static Font TitleFont(string text, float scale) => AppFonts.Card(text, 10.5f * scale, strong: true);
    static Font SubtitleFont(string text, float scale) => AppFonts.Card(text, 9f * scale, strong: false);

    /// <summary>
    /// Whether a title and the line under it show whole on the card: the title on one line, the line under it on up to
    /// two (more ends in "…"), on the widest card.
    /// </summary>
    public static bool Fits(string title, string subtitle, float scale = 1) => Measure(g =>
    {
        using var titleFont = TitleFont(title, scale);
        using var subFont = SubtitleFont(subtitle, scale);
        float width = TextWidth((int)(MaxWidth * scale), scale);
        return g.MeasureString(title, titleFont).Width <= width
            && g.MeasureString(subtitle, subFont, (int)width).Height < subFont.GetHeight(g) * 2.5; // two lines, with GDI+'s padding
    });

    /// <summary>
    /// The card's width and whether the line under the title takes two lines: as wide as the title and a one-line subtitle
    /// need, from <see cref="BaseWidth"/> to <see cref="MaxWidth"/>; only a line too long for the widest card wraps, on it.
    /// </summary>
    public static (int Width, bool TwoLines) Layout(string title, string subtitle, float scale) => Measure(g =>
    {
        using var titleFont = TitleFont(title, scale);
        using var subFont = SubtitleFont(subtitle, scale);
        int min = (int)(BaseWidth * scale), max = (int)(MaxWidth * scale);
        float sub = g.MeasureString(subtitle, subFont).Width;
        if (sub > TextWidth(max, scale))
            return (max, true);
        float text = Math.Max(g.MeasureString(title, titleFont).Width, sub);
        return (Math.Clamp((int)Math.Ceiling(text + (Pad * 2 + IconSize + IconGap) * scale), min, max), false);
    });

    /// <summary>Text measured as the card draws it: on a 96-dpi bitmap (the screen's own scale would be counted twice).</summary>
    static T Measure<T>(Func<Graphics, T> measure)
    {
        using var bmp = new Bitmap(1, 1);
        using var g = Graphics.FromImage(bmp);
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        return measure(g);
    }

    /// <summary>Draws the card. Shared with --render-toast so it can be checked without showing a window.</summary>
    /// <param name="action">The line under the title is what a click does: drawn in the accent.</param>
    public static Bitmap Paint(string title, string subtitle, bool rtl, float scale, ToastIcon icon = ToastIcon.Saved, bool action = false)
    {
        var (w, twoLines) = Layout(title, subtitle, scale);
        using var titleFont = TitleFont(title, scale);
        using var subFont = SubtitleFont(subtitle, scale);
        float line = Measure(g => subFont.GetHeight(g)); // Plex's lines stand taller than Inter's
        int h = (int)(BaseHeight * scale + (twoLines ? line : 0));
        var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.Clear(Color.Transparent);

        float r = BaseHeight / 2f * scale; // a pill; two lines keep the same round ends
        using (var path = GdiShapes.Rounded(new RectangleF(0.5f, 0.5f, w - 1, h - 1), r))
        using (var bg = new SolidBrush(Color.FromArgb(245, TrayMenu.Rgb(Settings.ThemeColors.Rgb("PanelSolid"))))) // over a game: solid
        using (var border = new Pen(TrayMenu.Rgb(Settings.ThemeColors.Rgb("Stroke")), 1))
        {
            g.FillPath(bg, path);
            g.DrawPath(border, path);
        }

        float pad = Pad * scale, size = IconSize * scale;
        float iconX = rtl ? w - pad - size : pad;
        float iconY = (h - size) / 2;
        using (var disc = new SolidBrush(TrayMenu.Rgb(icon switch
               {
                   ToastIcon.Warning => Settings.ThemeColors.Warning,
                   ToastIcon.Update or ToastIcon.Tip => Settings.ThemeColors.Accent,
                   _ => Settings.ThemeColors.Saved,
               })))
            g.FillEllipse(disc, iconX, iconY, size, size);
        // The arrow keeps the window's colour where it reads on the accent (Kairos's brown on its rose), else takes OnAccent
        bool onAccent = icon == ToastIcon.Tip
            || icon == ToastIcon.Update && Settings.ThemeColors.Contrast(Settings.ThemeColors.Background, Settings.ThemeColors.Accent) < 4.5;
        using (var mark = new Pen(TrayMenu.Rgb(onAccent ? Settings.ThemeColors.OnAccent : Settings.ThemeColors.Background),
                   (icon == ToastIcon.Tip ? 2.2f : 2.6f) * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
        {
            if (icon == ToastIcon.Tip)
            {
                // A screen on its stand: the game's display mode
                using (var screen = GdiShapes.Rounded(new RectangleF(iconX + size * 0.27f, iconY + size * 0.29f, size * 0.46f, size * 0.32f), 2.5f * scale))
                    g.DrawPath(mark, screen);
                g.DrawLine(mark, iconX + size * 0.5f, iconY + size * 0.62f, iconX + size * 0.5f, iconY + size * 0.71f);
                g.DrawLine(mark, iconX + size * 0.39f, iconY + size * 0.72f, iconX + size * 0.61f, iconY + size * 0.72f);
            }
            else if (icon == ToastIcon.Update)
            {
                // An arrow down: a stroke and its head
                g.DrawLine(mark, iconX + size * 0.5f, iconY + size * 0.27f, iconX + size * 0.5f, iconY + size * 0.68f);
                g.DrawLines(mark,
                [
                    new PointF(iconX + size * 0.33f, iconY + size * 0.52f),
                    new PointF(iconX + size * 0.5f, iconY + size * 0.69f),
                    new PointF(iconX + size * 0.67f, iconY + size * 0.52f),
                ]);
            }
            else if (icon == ToastIcon.Warning)
            {
                // "!": a stroke and a dot
                g.DrawLine(mark, iconX + size * 0.5f, iconY + size * 0.26f, iconX + size * 0.5f, iconY + size * 0.56f);
                g.DrawLine(mark, iconX + size * 0.5f, iconY + size * 0.74f, iconX + size * 0.5f, iconY + size * 0.745f);
            }
            else
            {
                g.DrawLines(mark,
                [
                    new PointF(iconX + size * 0.28f, iconY + size * 0.52f),
                    new PointF(iconX + size * 0.44f, iconY + size * 0.67f),
                    new PointF(iconX + size * 0.73f, iconY + size * 0.36f),
                ]);
            }
        }

        float textLeft = rtl ? pad : pad + size + IconGap * scale;
        float textWidth = TextWidth(w, scale);
        var format = new StringFormat(rtl ? StringFormatFlags.DirectionRightToLeft : 0)
        {
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = (rtl ? StringFormatFlags.DirectionRightToLeft : 0) | StringFormatFlags.NoWrap,
        };
        using var white = new SolidBrush(TrayMenu.Rgb(Settings.ThemeColors.Rgb("TextPrimary")));
        using var grey = new SolidBrush(TrayMenu.Rgb(action ? Settings.ThemeColors.AccentText : Settings.ThemeColors.Rgb("TextSecondary")));
        g.DrawString(title, titleFont, white, new RectangleF(textLeft, 12 * scale, textWidth, 22 * scale), format);
        if (twoLines)
        {
            format.FormatFlags = (format.FormatFlags & ~StringFormatFlags.NoWrap) | StringFormatFlags.LineLimit;
            format.Trimming = StringTrimming.EllipsisWord;
        }
        g.DrawString(subtitle, subFont, grey, new RectangleF(textLeft, 34 * scale, textWidth, Math.Max(20 * scale, line + scale) + (twoLines ? line : 0)), format);
        return bmp;
    }

    void Present(Bitmap image, Point pos, byte alpha)
    {
        IntPtr screen = GetDC(IntPtr.Zero);
        IntPtr mem = CreateCompatibleDC(screen);
        IntPtr hbmp = image.GetHbitmap(Color.FromArgb(0));
        IntPtr old = SelectObject(mem, hbmp);
        try
        {
            var size = new SIZE { cx = image.Width, cy = image.Height };
            var src = new POINT();
            var dst = new POINT { x = pos.X, y = pos.Y };
            var blend = new BLENDFUNCTION { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = alpha, AlphaFormat = 1 };
            LastFrameOk = UpdateLayeredWindow(Handle, screen, ref dst, ref size, mem, ref src, 0, ref blend, 2 /* ULW_ALPHA */);
            Frames++;
            Presented?.Invoke(image, new Rectangle(pos, image.Size), alpha, _monitor);
        }
        finally
        {
            SelectObject(mem, old);
            DeleteObject(hbmp);
            DeleteDC(mem);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    public void Dispose()
    {
        _timer.Dispose();
        Clear();
        DestroyHandle();
    }

    [StructLayout(LayoutKind.Sequential)] struct POINT { public int x, y; }
    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

    [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize, IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);
    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
    static void SetWindowLongPtr(IntPtr hwnd, int index, int value) => SetWindowLongPtr(hwnd, index, (IntPtr)value);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll")] static extern IntPtr SetCursor(IntPtr cursor);
    [DllImport("user32.dll", EntryPoint = "LoadCursorW")] static extern IntPtr LoadCursor(IntPtr instance, int name);
    [DllImport("user32.dll")] static extern IntPtr SetCapture(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool ReleaseCapture();
}
