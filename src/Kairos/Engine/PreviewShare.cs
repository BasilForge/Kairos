using Kairos.Native;

namespace Kairos.Engine;

/// <summary>
/// The Status page's live picture the way OBS Studio shows its own: drawn on the card at every frame the canvas makes,
/// into a texture the window opens and draws from, so nothing goes through memory or the pipe. The texture is shared
/// with a keyed mutex: the engine draws into it only when the window has taken the last picture (key 0) and hands it
/// over (key 1); it never waits for the window, a picture the window has not taken yet is simply not drawn over.
/// Runs through a tick callback while a page is connected and does nothing once the last one goes.
/// </summary>
public static class PreviewShare
{
    /// <summary>The picture's box on the card: the canvas fitted in it (the stage is about this wide on a large screen).</summary>
    public const int MaxWidth = 1280, MaxHeight = 720;

    static readonly object Gate = new();
    static readonly ObsTickCallback Tick = OnTick; // held here for as long as libobs may call it
    static int _open;
    // The wanted picture (0: none now) and the canvas it is drawn from.
    static int _width, _height, _canvasWidth, _canvasHeight;
    /// <summary>The shared texture made, its size and handle together (never a new size with an old handle).</summary>
    static (int Width, int Height, uint Handle)? _made;
    static bool _refused;

    // Made and freed inside obs_enter_graphics.
    static IntPtr _texRender, _shared;

    /// <summary>A page connected: the tick starts (a picture comes once <see cref="Want"/> gives a size).</summary>
    public static void Open()
    {
        lock (Gate)
            if (_open++ > 0)
                return;
        Obs.obs_add_tick_callback(Tick, IntPtr.Zero);
    }

    /// <summary>A page went: with the last one the tick ends and the textures go.</summary>
    public static void Close()
    {
        lock (Gate)
        {
            if (_open == 0 || --_open > 0)
                return;
            (_width, _height, _refused) = (0, 0, false);
        }
        if (!ObsHost.Started)
            return;
        Obs.obs_remove_tick_callback(Tick, IntPtr.Zero); // waits for a tick in progress to end
        InGraphics(Free);
    }

    /// <summary>
    /// The picture's size and the canvas it shows (null: no picture now, nothing is drawn). A new size makes its shared
    /// texture here and now, so the page's next line already carries it.
    /// </summary>
    public static void Want((int Width, int Height, int CanvasWidth, int CanvasHeight)? picture)
    {
        bool make;
        lock (Gate)
        {
            (_width, _height, _canvasWidth, _canvasHeight) = picture ?? (0, 0, 0, 0);
            make = picture is { } p && !_refused && (_made is not { } m || m.Width != p.Width || m.Height != p.Height);
        }
        if (make && ObsHost.Started)
            InGraphics(() => Make(picture!.Value.Width, picture.Value.Height));
    }

    /// <summary>The card would not make the shared texture: the page shows the picture through memory instead.</summary>
    public static bool Refused
    {
        get
        {
            lock (Gate)
                return _refused;
        }
    }

    /// <summary>The shared texture to open; null while there is none (nothing records, or not made yet).</summary>
    public static (int Width, int Height, uint Handle)? Shared
    {
        get
        {
            lock (Gate)
                return _width > 0 ? _made : null;
        }
    }

    static void OnTick(IntPtr param, float seconds)
    {
        int width, height, canvasWidth, canvasHeight;
        lock (Gate)
        {
            // Not wanted, refused, or a size whose texture is not made yet: nothing to do, the graphics lock is not taken.
            if (_width == 0 || _made is not { } m || m.Width != _width || m.Height != _height)
                return;
            (width, height, canvasWidth, canvasHeight) = (_width, _height, _canvasWidth, _canvasHeight);
        }
        Obs.obs_enter_graphics();
        try
        {
            // Made again at another size meanwhile (Want, on the pipe's thread): the next tick draws it.
            lock (Gate)
                if (_made is not { } now || now.Width != width || now.Height != height)
                    return;
            // The window has not taken the last picture: nothing is drawn this frame (never waited for).
            if (Obs.obs_get_main_texture() == IntPtr.Zero || Obs.gs_texture_acquire_sync(_shared, 0, 0) != 0)
                return;
            try
            {
                Obs.gs_texrender_reset(_texRender);
                if (ScreenshotGrabber.DrawInto(_texRender, IntPtr.Zero, width, height, canvasWidth, canvasHeight))
                    Obs.gs_copy_texture(_shared, Obs.gs_texrender_get_texture(_texRender));
            }
            finally
            {
                Obs.gs_texture_release_sync(_shared, 1);
            }
        }
        catch (Exception e)
        {
            ObsLog.Warn($"preview share: {e.Message}");
        }
        finally
        {
            Obs.obs_leave_graphics();
        }
    }

    /// <summary>The drawing texture and the shared one at a new size (inside the graphics lock); the window opens the new handle.</summary>
    static void Make(int width, int height)
    {
        Free();
        _texRender = Obs.gs_texrender_create(ObsConst.GsBgra, ObsConst.GsZsNone);
        _shared = Obs.gs_texture_create((uint)width, (uint)height, ObsConst.GsBgra, 1, IntPtr.Zero, ObsConst.GsSharedKmTex);
        uint handle = _shared == IntPtr.Zero ? 0 : Obs.gs_texture_get_shared_handle(_shared);
        if (_texRender != IntPtr.Zero && handle != 0)
        {
            lock (Gate)
                _made = (width, height, handle);
            return;
        }
        ObsLog.Warn("preview share: no shared texture");
        Free();
        lock (Gate)
            _refused = true;
    }

    static void Free()
    {
        lock (Gate)
            _made = null;
        ScreenshotGrabber.Free(_texRender, IntPtr.Zero);
        if (_shared != IntPtr.Zero)
            Obs.gs_texture_destroy(_shared);
        (_texRender, _shared) = (IntPtr.Zero, IntPtr.Zero);
    }

    static void InGraphics(Action work)
    {
        Obs.obs_enter_graphics();
        try
        {
            work();
        }
        finally
        {
            Obs.obs_leave_graphics();
        }
    }
}
