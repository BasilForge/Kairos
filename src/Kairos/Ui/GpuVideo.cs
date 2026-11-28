using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Kairos.Engine;
using Kairos.Engine.Gpu;
using Vortice.Direct3D11;

namespace Kairos.Ui;

/// <summary>
/// A picture element showing video drawn on the graphics card: a surface shared with WPF, exactly as many pixels as the element takes on
/// screen, so nothing softens it afterwards. Texts and handles stay over it as over any picture. Everything here runs on the window's thread.
/// </summary>
public sealed class GpuVideo : IDisposable
{
    readonly Image _image;
    readonly FrameworkElement _area;
    readonly D3DImage _shown = new();
    readonly ID3D11Query _done;
    IntPtr _surface;
    ID3D11Texture2D? _texture;
    ID3D11RenderTargetView? _target;
    /// <summary>A surface of a new size, drawn before it is shown: until then WPF keeps the last picture (stretched), never a black one.</summary>
    (IntPtr Surface, ID3D11Texture2D Texture, ID3D11RenderTargetView Target)? _next;
    int _width, _height;
    double _aspect;
    bool _disposed, _lost;

    /// <summary>
    /// A picture's way to the screen, with no waiting on WPF: drawn on the surface when one is wanted and WPF has copied the
    /// last one (<see cref="_handed"/> a frame before, and its copy done); handed to WPF once the card has finished drawing
    /// it (<see cref="_waiting"/> until then). What cannot happen yet happens on a later frame (<see cref="OnFrame"/>).
    /// </summary>
    bool _drawWanted, _waiting, _handed, _hooked;
    /// <summary>When the picture waiting was drawn (one drawn over it keeps the time: a picture is shown at least every 12 ms).</summary>
    long _drawnAt;
    /// <summary>The picture on show; it stays on the card, so a new look or size shows at once with nothing decoded.</summary>
    FrameTexture? _held;

    public GpuDevice Gpu { get; }

    /// <summary>How the picture at a time in the clip is drawn (null: as it is).</summary>
    public Func<double, (PictureRecipe Recipe, PictureCross? Cross)>? Recipe { get; set; }

    /// <summary>The card reset or refused: whoever uses this goes back to the processor's way.</summary>
    public event Action? Lost;

    /// <summary>The surface's size in screen pixels: what a picture is drawn at.</summary>
    internal (int Width, int Height) Pixels => (_width, _height);

    /// <summary>The picture on show (a new look on it needs no decoding).</summary>
    public FrameTexture? Held => _held;

    /// <summary>On this element, its picture fitted in <paramref name="area"/>; null when the card cannot do it (a remote session, software drawing).</summary>
    /// <summary>The card can show the picture here: not a remote session, not WPF drawing on the processor, not turned off.</summary>
    // WPF's own remote-session check: WinForms's loaded its whole library for it, 78 ms of the window's start (2026-11-11).
    internal static bool CardCanShow => RenderCapability.Tier >> 16 >= 2 && !SystemParameters.IsRemoteSession && !GpuDevice.Disabled;

    static int _warming;

