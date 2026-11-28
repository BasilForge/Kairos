using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Kairos.Ui;

/// <summary>What the full-screen motion moves: the player.</summary>
internal interface IFullScreenStage
{
    Window Window { get; }

    /// <summary>The element the live picture is drawn in (its Source is shown on the cover too).</summary>
    Image Picture { get; }

    /// <summary>The picture is drawn at the size its place now asks for.</summary>
    bool PictureReady { get; }

    /// <summary>The picture's frame on screen in pixels, where it rests (no motion on it).</summary>
    Rect FramePixels();

    /// <summary>Behind the picture: the desktop and the window's look, each at its place in screen pixels; nulls take them away.</summary>
    void Backdrop(BitmapSource? desktop, Rect desktopPixels, BitmapSource? window, Rect windowPixels);

    /// <summary>The live picture at <paramref name="pixels"/> on screen (null: where it rests), <paramref name="dim"/> black over the backdrop.</summary>
    void Pose(Rect? pixels, double dim);

    /// <summary>Into or out of full screen at once.</summary>
    void Jump(bool full);

    /// <summary>The clip's state for the log (playing or not, the picture's size).</summary>
    string Note { get; }

    /// <summary>The motion is over (or there was none): what was put aside for it comes back.</summary>
    void Done();
}

/// <summary>
/// The player's way into and out of full screen, the clip playing all along (the owner, 2026-11-11: as smooth as Apple's).
/// The live picture grows from where it was over a picture of the desktop that fades to black, or shrinks back to its place
/// as the desktop (with the window as it was) comes back. The window's own jump happens under a cover that shows the same
/// thing (the desktop, the window's look and the live picture), so neither the jump nor its first frames ever show.
/// Pictures of the screen are taken off the window's thread: the clip never stops for them.
/// </summary>
internal sealed class FullScreenMotion
{
    Window? _cover;
    Image? _desk, _look, _live;
    IntPtr _hwnd;
    bool _usable = true;
    static int _warmed;

    /// <summary>The window as it was before full screen: its look, place and the picture's place, on which screen.</summary>
    (BitmapSource Look, Rect Window, Rect Frame, System.Drawing.Rectangle Screen)? _before;

    public bool Running { get; private set; }

    /// <summary>
    /// A picture taken ahead (the pointer came over the full-screen button): of the screen for going in, of the desktop behind
    /// the window for going out; when, of which screen.
    /// </summary>
    (long At, Task<BitmapSource> Shot, System.Drawing.Rectangle Screen, bool Out)? _early;

