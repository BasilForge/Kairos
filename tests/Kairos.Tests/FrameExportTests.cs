using Kairos.Engine;
using Kairos.Engine.Audio;
using Kairos.Engine.Edit;
using Kairos.Engine.Share;
using Kairos.Settings;

namespace Kairos.Tests;

/// <summary>9:16 edits saved for real with the FFmpeg OBS ships (fixtures only; a fixture copied as its own camera file).</summary>
public static class FrameExportTests
{
    static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Share");
    static string H264 => Path.Combine(Fixtures, "clip-h264.mp4");

    static string Export(EditProject p, string target)
    {
        var info = ClipTranscoder.Probe(p.Source);
        var (w, h) = FrameLayout.Size();
        var graph = EditGraph.Build(p, w, h, info.Fps, info.AudioStreams, new Dictionary<Guid, Overlay>(), TrackLayout.Of(info));
        var plan = EncoderPresets.Plan(VideoCodec.H264, QualityPreset.High, w, h, (int)Math.Round(info.Fps), 22, 40, nvencAvailable: true);
        return EditExporter.Export(p.Source, target, graph, plan, null, default).Path;
    }

    static GrabbedFrame Grab(string clip, double at, int width)
    {
        using var grabber = new FrameGrabber(clip);
        return grabber.Grab(at, width, exact: true)!;
    }

    static (double B, double G, double R) Mean(GrabbedFrame f, int x, int y, int w, int h)
    {
        double b = 0, g = 0, r = 0;
        for (int row = y; row < y + h; row++)
            for (int col = x; col < x + w; col++)
            {
                int i = (row * f.Width + col) * 4;
                (b, g, r) = (b + f.Bgra[i], g + f.Bgra[i + 1], r + f.Bgra[i + 2]);
            }
        int n = w * h;
        return (b / n, g / n, r / n);
    }

    static double Apart((double B, double G, double R) a, (double B, double G, double R) b) =>
        (Math.Abs(a.B - b.B) + Math.Abs(a.G - b.G) + Math.Abs(a.R - b.R)) / 3;

    [Test]
    public static void A_vertical_crop_exports_1080_by_1920()
    {
        TestFfmpeg.Load();
        var info = ClipTranscoder.Probe(H264);
        var p = EditProject.For(H264, info.Duration) with { Frame = new FrameLayout(FrameKind.Fill) };
        string saved = Export(p, Path.Combine(Folder(), "fill.mp4"));
        var o = ClipTranscoder.Probe(saved);
        Assert.Equal((1080, 1920), (o.Width, o.Height), "the share sites' 9:16");
        // A column a quarter into the output is the same column of the clip's middle window (the test card's colour bars).
        int windowWidth = (int)Math.Round(info.Height * 9 / 16.0) & ~1;
        var output = Grab(saved, 1.0, windowWidth);
        var source = Grab(H264, 1.0, info.Width);
        int outX = output.Width / 4, srcX = (info.Width - windowWidth) / 2 + outX;
        double sum = 0;
        int rows = Math.Min(output.Height, source.Height);
        for (int y = 0; y < rows; y++)
            for (int c = 0; c < 3; c++)
                sum += Math.Abs(output.Bgra[(y * output.Width + outX) * 4 + c] - source.Bgra[(y * source.Width + srcX) * 4 + c]);
        Assert.True(sum / (rows * 3) < 12, $"the clip's middle window ({sum / (rows * 3):0.0})");
    }

    [Test]
    public static void A_blurred_background_keeps_the_whole_picture()
    {
        TestFfmpeg.Load();
        var info = ClipTranscoder.Probe(H264);
        string saved = Export(EditProject.For(H264, info.Duration) with { Frame = new FrameLayout(FrameKind.Blur) }, Path.Combine(Folder(), "blur.mp4"));
        var o = ClipTranscoder.Probe(saved);
        Assert.Equal((1080, 1920), (o.Width, o.Height), "9:16");
        var f = Grab(saved, 1.0, 270);
        // Whole picture in the middle (a 16:9 band), the blurred copy above it: neighbours there differ far less.
        double Sharp(int y0, int h)
        {
            double s = 0;
            for (int y = y0; y < y0 + h; y++)
                for (int x = 0; x < f.Width - 1; x++)
                    s += Math.Abs(f.Bgra[(y * f.Width + x) * 4 + 1] - f.Bgra[(y * f.Width + x + 1) * 4 + 1]);
            return s / (h * (f.Width - 1));
        }
        double top = Sharp(10, 60), middle = Sharp(f.Height / 2 - 30, 60);
        Assert.True(top < middle, $"the band above is blurred ({top:0.00} vs {middle:0.00})");
    }

    static string CameraCopy(string dir, string camera)
    {
        string clip = Path.Combine(dir, "clip.mp4");
        File.Copy(H264, clip);
        File.Copy(camera, ClipLibrary.CameraOf(clip));
        return clip;
    }

    [Test]
    public static void A_camera_edit_puts_the_camera_on_top()
    {
        TestFfmpeg.Load();
        foreach (string fixture in new[] { "clip-h264.mp4", "clip-vertical.mp4", "clip-av1-2tracks.mp4" })
        {
            string dir = Folder(), clip = CameraCopy(dir, Path.Combine(Fixtures, fixture)), camera = ClipLibrary.CameraOf(clip);
            double clipSeconds = ClipTranscoder.Probe(clip).Duration, offset = ClipTranscoder.Probe(camera).Duration - clipSeconds;
            var p = EditProject.For(clip, clipSeconds) with { Frame = new FrameLayout(FrameKind.Camera, 0.5, camera, offset) };
            string saved = Export(p, Path.Combine(dir, "camera.mp4"));
            var o = ClipTranscoder.Probe(saved);
            Assert.Equal((1080, 1920), (o.Width, o.Height), fixture);
            double at = clipSeconds - 0.5; // both files end at the save: the camera is there at the end
            var f = Grab(saved, at, 108);
            int band = (int)(f.Height * FrameLayout.CameraShare) - 2;
            var shown = Mean(f, 0, 0, f.Width, band);
            // The camera's own middle (it covers its band) at the same moment.
            var cam = Grab(camera, at + offset, 108);
            int camH = Math.Min(cam.Height, (int)Math.Round(cam.Width * band / (double)f.Width));
            var own = Mean(cam, 0, (cam.Height - camH) / 2, cam.Width, camH);
            Assert.True(shown.B + shown.G + shown.R > 15, $"{fixture}: the band is not black");
            Assert.True(Apart(shown, own) < 20, $"{fixture}: the band shows the camera ({Apart(shown, own):0.0})");
        }
    }
}