    /// <summary>
    /// Makes the device and the first shaders on a thread of their own (the Library shows: a clip may be opened next), so the
    /// player does not make them on the window's thread (about 160 ms, measured 2026-11-08). Unused, they go after
    /// <see cref="GpuDevice.KeepIdle"/>. On the window's thread (it reads how WPF draws).
    /// </summary>
    internal static void WarmUp()
    {
        if (!CardCanShow || Interlocked.Exchange(ref _warming, 1) == 1)
            return;
        new Thread(() =>
        {
            try
            {
                using var gpu = GpuDevice.Acquire();
                gpu?.Renderer.PrepareShaders();
            }
            catch (Exception e)
            {
                ObsLog.Warn("gpu preview: warm-up: " + e.GetType().Name); // made when first needed, as before
            }
            finally
            {
                Volatile.Write(ref _warming, 0);
            }
        }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Kairos preview warm-up" }.Start();
    }

    public static GpuVideo? Create(Image image, FrameworkElement area, double aspect)
    {
        if (!CardCanShow)
            return null;
        var gpu = GpuDevice.Acquire();
        if (gpu == null)
            return null;
        try
        {
            return new GpuVideo(gpu, image, area, aspect);
        }
        catch (Exception e) when (e is COMException or SharpGen.Runtime.SharpGenException)
        {
            ObsLog.Warn("gpu preview: no surface: " + e.GetType().Name);
            gpu.Dispose();
            return null;
        }
    }

    GpuVideo(GpuDevice gpu, Image image, FrameworkElement area, double aspect)
    {
        Gpu = gpu;
        _image = image;
        _area = area;
        _aspect = aspect;
        _done = gpu.Device.CreateQuery(new QueryDescription(QueryType.Event));
        _shown.IsFrontBufferAvailableChanged += OnFrontBuffer;
        area.SizeChanged += OnAreaChanged;
        image.DpiChanged += OnDpiChanged;
        // One screen pixel for each of the surface's: its size is set below, so WPF only places it.
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
        image.Stretch = Stretch.Fill;
        image.HorizontalAlignment = HorizontalAlignment.Center;
        image.VerticalAlignment = VerticalAlignment.Center;
        image.Source = _shown;
        Fit();
    }

    /// <summary>The picture's shape (the next clip's may differ).</summary>
    public double Aspect
    {
        get => _aspect;
        set
        {
            _aspect = value;
            Fit();
        }
    }

    void OnDpiChanged(object sender, DpiChangedEventArgs e)
    {
        Fit();
        Redraw();
    }

    void OnAreaChanged(object sender, SizeChangedEventArgs e)
    {
        Fit();
        Redraw();
    }

    void OnFrontBuffer(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_disposed)
            return;
        if (!_shown.IsFrontBufferAvailable)
        {
            // A remote session took over the drawing: it will not come back. Otherwise (the screen locked, a secure desktop) it will.
            if (SystemParameters.IsRemoteSession || RenderCapability.Tier >> 16 < 2)
                GoneAway(null);
            return;
        }
        Attach();
        Redraw();
    }

    /// <summary>The size in screen pixels the picture takes in its area (its shape kept), each side at least two.</summary>
    internal static (int Width, int Height) PixelsFor(double areaPixelsWide, double areaPixelsHigh, double aspect)
    {
        double wide = Math.Min(areaPixelsWide, areaPixelsHigh * aspect);
        int width = Math.Max(2, (int)Math.Round(wide)), height = Math.Max(2, (int)Math.Round(wide / aspect));
        return (width, Math.Min(height, Math.Max(2, (int)Math.Round(areaPixelsHigh))));
    }

    void Fit()
    {
        if (_disposed || _area.ActualWidth <= 0 || _area.ActualHeight <= 0)
            return;
        var dpi = VisualTreeHelper.GetDpi(_area);
        var (width, height) = PixelsFor(_area.ActualWidth * dpi.DpiScaleX, _area.ActualHeight * dpi.DpiScaleY, _aspect);
        _image.Width = width / dpi.DpiScaleX;
        _image.Height = height / dpi.DpiScaleY;
        if (width == _width && height == _height && _target != null)
            return;
        (_width, _height) = (width, height);
        _waiting = false; // what was on its way was drawn at the old size
        try
        {
            FreeNext();
            if (_target == null)
            {
                (_surface, _texture) = Gpu.CreateSharedSurface(width, height);
                _target = Gpu.Device.CreateRenderTargetView(_texture);
                _handed = false;
                Attach();
            }
            else
            {
                // The old picture stays on show, stretched, until this one is drawn (the full screen's jump showed black frames).
                var (surface, texture) = Gpu.CreateSharedSurface(width, height);
                _next = (surface, texture, Gpu.Device.CreateRenderTargetView(texture));
                _drawWanted = true;
            }
        }
        catch (Exception e) when (e is COMException or SharpGen.Runtime.SharpGenException)
        {
            GoneAway(e);
        }
    }

