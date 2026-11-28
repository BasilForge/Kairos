using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Kairos.Ui;

/// <summary>
/// Keeps a variable-refresh screen (G-SYNC, FreeSync) at its full rate while the window is in use. WPF draws a frame, then
/// waits for the screen's next refresh before the next one; a variable-refresh screen refreshes only when something is
/// drawn, so the two waited on each other until the screen's slowest rate (64 Hz on a 280 Hz screen, 2026-11-11:
/// every frame 15-16 ms, the screen's refreshes exactly the window's frames). A one-pixel picture of its own, in the
/// window's own colour, shown at each refresh, keeps the refreshes coming: while anything moves, and for a moment after
/// any touch of the mouse or the keyboard, so a press, a hover or a wheel answers at the full rate from its first frame
/// (started only by the motion, its first two frames came at 64 Hz; the pointer over the cards ran at 65 frames a second).
/// </summary>
internal static class RefreshDriver
{
    /// <summary>How long it keeps going after the last motion or touch.</summary>
    const int LingerMs = 1500;

    [ThreadStatic] static int _held;
    static readonly ManualResetEventSlim Wanted = new(false);
    static Thread? _thread;
    static IntPtr _child, _parent;
    static volatile IntPtr _target;
    static volatile bool _broken;
    static DispatcherTimer? _linger;
    static Color4Values _colour = new(0, 0, 0);

    readonly record struct Color4Values(float R, float G, float B);

    /// <summary>Something started moving on the window's thread (held until <see cref="Release"/>).</summary>
    public static void Hold()
    {
        if (_held++ == 0)
            Run(true);
    }

    public static void Release()
    {
        if (_held == 0 || --_held > 0)
            return;
        Linger();
    }

    /// <summary>The mouse or the keyboard touched the window: the full rate now, for a moment.</summary>
    public static void Touch()
    {
        if (_held == 0)
        {
            Run(true);
            Linger();
        }
    }

    internal static bool Held => _held > 0;

    internal static bool Running => Wanted.IsSet;

    /// <summary>Pictures shown so far, and how many of them Windows said nobody could see (the measuring harness).</summary>
    internal static long Shown, Unseen;

