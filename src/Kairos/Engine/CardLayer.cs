using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Kairos.Native;

namespace Kairos.Engine;

/// <summary>
/// A card drawn into the video itself (a trophy's, as it shows on screen): Kairos's own libobs source (<see cref="Id"/>)
/// handed the card's frames, on top of the scene where the card sits on its screen. The window on screen stays out of
/// every capture (a game capture never sees it anyway); this is its copy in the clip, frame for frame.
/// </summary>
public sealed unsafe class CardLayer : IDisposable
{
    public const string Id = "kairos_card";

    static IntPtr _id, _name;

    readonly IntPtr _source, _item;
    readonly int _canvasW, _canvasH;
    byte[] _pixels = [];
    bool _shown;

    public static void Register()
    {
        if (_id != IntPtr.Zero)
            return;
        _id = Marshal.StringToCoTaskMemUTF8(Id); // libobs keeps the pointer: never freed
        _name = Marshal.StringToCoTaskMemUTF8("Kairos card");
        var info = new ObsSourceInfo
        {
            Id = _id,
            Type = 0, // OBS_SOURCE_TYPE_INPUT
            OutputFlags = ObsConst.SourceAsyncVideo,
            GetName = &GetName,
            Create = &Create,
            Destroy = &Destroy,
        };
        Obs.obs_register_source_s((IntPtr)(&info), (nuint)sizeof(ObsSourceInfo));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static IntPtr GetName(IntPtr typeData) => _name;

    /// <summary>No state of its own (its pictures come from <see cref="Show"/>); libobs wants data that is not null.</summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static IntPtr Create(IntPtr settings, IntPtr source) => source;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void Destroy(IntPtr data)
    {
    }

    public CardLayer(IntPtr scene, int canvasW, int canvasH)
    {
        Register();
        (_canvasW, _canvasH) = (canvasW, canvasH);
        _source = Obs.obs_source_create_private(Id, "Kairos card", IntPtr.Zero);
        if (_source == IntPtr.Zero)
            throw new InvalidOperationException("the card source was not made");
        Obs.obs_source_set_async_unbuffered(_source, true); // each picture at once: it follows the window, not a clock
        _item = Obs.obs_scene_add(scene, _source);
        Obs.obs_sceneitem_set_bounds_type(_item, ObsConst.BoundsScaleInner);
    }

    /// <summary>
    /// The card's picture now: <paramref name="picture"/> at <paramref name="onScreen"/> on <paramref name="monitor"/>,
    /// <paramref name="alpha"/> its window's opacity (0..255).
    /// </summary>
    public void Show(Bitmap picture, Rectangle onScreen, byte alpha, Rectangle monitor)
    {
        if (!_shown)
            Obs.obs_sceneitem_set_order(_item, ObsConst.OrderMoveTop); // over a game layer added since
        var (x, y, w, h) = Place(onScreen, monitor, _canvasW, _canvasH);
        var bounds = new Vec2(w, h);
        var pos = new Vec2(x, y);
        Obs.obs_sceneitem_set_bounds(_item, ref bounds);
        Obs.obs_sceneitem_set_pos(_item, ref pos);
        int stride = picture.Width * 4, size = stride * picture.Height;
        if (_pixels.Length != size)
            _pixels = new byte[size];
        // Straight alpha whatever the bitmap keeps (a layered window's are premultiplied): libobs's BGRA is straight.
        var bits = picture.LockBits(new Rectangle(Point.Empty, picture.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (int row = 0; row < picture.Height; row++)
                Marshal.Copy(bits.Scan0 + row * bits.Stride, _pixels, row * stride, stride);
        }
        finally
        {
            picture.UnlockBits(bits);
        }
        if (alpha < 255)
            for (int i = 3; i < size; i += 4)
                _pixels[i] = (byte)(_pixels[i] * alpha / 255);
        fixed (byte* data = _pixels)
        {
            var frame = new ObsSourceFrame
            {
                Data0 = (IntPtr)data,
                Width = (uint)picture.Width,
                Height = (uint)picture.Height,
                Timestamp = Obs.os_gettime_ns(),
                Format = ObsConst.VideoFormatBgra,
                Range = ObsConst.VideoRangeFull,
            };
            frame.Linesize[0] = (uint)stride;
            Obs.obs_source_output_video2(_source, (IntPtr)(&frame)); // libobs copies it
        }
        _shown = true;
    }

    /// <summary>The card gone from the video too.</summary>
    public void Hide()
    {
        if (!_shown)
            return;
        _shown = false;
        Obs.obs_source_output_video(_source, IntPtr.Zero);
    }

    /// <summary>
    /// Where a card at <paramref name="onScreen"/> on <paramref name="monitor"/> sits on a canvas: as far from the
    /// canvas's right and top edges as from the monitor's, everything scaled as the monitor fits the canvas.
    /// </summary>
    internal static (float X, float Y, float W, float H) Place(Rectangle onScreen, Rectangle monitor, int canvasW, int canvasH)
    {
        float s = Math.Min((float)canvasW / monitor.Width, (float)canvasH / monitor.Height);
        return (canvasW - (monitor.Right - onScreen.Left) * s, (onScreen.Top - monitor.Top) * s, onScreen.Width * s, onScreen.Height * s);
    }

    public void Dispose()
    {
        Obs.obs_sceneitem_remove(_item);
        Obs.obs_source_release(_source);
    }
}
