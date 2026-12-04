using Kairos.Engine;
using Kairos.Settings;

namespace Kairos.Tests;

/// <summary>The camera over the game: a corner box, or the top of a 9:16 picture, and its own file.</summary>
public static class CameraTests
{
    [Test]
    public static void The_camera_is_off_until_turned_on_and_its_place_stays_inside()
    {
        var s = new AppSettings();
        Assert.True(!s.Camera.Enabled && s.Camera.Layout == CameraLayout.Corner && !s.Camera.SeparateFile, "off, corner, one file");
        Assert.True(!s.Camera.GreenScreen && s.Camera.KeyColor == CameraKey.Green, "no green screen until turned on; green when it is");
        s.Camera.X = 4;
        s.Camera.Y = -1;
        s.Camera.Size = 3;
        s.Normalize();
        Assert.True(s.Camera.X is >= 0 and <= 1 && s.Camera.Y is >= 0 and <= 1, "a place on the picture");
        Assert.Equal(CameraSettings.MaxSize, s.Camera.Size, "not bigger than half the picture");
        var copy = SettingsStore.Deserialize(SettingsStore.Serialize(s));
        Assert.Equal(s.Camera.Size, copy.Camera.Size, "saved");
    }

    [Test]
    public static void The_corner_box_keeps_the_cameras_shape_inside_the_picture()
    {
        var c = new CameraSettings { X = 0.9, Y = 0.9, Size = 0.25 };
        var (x, y, w, h) = CameraMath.Corner(c, 1920, 1080, 16 / 9.0);
        Assert.Equal((480.0, 270.0), (w, h), "a quarter of the width, the camera's shape");
        Assert.Equal((1440.0, 810.0), (x, y), "pushed back inside at the corner");
        var round = CameraMath.Corner(c with { Shape = CameraShape.Round }, 1920, 1080, 16 / 9.0);
        Assert.Equal(round.W, round.H, "a circle's box is square");
    }

    [Test]
    public static void The_vertical_picture_is_9_16_with_the_camera_on_top()
    {
        Assert.Equal((1080, 1920), CameraMath.VerticalSize(OutputResolution.P1080, 1440), "1080p");
        Assert.Equal((720, 1280), CameraMath.VerticalSize(OutputResolution.P720, 1440), "720p");
        Assert.Equal((1440, 2560), CameraMath.VerticalSize(OutputResolution.P1440, 1440), "1440p");
        Assert.Equal((1080, 1920), CameraMath.VerticalSize(OutputResolution.Native, 1080), "the screen's own height as the width");
        Assert.Equal((1440, 2560), CameraMath.VerticalSize(OutputResolution.Native, 2160), "a 4K screen: no bigger than 1440x2560");
        var (camera, game) = CameraMath.Bands(1080, 1920);
        Assert.Equal((0, 0, 1080, 672), camera, "the top 35 %, even");
        Assert.Equal((0, 672, 1080, 1248), game, "the game below");
    }

    [Test]
    public static void Only_the_cameras_place_and_shape_are_changed_without_a_rebuild()
    {
        var before = new AppSettings();
        before.Camera.Enabled = true;
        var moved = SettingsStore.Copy(before);
        moved.Camera.X = 0.1;
        moved.Camera.Size = 0.3;
        moved.Camera.Shape = CameraShape.Round;
        Assert.True(!SettingsDiff.NeedsRebuild(before, moved), "place, size, shape: live");
        var vertical = SettingsStore.Copy(before);
        vertical.Camera.Layout = CameraLayout.Vertical;
        Assert.True(SettingsDiff.NeedsRebuild(before, vertical), "the layout changes the canvas");
        var off = SettingsStore.Copy(before);
        off.Camera.Enabled = false;
        Assert.True(SettingsDiff.NeedsRebuild(before, off), "on and off");
    }

    [Test]
    public static void The_camera_file_runs_at_60_fps_or_less()
    {
        Assert.Equal(1u, CameraMath.FileFpsDivisor(30), "30 fps as it is");
        Assert.Equal(1u, CameraMath.FileFpsDivisor(60), "60 fps as it is");
        Assert.Equal(3u, CameraMath.FileFpsDivisor(144), "144 fps: every third frame (48)");
        Assert.Equal(4u, CameraMath.FileFpsDivisor(240), "240 fps: every fourth (60)");
        Assert.Equal(2u, CameraMath.FileFpsDivisor(120), "120 fps: every second (60)");
    }

    // The camera's own file keeps the camera's shape and rate (gap-camera-file-shape).
    [Test]
    public static void The_camera_file_keeps_an_upright_phone_upright()
    {
        Assert.Equal((1080, 1920, 30), CameraMath.FileShape("1080x1920", [30], 60), "a phone held upright");
        Assert.Equal((1920, 1080, 30), CameraMath.FileShape(null, [], 60), "unknown size and rates: 1080p at 30");
    }

    [Test]
    public static void The_camera_file_of_a_small_camera_is_not_made_bigger()
    {
        Assert.Equal((640, 480, 30), CameraMath.FileShape("640x480", [15, 30], 144), "a 480p webcam");
        Assert.Equal((1280, 720, 60), CameraMath.FileShape("1280x720", [30, 60], 144), "a 720p webcam");
    }