    /// <summary>
    /// WPF's own Lock waits for the last picture to be taken, for ever: where nothing is being drawn (a screen asleep, a locked or
    /// hidden desktop) it would freeze the window. True when the lock came in time; the unlock is due either way.
    /// </summary>
    bool Lock() => _shown.TryLock(new Duration(TimeSpan.FromMilliseconds(50)));

    void Attach()
    {
        Lock();
        _shown.SetBackBuffer(D3DResourceType.IDirect3DSurface9, _surface);
        _shown.Unlock();
    }

    /// <summary>Shows <paramref name="frame"/>; the one shown before comes back for reuse (null at first).</summary>
    public FrameTexture? Swap(FrameTexture frame)
    {
        var old = _held;
        _held = frame;
        Redraw();
        return old;
    }

    /// <summary>
    /// Draws the picture on show again, as things are now (a look changed, the window resized): now, or on a later frame while
    /// WPF still copies the one before. Neither a busy card nor a WPF that is behind holds the window's thread.
    /// </summary>
    public void Redraw()
    {
        _drawWanted = true;
        Pump();
    }

    /// <summary>A picture is on its way to the screen (tests).</summary>
    internal bool Waiting => _drawWanted || _waiting;

    /// <summary>The picture on show is at the size its place asks for (a new size's first picture has been handed to WPF).</summary>
    internal bool AtSize => _next == null && !_drawWanted && !_waiting;

    /// <summary>The longest any picture held the window's thread here, in milliseconds (the measuring harness; tests set it back).</summary>
    internal static double LongestRedrawMs { get; set; }

    /// <summary>The card's own time for a picture, waited for at most this long before it goes on at a later frame instead.</summary>
    const double BriefMs = 2;

    /// <summary>
    /// The card's time for a picture is waited for briefly (see <see cref="Draw"/>): a clip as fast as the screen needs it. A
    /// picture that comes far slower than the screen (the Status page's live one, 60 a second on a faster screen) does not:
    /// it goes at the next frame, and the window's thread never spins for it.
    /// </summary>
    public bool WaitForCard { get; set; } = true;

    /// <summary>A drawn picture can go to WPF: the card has finished it, or 12 ms went by (as before; a card that never says stays shown).</summary>
    internal static bool ReadyToShow(bool cardDone, double msSinceDraw) => cardDone || msSinceDraw >= 12;

