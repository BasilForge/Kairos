using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace Kairos.Ui.Edit;

/// <summary>
/// The eyedropper: every screen frozen as a picture (a GDI copy) under a borderless topmost window of its own, a loupe
/// beside the pointer showing the pixels around it enlarged with their code, a left click picking that pixel, Esc or a
/// right click picking nothing. Points are desktop pixels (a screen's own place is <c>Bounds</c>), not WPF units, so no
/// DPI sum is in the rules. A game that blocks the copy shows black, and so picks black.
/// </summary>
public sealed class ScreenDropper
{
    readonly IReadOnlyList<(Int32Rect Bounds, BitmapSource Image)> _screens;
    readonly TaskCompletionSource<uint?> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly List<Window> _windows = [];

    /// <summary>The test seam: screens already copied (no capture, no window until <see cref="Open"/>).</summary>
    internal ScreenDropper(IReadOnlyList<(Int32Rect Bounds, BitmapSource Image)> screens) => _screens = screens;

    internal Task<uint?> Result => _done.Task;

    /// <summary>Freezes every screen and returns the RGB (0xRRGGBB) clicked, or null when cancelled. On the UI thread.</summary>
    public static Task<uint?> Pick()
    {
        ScreenDropper drop;
        try
        {
            drop = new ScreenDropper(Capture());
        }
        catch (Exception e)
        {
            Engine.ObsLog.Warn($"eyedropper: the screen was not copied ({e.GetType().Name}: {e.Message})"); // a locked or secure desktop
            return Task.FromResult<uint?>(null);
        }
        drop.Open();
        return drop.Result;
    }

    /// <summary>Makes a screen's window and shows it (a test puts its own in, so none shows on the desktop).</summary>
    internal Func<Int32Rect, BitmapSource, Window>? MakeWindow;
    internal Action<Window> Present = w => w.Show();
    /// <summary>Whether one of the dropper's windows has the keyboard (a test says it).</summary>
    internal Func<bool>? AnyActive;

    internal int OpenWindows => _windows.Count;

    /// <summary>The pixel of a screen's picture (Bgr32 or Bgra32) as 0xRRGGBB.</summary>
    internal static uint PixelAt(BitmapSource image, int x, int y)
    {
        var bgr = new byte[4];
        image.CopyPixels(new Int32Rect(x, y, 1, 1), bgr, 4, 0);
        return (uint)(bgr[2] << 16 | bgr[1] << 8 | bgr[0]);
    }

    /// <summary>The code of the pixel under the desktop point <paramref name="p"/> (off every screen: the nearest edge pixel).</summary>
    internal string HexUnder(Point p) => $"#{Colour(p):X6}";

    internal void Choose(Point p)
    {
        if (_done.TrySetResult(Colour(p)))
            CloseAll();
    }

    internal void Cancel()
    {
        if (_done.TrySetResult(null))
            CloseAll();
    }

    uint Colour(Point p)
    {
        var (bounds, image) = _screens.MinBy(s => Gap(s.Bounds.X, s.Bounds.Width, p.X) + Gap(s.Bounds.Y, s.Bounds.Height, p.Y));
        return PixelAt(image, Math.Clamp((int)Math.Floor(p.X) - bounds.X, 0, bounds.Width - 1), Math.Clamp((int)Math.Floor(p.Y) - bounds.Y, 0, bounds.Height - 1));
    }

    static double Gap(int start, int length, double at) => at < start ? start - at : at >= start + length ? at - (start + length - 1) : 0;

    void CloseAll()
    {
        foreach (var window in _windows.ToList())
            window.Close();
        _windows.Clear();
    }