    [Test]
    public static void The_camera_file_of_a_4k_camera_is_capped_at_1080_on_its_short_side()
    {
        Assert.Equal((1920, 1080, 30), CameraMath.FileShape("3840x2160", [30], 60), "4K landscape");
        Assert.Equal((1080, 1920, 30), CameraMath.FileShape("2160x3840", [30], 60), "4K upright");
        Assert.Equal((1080, 1440, 30), CameraMath.FileShape("1536x2048", [30], 60), "4:3 upright, even");
    }

    [Test]
    public static void The_camera_file_of_a_30_fps_camera_files_at_30()
    {
        var (_, _, fps) = CameraMath.FileShape("1920x1080", [30], 144);
        Assert.Equal(30, fps, "its own rate");
        Assert.Equal(5u, CameraMath.FileFpsDivisor(144, fps), "144 fps: every fifth frame (28.8), never above 30");
        Assert.Equal(2u, CameraMath.FileFpsDivisor(60, fps), "60 fps: every second");
        Assert.Equal(60, CameraMath.FileShape("1920x1080", [30, 60, 120], 144).Fps, "60 at most");
        Assert.Equal(30, CameraMath.FileShape("1920x1080", [60], 30).Fps, "never above the canvas");
    }

    /// <summary>
    /// A camera opened at its "default" size can be 640x480 (many webcams), blurry over a 9:16 picture: the biggest size
    /// it gives up to 1080p is asked for (2026-10-22).
    /// </summary>
    [Test]
    public static void The_camera_is_asked_for_its_biggest_size_up_to_1080p()
    {
        Assert.Equal("1920x1080", First(["640x480", "1920x1080", "1280x720", "3840x2160"]), "a 4K webcam: 1080p");
        Assert.Equal("1280x720", First(["320x240", "640x480", "1280x720"]), "a 720p webcam: all of it");
        Assert.Equal("1080x1920", First(["720x1280", "1080x1920"]), "a phone held upright: 1080 wide");
        Assert.Equal("1440x1080", First(["1440x1080", "1280x720"]), "4:3 at 1080 lines");
        Assert.Equal(null, First(["3840x2160"]), "only bigger than 1080p: its own default");
        Assert.Equal(null, First([]), "no list: its own default");
        Assert.Equal("1280x720", First(["junk", "1280x720"]), "a line that is not a size is left out");
    }

    /// <summary>
    /// A camera that gives no picture at a size (Windows: "insufficient system resources", a USB port without room for
    /// it) is tried smaller, 720p then 480p, and last at its own default (null); never at the same size twice.
    /// </summary>
    [Test]
    public static void A_camera_without_a_picture_is_tried_smaller()
    {
        Assert.Equal("1920x1080 1280x720 848x480 default", Ladder("640x480", "2560x1440", "1920x1080", "848x480", "1280x720", "320x240"),
            "a 2K webcam (its default 1440p, bigger than the first try): 1080p, 720p, 480p, then its default");
        Assert.Equal("1080x1920 720x1280 480x640 default", Ladder("720x1280", "1080x1920", "480x640"), "a phone held upright");
        Assert.Equal("1280x720 640x480 default", Ladder("1280x720", "640x480"), "a 720p webcam: from 720p");
        Assert.Equal("1920x1080 default", Ladder("3840x2160", "1920x1080"), "nothing smaller listed: its default after 1080p");
        Assert.Equal("default", Ladder("3840x2160"), "only bigger than 1080p: its own default alone");
        Assert.Equal("default", Ladder(), "no list: its own default alone");
    }

    [Test]
    public static void A_camera_without_a_picture_tries_again_from_its_first_size()
    {
        Assert.Equal((1, 8), CameraMath.NextTry(0, 3), "the next smaller size, soon");
        Assert.Equal((2, 8), CameraMath.NextTry(1, 3), "the last size");
        Assert.Equal((0, 300), CameraMath.NextTry(2, 3), "every size tried: the first again, five minutes later (another app may let it go)");
        Assert.Equal((0, 300), CameraMath.NextTry(0, 1), "its own default alone: asked again every five minutes");
    }

    static string? First(params string[] sizes) => CameraMath.SizeLadder(sizes)[0];

    static string Ladder(params string[] sizes) => string.Join(" ", CameraMath.SizeLadder(sizes).Select(s => s ?? "default"));

    [Test]
    public static void A_camera_clip_that_never_came_lets_the_next_save_ask_again()
    {
        var coming = new System.Collections.Concurrent.ConcurrentQueue<long>();
        var limit = TimeSpan.FromSeconds(30);
        Assert.True(Kairos.Engine.CapturePipeline.CameraFree(coming, TimeSpan.Zero, limit), "none coming: asked");
        coming.Enqueue(7);
        Assert.True(!Kairos.Engine.CapturePipeline.CameraFree(coming, TimeSpan.FromSeconds(5), limit), "one still being written: not asked again");
        Assert.True(Kairos.Engine.CapturePipeline.CameraFree(coming, TimeSpan.FromSeconds(31), limit), "asked longer ago than a save takes: it never came");
        Assert.True(coming.IsEmpty, "its number goes, never onto the next camera clip");
    }
}
