using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FFmpeg.AutoGen;
using Kairos.Engine;
using Kairos.Engine.Edit;
using Kairos.Engine.Share;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

/// <summary>
/// A colour removed from an image or a video over the picture (a green screen), and a mask on it: the rule itself, the
/// shipped FFmpeg's own filter, the preview's drawing and real exports. Its pictures and clips are made here; no window is
/// shown, nothing is heard.
/// </summary>
public static unsafe class EditMaskTests
{
    static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Share");
    /// <summary>640x360, 60 pictures a second, 6 seconds, one sound track.</summary>
    static string H264 => Path.Combine(Fixtures, "clip-h264.mp4");

    const int W = 640, H = 360;

    static Guid Id(int n) => new($"00000000-0000-0000-0000-{n:D12}");

    internal static void Remove(string dir)
    {
        OverVideo.Clear();
        ImageCache.Clear();
        for (int i = 0; i < 60; i++)
            try
            {
                Directory.Delete(dir, true);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(50); // a reader still letting go of its file
            }
    }

    static void Sta(Action work)
    {
        Exception? failed = null;
        var thread = new Thread(() =>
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
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failed != null)
            throw new InvalidOperationException("on the STA thread: " + failed.Message, failed);
    }

    /// <summary>A picture all <paramref name="colour"/>, with a white square over its middle third when <paramref name="square"/>.</summary>
    static BitmapSource Picture(int w, int h, Color colour, bool square)
    {
        var pixels = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                var c = square && x >= w / 3 && x < w * 2 / 3 && y >= h / 3 && y < h * 2 / 3 ? Colors.White : colour;
                int i = (y * w + x) * 4;
                (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (c.B, c.G, c.R, 255);
            }
        return BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, w * 4);
    }

    internal static string Png(string dir, string name, int w, int h, Color colour, bool square = false)
    {
        string path = Path.Combine(dir, name);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(Picture(w, h, colour, square)));
        using var file = File.Create(path);
        encoder.Save(file);
        return path;
    }

    /// <summary>An animated GIF, 40x40: one picture of each colour, a tenth of a second each.</summary>
    static string Gif(string dir, string name, params Color[] frames)
    {
        string path = Path.Combine(dir, name);
        var encoder = new GifBitmapEncoder();
        foreach (var colour in frames)
            encoder.Frames.Add(BitmapFrame.Create(Picture(40, 40, colour, false)));
        using var file = File.Create(path);
        encoder.Save(file);
        return path;
    }

    /// <summary>A made-up clip: the fixture's length and sound, its picture <paramref name="paint"/>ed over, <paramref name="width"/> wide.</summary>
    internal static string Clip(string dir, string name, int width, int height, string paint)
    {
        var info = ClipTranscoder.Probe(H264);
        var graph = EditGraph.Build(EditProject.For(H264, info.Duration), info.Width, info.Height, info.Fps, info.AudioStreams, new Dictionary<Guid, Overlay>(), Engine.Audio.TrackLayout.Of(info));
        graph = graph with { Video = graph.Video.Replace("[vout]", $",scale={width}:{height},{paint}[vout]") };
        var plan = EncoderPresets.Plan(Settings.VideoCodec.Av1, Settings.QualityPreset.High, info.Width, info.Height, (int)Math.Round(info.Fps), 22, 40, nvencAvailable: true);
        return EditExporter.Export(H264, Path.Combine(dir, name), graph, plan, null, default).Path;
    }

    internal const string Blue = "drawbox=w=iw:h=ih:color=blue:t=fill", Red = "drawbox=w=iw:h=ih:color=red:t=fill";
    /// <summary>A green screen with a white square over its middle third.</summary>
    const string Screen = "drawbox=w=iw:h=ih:color=lime:t=fill,drawbox=x=iw/3:y=ih/3:w=iw/3:h=ih/3:color=white:t=fill";

    /// <summary>The edit saved as the app saves it: each drawn item's picture, and what a video or a GIF needs beside its file.</summary>
    internal static string Save(string source, EditProject p, string target)
    {
        var info = ClipTranscoder.Probe(source);
        var pngs = new Dictionary<Guid, Overlay>();
        Sta(() =>
        {
            string folder = Path.GetDirectoryName(target)!;
            foreach (var item in p.Items)
                if ((ItemRenderer.Played(item, info.Width, info.Height, folder) ?? (item is VideoItem ? null : ItemRenderer.RenderPng(item, info.Width, info.Height, folder))) is { } overlay)
                    pngs[item.Id] = overlay;
        });
        return EditExportTests.Export(source, p, target, pngs).Path;
    }

    /// <summary>A saved clip's colour at a moment, at a pixel of its 640x360 picture.</summary>
    internal static (int R, int G, int B) Saved(string clip, double at, int x, int y)
    {
        using var grabber = new FrameGrabber(clip);
        var frame = grabber.Grab(at, W, exact: true)!;
        int i = (y * frame.Width + x) * 4;
        return (frame.Bgra[i + 2], frame.Bgra[i + 1], frame.Bgra[i]);
    }

    static bool IsBlue((int R, int G, int B) c) => c.B > 180 && c.R < 60 && c.G < 60;

    static bool IsRed((int R, int G, int B) c) => c.R > 180 && c.G < 60 && c.B < 60;

    /// <summary>The item as the preview draws it at a source moment on an empty 640x360 picture (premultiplied BGRA).</summary>
    static byte[] Drawn(EditItem item, double at)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
            ItemRenderer.DrawAt(dc, item, new Size(W, H), at);
        var bitmap = new RenderTargetBitmap(W, H, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        return EditorUiTests.Pixels(bitmap);
    }

    static int Alpha(byte[] bgra, int x, int y) => bgra[(y * W + x) * 4 + 3];

    /// <summary>The picture the save lays over for an item (its PNG), as a whole 640x360 picture's alpha: 0 where the PNG is not.</summary>
    static Func<int, int, int> Exported(EditItem item, string dir)
    {
        var png = ItemRenderer.RenderPng(item, W, H, dir);
        // Read from its bytes: the next picture of the item takes the file's name, and WPF would hand back the one it read under that name.
        var read = BitmapFrame.Create(new MemoryStream(File.ReadAllBytes(png.Path)), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var bitmap = new FormatConvertedBitmap(read, PixelFormats.Bgra32, null, 0);
        byte[] pixels = EditorUiTests.Pixels(bitmap);
        int w = bitmap.PixelWidth, h = bitmap.PixelHeight;
        return (x, y) => x < png.X || y < png.Y || x >= png.X + w || y >= png.Y + h ? 0 : pixels[((y - png.Y) * w + x - png.X) * 4 + 3];
    }

    /// <summary>The preview's drawing of a video over the picture once its reader has the picture for that moment (it never waits).</summary>
    static byte[] Played(VideoItem video, double at, int x, int y)
    {
        byte[] drawn = Drawn(video, at);
        for (int i = 0; i < 240 && Alpha(drawn, x, y) < 200; i++)
        {
            Thread.Sleep(25);
            drawn = Drawn(video, at);
        }
        return drawn;
    }

    /// <summary>The alpha the shipped FFmpeg gives each colour through <paramref name="filter"/> (a band of each, read in its middle).</summary>
    static int[] Filtered(string filter, (byte R, byte G, byte B)[] colours)
    {
        const int band = 32;
        int width = band * colours.Length;
        var alphas = new int[colours.Length];
        AVFilterGraph* graph = ffmpeg.avfilter_graph_alloc();
        AVFrame* picture = ffmpeg.av_frame_alloc();
        AVFrame* got = ffmpeg.av_frame_alloc();
        try
        {
            FilterChain.Build(graph, sound: false, $"video_size={width}x{band}:pix_fmt={(int)AVPixelFormat.AV_PIX_FMT_BGRA}:time_base=1/60:pixel_aspect=1/1:frame_rate=60/1",
                $"[in]{filter},format=bgra[out]", "Key", out var source, out var sink);
            picture->width = width;
            picture->height = band;
            picture->format = (int)AVPixelFormat.AV_PIX_FMT_BGRA;
            ClipTranscoder.Check(ffmpeg.av_frame_get_buffer(picture, 0), "picture");
            bool read = false;
            for (int n = 0; n < 8 && !read; n++)
            {
                ClipTranscoder.Check(ffmpeg.av_frame_make_writable(picture), "picture");
                for (int y = 0; y < band; y++)
                {
                    byte* row = picture->data[0] + y * picture->linesize[0];
                    for (int x = 0; x < width; x++)
                        (row[x * 4], row[x * 4 + 1], row[x * 4 + 2], row[x * 4 + 3]) = (colours[x / band].B, colours[x / band].G, colours[x / band].R, 255);
                }
                picture->pts = n;
                ClipTranscoder.Check(ffmpeg.av_buffersrc_add_frame_flags(source, picture, 8), "push");
                while (ffmpeg.av_buffersink_get_frame(sink, got) >= 0)
                {
                    for (int c = 0; c < colours.Length; c++)
                        alphas[c] = (got->data[0] + band / 2 * got->linesize[0])[(c * band + band / 2) * 4 + 3];
                    read = true;
                    ffmpeg.av_frame_unref(got);
                }
            }
            Assert.True(read, "the filter gave a picture");
        }
        finally
        {
            ffmpeg.av_frame_free(&picture);
            ffmpeg.av_frame_free(&got);
            ffmpeg.avfilter_graph_free(&graph);
        }
        return alphas;
    }

    [Test]
    public static void A_green_background_goes_and_the_subject_stays_in_preview_and_export()
    {
        TestFfmpeg.Load();
        var key = new ColourKey("#00FF00");
        Assert.True(key is { Tolerance: 0.3, Softness: 0.1 }, "the tolerance and softness a key starts with");

        // The rule: green goes, white stays; a see-through pixel never gets more solid.
        byte[] two = [0, 255, 0, 255, 255, 255, 255, 255, 255, 255, 255, 100];
        Keying.Apply(two, key);
        Assert.True(two[3] < 20 && two[7] > 235, $"green {two[3]}, white {two[7]}");
        Assert.True(two[11] is > 90 and <= 100, $"a see-through white keeps its own: {two[11]}");
        Assert.True(two[0] == 0 && two[1] == 255 && two[4] == 255, "only the alpha changes");

        // The shipped FFmpeg's chromakey, given the text the save writes, decides the same for every colour.
        var colours = new (byte R, byte G, byte B)[]
        {
            (0, 255, 0), (255, 255, 255), (0, 0, 0), (255, 0, 0), (0, 0, 255), (20, 160, 40), (60, 200, 60), (90, 220, 90), (120, 220, 110),
            (130, 230, 120), (150, 235, 140), (170, 240, 160), (224, 172, 140), (0, 255, 140), (200, 255, 0),
            (40, 220, 40), (50, 215, 50), (55, 210, 55), (60, 205, 60), (30, 235, 30), (0, 230, 60), (60, 255, 0),
        };
        var saved = Filtered(Keying.Filter(key), colours);
        Assert.True(saved[0] < 20 && saved[1] > 235, $"FFmpeg: green {saved[0]}, white {saved[1]}");
        int between = 0;
        for (int i = 0; i < colours.Length; i++)
        {
            var (r, g, b) = colours[i];
            byte[] one = [b, g, r, 255];
            Keying.Apply(one, key);
            Console.WriteLine($"  {colours[i]}: the preview {one[3]}, FFmpeg {saved[i]}");
            Assert.True(Math.Abs(one[3] - saved[i]) <= 16, $"{colours[i]}: the preview {one[3]}, FFmpeg {saved[i]}");
            if (saved[i] is > 30 and < 225)
                between++;
        }
        Assert.True(between >= 2, "some of the colours are half removed (the soft edge is compared too)");
        // A wider tolerance takes more, no softness is a hard edge.
        var wide = Filtered(Keying.Filter(key with { Tolerance = 0.9 }), colours);
        byte[] skin = [140, 172, 224, 255];
        Keying.Apply(skin, key with { Tolerance = 0.9 });
        Assert.True(wide[12] < 20 && skin[3] < 20 && saved[12] > 235, $"a wide tolerance takes a skin tone too: FFmpeg {wide[12]}, the preview {skin[3]}; the usual one leaves it: {saved[12]}");
        Assert.True(Filtered(Keying.Filter(key with { Softness = 0 }), colours).All(a => a is 0 or 255), "no softness: gone or whole");

        string dir = Folder();
        try
        {
            // A picture: 160x90 in a box of 320x180 from (160, 90); its white square is 266..373 across, 150..210 down.
            string card = Png(dir, "card.png", 160, 90, Colors.Lime, square: true);
            var image = new ImageItem(Guid.NewGuid(), 0, 6, card, new Rect(0.25, 0.25, 0.5, 0.5)) { Key = key };
            Sta(() =>
            {
                int made = ImageCache.Keyings;
                byte[] shown = Drawn(image, 1);
                Assert.True(Alpha(shown, 180, 100) < 20 && Alpha(shown, 460, 260) < 20, $"the preview, on the green: {Alpha(shown, 180, 100)}");
                Assert.True(Alpha(shown, 320, 180) > 235 && Alpha(shown, 280, 160) > 235, $"the preview, on the white square: {Alpha(shown, 320, 180)}");
                Assert.Equal(made + 1, ImageCache.Keyings, "the picture's colour is taken out once");
                Drawn(image, 2);
                Drawn(image with { Box = new Rect(0.1, 0.1, 0.3, 0.3) }, 3);
                Assert.Equal(made + 1, ImageCache.Keyings, "and not again for each drawing");
                Assert.True(Alpha(Drawn(image with { Key = null }, 1), 180, 100) > 235, "without the key the green is there");

                var png = Exported(image, dir);
                Assert.True(png(180, 100) < 20 && png(460, 260) < 20, $"the picture the save lays over, on the green: {png(180, 100)}");
                Assert.True(png(320, 180) > 235 && png(280, 160) > 235, $"and on the white square: {png(320, 180)}");
            });

            // A video: 160x90 in a box that size from (320, 90); its white square is 374..426 across, 120..150 down.
            string blue = Clip(dir, "blue.mp4", W, H, Blue), screen = Clip(dir, "screen.mp4", 160, 90, Screen);
            var video = new VideoItem(Guid.NewGuid(), 1, 3, screen, 0, new Rect(0.5, 0.25, 0.25, 0.25)) { Key = key };
            string plain = Save(blue, EditProject.For(blue, 6).With(video with { Key = null }), Path.Combine(dir, "plain.mp4"));
            var green = Saved(plain, 2, 335, 100);
            Assert.True(green.G > 200 && green.B < 60, $"without the key its green is in the saved clip: {green}");
            string keyed = Save(blue, EditProject.For(blue, 6).With(video), Path.Combine(dir, "keyed.mp4"));
            foreach (var (x, y) in new[] { (335, 100), (465, 170), (400, 100) })
            {
                var under = Saved(keyed, 2, x, y);
                Assert.True(IsBlue(under) && under.G < 20, $"the saved clip at {x},{y}: the blue under the green shows ({under})");
            }
            var white = Saved(keyed, 2, 400, 135);
            Assert.True(Math.Min(white.R, Math.Min(white.G, white.B)) > 235, $"the white square stays whole: {white}");
            Sta(() =>
            {
                byte[] shown = Played(video, 2, 400, 135);
                Assert.True(Alpha(shown, 400, 135) > 235, $"the preview's video, on the white square: {Alpha(shown, 400, 135)}");
                Assert.True(Alpha(shown, 335, 100) < 20 && Alpha(shown, 465, 170) < 20, $"and on the green: {Alpha(shown, 335, 100)}");
            });

            // An animated GIF, which FFmpeg plays itself: green for a tenth of a second, then red.
            string gif = "";
            Sta(() => gif = Gif(dir, "turn.gif", Colors.Lime, Colors.Red));
            var moving = new ImageItem(Guid.NewGuid(), 0, 6, gif, new Rect(0.1, 0.1, 0.25, 0.4)) { Key = key };
            string turned = Save(blue, EditProject.For(blue, 6).With(moving), Path.Combine(dir, "gif.mp4"));
            Assert.True(IsBlue(Saved(turned, 1.05, 144, 108)), $"the GIF's green picture is gone: {Saved(turned, 1.05, 144, 108)}");
            Assert.True(IsRed(Saved(turned, 1.15, 144, 108)), $"its red one stays: {Saved(turned, 1.15, 144, 108)}");
        }
        finally
        {
            Remove(dir);
        }
    }

    [Test]
    public static void A_circle_mask_cuts_the_corners_in_preview_and_export()
    {
        TestFfmpeg.Load();
        // The shapes: a circle as wide as the box's shorter side, in its middle; a box with its corners rounded.
        Assert.True(Masks.Alpha(MaskKind.Circle, 0, 200, 100, 100, 50) == 1 && Masks.Alpha(MaskKind.Circle, 0, 200, 100, 100, 4) == 1, "inside the circle");
        Assert.True(Masks.Alpha(MaskKind.Circle, 0, 200, 100, 40, 50) == 0 && Masks.Alpha(MaskKind.Circle, 0, 200, 100, 3, 3) == 0, "beside it, and in a corner");
        Assert.True(Masks.Alpha(MaskKind.Rounded, 0, 200, 100, 2, 2) == 0 && Masks.Alpha(MaskKind.Rounded, 0, 200, 100, 2, 50) == 1
            && Masks.Alpha(MaskKind.Rounded, 0, 200, 100, 100, 2) == 1 && Masks.Alpha(MaskKind.Rounded, 0, 200, 100, 12, 12) == 1, "only the corners of a rounded box go");
        Assert.True(Masks.Alpha(MaskKind.None, 0.5, 200, 100, 0, 0) == 1, "no mask: everything");

        string dir = Folder();
        try
        {
            // A red picture in a square box, 180 px a side from (160, 90).
            string red = Png(dir, "red.png", 100, 100, Colors.Red);
            var image = new ImageItem(Guid.NewGuid(), 0, 6, red, new Rect(0.25, 0.25, 180.0 / W, 0.5));
            Sta(() =>
            {
                var whole = Drawn(image, 1);
                Assert.True(Alpha(whole, 165, 95) > 235, "unmasked, its corner is there");
                foreach (var (mask, name) in new[] { (MaskKind.Circle, "a circle"), (MaskKind.Rounded, "rounded") })
                {
                    var masked = image with { Mask = mask };
                    var shown = Drawn(masked, 1);
                    var png = Exported(masked, dir);
                    foreach (var (path, alpha) in new (string, Func<int, int, int>)[] { ("the preview", (x, y) => Alpha(shown, x, y)), ("the saved picture", png) })
                    {
                        Assert.True(alpha(250, 180) > 235, $"{name}, {path}: the middle ({alpha(250, 180)})");
                        Assert.True(alpha(250, 95) > 235 && alpha(165, 180) > 235, $"{name}, {path}: the middle of an edge ({alpha(250, 95)})");
                        Assert.True(alpha(163, 93) < 20 && alpha(336, 266) < 20, $"{name}, {path}: the corners ({alpha(163, 93)})");
                        // 23 px in from a corner both ways: inside a rounded box (its corners turn over 32 px), outside the circle.
                        Assert.True(mask == MaskKind.Circle ? alpha(183, 113) < 20 : alpha(183, 113) > 235, $"{name}, {path}: near a corner ({alpha(183, 113)})");
                    }
                }
            });

            // A red video in a box of 160x90 from (320, 90): the circle is 90 across, about (400, 135).
            string blue = Clip(dir, "blue.mp4", W, H, Blue), clip = Clip(dir, "red.mp4", 160, 90, Red);
            var video = new VideoItem(Guid.NewGuid(), 1, 3, clip, 0, new Rect(0.5, 0.25, 0.25, 0.25)) { Mask = MaskKind.Circle };
            string whole = Save(blue, EditProject.For(blue, 6).With(video with { Mask = MaskKind.None }), Path.Combine(dir, "whole.mp4"));
            Assert.True(IsRed(Saved(whole, 2, 335, 135)) && IsRed(Saved(whole, 2, 325, 95)), "unmasked, the whole box is red in the saved clip");
            string saved = Save(blue, EditProject.For(blue, 6).With(video), Path.Combine(dir, "circle.mp4"));
            Assert.True(IsRed(Saved(saved, 2, 400, 135)) && IsRed(Saved(saved, 2, 400, 100)) && IsRed(Saved(saved, 2, 365, 135)), $"inside the circle: {Saved(saved, 2, 400, 135)}");
            Assert.True(IsBlue(Saved(saved, 2, 335, 135)) && IsBlue(Saved(saved, 2, 465, 135)), $"beside it, in the box: {Saved(saved, 2, 335, 135)}");
            Assert.True(IsBlue(Saved(saved, 2, 325, 95)) && IsBlue(Saved(saved, 2, 475, 175)), $"the corners: {Saved(saved, 2, 325, 95)}");
            Sta(() =>
            {
                byte[] shown = Played(video, 2, 400, 135);
                Assert.True(Alpha(shown, 400, 135) > 235 && Alpha(shown, 365, 135) > 235, $"the preview's video, inside the circle: {Alpha(shown, 400, 135)}");
                Assert.True(Alpha(shown, 335, 135) < 20 && Alpha(shown, 325, 95) < 20, $"and outside it: {Alpha(shown, 335, 135)}");
            });
            // Turned and half its size by its own values: the circle goes with it (its middle stays).
            var small = (VideoItem)(video with { Scale = 0.5, Rotation = 90 });
            string turned = Save(blue, EditProject.For(blue, 6).With(small), Path.Combine(dir, "small.mp4"));
            Assert.True(IsRed(Saved(turned, 2, 400, 135)) && IsRed(Saved(turned, 2, 400, 120)), $"the small circle's middle: {Saved(turned, 2, 400, 135)}");
            Assert.True(IsBlue(Saved(turned, 2, 400, 105)) && IsBlue(Saved(turned, 2, 370, 135)), $"round it: {Saved(turned, 2, 400, 105)}");

            // An animated GIF (red, then green), which FFmpeg plays itself, in a box of 128x108 from (64, 36): the circle is 108 across.
            string gif = "";
            Sta(() => gif = Gif(dir, "turn.gif", Colors.Red, Colors.Lime));
            var moving = new ImageItem(Guid.NewGuid(), 0, 6, gif, new Rect(0.1, 0.1, 0.2, 0.3)) { Mask = MaskKind.Circle };
            string played = Save(blue, EditProject.For(blue, 6).With(moving), Path.Combine(dir, "gif.mp4"));
            Assert.True(IsRed(Saved(played, 1.05, 128, 90)), $"the GIF's middle: {Saved(played, 1.05, 128, 90)}");
            Assert.True(Saved(played, 1.15, 128, 90) is { G: > 180, R: < 80 }, $"and its next picture: {Saved(played, 1.15, 128, 90)}");
            Assert.True(IsBlue(Saved(played, 1.05, 78, 40)) && IsBlue(Saved(played, 1.15, 178, 140)), $"its corners are cut: {Saved(played, 1.05, 78, 40)}");
        }
        finally
        {
            Remove(dir);
        }
    }

    [Test]
    public static void Feather_softens_the_masks_edge()
    {
        TestFfmpeg.Load();
        // Half feathered: from nothing at the edge to whole half way to the middle (a circle 200 across: over 50).
        Assert.Near(0.5, Masks.Alpha(MaskKind.Circle, 0.5, 200, 200, 25.5, 100), 0.03, "half way through the soft edge");
        Assert.True(Masks.Alpha(MaskKind.Circle, 0.5, 200, 200, 0.5, 100) < 0.03 && Masks.Alpha(MaskKind.Circle, 0.5, 200, 200, 60, 100) == 1, "nothing at the edge, whole past it");
        Assert.Near(0.25, Masks.Alpha(MaskKind.Rounded, 1, 200, 100, 100, 12.5), 0.03, "a rounded box softens from its sides too");

        string dir = Folder();
        try
        {
            // A red picture in a square box, 180 px a side from (160, 90): the circle's soft edge is 45 px.
            string red = Png(dir, "red.png", 100, 100, Colors.Red);
            var hard = new ImageItem(Guid.NewGuid(), 0, 6, red, new Rect(0.25, 0.25, 180.0 / W, 0.5)) { Mask = MaskKind.Circle };
            var soft = hard with { MaskFeather = 0.5 };
            Sta(() =>
            {
                var crisp = Drawn(hard, 1);
                Assert.True(Alpha(crisp, 166, 180) > 235, $"no feather: whole right up to the edge ({Alpha(crisp, 166, 180)})");
                var shown = Drawn(soft, 1);
                var png = Exported(soft, dir);
                foreach (var (path, alpha) in new (string, Func<int, int, int>)[] { ("the preview", (x, y) => Alpha(shown, x, y)), ("the saved picture", png) })
                {
                    Assert.True(alpha(250, 180) > 235 && alpha(215, 180) > 235, $"{path}: whole past the soft edge ({alpha(215, 180)})");
                    // 6 px, 22 px and 38 px in from the circle's left edge.
                    foreach (int inside in new[] { 6, 22, 38 })
                    {
                        double formula = 255 * Masks.Alpha(MaskKind.Circle, 0.5, 180, 180, inside + 0.5, 90.5);
                        Assert.Near(formula, alpha(160 + inside, 180), 26, $"{path}: {inside} px in from the edge");
                    }
                    Assert.True(alpha(166, 180) < alpha(182, 180) && alpha(182, 180) < alpha(198, 180), $"{path}: it rises towards the middle");
                    Assert.True(alpha(250, 96) is > 5 and < 80, $"{path}: soft at the top too ({alpha(250, 96)})");
                }
            });

            // A red video in a box of 160x90 from (320, 90): the circle is 90 across, its soft edge 22 px.
            string blue = Clip(dir, "blue.mp4", W, H, Blue), clip = Clip(dir, "red.mp4", 160, 90, Red);
            var video = new VideoItem(Guid.NewGuid(), 1, 3, clip, 0, new Rect(0.5, 0.25, 0.25, 0.25)) { Mask = MaskKind.Circle };
            var crispClip = Saved(Save(blue, EditProject.For(blue, 6).With(video), Path.Combine(dir, "hard.mp4")), 2, 366, 135);
            Assert.True(IsRed(crispClip), $"no feather: red 11 px inside the circle ({crispClip})");
            string saved = Save(blue, EditProject.For(blue, 6).With(video with { MaskFeather = 0.5 }), Path.Combine(dir, "soft.mp4"));
            var half = Saved(saved, 2, 366, 135);
            Assert.True(half.R is > 70 and < 190 && half.B is > 70 and < 190, $"feathered: half red, half the blue under it there ({half})");
            Assert.True(IsRed(Saved(saved, 2, 400, 135)), $"whole in the middle: {Saved(saved, 2, 400, 135)}");
            var edge = Saved(saved, 2, 358, 135);
            Assert.True(edge.B > half.B && edge.R < half.R, $"fainter nearer the edge: {edge} then {half}");
            Sta(() =>
            {
                byte[] shown = Played(video with { MaskFeather = 0.5 }, 2, 400, 135);
                Assert.Near(255 * Masks.Alpha(MaskKind.Circle, 0.5, 160, 90, 46.5, 45.5), Alpha(shown, 366, 135), 30, "the preview's video, 11 px inside the circle");
                Assert.True(Alpha(shown, 400, 135) > 235, "and whole in the middle");
            });
        }
        finally
        {
            Remove(dir);
        }
    }

    /// <summary>What <see cref="Plain"/> wrote in the build before colours were removed and layers masked.</summary>
    const string Before =
        @"movie='C\:/o/image.png'[v0];[vin][v0]overlay=192:108:enable='between(t,1,5)'[v1];movie='C\:/Clips/spin.gif',format=rgba,scale=480:270:force_original_aspect_ratio=decrease,loop=loop=-1:size=32767,setpts=PTS-STARTPTS+2/TB,trim=end=7[v2];[v1][v2]overlay=x='1152+(480-overlay_w)/2':y='108+(270-overlay_h)/2':eof_action=pass:enable='between(t,2,5)+between(t,5,6)'[v3];movie='C\:/Clips/spin.gif',format=rgba,scale=384:216:force_original_aspect_ratio=decrease,loop=loop=-1:size=32767,setpts=PTS-STARTPTS+2/TB,trim=end=7,rotate=a='(20)*PI/180':ow='hypot(iw,ih)':oh=ow:c=black@0[v4];[v3][v4]overlay=x='384-overlay_w/2':y='756-overlay_h/2':eval=frame:eof_action=pass:enable='between(t,2,5)+between(t,5,6)'[v5];movie='C\:/Clips/over.mp4',setpts=PTS+(0.5)/TB,trim=end=4,scale=480:270:force_original_aspect_ratio=decrease[v6];[v5][v6]overlay=x='960+(480-overlay_w)/2':y='540+(270-overlay_h)/2':eof_action=repeat:enable='between(t,1,4)'[v7];movie='C\:/Clips/over.mp4',setpts=PTS+(3)/TB,trim=end=8,scale=576:324:force_original_aspect_ratio=decrease,format=rgba,colorchannelmixer=aa=0.5[v8];[v7][v8]overlay=x='384-overlay_w/2':y='486-overlay_h/2':eval=frame:eof_action=repeat:enable='between(t,3,5)+between(t,5,8)'[v9];[v9]split=2[v10][v11];[v10]trim=start=0:end=5,setpts=(PTS-STARTPTS)/1[v12];[v11]trim=start=5:end=10,setpts=(PTS-STARTPTS)/2[v13];[v12][v13]concat=n=2:v=1:a=0,fps=60[vout]" + "\n" +
        @"[a0]asplit=2[s0][s1];[s0]atrim=start=0:end=5,asetpts=PTS-STARTPTS,volume=1,afade=t=out:st=4.995:d=0.005[ap0];[s1]atrim=start=5:end=10,asetpts=PTS-STARTPTS,volume=1,afade=t=in:d=0.01,atempo=2[ap1];[ap0][ap1]concat=n=2:v=0:a=1[amain];amovie='C\:/Clips/over.mp4':streams=da,atrim=start=0.5:end=3.5,asetpts=PTS-STARTPTS,aresample=48000,aformat=channel_layouts=stereo,volume=1,afade=t=in:d=0.005,afade=t=out:st=2.995:d=0.005,adelay=1000:all=1,aresample=async=1:first_pts=0,apad=whole_dur=10[ov0a0];[ov0a0]asplit=2[ov0s0][ov0s1];[ov0s0]atrim=start=0:end=5,asetpts=PTS-STARTPTS,volume=1,afade=t=out:st=4.995:d=0.005[ov0ap0];[ov0s1]atrim=start=5:end=10,asetpts=PTS-STARTPTS,volume=1,afade=t=in:d=0.01,atempo=2[ov0ap1];[ov0ap0][ov0ap1]concat=n=2:v=0:a=1[ov0aout];[amain][ov0aout]amix=inputs=2:normalize=0:duration=first[aout]";

    /// <summary>
    /// An edit with a picture, two animated GIFs (one turned) and two videos over the picture (one half see-through), as graph
    /// text; <paramref name="look"/> changes each picture and video before it is put in (none: as they were before this).
    /// </summary>
    static string Plain(Func<EditItem, EditItem>? look = null, string? mask = null)
    {
        look ??= item => item;
        var image = look(new ImageItem(Id(1), 1, 5, @"C:\Clips\logo.png", new Rect(0.1, 0.1, 0.25, 0.25)));
        var gif = look(new ImageItem(Id(2), 2, 6, @"C:\Clips\spin.gif", new Rect(0.6, 0.1, 0.25, 0.25)));
        var turning = look(new ImageItem(Id(3), 2, 6, @"C:\Clips\spin.gif", new Rect(0.1, 0.6, 0.2, 0.2)) with { Rotation = 20 });
        var video = look(new VideoItem(Id(4), 1, 4, @"C:\Clips\over.mp4", 0.5, new Rect(0.5, 0.5, 0.25, 0.25)) { HasSound = true });
        var faded = look(new VideoItem(Id(5), 3, 8, @"C:\Clips\over.mp4", 0, new Rect(0.05, 0.3, 0.3, 0.3)) with { Opacity = 0.5 });
        var pngs = new Dictionary<Guid, Overlay>
        {
            [image.Id] = new(@"C:\o\image.png", 192, 108),
            [gif.Id] = new(@"C:\Clips\spin.gif", 0, 0) { Animated = true, Mask = mask },
            [turning.Id] = new(@"C:\Clips\spin.gif", 0, 0) { Animated = true, Mask = mask },
        };
        if (mask != null)
            pngs[video.Id] = pngs[faded.Id] = new("", 0, 0) { Mask = mask };
        var p = EditProject.For(@"C:\Clips\a.mp4", 10).SplitAt(5).WithParts([1], k => k with { Speed = 2 })
            .With(image).With(gif).With(turning).With(video).With(faded);
        var g = EditGraph.Build(p, 1920, 1080, 60, 1, pngs);
        return g.Video + "\n" + g.Audio;
    }

    [Test]
    public static void No_key_and_no_mask_write_what_they_always_did()
    {
        Assert.Equal(Before, Plain(), "pictures, GIFs and videos without a key or a mask: the graph text of the build before");
        Assert.True(new ImageItem(Id(1), 0, 1, "a.png", new Rect(0, 0, 1, 1)) is { Key: null, Mask: MaskKind.None, MaskFeather: 0 }
            && new VideoItem(Id(2), 0, 1, "a.mp4", 0, new Rect(0, 0, 1, 1)) is { Key: null, Mask: MaskKind.None, MaskFeather: 0 }, "the defaults mean nothing new");

        // With them, only the chains of the GIFs and the videos change (a still picture's are drawn into its PNG): each gets its
        // key after it is sized, and its mask's picture multiplied into its alpha; the sound is the same.
        var key = new ColourKey("#12AB34", 0.4, 0.2);
        string keyed = Plain(item => LayerLook.With(item, key, MaskKind.Circle, 0.25), @"C:\o\mask.png");
        Assert.Equal(Before.Split('\n')[1], keyed.Split('\n')[1], "the sound does not change");
        Assert.True(keyed.StartsWith(@"movie='C\:/o/image.png'[v0];[vin][v0]overlay=192:108:enable='between(t,1,5)'[v1];", StringComparison.Ordinal), "the still picture's chain does not change");
        Assert.Equal("chromakey=color=0x12AB34:similarity=0.2:blend=0.1", Keying.Filter(key), "the key as the save writes it: half its tolerance and softness");
        Assert.Equal(4, Regex.Matches(keyed, Regex.Escape(Keying.Filter(key))).Count, "the key on each GIF and video");
        Assert.Equal(4, Regex.Matches(keyed, Regex.Escape(@"movie='C\:/o/mask.png'")).Count, "the mask's picture on each");
        Assert.True(keyed.Contains("scale=480:270:force_original_aspect_ratio=decrease," + Keying.Filter(key) + ",format=yuva420p,pad=480:270:(ow-iw)/2:(oh-ih)/2:color=black@0["),
            "a video: sized, keyed, then set in its box for its mask: " + keyed);
        Assert.True(keyed.Contains("blend=c3_mode=multiply,format=rgba,colorchannelmixer=aa=0.5["), "its own opacity comes after them, as before");
        Assert.True(keyed.Contains("blend=c3_mode=multiply,loop=loop=-1:size=32767,"), "a GIF is keyed and masked before it loops");
        // A mask without its picture (nothing drew it) writes no mask, and still the key.
        string unmasked = Plain(item => LayerLook.With(item, key, MaskKind.Circle, 0));
        Assert.True(!unmasked.Contains(",pad=") && !unmasked.Contains("mask.png") && Regex.Matches(unmasked, "chromakey=").Count == 4, "no picture of the mask: no mask in the graph");

        string dir = Folder();
        try
        {
            string card = Png(dir, "card.png", 160, 90, Colors.Lime, square: true);
            var image = new ImageItem(Guid.NewGuid(), 0, 6, card, new Rect(0.25, 0.25, 0.4, 0.5));
            Sta(() =>
            {
                int made = ImageCache.Keyings;
                byte[] now = Drawn(image, 1);
                // As it was drawn before: the picture as it is, as big as fits its box, in the middle of it.
                var picture = ImageCache.At(card, 0)!;
                var visual = new DrawingVisual();
                using (var dc = visual.RenderOpen())
                    dc.DrawImage(picture, new Rect(160 + (256 - 256) / 2, 90 + (180 - 144) / 2, 256, 144));
                var bitmap = new RenderTargetBitmap(W, H, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(visual);
                Assert.True(now.AsSpan().SequenceEqual(EditorUiTests.Pixels(bitmap)), "a picture without them is drawn pixel for pixel as before");
                Assert.Equal(made, ImageCache.Keyings, "and no colour is looked for");
                Assert.True(ItemRenderer.Played(image, W, H, dir) == null && ItemRenderer.RenderPng(image, W, H, dir).Mask == null, "no mask's picture is made for the save");
                Assert.True(ItemRenderer.Played(new VideoItem(Guid.NewGuid(), 0, 1, card, 0, image.Box), W, H, dir) == null, "nor for a video without a mask");
                Assert.Equal(2, Directory.GetFiles(dir).Length, "only the picture and its PNG are there");
            });
        }
        finally
        {
            Remove(dir);
        }
    }

    [Test]
    public static void They_round_trip_in_a_draft()
    {
        string dir = Folder();
        try
        {
            string clip = Path.Combine(dir, "Sam game 2026-11-10.mp4"), drafts = Path.Combine(dir, "Drafts");
            File.WriteAllBytes(clip, new byte[1000]);
            var image = new ImageItem(Guid.NewGuid(), 1, 4, @"C:\Clips\logo.png", new Rect(0.1, 0.1, 0.2, 0.2))
            {
                Key = new ColourKey("#00B140", 0.45, 0.2), Mask = MaskKind.Rounded, MaskFeather = 0.3,
            };
            var video = new VideoItem(Guid.NewGuid(), 2, 9.5, @"C:\Clips\reaction.mp4", 1.25, new Rect(0.6, 0.05, 0.35, 0.35))
            {
                Key = new ColourKey("#0000FF"), Mask = MaskKind.Circle, MaskFeather = 1, HasSound = true,
            };
            var plain = new ImageItem(Guid.NewGuid(), 0, 2, @"C:\Clips\plain.png", new Rect(0.5, 0.5, 0.2, 0.2));
            var p = EditProject.For(clip, 30).With(image).With(video).With(plain);
            EditDraft.Save(drafts, clip, p);
            string file = Directory.GetFiles(drafts, "*.json").Single();
            var back = EditDraft.Load(drafts, clip, 30);
            Assert.True(back is { Items.Count: 3 }, "read back");
            Assert.Equal(image, back!.Items[0] with { Keys = image.Keys }, "the picture: its key (colour, tolerance, softness), its mask and feather");
            Assert.Equal(video, back.Items[1] with { Keys = video.Keys }, "the video: the same");
            Assert.Equal(plain, back.Items[2] with { Keys = plain.Keys }, "one without them: none");

            // A draft from before them (no such fields) opens as it was: no key, no mask.
            string text = File.ReadAllText(file);
            string old = Regex.Replace(Regex.Replace(text, "\"key\":(null|\\{[^}]*\\}),?", ""), "\"mask(Feather)?\":[^,}]*,?", "").Replace(",}", "}");
            Assert.True(text.Contains("\"mask\"") && !old.Contains("\"key\"") && !old.Contains("\"mask"), "the fields are written, and taken out for the old draft");
            File.WriteAllText(file, old);
            var before = EditDraft.Load(drafts, clip, 30);
            Assert.True(before is { Items.Count: 3 }, "an old draft opens: " + old[..Math.Min(400, old.Length)]);
            Assert.Equal(image with { Key = null, Mask = MaskKind.None, MaskFeather = 0 }, before!.Items[0] with { Keys = image.Keys }, "its picture as it was");
            Assert.Equal(video with { Key = null, Mask = MaskKind.None, MaskFeather = 0 }, before.Items[1] with { Keys = video.Keys }, "its video as it was");
        }
        finally
        {
            Remove(dir);
        }
    }

    /// <summary>The two sections on a picture's and a video's page in Advanced, and the picker that takes the colour under a press on the preview.</summary>
    [Test]
    public static void The_page_sets_them_and_the_picker_reads_the_picture()
    {
        string dir = Folder();
        try
        {
            Sta(() =>
            {
                SectionStackTests.Theme();
                // 160x90 in a box of 320x180 from (160, 90) on a 640x360 preview; its white square is 266..373 across, 150..210 down.
                string card = Png(dir, "card.png", 160, 90, Colors.Lime, square: true);
                var image = new ImageItem(Guid.NewGuid(), 0, 30, card, new Rect(0.25, 0.25, 0.5, 0.5));
                var video = new VideoItem(Guid.NewGuid(), 0, 30, @"C:\Clips\over.mp4", 0, new Rect(0.05, 0.05, 0.1, 0.1));
                var vm = new EditorViewModel(EditProject.For(@"C:\Clips\a.mp4", 30).With(image).With(video), isPicture: false, EditorMode.Library, aspect: 16 / 9.0, audioStreams: 3);
                ImageItem Now() => vm.Project.Items.OfType<ImageItem>().Single();
                vm.Select(video);
                Assert.Equal("TransformSection,VideoItemSection,KeySection,MaskSection,BlendSection", string.Join(",", vm.PageSections), "a video's page");
                vm.Select(image);
                Assert.Equal("TransformSection,ImageSection,KeySection,MaskSection,BlendSection", string.Join(",", vm.PageSections), "a picture's page");
                Assert.True(!vm.ChromaOn && vm.LayerMask == MaskKind.None && !vm.HasLayerMask && !vm.PicksChroma, "nothing removed, no mask");

                vm.ChromaOn = true;
                Assert.Equal(new ColourKey("#00FF00"), Now().Key, "switched on: green, the usual tolerance and softness");
                Assert.True(vm.ChromaColour == "#00FF00" && vm.ChromaTolerance == 0.3 && vm.ChromaSoftness == 0.1 && vm.ChromaToleranceLabel == "30%", "its values on the page");
                vm.ChromaTolerance = 0.5;
                vm.ChromaSoftness = 0.25;
                vm.ChromaColour = "#0000FF";
                Assert.Equal(new ColourKey("#0000FF", 0.5, 0.25), Now().Key, "the colour, the tolerance and the softness set");
                vm.LayerMask = MaskKind.Circle;
                vm.LayerFeather = 0.4;
                Assert.True(Now() is { Mask: MaskKind.Circle, MaskFeather: 0.4 } && vm.HasLayerMask && vm.LayerFeatherLabel == "40%", "the mask and its feather set");
                Assert.True(vm.Project.Items.OfType<VideoItem>().Single() is { Key: null, Mask: MaskKind.None }, "the other item is untouched");

                // The two sections, made from the model: the switch, the colours, the picker's button, two sliders; three shapes and the feather.
                string Names<T>(System.Windows.Controls.ContentControl made) where T : FrameworkElement =>
                    string.Join(",", SectionStackTests.Under<T>(made).Where(c => c.ActualWidth > 0 && c.GetType() == typeof(T)).Select(System.Windows.Automation.AutomationProperties.GetName));
                var keySection = SectionStackTests.Made(vm, "KeySection");
                Assert.Equal(Kairos.App.Text.Get("editor.chroma"), Names<System.Windows.Controls.CheckBox>(keySection), "its switch");
                Assert.Equal(Kairos.App.Text.Get("editor.chroma.pick"), Names<System.Windows.Controls.Primitives.ToggleButton>(keySection), "the picker's button");
                Assert.Equal(Kairos.App.Text.Get("editor.chroma.tolerance") + "," + Kairos.App.Text.Get("editor.chroma.softness"), Names<System.Windows.Controls.Slider>(keySection), "tolerance and softness");
                Assert.True(SectionStackTests.Under<ColourRow>(keySection).Single() is { Colour: "#0000FF", ActualWidth: > 0 }, "the colour's row shows the key's colour");
                var maskSection = SectionStackTests.Made(vm, "MaskSection");
                Assert.Equal(Kairos.App.Text.Get("editor.mask.feather"), Names<System.Windows.Controls.Slider>(maskSection), "the mask's feather");
                var shapes = SectionStackTests.Under<System.Windows.Controls.ComboBox>(maskSection).Single();
                Assert.True(shapes.Items.Count == 3 && Equals(shapes.SelectedValue, MaskKind.Circle) && System.Windows.Automation.AutomationProperties.GetName(shapes) == Kairos.App.Text.Get("editor.mask"),
                    "None, Rounded, Circle in a list named Mask: the circle chosen");

                // The picker: the next press on the preview takes the colour of the item's own picture there (not what the key left of it).
                var canvas = new EditCanvas(vm);
                EditorUiTests.Shot(canvas, W, H);
                vm.PicksChroma = true;
                Assert.True(!canvas.Press(new Point(60, 300)) && vm.PicksChroma && Now().Key!.ColorHex == "#0000FF" && vm.IsChosen(Now()), "a press off the picture: still picking, nothing lost");
                Assert.True(!canvas.Press(new Point(320, 180)), "a press on it holds nothing");
                Assert.True(Now().Key == new ColourKey("#FFFFFF", 0.5, 0.25) && !vm.PicksChroma && vm.IsChosen(Now()), $"the white square's colour is the key: {Now().Key}");
                vm.PicksChroma = true;
                canvas.Press(new Point(170, 100));
                Assert.True(Now().Key!.ColorHex == "#00FF00" && !vm.PicksChroma, $"the green beside it: {Now().Key}");
                Assert.True(canvas.Press(new Point(320, 180)), "picked: a press moves the item again");
                canvas.Release(new Point(320, 180));

                vm.UndoCommand.Execute(null);
                Assert.Equal("#FFFFFF", Now().Key!.ColorHex, "a pick is one step to undo");
                vm.ChromaOn = false;
                Assert.True(Now().Key == null && Now().Mask == MaskKind.Circle, "switched off: the colour is back, the mask stays");
                vm.LayerMask = MaskKind.None;
                Assert.True(Now() is { Mask: MaskKind.None } && !vm.HasLayerMask, "no mask");

                // Without a mask or a key the sections are short: no feather, nothing under the switch.
                Assert.Equal("", Names<System.Windows.Controls.Slider>(SectionStackTests.Made(vm, "MaskSection")), "no mask: no feather");
                Assert.Equal("", Names<System.Windows.Controls.Slider>(SectionStackTests.Made(vm, "KeySection")), "no colour removed: only the switch");

                // Simple has neither, and never picks.
                vm.ChromaOn = true;
                vm.PicksChroma = true;
                vm.EditorLayout = EditorLook.Simple;
                Assert.True(!vm.SheetSections.Contains("KeySection") && !vm.SheetSections.Contains("MaskSection") && !vm.PicksChroma, "Simple: no such sections, no picking");
            });
        }
        finally
        {
            Remove(dir);
        }
    }

    /// <summary>The picker is put down when something else is chosen, and by Esc: a later press on the preview chooses and drags again.</summary>
    [Test]
    public static void Picking_a_colour_ends_when_the_choice_changes_and_on_Esc()
    {
        string dir = Folder();
        try
        {
            Sta(() =>
            {
                SectionStackTests.Theme();
                // Two keyed pictures on a 640x360 preview: 160x90 from (40, 40), and from (360, 200); and a text.
                string card = Png(dir, "card.png", 160, 90, Colors.Lime, square: true);
                var key = new ColourKey("#0000FF");
                var one = new ImageItem(Guid.NewGuid(), 0, 30, card, new Rect(40.0 / W, 40.0 / H, 0.25, 0.25)) { Key = key };
                var other = new ImageItem(Guid.NewGuid(), 0, 30, card, new Rect(360.0 / W, 200.0 / H, 0.25, 0.25)) { Key = key };
                var text = new TextItem(Guid.NewGuid(), 0, 30, "Hi", new Rect(0.1, 0.8, 0.25, 0.1), "#FFFFFF", 0.05, Kairos.Engine.Edit.TextEffect.Plain);
                var vm = new EditorViewModel(EditProject.For(@"C:\Clips\a.mp4", 30).With(one).With(other).With(text), isPicture: false, EditorMode.Library, aspect: 16 / 9.0, audioStreams: 3);
                ImageItem Now(ImageItem item) => vm.Project.Items.OfType<ImageItem>().Single(i => i.Id == item.Id);
                var canvas = new EditCanvas(vm);
                EditorUiTests.Shot(canvas, W, H);

                vm.Select(one);
                vm.PicksChroma = true;
                Assert.True(vm.PicksChroma, "picking from the chosen picture");
                vm.Select(text);
                vm.Select(other);
                Assert.True(!vm.PicksChroma, "another thing chosen: the picker is put down");
                Assert.True(canvas.Press(new Point(440, 245)), "so a press on the other picture holds it");
                canvas.Release(new Point(440, 245));
                Assert.True(Now(other).Key == key && Now(one).Key == key, "and takes no colour");

                vm.PicksChroma = true;
                Assert.True(vm.KeyCommand("Escape", false) && !vm.PicksChroma && vm.IsChosen(Now(other)), "Esc puts it down, the picture stays chosen");
                Assert.True(canvas.Press(new Point(440, 245)) && Now(other).Key == key, "the next press holds it again");
                canvas.Release(new Point(440, 245));
                // Chosen from the timeline with the picker up, the same.
                vm.PicksChroma = true;
                vm.SetChoice([Now(one)]);
                Assert.True(!vm.PicksChroma, "any change of the choice ends it");
            });
        }
        finally
        {
            Remove(dir);
        }
    }

    /// <summary>
    /// A keyed video's picture has its colour taken out where it is read (its reader's thread), before the window's thread
    /// sees it; the look-up table is worked out once a key, not once a picture.
    /// </summary>
    [Test]
    public static void A_keyed_videos_picture_comes_from_its_reader_already_keyed()
    {
        TestFfmpeg.Load();
        string dir = Folder();
        try
        {
            // 160x90, in a box that size from (320, 90) on a 640x360 preview: its white square is 53..106 across, 30..60 down.
            string screen = Clip(dir, "screen.mp4", 160, 90, Screen);
            var key = new ColourKey("#00FF00", 0.31, 0.11); // a key no other test uses: its table is not made yet
            var video = new VideoItem(Guid.NewGuid(), 1, 5, screen, 0, new Rect(0.5, 0.25, 0.25, 0.25)) { Key = key };
            BitmapSource? last = null;
            // The reader never waits: asked until the picture for the moment has come (another than the last one given).
            BitmapSource Read(VideoItem item, double at)
            {
                for (int i = 0; i < 400; i++)
                {
                    if (OverVideo.FrameAt(item, at, new Size(160, 90)) is { } picture && !ReferenceEquals(picture, last))
                        return last = picture;
                    Thread.Sleep(25);
                }
                throw new InvalidOperationException($"no picture for {at}");
            }
            static (byte B, byte G, byte R, byte A) At(BitmapSource picture, int x, int y)
            {
                var pixel = new byte[4];
                picture.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
                return (pixel[0], pixel[1], pixel[2], pixel[3]);
            }

            int tables = Keying.Tables;
            var first = Read(video, 2);
            Assert.True(first.IsFrozen && first.Format == PixelFormats.Bgra32, "ready for any thread, its alpha straight");
            Assert.True(At(first, 15, 10).A < 20 && At(first, 150, 80).A < 20, $"the picture handed over has no green: {At(first, 15, 10)}");
            Assert.True(At(first, 80, 45).A > 235, $"and its subject whole: {At(first, 80, 45)}");
            Assert.True(At(first, 15, 10) is { G: > 200, R: < 60, B: < 60 }, $"its own colours are still there under it (the picker reads them): {At(first, 15, 10)}");
            for (int n = 1; n <= 8; n++)
                Assert.True(At(Read(video, 2 + n * 0.2), 15, 10).A < 20, "each picture after it too");
            Assert.Equal(tables + 1, Keying.Tables, "one look-up table for all the pictures of one key");

            Sta(() =>
            {
                int keyings = ImageCache.Keyings;
                byte[] shown = Played(video, 3.6, 400, 135);
                Assert.True(Alpha(shown, 400, 135) > 235 && Alpha(shown, 335, 100) < 20, $"the canvas draws it keyed: {Alpha(shown, 400, 135)}, {Alpha(shown, 335, 100)}");
                Assert.Equal(keyings, ImageCache.Keyings, "and the window's thread took no colour out of it");
                var under = ItemRenderer.ColourAt(video, new Size(W, H), new Point(335.0 / W, 100.0 / H), 3.6);
                Assert.True(under is { G: > 200, R: < 60, B: < 60 }, $"the picker still reads the green: {under}");
            });

            // Another key: one more table, and the pictures come with that one.
            var wide = video with { Key = key with { ColorHex = "#FFFFFF" } };
            var white = Read(wide, 3.6);
            Assert.True(At(white, 80, 45).A < 20 && At(white, 15, 10).A > 235, $"white removed in place of green: {At(white, 80, 45)}, {At(white, 15, 10)}");
            Assert.Equal(tables + 2, Keying.Tables, "a table for the other key");
            // Without a key: as it was read.
            var plain = Read(video with { Key = null }, 3.6);
            Assert.True(At(plain, 15, 10).A == 255 && At(plain, 80, 45).A == 255, "no key: whole");
            Assert.Equal(tables + 2, Keying.Tables, "and no table");
        }
        finally
        {
            Remove(dir);
        }
    }
}
