using Kairos.Settings;

namespace Kairos.Engine;

/// <summary>Where the camera goes on the picture: a corner box, or the top band of a 9:16 picture.</summary>
public static class CameraMath
{
    /// <summary>
    /// The camera's own file takes every n-th frame of the canvas's <paramref name="fps"/> so it runs at the camera's
    /// <paramref name="fileFps"/> or less: a camera gives 30 or 60, and a 144 fps file would only repeat its frames at a
    /// higher bitrate.
    /// </summary>
    public static uint FileFpsDivisor(int fps, int fileFps = 60) => (uint)Math.Max(1, (fps + fileFps - 1) / fileFps);

    /// <summary>
    /// The camera's own file in the camera's shape (a phone held upright: 1080x1920): the size asked of it (its
    /// <see cref="SizeLadder"/>'s first), its short side 1080 at most, even, never bigger than the camera (1920x1080 when
    /// its sizes are unknown); at its highest listed rate up to 60 (30 with none listed), never above the canvas's.
    /// </summary>
    public static (int W, int H, int Fps) FileShape(string? asked, IReadOnlyCollection<int> rates, int canvasFps)
    {
        var (w, h) = asked != null && TryParseSize(asked, out int aw, out int ah) ? (aw, ah) : (CameraLayer.FileWidth, CameraLayer.FileHeight);
        double scale = Math.Min(1, CameraLayer.FileHeight / (double)Math.Min(w, h));
        int fps = rates.Count == 0 ? 30 : Math.Min(60, rates.Max());
        return ((int)Math.Round(w * scale) & ~1, (int)Math.Round(h * scale) & ~1, Math.Min(fps, canvasFps));
    }

    /// <summary>The biggest of a camera's sizes inside a box, either way up (a phone held upright: 1080x1920); null when none fits.</summary>
    static string? BestSize(IEnumerable<string> sizes, int longSide, int shortSide) =>
        sizes.Where(s => FitArea(s, longSide, shortSide) > 0).MaxBy(s => FitArea(s, longSide, shortSide));

    static long FitArea(string size, int longSide, int shortSide) => TryParseSize(size, out int w, out int h)
        && Math.Max(w, h) <= longSide && Math.Min(w, h) <= shortSide ? (long)w * h : 0;

    /// <summary>
    /// The sizes to open the camera at, one after another while it gives no picture (Windows' "insufficient system
    /// resources"): its biggest up to its own file's 1080p (its own default can be 640x480: many webcams), then up to 720p
    /// and 480p, then its own default (null), which alone when none of its sizes fits.
    /// </summary>
    public static List<string?> SizeLadder(IReadOnlyCollection<string> sizes) =>
        [.. new[] { (CameraLayer.FileWidth, CameraLayer.FileHeight), (1280, 720), (854, 480) }
            .Select(box => BestSize(sizes, box.Item1, box.Item2)).OfType<string>().Distinct(), null];

    /// <summary>A size as win-dshow lists a camera's ("1920x1080").</summary>
    public static bool TryParseSize(string size, out int w, out int h)
    {
        (w, h) = (0, 0);
        return size.Split('x') is [var a, var b] && int.TryParse(a, out w) && int.TryParse(b, out h) && w > 0 && h > 0;
    }

    /// <summary>The top band of a vertical picture the camera fills.</summary>
    public const double CameraBand = 0.35;

    /// <summary>
    /// The corner box in pixels: <see cref="CameraSettings.Size"/> of the width, the camera's shape (a square for a circle),
    /// at its place, pushed back inside the picture.
    /// </summary>
    public static (double X, double Y, double W, double H) Corner(CameraSettings c, int width, int height, double cameraAspect)
    {
        double w = Math.Round(c.Size * width);
        double h = Math.Round(c.Shape == CameraShape.Round ? w : w / (cameraAspect > 0 ? cameraAspect : 16 / 9.0));
        if (h > height)
        {
            w = Math.Round(w * height / h);
            h = height;
        }
        return (Math.Clamp(Math.Round(c.X * width), 0, width - w), Math.Clamp(Math.Round(c.Y * height), 0, height - h), w, h);
    }

    /// <summary>
    /// The 9:16 picture for a size choice: 1080x1920 at 1080p, 720x1280 at 720p, 1440x2560 at 1440p and 4K; Native takes
    /// the screen's height as its width (1440 at most).
    /// </summary>
    public static (int W, int H) VerticalSize(OutputResolution resolution, int screenHeight)
    {
        int width = Math.Min(ResolutionOptions.Height(resolution, screenHeight), 1440) & ~1;
        return (width, (int)Math.Round(width * 16 / 9.0) & ~1);
    }

    /// <summary>The camera's band (the top <see cref="CameraBand"/>) and the game's below it, in pixels, even.</summary>
    public static ((int X, int Y, int W, int H) Camera, (int X, int Y, int W, int H) Game) Bands(int width, int height)
    {
        int top = (int)Math.Round(height * CameraBand) & ~1;
        return ((0, 0, width, top), (0, top, width, height - top));
    }

    /// <summary>
    /// The size ladder's next try after no picture at <paramref name="step"/> of <paramref name="count"/>: the next smaller
    /// size, looked at 8 s later; after the last, the first again, looked at five minutes later (a camera busy in another
    /// app is not opened again every few seconds, nor written down each time: a day of it filled the log's room).
    /// </summary>
    public static (int Step, int WaitSeconds) NextTry(int step, int count) => step + 1 < count ? (step + 1, 8) : (0, 300);
}
