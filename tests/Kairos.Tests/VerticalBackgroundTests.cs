using Kairos.Engine.Share;

namespace Kairos.Tests;

public static class VerticalBackgroundTests
{
    static string H264 => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Share", "clip-h264.mp4");

    [Test]
    public static void A_wide_clip_keeps_its_whole_picture_over_a_blurred_copy()
    {
        TestFfmpeg.Load();
        string dir = Path.Combine(Path.GetTempPath(), "kairos-vertical", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var info = ClipTranscoder.Probe(H264);
            var plan = SharePlanner.Plan(SharePlanner.Spec(SharePlatform.Copy), 0, 2, info.Width, info.Height, info.Fps, 128_000, true, 0.5, 720);
            plan = plan with { Crop = null, Background = true };
            var cropped = SharePlanner.Plan(SharePlanner.Spec(SharePlatform.Copy), 0, 2, info.Width, info.Height, info.Fps, 128_000, true, 0.5, 720);
            Assert.True(cropped.Crop != null && !cropped.Background, "the crop stays the default");
            Assert.True(plan.Width % 2 == 0 && plan.Height % 2 == 0, "even");
            string saved = ClipTranscoder.Transcode(H264, Path.Combine(dir, "v.mp4"), plan, long.MaxValue, null, CancellationToken.None).Path;
            var o = ClipTranscoder.Probe(saved);
            Assert.Equal((plan.Width, plan.Height), (o.Width, o.Height), "tall");
            using var grabber = new FrameGrabber(saved);
            var frame = grabber.Grab(1, o.Width, exact: true)!;
            int At(int x, int y, int c) => frame.Bgra[(y * frame.Width + x) * 4 + c];
            bool Dark(int y) => At(frame.Width / 2, y, 0) + At(frame.Width / 2, y, 1) + At(frame.Width / 2, y, 2) < 15;
            Assert.True(!Dark(4), "the top is filled, not black");
            Assert.True(!Dark(frame.Height - 4), "the bottom too");
            using var source = new FrameGrabber(H264);
            var whole = source.Grab(1, frame.Width, exact: true)!;
            int Sharp(GrabbedFrame f, int y)
            {
                int edges = 0;
                for (int x = 1; x < f.Width; x++)
                    edges += Math.Abs(f.Bgra[(y * f.Width + x) * 4 + 1] - f.Bgra[(y * f.Width + x - 1) * 4 + 1]);
                return edges;
            }
            Assert.True(Sharp(frame, frame.Height / 2) > Sharp(frame, 4) * 2, "the picture in the middle is sharp, behind it blurred");
            Assert.True(whole.Height < frame.Height, "and it is all there, shorter than the frame");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