    /// <summary>Takes the picture as far as it can go now: drawn when wanted and the surface is free, handed over when finished.</summary>
    void Pump()
    {
        if (_held == null || _target == null || _disposed || !_shown.IsFrontBufferAvailable || _lost)
        {
            Unhook(); // the front buffer coming back (or a new picture) starts it again
            return;
        }
        long start = Stopwatch.GetTimestamp();
        try
        {
            // Not over a picture handed over this frame: WPF copies it after this frame, and would copy a half-drawn one.
            // A new size's surface is not WPF's yet: it can be drawn on at once.
            if (_drawWanted && (_next != null || (!_handed && SurfaceFree())))
                Draw();
            if (_waiting)
                Present();
            if (Gpu.Lost)
                GoneAway(null);
        }
        catch (Exception e) when (e is COMException or SharpGen.Runtime.SharpGenException or InvalidOperationException)
        {
            GoneAway(e);
        }
        if (!_lost && (_drawWanted || _waiting || _handed))
            Hook();
        else
            Unhook();
        LongestRedrawMs = Math.Max(LongestRedrawMs, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
    }

    /// <summary>WPF has copied the last picture it was given (it does so on its own thread, after the frame it was given in).</summary>
    bool SurfaceFree()
    {
        bool free = _shown.TryLock(new Duration(TimeSpan.Zero));
        _shown.Unlock(); // due either way
        return free;
    }

    void Draw()
    {
        _drawWanted = false;
        var held = _held!;
        var (recipe, cross) = Recipe?.Invoke(held.Time) ?? (PictureRecipe.Plain, null);
        var context = Gpu.Context;
        if (!Gpu.Renderer.Render(held, recipe, _next?.Target ?? _target!, _width, _height, cross))
            throw new InvalidOperationException("A step was refused");
        context.End(_done);
        context.Flush();
        if (!_waiting)
            _drawnAt = Stopwatch.GetTimestamp();
        _waiting = true;
        // WPF reads the surface on its own device: it is handed over once the card has finished. That takes a fraction of a
        // millisecond, waited for here; handed over a frame later instead, one surface could show only every other picture of
        // a clip as fast as the screen. A busy card's longer time is not waited for: the picture goes at a later frame.
        long brief = Stopwatch.GetTimestamp();
        while (WaitForCard && !context.IsDataAvailable(_done) && Stopwatch.GetElapsedTime(brief).TotalMilliseconds < BriefMs)
            Thread.SpinWait(200);
    }

    /// <summary>Hands the drawn picture to WPF when the card has finished it and WPF can take it now; else it stays waiting.</summary>
    void Present()
    {
        if (!ReadyToShow(Gpu.Context.IsDataAvailable(_done), Stopwatch.GetElapsedTime(_drawnAt).TotalMilliseconds))
            return;
        bool locked = _shown.TryLock(new Duration(TimeSpan.Zero));
        if (locked && _next is { } next)
        {
            // The new size's first picture: its surface takes the old one's place in the same frame.
            _shown.SetBackBuffer(D3DResourceType.IDirect3DSurface9, next.Surface);
            _target?.Dispose();
            _texture?.Dispose();
            if (_surface != IntPtr.Zero)
                Marshal.Release(_surface);
            (_surface, _texture, _target) = next;
            _next = null;
        }
        if (locked)
            _shown.AddDirtyRect(new Int32Rect(0, 0, _width, _height));
        _shown.Unlock(); // due either way
        if (!locked)
            return;
        _waiting = false;
        _handed = true;
        if (!ReferenceEquals(_image.Source, _shown))
            _image.Source = _shown; // the picture it had until now stays until the first one is ready
    }

    void OnFrame(object? sender, EventArgs e)
    {
        Pump();
        // WPF copies what was handed over up to now after this frame's drawing: the surface may be drawn on again after it.
        _handed = false;
        if (!_drawWanted && !_waiting)
            Unhook(); // nothing more on its way: no frame is asked for
    }

    void Hook()
    {
        if (_hooked)
            return;
        _hooked = true;
        CompositionTarget.Rendering += OnFrame;
    }

    void Unhook()
    {
        if (!_hooked)
            return;
        _hooked = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    void GoneAway(Exception? why)
    {
        if (_lost)
            return;
        _lost = true;
        ObsLog.Warn("gpu preview: back to the processor: " + (why?.GetType().Name ?? "device lost"));
        // Not from inside a draw: whoever listens lets go of this.
        _image.Dispatcher.BeginInvoke(() =>
        {
            if (!_disposed)
                Lost?.Invoke();
        });
    }

    void FreeNext()
    {
        if (_next is not { } next)
            return;
        _next = null;
        next.Target.Dispose();
        next.Texture.Dispose();
        Marshal.Release(next.Surface);
    }

    void FreeSurface()
    {
        FreeNext();
        _target?.Dispose();
        _target = null;
        _texture?.Dispose();
        _texture = null;
        if (_surface != IntPtr.Zero)
        {
            Lock();
            _shown.SetBackBuffer(D3DResourceType.IDirect3DSurface9, IntPtr.Zero);
            _shown.Unlock();
            Marshal.Release(_surface);
            _surface = IntPtr.Zero;
        }
    }

    /// <summary>Lets go of everything on the card; the element goes back to showing plain pictures.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Unhook();
        _area.SizeChanged -= OnAreaChanged;
        _image.DpiChanged -= OnDpiChanged;
        _shown.IsFrontBufferAvailableChanged -= OnFrontBuffer;
        _image.Source = null;
        _image.ClearValue(FrameworkElement.WidthProperty);
        _image.ClearValue(FrameworkElement.HeightProperty);
        _image.ClearValue(Image.StretchProperty);
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);
        FreeSurface();
        _held?.Dispose();
        _held = null;
        _done.Dispose();
        Gpu.Dispose();
    }
}