    static List<(Int32Rect, BitmapSource)> Capture()
    {
        var list = new List<(Int32Rect, BitmapSource)>();
        foreach (var screen in System.Windows.Forms.Screen.AllScreens)
        {
            var b = screen.Bounds; // pixels: the app is per-monitor DPI aware
            using var bitmap = new System.Drawing.Bitmap(b.Width, b.Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
            using (var g = System.Drawing.Graphics.FromImage(bitmap))
                g.CopyFromScreen(b.X, b.Y, 0, 0, b.Size, System.Drawing.CopyPixelOperation.SourceCopy | System.Drawing.CopyPixelOperation.CaptureBlt); // CaptureBlt: layered windows (overlays) too
            var bits = bitmap.LockBits(new System.Drawing.Rectangle(0, 0, b.Width, b.Height), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
            try
            {
                var image = BitmapSource.Create(b.Width, b.Height, 96, 96, PixelFormats.Bgr32, null, bits.Scan0, bits.Stride * b.Height, bits.Stride);
                image.Freeze();
                list.Add((new Int32Rect(b.X, b.Y, b.Width, b.Height), image));
            }
            finally
            {
                bitmap.UnlockBits(bits);
            }
        }
        return list;
    }

    internal void Open()
    {
        try
        {
            foreach (var (bounds, image) in _screens)
                _windows.Add(MakeWindow?.Invoke(bounds, image) ?? Surface(bounds, image));
            foreach (var window in _windows)
                Present(window);
            _windows.FirstOrDefault()?.Activate();
        }
        catch (Exception e)
        {
            Engine.ObsLog.Warn($"eyedropper: its windows did not open ({e.GetType().Name}: {e.Message})");
            Cancel(); // no window stays over the screen
        }
    }

    /// <summary>
    /// A dropper window lost the keyboard: another app was chosen (Alt+Tab, a click away) and Esc would never reach us, so it
    /// ends, unless the keyboard went to another of the dropper's own windows (the mouse crossed to a second screen).
    /// </summary>
    internal void CheckActivation()
    {
        if (!(AnyActive?.Invoke() ?? _windows.Any(w => w.IsActive)))
            Cancel();
    }

    /// <summary>One screen's window: its frozen picture, the loupe following the pointer on it.</summary>
    Window Surface(Int32Rect bounds, BitmapSource image)
    {
        var canvas = new Canvas();
        var loupe = new Loupe { Visibility = Visibility.Collapsed };
        canvas.Children.Add(loupe);
        var root = new Grid { Background = Brushes.Black, Children = { new Image { Source = image, Stretch = Stretch.Fill }, canvas } };
        RenderOptions.SetBitmapScalingMode(root, BitmapScalingMode.NearestNeighbor);
        var window = new Window
        {
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Topmost = true,
            AllowsTransparency = false,
            Background = Brushes.Black,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = bounds.X,
            Top = bounds.Y,
            Width = bounds.Width,
            Height = bounds.Height,
            Cursor = Cursors.Cross,
            Content = root,
        };
        void Place() // in pixels, whatever the screen's scale
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            if (hwnd != IntPtr.Zero)
                SetWindowPos(hwnd, new IntPtr(-1) /* HWND_TOPMOST */, bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x0010 /* SWP_NOACTIVATE */);
        }
        window.SourceInitialized += (_, _) => Place();
        window.ContentRendered += (_, _) => Place();
        Point Desktop(MouseEventArgs e)
        {
            var at = e.GetPosition(root);
            double scale = bounds.Width / Math.Max(1, root.ActualWidth);
            return new Point(bounds.X + at.X * scale, bounds.Y + at.Y * scale);
        }
        window.MouseMove += (_, e) =>
        {
            var at = e.GetPosition(root);
            var desktop = Desktop(e);
            loupe.Aim(image, (int)Math.Clamp(Math.Floor(desktop.X) - bounds.X, 0, bounds.Width - 1), (int)Math.Clamp(Math.Floor(desktop.Y) - bounds.Y, 0, bounds.Height - 1));
            loupe.Visibility = Visibility.Visible;
            loupe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double x = at.X + 22, y = at.Y + 22; // beside the pointer, turned round at the screen's edge
            if (x + loupe.DesiredSize.Width > root.ActualWidth)
                x = at.X - 22 - loupe.DesiredSize.Width;
            if (y + loupe.DesiredSize.Height > root.ActualHeight)
                y = at.Y - 22 - loupe.DesiredSize.Height;
            Canvas.SetLeft(loupe, x);
            Canvas.SetTop(loupe, y);
        };
        window.MouseLeftButtonUp += (_, e) => Choose(Desktop(e));
        window.MouseRightButtonUp += (_, _) => Cancel();
        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
                Cancel();
        };
        window.Deactivated += (_, _) => window.Dispatcher.BeginInvoke(CheckActivation, System.Windows.Threading.DispatcherPriority.Background);
        window.Closed += (_, _) => Cancel(); // closed any other way (Alt+F4): nothing picked
        return window;
    }

    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}

/// <summary>The loupe: the 11 x 11 pixels around the pointer enlarged, the middle one marked, their code below. Drawn over a frozen screen, so its frame is not a theme surface.</summary>
internal sealed class Loupe : StackPanel
{
    const int Cells = 11, Cell = 10;
    readonly Rectangle _glass = new() { Width = Cells * Cell, Height = Cells * Cell };
    readonly TextBlock _hex = new() { Foreground = Brushes.White, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center };

    public Loupe()
    {
        IsHitTestVisible = false;
        FlowDirection = FlowDirection.LeftToRight;
        RenderOptions.SetBitmapScalingMode(_glass, BitmapScalingMode.NearestNeighbor);
        var middle = new Rectangle { Width = Cell, Height = Cell, Stroke = Brushes.Black, StrokeThickness = 1, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var inner = new Rectangle { Width = Cell - 2, Height = Cell - 2, Stroke = Brushes.White, StrokeThickness = 1, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        Children.Add(new Border
        {
            BorderBrush = Brushes.White,
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(6),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { ShadowDepth = 0, BlurRadius = 6, Opacity = 0.7 },
            Child = new Grid { Children = { _glass, middle, inner } },
        });
        Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xD0, 0, 0, 0)),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8, 2, 8, 3),
            Margin = new Thickness(0, 4, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = _hex,
        });
    }

    /// <summary>Shows the pixels around (<paramref name="x"/>, <paramref name="y"/>) of <paramref name="image"/> (a 96 dpi picture) and the code of that one.</summary>
    public void Aim(BitmapSource image, int x, int y)
    {
        _glass.Fill = new ImageBrush(image) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(x - Cells / 2, y - Cells / 2, Cells, Cells), Stretch = Stretch.Fill };
        _hex.Text = $"#{ScreenDropper.PixelAt(image, x, y):X6}";
    }
}