    /// <summary>
    /// Takes the picture the next motion needs ahead of the press: the press then starts it at once (about 35 ms in), and
    /// going out the window is let out of and back into captures before, not as it starts (Windows then took two frames of
    /// 15 ms, the shrink's first).
    /// </summary>
    public void Prepare(IFullScreenStage stage, bool leaving)
    {
        if (Running || !_usable || _early is { } early && early.Out == leaving && Stopwatch.GetElapsedTime(early.At).TotalSeconds < 0.5)
            return;
        var screen = System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(stage.Window).Handle).Bounds;
        _early = (Stopwatch.GetTimestamp(), leaving ? Behind(stage.Window, screen) : ShotOff(screen), screen, leaving);
    }

    /// <summary>The picture taken ahead when it is recent (what else is on screen hardly changes in that time), else one now.</summary>
    Task<BitmapSource> ShotFor(Window window, System.Drawing.Rectangle screen, bool leaving)
    {
        var early = _early;
        _early = null;
        // shortcut: up to 1.5 s old; a desktop that changed meanwhile shows its old look for the motion's first frames.
        return early is { } e && e.Out == leaving && e.Screen == screen && Stopwatch.GetElapsedTime(e.At).TotalSeconds < 1.5 && !e.Shot.IsFaulted
            ? e.Shot : leaving ? Behind(window, screen) : ShotOff(screen);
    }

    /// <summary>The desktop behind the window as it is now: the window kept out of captures while it is taken.</summary>
    static async Task<BitmapSource> Behind(Window window, System.Drawing.Rectangle screen)
    {
        IntPtr own = new WindowInteropHelper(window).Handle;
        App.ScreenCapture.Exclude(own, true);
        try
        {
            await Frames(3);
            return await ShotOff(screen);
        }
        finally
        {
            App.ScreenCapture.Exclude(own, false);
        }
    }

    /// <summary>Readies the screen copy once (its first one took 120 ms, the next ones 40), off the window's thread.</summary>
    public static void Warm()
    {
        if (Interlocked.Exchange(ref _warmed, 1) == 0)
            Task.Run(() =>
            {
                try
                {
                    Shot(new System.Drawing.Rectangle(0, 0, 8, 8));
                }
                catch (Exception e) when (e is ExternalException or ArgumentException)
                {
                }
            });
    }

    public async void Run(IFullScreenStage stage, bool full)
    {
        if (Running)
            return;
        var main = stage.Window;
        var screen = System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(main).Handle).Bounds;
        var before = _before;
        if (Spring.Immediate || !_usable || !main.IsVisible || (!full && before?.Screen != screen))
        {
            _before = null;
            stage.Jump(full);
            stage.Done();
            return;
        }
        Running = true;
        RefreshDriver.Hold(); // its waits for frames too, before and after the spring moves
        bool jumped = false;
        var times = new Times();
        try
        {
            Cover(main, stage.Picture, screen);
            if (full)
                await Enter(stage, screen, times, () => jumped = true);
            else
                await Leave(stage, screen, before!.Value, times, () => jumped = true);
            string line = $"full screen {(full ? "in" : "out")} ({stage.Note}, top {main.Topmost}, active {main.IsActive}): {times}";
            Engine.ObsLog.Info(line);
        }
        catch (Exception e) when (e is ExternalException or ArgumentException or InvalidOperationException)
        {
            _usable = false; // the screen cannot be read here: full screen as before, at once
            Engine.ObsLog.Warn($"full screen motion: off ({e.GetType().Name})");
            if (!jumped)
                stage.Jump(full);
        }
        finally
        {
            Cloak(true);
            Show(null, default, null, default, null);
            stage.Pose(null, 0);
            stage.Backdrop(null, default, null, default);
            Running = false;
            RefreshDriver.Release();
            stage.Done();
        }
    }

    async Task Enter(IFullScreenStage stage, System.Drawing.Rectangle screen, Times times, Action jumping)
    {
        var shot = await ShotFor(stage.Window, screen, leaving: false); // the cover is kept out of captures
        times.Mark("shot");
        Rect from = stage.FramePixels(), window = WindowPixels(stage.Window);
        // The part on this screen only (a maximized window reaches past its edges), put back exactly where it was.
        var part = Whole(Relative(window, screen), shot);
        _before = (new CroppedBitmap(shot, part), new Rect(part.X + screen.Left, part.Y + screen.Top, part.Width, part.Height), from, screen);
        await ShowCover(screen, shot, null, default, from);
        times.Mark("cover");
        jumping();
        stage.Jump(true);
        Raise(); // the window went on top as it filled the screen: the cover over it again
        stage.Window.UpdateLayout();
        times.Mark("jump");
        Rect to = stage.FramePixels();
        stage.Backdrop(shot, Absolute(screen), null, default);
        stage.Pose(from, 0); // as the cover shows it
        await Ready(stage);
        times.Mark("ready");
        Cloak(true);
        // Hidden, it was still drawn: the clip on it again at every picture, the whole screen twice a frame (the motion
        // in ran at 70 frames a second instead of the screen's 280, 2026-11-11).
        Show(null, default, null, default, null);
        await Move(times, v => stage.Pose(Lerp(from, to, v), v));
    }

    async Task Leave(IFullScreenStage stage, System.Drawing.Rectangle screen, (BitmapSource Look, Rect Window, Rect Frame, System.Drawing.Rectangle Screen) before,
        Times times, Action jumping)
    {
        _before = null;
        Rect from = stage.FramePixels(), to = before.Frame;
        // The desktop behind the window; the window's look from before goes on it.
        var desktop = await ShotFor(stage.Window, screen, leaving: true);
        times.Mark("shot");
        stage.Backdrop(desktop, Absolute(screen), before.Look, before.Window);
        // A hair smaller already, while all around is still black: the desktop's pictures go to the card and the picture is
        // drawn shrunk once before it shows. Two frames only: held still longer at full screen (25 ms), Windows stopped
        // composing for the whole motion that followed (measured on a G-SYNC screen, 2026-11-11).
        stage.Pose(Lerp(from, to, 0.002), 1);
        await Frames(2);
        await Move(times, v => stage.Pose(Lerp(from, to, v), 1 - v));
        await ShowCover(screen, desktop, before.Look, before.Window, to); // the window as it will be, the clip playing on it
        times.Mark("cover");
        jumping();
        stage.Pose(null, 0);
        stage.Backdrop(null, default, null, default);
        stage.Jump(false);
        Raise();
        stage.Window.UpdateLayout();
        times.Mark("jump");
        await Ready(stage);
        times.Mark("ready");
    }

    /// <summary>The window's frames at its new size have been drawn, its picture at its new size among them (at most 0.3 s).</summary>
    static async Task Ready(IFullScreenStage stage)
    {
        var clock = Stopwatch.StartNew();
        do
            await Frames(1);
        while (!stage.PictureReady && clock.ElapsedMilliseconds < 300);
        await OnScreen(); // that picture handed over, drawn and on the screen
    }

    static Task Move(Times times, Action<double> apply)
    {
        var settled = new TaskCompletionSource();
        EventHandler count = (_, e) => times.Frame(((RenderingEventArgs)e).RenderingTime);
        CompositionTarget.Rendering += count;
        times.Screen(start: true);
        // What held the window's thread while it moved (a late frame with none came from the drawing side, not this thread).
        var hooks = System.Windows.Threading.Dispatcher.CurrentDispatcher.Hooks;
        var begun = new Dictionary<System.Windows.Threading.DispatcherOperation, long>();
        System.Windows.Threading.DispatcherHookEventHandler onBegin = (_, e) => begun[e.Operation] = Stopwatch.GetTimestamp();
        System.Windows.Threading.DispatcherHookEventHandler onEnd = (_, e) =>
        {
            if (begun.Remove(e.Operation, out long from))
                times.Held(OperationName(e.Operation), Stopwatch.GetElapsedTime(from).TotalMilliseconds);
        };
        hooks.OperationStarted += onBegin;
        hooks.OperationCompleted += onEnd;
        hooks.OperationAborted += onEnd;
        var spring = new Spring(v =>
        {
            apply(v);
            if (v >= 1 && settled.TrySetResult())
            {
                CompositionTarget.Rendering -= count;
                hooks.OperationStarted -= onBegin;
                hooks.OperationCompleted -= onEnd;
                hooks.OperationAborted -= onEnd;
                times.Screen(start: false);
                times.Mark("moving");
            }
        }, 540, 45) { Tolerance = 0.004 };
        spring.Jump(0);
        spring.To(1);
        return settled.Task;
    }

    /// <summary>The cover, drawn while hidden, then shown: the desktop, the window's look, and the live picture at <paramref name="live"/>.</summary>
    async Task ShowCover(System.Drawing.Rectangle screen, BitmapSource desktop, BitmapSource? look, Rect lookAt, Rect live)
    {
        Show(desktop, Absolute(screen), look, lookAt, live);
        _cover!.UpdateLayout();
        // Shown before it was drawn, the cover flashed black (its empty background) as the window went back (2026-11-11).
        await OnScreen();
        Cloak(false);
    }

    void Show(BitmapSource? desktop, Rect desktopAt, BitmapSource? look, Rect lookAt, Rect? live)
    {
        if (_cover == null)
            return;
        _desk!.Source = desktop;
        _look!.Source = look;
        _live!.Visibility = live != null ? Visibility.Visible : Visibility.Collapsed;
        if (desktop == null)
            return;
        var origin = desktopAt.TopLeft;
        Place(_desk, desktopAt, origin);
        if (look != null)
            Place(_look, lookAt, origin);
        if (live is { } at)
            Place(_live, at, origin);
    }

    /// <summary>The cover: made once, owned by the window, on top, never active, never in a capture, hidden (cloaked) between uses.</summary>
    void Cover(Window main, Image picture, System.Drawing.Rectangle screen)
    {
        if (_cover == null)
        {
            var canvas = new Canvas { Background = Brushes.Black, IsHitTestVisible = false };
            canvas.Children.Add(_desk = new Image { Stretch = Stretch.Fill });
            canvas.Children.Add(_look = new Image { Stretch = Stretch.Fill });
            // The clip's own picture, live: the same source the player draws (if this window cannot show it, the desktop's
            // picture of it shows through)
            canvas.Children.Add(_live = new Image { Stretch = Stretch.Fill });
            RenderOptions.SetBitmapScalingMode(_live, BitmapScalingMode.HighQuality);
            _live.SetBinding(Image.SourceProperty, new Binding(nameof(Image.Source)) { Source = picture });
            _cover = WindowPlacement.OffScreen(new Window
            {
                WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Topmost = true, Background = Brushes.Black,
                Content = canvas, Title = "Kairos", IsHitTestVisible = false,
                Owner = main, // closes with the window, never keeps Kairos open
            });
            _cover.SourceInitialized += (_, _) =>
            {
                _hwnd = new WindowInteropHelper(_cover).Handle;
                Cloak(true);
                if (!App.ScreenCapture.Exclude(_hwnd, true))
                    _usable = false; // before Windows 10 2004: the cover would be in the next picture of the screen
            };
            _cover.Show();
            if (!_usable)
                throw new InvalidOperationException("captures cannot leave the cover out");
        }
        // One row short of the screen: covering all of the window, it made the window's drawing count as hidden, and WPF went
        // on drawing it by a 15.6 ms timer instead of the screen's 280 Hz for the motion in (every frame 15-16 ms, 2026-11-11).
        // That row shows the same on both (the desktop's picture), so it is never seen.
        SetWindowPos(_hwnd, (IntPtr)(-1) /* HWND_TOPMOST */, screen.Left, screen.Top, screen.Width, screen.Height - 1, NoActivate);
        _cover.UpdateLayout();
    }

    /// <summary>An element of the cover at <paramref name="pixels"/> (screen pixels; the cover's corner at <paramref name="origin"/>).</summary>
    void Place(FrameworkElement element, Rect pixels, Point origin)
    {
        var dpi = VisualTreeHelper.GetDpi(_cover);
        Canvas.SetLeft(element, (pixels.X - origin.X) / dpi.DpiScaleX);
        Canvas.SetTop(element, (pixels.Y - origin.Y) / dpi.DpiScaleY);
        element.Width = Math.Max(1, pixels.Width / dpi.DpiScaleX);
        element.Height = Math.Max(1, pixels.Height / dpi.DpiScaleY);
    }

    void Raise() => SetWindowPos(_hwnd, (IntPtr)(-1), 0, 0, 0, 0, NoActivate | 0x3 /* SWP_NOSIZE | SWP_NOMOVE */);

    void Cloak(bool on)
    {
        if (_hwnd == IntPtr.Zero)
            return;
        int value = on ? 1 : 0;
        DwmSetWindowAttribute(_hwnd, 13 /* DWMWA_CLOAK */, ref value, sizeof(int));
    }

    static Rect WindowPixels(Window window)
    {
        GetWindowRect(new WindowInteropHelper(window).Handle, out var r);
        return new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
    }

    static Rect Absolute(System.Drawing.Rectangle screen) => new(screen.Left, screen.Top, screen.Width, screen.Height);

    static Rect Relative(Rect r, System.Drawing.Rectangle screen) => new(r.X - screen.Left, r.Y - screen.Top, r.Width, r.Height);

    /// <summary>Where <paramref name="element"/> is on screen, in pixels.</summary>
    internal static Rect PixelsOf(FrameworkElement element) =>
        // two corners: a mirrored (Arabic) window gives them the other way round
        new(element.PointToScreen(new Point(0, 0)), element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight)));

    /// <summary>A screen-pixel rect in <paramref name="element"/>'s own space.</summary>
    internal static Rect Inside(FrameworkElement element, Rect pixels) =>
        new(element.PointFromScreen(pixels.TopLeft), element.PointFromScreen(pixels.BottomRight));

    internal static Rect Lerp(Rect a, Rect b, double v) =>
        new(a.X + (b.X - a.X) * v, a.Y + (b.Y - a.Y) * v, Math.Max(0, a.Width + (b.Width - a.Width) * v), Math.Max(0, a.Height + (b.Height - a.Height) * v));

    /// <summary>The whole pixels of <paramref name="r"/> inside the still (a crop past its edge throws).</summary>
    internal static Int32Rect Whole(Rect r, BitmapSource still)
    {
        int x = Math.Clamp((int)Math.Round(r.X), 0, still.PixelWidth - 1), y = Math.Clamp((int)Math.Round(r.Y), 0, still.PixelHeight - 1);
        return new Int32Rect(x, y, Math.Clamp((int)Math.Round(r.Width), 1, still.PixelWidth - x), Math.Clamp((int)Math.Round(r.Height), 1, still.PixelHeight - y));
    }

    /// <summary>A picture of the screen, taken on another thread (about 40 ms the clip would have stood still for).</summary>
    static Task<BitmapSource> ShotOff(System.Drawing.Rectangle screen) => Task.Run(() => Shot(screen));

    static BitmapSource Shot(System.Drawing.Rectangle screen)
    {
        using var bitmap = new System.Drawing.Bitmap(screen.Width, screen.Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        using (var g = System.Drawing.Graphics.FromImage(bitmap))
            g.CopyFromScreen(screen.Left, screen.Top, 0, 0, screen.Size);
        var bits = bitmap.LockBits(new System.Drawing.Rectangle(0, 0, screen.Width, screen.Height), System.Drawing.Imaging.ImageLockMode.ReadOnly,
            System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        try
        {
            var still = BitmapSource.Create(screen.Width, screen.Height, 96, 96, PixelFormats.Bgr32, null, bits.Scan0, bits.Stride * screen.Height, bits.Stride);
            still.Freeze();
            return still;
        }
        finally
        {
            bitmap.UnlockBits(bits);
        }
    }

    /// <summary>
    /// Done once <paramref name="count"/> frames have been drawn. WPF can tell the same frame more than once (three "frames"
    /// went by in 4 ms on a 280 Hz screen): one per frame time.
    /// </summary>
    static Task Frames(int count)
    {
        var done = new TaskCompletionSource();
        var last = TimeSpan.MinValue;
        EventHandler? tick = null;
        tick = (_, e) =>
        {
            var time = ((RenderingEventArgs)e).RenderingTime;
            if (time == last)
                return;
            last = time;
            if (--count > 0)
                return;
            CompositionTarget.Rendering -= tick;
            done.TrySetResult();
        };
        CompositionTarget.Rendering += tick;
        return done.Task;
    }

    /// <summary>
    /// What was just changed is on the screen: three frames drawn and at least 25 ms (under the cover, or before it shows,
    /// a longer wait is never seen). Not DwmFlush: with it, Windows stopped composing for a whole motion now and then.
    /// </summary>
    internal static async Task OnScreen()
    {
        var clock = Stopwatch.StartNew();
        await Frames(3);
        while (clock.ElapsedMilliseconds < 25)
            await Frames(1);
    }

    /// <summary>How long each step took and how even the motion's frames were, for the log (only a real screen tells).</summary>
    sealed class Times
    {
        readonly Stopwatch _clock = Stopwatch.StartNew();
        readonly List<string> _steps = [];
        double _lastMark, _worst;
        readonly List<string> _late = [];
        readonly List<(double Ms, string Name)> _held = [];
        int _frames;
        long _lastFrame;
        TimeSpan _lastTime = TimeSpan.MinValue;

        (ulong Refreshes, ulong Composed)? _screenFrom;
        string _screen = "";

        /// <summary>
        /// The screen's own count over the motion: its refreshes and the frames Windows composed (if Windows composed as few as
        /// the window drew, the slowness is the system's; if it composed every refresh, it is the window's own drawing).
        /// </summary>
        public void Screen(bool start)
        {
            if (App.Displays.DwmTiming() is not { } now)
                return;
            if (start)
                _screenFrom = (now.Refreshes, now.Composed);
            else if (_screenFrom is { } from)
                _screen = FormattableString.Invariant($", screen {now.Refreshes - from.Refreshes} refreshes ({now.PeriodMs:F2} ms), composed {now.Composed - from.Composed}");
        }

        public void Held(string name, double ms)
        {
            if (ms > 4)
                _held.Add((ms, $"#{_frames} {name}"));
        }

        public void Mark(string step)
        {
            double now = _clock.Elapsed.TotalMilliseconds;
            _steps.Add(FormattableString.Invariant($"{step} {now - _lastMark:F0} ms"));
            _lastMark = now;
        }

        /// <summary>A frame: one per frame time (WPF can tell the same one twice).</summary>
        public void Frame(TimeSpan time)
        {
            if (time == _lastTime)
                return;
            _lastTime = time;
            long now = Stopwatch.GetTimestamp();
            if (_lastFrame != 0)
            {
                double gap = Stopwatch.GetElapsedTime(_lastFrame, now).TotalMilliseconds;
                _worst = Math.Max(_worst, gap);
                if (gap > 8)
                    _late.Add(FormattableString.Invariant($"#{_frames}:{gap:F0}"));
                _frames++;
            }
            _lastFrame = now;
        }

        public override string ToString() =>
            string.Join(", ", _steps) + FormattableString.Invariant($"; {_frames} frames moving{_screen}, worst {_worst:F1} ms, late {string.Join(" ", _late)}")
            + "; held " + string.Join("; ", _held.OrderByDescending(h => h.Ms).Take(4).Select(h => FormattableString.Invariant($"{h.Ms:F0} ms {h.Name}")));
    }

    /// <summary>The code a piece of the window's work runs: its method (WPF's own name for it, else the delegate's).</summary>
    internal static string OperationName(System.Windows.Threading.DispatcherOperation op)
    {
        var name = typeof(System.Windows.Threading.DispatcherOperation).GetProperty("Name", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(op) as string;
        var method = typeof(System.Windows.Threading.DispatcherOperation).GetField("_method", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(op) as Delegate;
        string target = method != null ? $"{method.Method.DeclaringType?.Name}.{method.Method.Name}" : "";
        return string.IsNullOrEmpty(name) ? target : $"{name} ({target})";
    }


    const uint NoActivate = 0x10; // SWP_NOACTIVATE

    [StructLayout(LayoutKind.Sequential)]
    struct Box
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out Box rect);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
