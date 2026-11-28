using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Kairos.Engine;
using Kairos.Engine.Edit;
using Kairos.Engine.Share;
using Kairos.Settings;
using Kairos.Ui.Edit;
using TextEffect = Kairos.Engine.Edit.TextEffect;

namespace Kairos.Tests;

/// <summary>
/// Items that move, grow, turn and fade are in the saved clip where the preview draws them: real exports of a dark
/// 320×180 fixture, read back picture by picture, beside the same item drawn by the preview's own drawing.
/// </summary>
public static class EditPoseExportTests
{
    /// <summary>Six seconds of dark grey (16, 16, 16), 320×180 at 60 a second.</summary>
    static string Dark => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Share", "clip-dark.mp4");

    const int W = 320, H = 180, Ground = 16;

    static void OnSta(Action work)
    {
        Exception? failed = null;
        var sta = new Thread(() =>
        {
            try
            {
                work();
            }
            catch (Exception e)
            {
                failed = e;
            }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();
        if (failed != null)
            throw new InvalidOperationException(failed.Message, failed);
    }

    /// <summary>A white picture file, 40×20, and an item showing it as it is in the middle of the frame.</summary>
    static ImageItem WhiteBox(string dir, double start, double end)
    {
        string file = Path.Combine(dir, "white.png");
        OnSta(() =>
        {
            var white = BitmapSource.Create(40, 20, 96, 96, PixelFormats.Bgra32, null, Enumerable.Repeat((byte)255, 40 * 20 * 4).ToArray(), 40 * 4);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(white));
            using var stream = File.Create(file);
            encoder.Save(stream);
        });
        return new ImageItem(Guid.NewGuid(), start, end, file, new Rect(140.0 / W, 80.0 / H, 40.0 / W, 20.0 / H));
    }

    /// <summary>The lit area of a picture given as brightness per pixel: every pixel over half-way from the ground to the brightest.</summary>
    static (int Left, int Top, int Right, int Bottom, int Peak) Lit(int[] bright, int width, int height)
    {
        int peak = bright.Max();
        int left = width, top = height, right = -1, bottom = -1;
        if (peak > Ground + 6)
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                    if (bright[y * width + x] > Ground + (peak - Ground) / 2)
                    {
                        left = Math.Min(left, x);
                        top = Math.Min(top, y);
                        right = Math.Max(right, x);
                        bottom = Math.Max(bottom, y);
                    }
        return (left, top, right, bottom, peak);
    }

    /// <summary>What the preview's drawing makes of the item at a source moment, over the fixture's dark ground.</summary>
    static (int Left, int Top, int Right, int Bottom, int Peak) Drawn(EditItem item, double source)
    {
        var bright = new int[W * H];
        OnSta(() =>
        {
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
                ItemRenderer.DrawAt(dc, item, new Size(W, H), source);
            var bitmap = new RenderTargetBitmap(W, H, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var pixels = new byte[W * H * 4];
            bitmap.CopyPixels(pixels, W * 4, 0);
            for (int i = 0; i < W * H; i++) // white, premultiplied: a colour byte is how much of it is there
                bright[i] = Ground + (255 - Ground) * pixels[i * 4] / 255;
        });
        return Lit(bright, W, H);
    }

    static (int Left, int Top, int Right, int Bottom, int Peak) Saved(string file, double at)
    {
        using var grabber = new FrameGrabber(file);
        var frame = grabber.Grab(at, W, exact: true) ?? throw new InvalidOperationException("no picture");
        Assert.True(frame.Width == W && frame.Height == H, "read at the clip's own size");
        var bright = new int[W * H];
        for (int i = 0; i < W * H; i++)
            bright[i] = (frame.Bgra[i * 4] + frame.Bgra[i * 4 + 1] + frame.Bgra[i * 4 + 2]) / 3;
        return Lit(bright, W, H);
    }

    static string Save(EditProject p, string dir, EditItem item, out EditGraph graph)
    {
        Overlay? png = null;
        OnSta(() => png = ItemRenderer.RenderPng(item, W, H, dir));
        var info = ClipTranscoder.Probe(p.Source);
        graph = EditGraph.Build(p, info.Width, info.Height, info.Fps, info.AudioStreams, new Dictionary<Guid, Overlay> { [item.Id] = png! });
        var plan = EncoderPresets.Plan(VideoCodec.H264, QualityPreset.High, info.Width, info.Height, 60, 22, 40, nvencAvailable: true);
        return EditExporter.Export(p.Source, Path.Combine(dir, Guid.NewGuid().ToString("N") + ".mp4"), graph, plan, null, CancellationToken.None).Path;
    }

    static void Same((int Left, int Top, int Right, int Bottom, int Peak) drawn, (int Left, int Top, int Right, int Bottom, int Peak) saved, string when,
        int pixels = 3, int levels = 12)
    {
        Assert.True(Math.Abs(drawn.Left - saved.Left) <= pixels && Math.Abs(drawn.Right - saved.Right) <= pixels
                    && Math.Abs(drawn.Top - saved.Top) <= pixels && Math.Abs(drawn.Bottom - saved.Bottom) <= pixels,
            $"{when}: drawn at {drawn}, saved at {saved}");
        Assert.True(Math.Abs(drawn.Peak - saved.Peak) <= levels, $"{when}: as bright as drawn ({drawn.Peak}), saved {saved.Peak}");
    }

    [Test]
    public static void A_keyed_item_is_in_the_saved_clip_where_the_preview_draws_it()
    {
        TestFfmpeg.Load();
        string dir = Folder();
        try
        {
            // From the left to the right, growing to twice its size, a quarter turn, fading to half: all four at once.
            var item = WhiteBox(dir, 0.5, 2.5)
                .WithKey(new PoseKey(0, KeyProp.Position, -0.25, 0.05, Ease.Linear)).WithKey(new PoseKey(2, KeyProp.Position, 0.25, -0.05))
                .WithKey(new PoseKey(0, KeyProp.Scale, 1)).WithKey(new PoseKey(2, KeyProp.Scale, 2))
                .WithKey(new PoseKey(0, KeyProp.Rotation, 0, Ease: Ease.EaseOut)).WithKey(new PoseKey(2, KeyProp.Rotation, 90))
                .WithKey(new PoseKey(0, KeyProp.Opacity, 1, Ease: Ease.EaseIn)).WithKey(new PoseKey(2, KeyProp.Opacity, 0.5));
            string saved = Save(EditProject.For(Dark, 6).With(item), dir, item, out _);
            foreach (double at in new[] { 0.2, 1.0, 1.8 })
                Same(Drawn(item, 0.5 + at), Saved(saved, 0.5 + at), $"{at} s into it");
            var first = Drawn(item, 0.7);
            var last = Drawn(item, 2.3);
            Assert.True(last.Left > first.Left + 100 && last.Bottom - last.Top > last.Right - last.Left && last.Peak < first.Peak - 60,
                $"(and it does move, stand up and fade: {first} -> {last})");
            Assert.Equal(-1, Saved(saved, 0.25).Right, "nothing before its time");
            Assert.Equal(-1, Saved(saved, 3).Right, "nothing after it");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void A_keyed_item_follows_its_footage_through_a_cut_a_double_speed_and_a_reverse()
    {
        TestFfmpeg.Load();
        string dir = Folder();
        try
        {
            // 0..2 as it is, 2..4 twice as fast, 4..6 backwards: the box crosses the picture once over the footage's six seconds.
            var item = WhiteBox(dir, 0.25, 5.75).WithKey(new PoseKey(0, KeyProp.Position, -0.3, 0, Ease.Linear)).WithKey(new PoseKey(5.5, KeyProp.Position, 0.3, 0));
            var p = EditProject.For(Dark, 6).SplitAt(2).SplitAt(4).WithParts([1], k => k with { Speed = 2 }).WithParts([2], k => k with { Reversed = true }).With(item);
            string saved = Save(p, dir, item, out _);
            Assert.Near(5, ClipTranscoder.Probe(saved).Duration, 0.1, "two seconds, one, two");
            foreach (double output in new[] { 1.0, 2.5, 4.0 })
            {
                double source = p.ToSource(output) ?? throw new InvalidOperationException("no footage there");
                Same(Drawn(item, source), Saved(saved, output), $"{output} s of the edit, {source:0.##} s of the footage");
            }
            Assert.True(Math.Abs((p.ToSource(2.5) ?? 0) - 3) < 0.05 && Math.Abs((p.ToSource(4.0) ?? 0) - 5) < 0.05, "(the fast part shows 3 s, the backwards one 5 s)");
            Assert.True(Saved(saved, 4.8).Left < Saved(saved, 3.2).Left - 30, "backwards footage carries it backwards");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void A_fixed_turn_is_drawn_into_the_item()
    {
        TestFfmpeg.Load();
        string dir = Folder();
        try
        {
            var item = WhiteBox(dir, 0.5, 2.5) with { Rotation = 90, Scale = 1.5, Opacity = 0.5 };
            string saved = Save(EditProject.For(Dark, 6).With(item), dir, item, out var graph);
            Assert.True(!graph.Video.Contains("rotate", StringComparison.Ordinal) && !graph.Video.Contains("scale=w", StringComparison.Ordinal)
                        && !graph.Video.Contains("sendcmd", StringComparison.Ordinal), "no key: the chain it always had: " + graph.Video);
            var seen = Saved(saved, 1.5);
            Same(Drawn(item, 1.5), seen, "as drawn");
            Assert.True(seen.Bottom - seen.Top > seen.Right - seen.Left + 20, $"standing: {seen}");
            Assert.Near(Ground + (255 - Ground) * 0.5, seen.Peak, 14, "half see-through");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    /// <summary>
    /// Every coming and going of a text, with keys under it, reads the same from the graph's expressions (FFmpeg's own
    /// reading of them) as from the preview's arithmetic, all the way through the text's time.
    /// </summary>
    [Test]
    public static void A_texts_motion_is_the_same_arithmetic_in_the_graph_as_in_the_preview()
    {
        TestFfmpeg.Load();
        foreach (var coming in Enum.GetValues<TextMotion>())
            foreach (var going in new[] { TextMotion.None, coming })
            {
                var text = (TextItem)(new TextItem(Guid.NewGuid(), 1.25, 3.5, "GG WP", new Rect(0.3, 0.4, 0.4, 0.1), "#FFFFFF", 0.06, TextEffect.Plain)
                    { In = coming, Out = going, Scale = 1.5 })
                    .WithKey(new PoseKey(0.2, KeyProp.Position, -0.1, 0.2, Ease.EaseOut)).WithKey(new PoseKey(1.4, KeyProp.Position, 0.3, -0.1))
                    .WithKey(new PoseKey(2, KeyProp.Position, 0.3, 0.1, Ease.Linear)).WithKey(new PoseKey(0.5, KeyProp.Rotation, -20)).WithKey(new PoseKey(1.5, KeyProp.Rotation, 200));
                for (double at = 1.25; at <= 3.5; at += 0.0625)
                {
                    var pose = text.PoseAt(at);
                    string what = $"{coming} in, {going} out, at {at}";
                    Assert.Near(pose.Dx, TestFfmpeg.Eval(PoseExpr.Offset(text, 0, "t") ?? "0", at), 1e-5, what + ": right");
                    Assert.Near(pose.Dy, TestFfmpeg.Eval(PoseExpr.Offset(text, 1, "t") ?? "0", at), 1e-5, what + ": down");
                    Assert.Near(pose.Rotation, TestFfmpeg.Eval(PoseExpr.Turn(text, true, "t") ?? "0", at), 1e-4, what + ": turned");
                    Assert.Near(pose.Scale, 1.5 * TestFfmpeg.Eval(PoseExpr.Factor(text, 1.5, "t") ?? "1", at), 1e-5, what + ": sized");
                }
            }
    }
}