    static void Linger()
    {
        if (_linger == null)
        {
            _linger = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(LingerMs) };
            _linger.Tick += (_, _) =>
            {
                _linger.Stop();
                if (_held > 0)
                    return;
                Wanted.Reset();
                if (_ticking)
                {
                    CompositionTarget.Rendering -= Tick;
                    _ticking = false;
                }
            };
        }
        _linger.Stop();
        _linger.Start();
    }

    static void Run(bool on)
    {
        if (!on || _broken)
            return;
        _linger?.Stop();
        if (Wanted.IsSet && IsWindow(_child))
            return;
        try
        {
            // Only the window's own thread drives it (a spring on another thread, in tests, leaves it alone).
            if (Application.Current is not { } app || !app.Dispatcher.CheckAccess() || app.MainWindow is not { IsVisible: true } window)
                return;
            IntPtr parent = new WindowInteropHelper(window).Handle;
            if (parent == IntPtr.Zero)
                return;
            if (parent != _parent || !IsWindow(_child))
            {
                // The window was made again (another language): a new pixel on it. Shown for good: hiding and showing it
                // again at each motion made the screen's first frames late.
                _child = CreateWindowEx(WsExTransparent | WsExNoActivate, "Static", "", WsChild | WsVisible | WsDisabled, 0, 0, 1, 1,
                    parent, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                _parent = parent;
            }
            if (_child == IntPtr.Zero)
                return;
            // Inside what shows of the window: at its very corner Windows 11's round corner cut it away, the pixel counted as
            // hidden, and its pictures went nowhere, as fast as they were asked for (a third of a core, the screen still slow).
            // A maximized window also reaches past the screen by its edge.
            double inset = window.WindowState == WindowState.Maximized ? 20 : 12;
            int edge = (int)Math.Ceiling(inset * VisualTreeHelper.GetDpi(window).DpiScaleX);
            SetWindowPos(_child, IntPtr.Zero, edge, edge, 1, 1, 0x14 /* SWP_NOZORDER | SWP_NOACTIVATE */);
            // A two-colour theme's window is a gradient top to bottom: the dot sits at the top, in its first colour (it was black)
            System.Windows.Media.Color? top = window.Background switch
            {
                SolidColorBrush s => s.Color,
                GradientBrush { GradientStops.Count: > 0 } g => g.GradientStops[0].Color,
                _ => null,
            };
            if (top is { } c)
                _colour = new Color4Values(c.R / 255f, c.G / 255f, c.B / 255f);
            _target = _child;
            _thread ??= new Thread(Present) { IsBackground = true, Name = "Kairos refresh driver" };
            if (!_thread.IsAlive)
                _thread.Start();
            // WPF's own frames keep going too, each with a change to draw: with nothing changed in a frame WPF stops drawing in
            // step with the screen and ticks by a 15.6 ms timer, and a motion's first frames move less than a pixel (the wheel's
            // glide stood still for its first 50 ms, then jumped 27 px). An unseen pixel of the window's own changes each frame.
            if (window.Content is System.Windows.Controls.Panel root && (_pulse == null || !ReferenceEquals(_pulse.Parent, root)))
            {
                (_pulse?.Parent as System.Windows.Controls.Panel)?.Children.Remove(_pulse);
                _pulse = new System.Windows.Shapes.Rectangle
                {
                    Width = 1, Height = 1, Fill = Brushes.Black, Opacity = 0.01, IsHitTestVisible = false,
                    HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                };
                System.Windows.Controls.Grid.SetRowSpan(_pulse, 10);
                System.Windows.Controls.Grid.SetColumnSpan(_pulse, 10);
                root.Children.Add(_pulse);
            }
            if (!_ticking)
            {
                CompositionTarget.Rendering += Tick;
                _ticking = true;
            }
            Wanted.Set();
        }
        catch (Exception e) when (e is ExternalException or InvalidOperationException)
        {
            _broken = true;
        }
    }

    static void Present()
    {
        ID3D11Device? device = null;
        IDXGISwapChain1? chain = null;
        ID3D11RenderTargetView? view = null;
        IntPtr made = IntPtr.Zero;
        try
        {
            while (true)
            {
                Wanted.Wait();
                IntPtr target = _target;
                if (chain == null || made != target)
                {
                    view?.Dispose();
                    chain?.Dispose();
                    if (device == null && D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport,
                            [FeatureLevel.Level_11_0, FeatureLevel.Level_10_0], out device).Failure)
                        throw new InvalidOperationException("no device");
                    using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory2>();
                    chain = factory.CreateSwapChainForHwnd(device!, target, new SwapChainDescription1
                    {
                        Width = 1,
                        Height = 1,
                        Format = Format.B8G8R8A8_UNorm,
                        BufferCount = 2,
                        BufferUsage = Usage.RenderTargetOutput,
                        SampleDescription = new SampleDescription(1, 0),
                        // Flip, not copied into the window: copied, it held the window's own drawing back (the side bar's
                        // motions at 120-160 frames a second instead of 240).
                        SwapEffect = SwapEffect.FlipDiscard,
                        Scaling = Scaling.Stretch,
                    });
                    factory.MakeWindowAssociation(target, WindowAssociationFlags.IgnoreAll);
                    using var buffer = chain.GetBuffer<ID3D11Texture2D>(0);
                    view = device!.CreateRenderTargetView(buffer);
                    made = target;
                }
                long since = System.Diagnostics.Stopwatch.GetTimestamp() - _lastShown;
                double leftMs = MinGapMs - since * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                if (leftMs > 0.2)
                    WaitFine(leftMs);
                _lastShown = System.Diagnostics.Stopwatch.GetTimestamp();
                var colour = _colour;
                device!.ImmediateContext.ClearRenderTargetView(view!, new Vortice.Mathematics.Color4(colour.R, colour.G, colour.B, 1));
                // At the screen's next refresh: as many as the screen can show, never more.
                var shown = chain.Present(1, PresentFlags.None);
                if (shown.Failure)
                    throw new InvalidOperationException("present refused");
                Interlocked.Increment(ref Shown);
                if (shown.Code == Occluded)
                {
                    Interlocked.Increment(ref Unseen);
                    Thread.Sleep(4);
                } // nothing of it shows (the window minimized or covered): it returns at once, so never spin

            }
        }
        catch (Exception e) when (e is SharpGen.Runtime.SharpGenException or InvalidOperationException or COMException)
        {
            _broken = true; // the screen goes on as before, only the motions may run slower on such a screen
            Engine.ObsLog.Warn($"refresh driver: off ({e.GetType().Name}: {e.Message})");
        }
        finally
        {
            view?.Dispose();
            chain?.Dispose();
            device?.Dispose();
        }
    }

    const int Occluded = 0x087A0001; // DXGI_STATUS_OCCLUDED

    /// <summary>
    /// The shortest time between two pictures. Its present returns at once in a window (4,500 a second, a third of a core);
    /// paced to the screen's own 3.57 ms the window's motions got slower (155 frames a second instead of 240), so this only
    /// keeps it from spinning.
    /// </summary>
    const double MinGapMs = 1.0;
    static long _lastShown;
    static bool _ticking;

    static System.Windows.Shapes.Rectangle? _pulse;

    static void Tick(object? sender, EventArgs e)
    {
        if (_pulse != null)
            _pulse.Opacity = _pulse.Opacity > 0.0105 ? 0.01 : 0.011;
    }
    static IntPtr _timer;

    /// <summary>Waits <paramref name="ms"/> on a fine timer (a plain sleep is 15.6 ms at Windows's own timer).</summary>
    static void WaitFine(double ms)
    {
        if (_timer == IntPtr.Zero)
            _timer = CreateWaitableTimerEx(IntPtr.Zero, null, 0x2 /* HIGH_RESOLUTION */, 0x1F0003 /* TIMER_ALL_ACCESS */);
        long due = -(long)(ms * 10_000); // relative, in 100 ns
        if (_timer != IntPtr.Zero && SetWaitableTimer(_timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false))
            WaitForSingleObject(_timer, 50);
        else
            Thread.Sleep(1);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr CreateWaitableTimerEx(IntPtr attributes, string? name, uint flags, uint access);
    [DllImport("kernel32.dll")]
    static extern bool SetWaitableTimer(IntPtr timer, ref long due, int period, IntPtr routine, IntPtr arg, bool resume);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr handle, uint ms);

    const uint WsChild = 0x40000000, WsVisible = 0x10000000, WsDisabled = 0x08000000, WsExTransparent = 0x20, WsExNoActivate = 0x08000000;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr CreateWindowEx(uint exStyle, string className, string name, uint style, int x, int y, int width, int height,
        IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr window);
}
