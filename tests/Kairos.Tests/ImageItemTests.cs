using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Kairos.Engine;
using Kairos.Engine.Audio;
using Kairos.Engine.Edit;
using Kairos.Engine.Share;
using Kairos.Settings;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

/// <summary>A picture or logo over the video: offered, placed, moved, laid out, played (GIFs) and saved.</summary>
public static class ImageItemTests
{
    static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Share");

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

    static BitmapSource Solid(int w, int h, Color colour)
    {
        var pixels = new byte[w * h * 4];
        for (int i = 0; i < pixels.Length; i += 4)
            (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (colour.B, colour.G, colour.R, 255);
        return BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, w * 4);
    }

    static string Png(string dir, int w, int h, Color colour)
    {
        string path = Path.Combine(dir, $"logo-{w}x{h}.png");
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(Solid(w, h, colour)));
        using var file = File.Create(path);
        encoder.Save(file);
        return path;
    }

    static string Gif(string dir, params Color[] frames)
    {
        string path = Path.Combine(dir, "spin.gif");
        var encoder = new GifBitmapEncoder();
        foreach (var colour in frames)
            encoder.Frames.Add(BitmapFrame.Create(Solid(40, 40, colour)));
        using var file = File.Create(path);
        encoder.Save(file);
        return path;
    }

    [Test]
    public static void The_image_picker_offers_pictures_only()
    {
        Assert.True(PickerRules.Offers("a.PNG", PickKind.Image) && PickerRules.Offers("b.gif", PickKind.Image), "pictures");
        Assert.True(!PickerRules.Offers("a.mp4", PickKind.Image) && !PickerRules.Offers("a.webp", PickKind.Image), "no videos, no WebP");
        Assert.True(PickerRules.Offers("a.mp4", PickKind.Video) && !PickerRules.Offers("a.mp3", PickKind.Video), "videos as before");
        Assert.True(PickerRules.Offers("a.mp3", PickKind.Sound) && !PickerRules.Offers("a.png", PickKind.Sound), "sounds as before");
    }

    [Test]
    public static void An_added_image_keeps_its_shape_on_the_frame()
    {
        string dir = Folder();
        Sta(() =>
        {
            string logo = Png(dir, 200, 100, Colors.Red);
            Kairos.App.Text.Language = "en";
            var vm = new EditorViewModel(EditProject.For(@"C:\Clips\c.mp4", 30), false, EditorMode.Library, 16 / 9.0, 1);
            vm.PlayheadOutput = 4;
            vm.AddImages([logo, Path.Combine(dir, "gone.png")]);
            var image = (ImageItem)vm.Project.Items.Single();
            Assert.Near(0.3, image.Box.Width, 1e-9, "30 % of the frame wide");
            Assert.Near(0.3 * (16 / 9.0) / 2, image.Box.Height, 1e-9, "its own shape");
            Assert.Near(0.5, image.Box.X + image.Box.Width / 2, 1e-9, "in the middle");
            Assert.Equal(4.0, image.Start, "at the playhead");
            Assert.True(vm.SelectedItem == image && vm.IsImagePage, "chosen, its page shows");
            // Since the timeline is tracks (Task 6) the top row is its family's track; the picture itself is named by its file.
            Assert.True(vm.Rows[0] is { Family: TrackFamily.Over, Name: "Overlay" } top && top.Items.SequenceEqual([image.Id]), $"on a track of its own, on top: {vm.Rows[0].Name}");
            Assert.True(Layers.NameOf(image) == Path.GetFileNameWithoutExtension(logo) && vm.PageTitle == Layers.NameOf(image), $"its bar and its page named by its file: {vm.PageTitle}");
            ImageCache.Clear();
        });
    }

    [Test]
    public static void An_image_moves_and_resizes_like_a_box()
    {
        var image = new ImageItem(Guid.NewGuid(), 0, 5, "logo.png", new Rect(0.8, 0.8, 0.15, 0.15));
        var moved = (ImageItem)EditGeometry.Move(image, new Vector(0.5, 0.5));
        Assert.True(moved.Box.Right <= 1 + 1e-9 && moved.Box.Bottom <= 1 + 1e-9, "kept on the picture");
        var resized = (ImageItem)EditGeometry.WithBounds(image, new Rect(0.1, 0.1, 0.3, 0.2));
        Assert.Equal(new Rect(0.1, 0.1, 0.3, 0.2), resized.Box, "its new box");
        Assert.Equal("image", EditTimeline.BarGlyph(image), "the picture icon");
    }

    [Test]
    public static void A_gifs_frames_follow_its_delays()
    {
        string dir = Folder();
        Sta(() =>
        {
            string gif = Gif(dir, Colors.Red, Colors.Blue, Colors.Lime);
            Assert.True(ImageCache.IsAnimated(gif), "three frames move");
            Color Middle(BitmapSource b)
            {
                var px = new byte[4];
                b.CopyPixels(new Int32Rect(b.PixelWidth / 2, b.PixelHeight / 2, 1, 1), px, 4, 0);
                return Color.FromRgb(px[2], px[1], px[0]);
            }
            Assert.Equal(Colors.Red, Middle(ImageCache.At(gif, 0.05)!), "no delay written: 100 ms each, the first");
            Assert.Equal(Colors.Blue, Middle(ImageCache.At(gif, 0.15)!), "the second");
            Assert.Equal(Colors.Red, Middle(ImageCache.At(gif, 0.35)!), "it loops");
            ImageCache.Clear();
        });
    }

    [Test]
    public static void An_animated_gif_loops_in_its_box()
    {
        var image = new ImageItem(Guid.NewGuid(), 2, 6, @"C:\Logos\spin.gif", new Rect(0.1, 0.1, 0.2, 0.2));
        var p = EditProject.For("c.mp4", 30).With(image);
        var g = EditGraph.Build(p, 1920, 1080, 60, 1, new Dictionary<Guid, Overlay> { [image.Id] = new(image.File, 0, 0) { Animated = true } });
        Assert.True(g.Video.Contains("movie='C\\:/Logos/spin.gif',format=rgba,scale=384:216:force_original_aspect_ratio=decrease,loop=loop=-1", StringComparison.Ordinal), g.Video);
        Assert.True(g.Video.Contains("setpts=PTS-STARTPTS+2/TB,trim=end=7", StringComparison.Ordinal), "from its start, ending after it");
        Assert.True(g.Video.Contains("enable='between(t,2,6)'", StringComparison.Ordinal), "only while it shows");
    }

    static string Export(EditProject p, string target, IReadOnlyDictionary<Guid, Overlay> pngs)
    {
        var info = ClipTranscoder.Probe(p.Source);
        var graph = EditGraph.Build(p, info.Width, info.Height, info.Fps, info.AudioStreams, pngs, TrackLayout.Of(info));
        var plan = EncoderPresets.Plan(VideoCodec.H264, QualityPreset.High, info.Width, info.Height, (int)Math.Round(info.Fps), 22, 40, nvencAvailable: true);
        return EditExporter.Export(p.Source, target, graph, plan, null, default).Path;
    }

    static (int R, int G, int B) At(string clip, double seconds, double x, double y)
    {
        using var grabber = new FrameGrabber(clip);
        var f = grabber.Grab(seconds, 320, exact: true)!;
        int i = ((int)(y * f.Height) * f.Width + (int)(x * f.Width)) * 4;
        return (f.Bgra[i + 2], f.Bgra[i + 1], f.Bgra[i]);
    }

    [Test]
    public static void A_still_image_is_in_the_picture()
    {
        TestFfmpeg.Load();
        string dir = Folder(), clip = Path.Combine(Fixtures, "clip-h264.mp4");
        var info = ClipTranscoder.Probe(clip);
        var image = new ImageItem(Guid.NewGuid(), 0, info.Duration, Path.Combine(dir, "logo-100x100.png"), new Rect(0.02, 0.05, 0.2, 0.3));
        Overlay? png = null;
        Sta(() =>
        {
            Png(dir, 100, 100, Colors.Red);
            png = ItemRenderer.RenderPng(image, info.Width, info.Height, dir);
            ImageCache.Clear();
        });
        string saved = Export(EditProject.For(clip, info.Duration).With(image), Path.Combine(dir, "logo.mp4"), new Dictionary<Guid, Overlay> { [image.Id] = png! });
        var (r, g, b) = At(saved, 1, 0.12, 0.2);
        Assert.True(r > 200 && g < 60 && b < 60, $"red in the top-left: {r},{g},{b}");
    }

    [Test]
    public static void An_animated_gif_changes_over_time()
    {
        TestFfmpeg.Load();
        string dir = Folder(), clip = Path.Combine(Fixtures, "clip-h264.mp4");
        var info = ClipTranscoder.Probe(clip);
        string gif = "";
        Sta(() => gif = Gif(dir, Colors.Red, Colors.Blue));
        var image = new ImageItem(Guid.NewGuid(), 0, info.Duration, gif, new Rect(0.02, 0.05, 0.2, 0.3));
        string saved = Export(EditProject.For(clip, info.Duration).With(image), Path.Combine(dir, "gif.mp4"),
            new Dictionary<Guid, Overlay> { [image.Id] = new(gif, 0, 0) { Animated = true } });
        var first = At(saved, 1.05, 0.12, 0.2);
        var second = At(saved, 1.15, 0.12, 0.2);
        Assert.True(first.R > 180 && second.B > 180, $"red, then blue: {first} then {second}");
        Assert.Near(info.Duration, ClipTranscoder.Probe(saved).Duration, 0.15, "the GIF's loop never makes the clip longer");
    }
}
