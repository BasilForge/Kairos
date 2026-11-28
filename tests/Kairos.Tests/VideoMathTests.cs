using Kairos.Engine;
using Kairos.Native;
using Kairos.Settings;

namespace Kairos.Tests;

public static class VideoMathTests
{
    [Test]
    public static void Native_keeps_base_size()
    {
        Assert.Equal((2560, 1440), VideoMath.OutputSize(2560, 1440, OutputResolution.Native), "size");
    }

    [Test]
    public static void Downscale_keeps_aspect_and_even_width()
    {
        Assert.Equal((1920, 1080), VideoMath.OutputSize(2560, 1440, OutputResolution.P1080), "16:9");
        Assert.Equal((2580, 1080), VideoMath.OutputSize(3440, 1440, OutputResolution.P1080), "21:9");
        Assert.Equal((1280, 720), VideoMath.OutputSize(2560, 1440, OutputResolution.P720), "720p");
    }

    [Test]
    public static void Never_upscales()
    {
        Assert.Equal((1920, 1080), VideoMath.OutputSize(1920, 1080, OutputResolution.P1440), "size");
    }

    static readonly List<MonitorInfo> Monitors =
    [
        new("id-lg", "LG: 2560x1440 @ -2560,0", 2560, 1440, false),
        new("id-asus", "ASUS: 2560x1440 @ 0,0 (Primary Monitor)", 2560, 1440, true),
    ];

    [Test]
    public static void Known_monitor_id_is_used()
    {
        Assert.Equal("id-lg", VideoMath.PickMonitor(Monitors, "id-lg")!.Id, "id");
    }

    [Test]
    public static void Stale_or_empty_monitor_id_uses_primary()
    {
        Assert.Equal("id-asus", VideoMath.PickMonitor(Monitors, "unplugged")!.Id, "stale");
        Assert.Equal("id-asus", VideoMath.PickMonitor(Monitors, "")!.Id, "empty");
    }

    [Test]
    public static void No_monitors_gives_null()
    {
        Assert.Equal(null, VideoMath.PickMonitor([], "x"), "monitor");
    }

    [Test]
    public static void The_fit_box_keeps_the_game_screen_shape()
    {
        Assert.Equal((0f, 180f, 2560f, 1080f), VideoMath.FitBox(2560, 1440, 2560, 1080), "a 21:9 screen on a 16:9 canvas: bars top and bottom");
        Assert.Equal((0f, 0f, 2560f, 1440f), VideoMath.FitBox(2560, 1440, 1920, 1080), "the same shape: the whole canvas (a stretched 4:3 game stays so)");
        Assert.Equal((0f, 0f, 1920f, 1080f), VideoMath.FitBox(1920, 1080, 1366, 768), "under 1 % apart: the whole canvas, no thin bar");
        Assert.Equal((240f, 0f, 1440f, 1080f), VideoMath.FitBox(1920, 1080, 1600, 1200), "a 4:3 screen: bars at the sides");
        Assert.Equal((0f, 0f, 1920f, 1080f), VideoMath.FitBox(1920, 1080, 0, 0), "unknown: the whole canvas");
    }

    [Test]
    public static void The_filter_is_off_at_one_to_one_area_down_and_bicubic_up()
    {
        const int Off = ObsConst.ScaleDisable, Bicubic = ObsConst.ScaleBicubic, Area = ObsConst.ScaleArea;
        Assert.Equal(Bicubic, VideoMath.ScaleFilter(1280, 720, 2560, 1440, ObsConst.BoundsScaleInner), "a 720p game on a 1440p canvas");
        Assert.Equal(Off, VideoMath.ScaleFilter(2560, 1440, 2560, 1440, ObsConst.BoundsStretch), "1:1: no extra pass");
        Assert.Equal(Area, VideoMath.ScaleFilter(3840, 2160, 2560, 1440, ObsConst.BoundsScaleInner), "drawn smaller");
        Assert.Equal(Area, VideoMath.ScaleFilter(2560, 1440, 1920, 1080, ObsConst.BoundsScaleInner), "a 1440p screen on a 1080p canvas");
        Assert.Equal(Off, VideoMath.ScaleFilter(1920, 1080, 1920, 1080, ObsConst.BoundsScaleInner), "a 1080p game on a 1080p canvas: 1:1");
        Assert.Equal(Off, VideoMath.ScaleFilter(1924, 1080, 1920, 1080, ObsConst.BoundsStretch), "under 1 % apart: no pass");
        Assert.Equal(Bicubic, VideoMath.ScaleFilter(1280, 960, 2560, 1440, ObsConst.BoundsStretch), "a 4:3 game stretched: each side on its own");
        Assert.Equal(Area, VideoMath.ScaleFilter(800, 2000, 2560, 1440, ObsConst.BoundsScaleInner), "fitted by its height, drawn smaller");
        Assert.Equal(Off, VideoMath.ScaleFilter(2000, 1080, 1920, 1080, ObsConst.BoundsStretch), "stretched smaller on one side only: no pass");
        Assert.Equal(Bicubic, VideoMath.ScaleFilter(1920, 1080, 1080, 1215, ObsConst.BoundsScaleOuter), "covering the 9:16 band by its height");
        Assert.Equal(Off, VideoMath.ScaleFilter(640, 480, 2560, 1440, 0), "no bounds: drawn at its own size");
        Assert.Equal(Off, VideoMath.ScaleFilter(0, 0, 2560, 1440, ObsConst.BoundsStretch), "no picture");
    }
}
