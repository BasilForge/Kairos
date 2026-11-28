using Kairos.Native;

namespace Kairos.Engine;

/// <summary>
/// The Status page's live picture: while a page is connected, the canvas is drawn small into one texture about
/// <see cref="Rate"/> times a second. Each copy is read just before the next draw, a whole turn later, so the GPU has
/// long finished it and libobs's graphics thread never waits on it (a wait there would cost the recording frames). It
/// runs through a tick callback, keeps its texture and copy surface while open, and does nothing at all once the last
/// page goes.
/// </summary>
public static class PreviewTap
{
    public const int Rate = 30;

    static readonly object Gate = new();
    static readonly ObsTickCallback Tick = OnTick; // held here for as long as libobs may call it
    static int _open;
    // The wanted picture (set from the pipe's side; 0: none now) and the canvas it is drawn from.
    static int _width, _height, _canvasWidth, _canvasHeight;

    // Graphics thread only.
    static IntPtr _texRender, _stage;
    static int _stageWidth, _stageHeight;
    static bool _staged;
    static float _sinceDraw;

    // The newest picture: written into the buffer that is not published, then published (each page copies it out).
    static readonly byte[]?[] Buffers = new byte[2][];
    static int _published = -1, _publishedWidth, _publishedHeight;
    static long _sequence;

    /// <summary>A page connected: the tick starts (pictures come once <see cref="Want"/> gives a size).</summary>
    public static void Open()
    {
        lock (Gate)
            if (_open++ > 0)
                return;
        Obs.obs_add_tick_callback(Tick, IntPtr.Zero);
    }

    /// <summary>A page went: with the last one the tick ends and the texture, the copy surface and the buffers go.</summary>
    public static void Close()
    {
        lock (Gate)
        {
            if (_open == 0 || --_open > 0)
                return;
            (_width, _height) = (0, 0);
        }
        if (!ObsHost.Started)
            return;
        Obs.obs_remove_tick_callback(Tick, IntPtr.Zero); // waits for a tick in progress to end
        Obs.obs_enter_graphics();
        try
        {
            FreeSurfaces();
        }
        finally
        {
            Obs.obs_leave_graphics();
        }
        lock (Gate)
        {
            if (_open > 0)
                return; // a page came back meanwhile: its buffers stay
            Array.Clear(Buffers);
            _published = -1;
        }
    }

    /// <summary>The picture's size and the canvas it shows; null: no picture now, nothing is drawn.</summary>
    public static void Want((int Width, int Height, int CanvasWidth, int CanvasHeight)? picture)
    {
        lock (Gate)
        {
            (_width, _height, _canvasWidth, _canvasHeight) = picture ?? (0, 0, 0, 0);
            if (picture == null)
                _published = -1;
        }
    }

    /// <summary>
    /// The newest picture since <paramref name="seen"/>, copied into <paramref name="into"/> (made or grown as needed:
    /// each page keeps its own, so two never share one being written), or null when there is none new.
    /// </summary>
    public static ScreenshotFrame? Take(ref long seen, ref byte[]? into)
    {
        lock (Gate)
        {
            if (_published < 0 || _sequence == seen)
                return null;
            seen = _sequence;
            int size = _publishedWidth * _publishedHeight * 4;
            if (into is not { } buffer || buffer.Length < size)
                into = new byte[size];
            Buffer.BlockCopy(Buffers[_published]!, 0, into, 0, size);
            return new ScreenshotFrame(into, _publishedWidth, _publishedHeight);
        }
    }

    static void OnTick(IntPtr param, float seconds)
    {
        int width, height, canvasWidth, canvasHeight;
        lock (Gate)
            (width, height, canvasWidth, canvasHeight) = (_width, _height, _canvasWidth, _canvasHeight);
        // Most ticks have nothing to do: they leave before taking libobs's graphics lock.
        _sinceDraw += seconds;
        if (width == 0)
        {
            _staged = false; // a copy from before the picture was let go is never shown
            return;
        }
        if (_sinceDraw < 1f / Rate - 0.004f)
            return;
        _sinceDraw = 0;
        Obs.obs_enter_graphics();
        try
        {
            if (_staged)
                Publish();
            _staged = Obs.obs_get_main_texture() != IntPtr.Zero && Draw(width, height, canvasWidth, canvasHeight);
        }
        catch (Exception e)
        {
            ObsLog.Warn($"preview: {e.Message}");
        }
        finally
        {
            Obs.obs_leave_graphics();
        }
    }

    /// <summary>Draws the canvas into the texture at the picture's size and starts its copy to memory.</summary>
    static bool Draw(int width, int height, int canvasWidth, int canvasHeight)
    {
        if (_stage == IntPtr.Zero || _stageWidth != width || _stageHeight != height)
        {
            FreeSurfaces();
            _texRender = Obs.gs_texrender_create(ObsConst.GsBgra, ObsConst.GsZsNone);
            _stage = Obs.gs_stagesurface_create((uint)width, (uint)height, ObsConst.GsBgra);
            (_stageWidth, _stageHeight) = (width, height);
            if (_texRender == IntPtr.Zero || _stage == IntPtr.Zero)
                return false;
        }
        Obs.gs_texrender_reset(_texRender);
        return ScreenshotGrabber.DrawInto(_texRender, _stage, width, height, canvasWidth, canvasHeight);
    }

    /// <summary>The copy staged last turn, into the buffer that is not published, then published.</summary>
    static void Publish()
    {
        int free;
        lock (Gate)
            free = _published == 0 ? 1 : 0;
        int size = _stageWidth * 4 * _stageHeight;
        var buffer = Buffers[free] is { } b && b.Length >= size ? b : Buffers[free] = new byte[size];
        if (!ScreenshotGrabber.CopyStaged(_stage, _stageWidth, _stageHeight, buffer))
            return;
        lock (Gate)
        {
            if (_width == 0)
                return; // let go meanwhile: no picture now
            (_published, _publishedWidth, _publishedHeight) = (free, _stageWidth, _stageHeight);
            _sequence++;
        }
    }

    static void FreeSurfaces()
    {
        ScreenshotGrabber.Free(_texRender, _stage);
        (_stage, _texRender, _stageWidth, _stageHeight, _staged) = (IntPtr.Zero, IntPtr.Zero, 0, 0, false);
    }
}
