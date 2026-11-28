using Kairos.Engine;
using Kairos.Engine.Audio;
using Kairos.Engine.Edit;
using Kairos.Engine.Share;
using Kairos.Settings;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

public static class ExportTests
{
    static string H264 => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Share", "clip-h264.mp4");

    [Test]
    public static void A_name_is_made_safe_and_never_empty()
    {
        Assert.Equal(Path.Combine("C:\\x", "a b.mp4"), new ExportChoice("a:b", "C:\\x").TargetPath("f"), "a bad character");
        Assert.Equal(Path.Combine("C:\\x", "f.mp4"), new ExportChoice(" .. ", "C:\\x").TargetPath("f"), "nothing left");
        Assert.Equal(Path.Combine("C:\\x", "a.gif"), new ExportChoice("a", "C:\\x", "gif").TargetPath("f"), "a GIF");
    }

    [Test]
    public static void Only_lower_heights_and_rates_are_offered()
    {
        Assert.Equal("0,1080,720,480", string.Join(",", ExportRules.Heights(1440)), "below 1440p");
        Assert.Equal("0,30", string.Join(",", ExportRules.FrameRates(60)), "below 60");
        Assert.Equal("0", string.Join(",", ExportRules.FrameRates(30)), "30: nothing lower");
    }

    [Test]
    public static void The_estimate_follows_the_choice()
    {
        var c = new ExportChoice("a", "b");
        long same = ExportRules.EstimateBytes(c, 100_000_000, 100, "h264", 1080, 60, 100);
        Assert.Equal(100_000_000L, same, "as recorded");
        Assert.True(ExportRules.EstimateBytes(c with { Format = "av1" }, 100_000_000, 100, "h264", 1080, 60, 100) < same, "AV1 is smaller");
        Assert.True(ExportRules.EstimateBytes(c with { Height = 720 }, 100_000_000, 100, "h264", 1080, 60, 100) < same, "a lower picture is smaller");
        Assert.Equal(10_000_000L, ExportRules.EstimateBytes(c with { MaxMb = 10 }, 100_000_000, 100, "h264", 1080, 60, 100), "a size is that size");
    }

    [Test]
    public static void A_GIF_takes_the_last_twenty_seconds()
    {
        Assert.Equal((40.0, 60.0), GifMaker.Range(0, 60), "of a minute");
        Assert.Equal((2.0, 8.0), GifMaker.Range(2, 8), "a short part: all of it");
    }

    [Test]
    public static void A_real_GIF_is_made_small_and_silent()
    {
        TestFfmpeg.Load();
        string dir = Folder();
        try
        {
            var result = GifMaker.Make(H264, Path.Combine(dir, "o.gif"), 0, 2, null, CancellationToken.None);
            var info = ClipTranscoder.Probe(result.Path);
            Assert.Equal("gif", info.VideoCodec, "a GIF");
            Assert.True(info.Duration >= 1.8, $"every picture drawn with the palette made first ({info.Duration:F2} s)");
            Assert.True(info.Fps <= 34, $"about 30 fps at most: a GIF counts in hundredths of a second ({info.Fps})");
            Assert.True(Math.Min(info.Width, info.Height) <= ExportRules.GifShortSide, $"small ({info.Width}x{info.Height})");
            Assert.Equal(0, info.AudioStreams, "no sound");
            Assert.True(!Directory.EnumerateFiles(dir, "*.part").Any(), "no part file left");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void A_cancelled_GIF_leaves_nothing()
    {
        TestFfmpeg.Load();
        string dir = Folder();
        try
        {
            using var stop = new CancellationTokenSource();
            stop.Cancel();
            bool threw = false;
            try
            {
                GifMaker.Make(H264, Path.Combine(dir, "o.gif"), 0, 2, null, stop.Token);
            }
            catch (OperationCanceledException)
            {
                threw = true;
            }
            Assert.True(threw, "stopped");
            Assert.True(!Directory.EnumerateFiles(dir).Any(), "nothing left");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void A_lower_picture_and_rate_come_out_as_asked()
    {
        TestFfmpeg.Load();
        string dir = Folder();
        try
        {
            var info = ClipTranscoder.Probe(H264);
            var graph = EditGraph.Build(EditProject.For(H264, info.Duration), info.Width, info.Height, info.Fps, info.AudioStreams, new Dictionary<Guid, Overlay>(), TrackLayout.Of(info)).WithOutput(180, 30);
            var plan = EncoderPresets.Plan(VideoCodec.H264, QualityPreset.High, 320, 180, 30, 22, 40, nvencAvailable: true);
            var o = ClipTranscoder.Probe(EditExporter.Export(H264, Path.Combine(dir, "o.mp4"), graph, plan, null, CancellationToken.None).Path);
            Assert.Equal((320, 180), (o.Width, o.Height), "the picture");
            Assert.True(Math.Abs(o.Fps - 30) < 1, $"the rate ({o.Fps})");
            Assert.True(Math.Abs(o.Duration - info.Duration) < 0.3, "the same length");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void The_page_warns_when_a_clip_is_too_long_for_its_size()
    {
        var vm = new EditorViewModel(EditProject.For("a.mp4", 600), false, EditorMode.Library, 16.0 / 9, 1, null, null, 1920, 60);
        vm.PrepareExport();
        Assert.True(!vm.ExportTooLong, "no size chosen");
        Assert.Equal("0,500,100,50,20", string.Join(",", vm.ExportSizes.Select(s => s.Value)), "no size, then down to Discord's free 20 MB");
        vm.ExportMb = 20;
        Assert.True(vm.ExportTooLong, "ten minutes in 20 MB");
        Assert.True(vm.ExportChoice.LastSeconds > 0 && vm.ExportChoice.LastSeconds < 600, "only the end is exported");
        Assert.True(!string.IsNullOrEmpty(vm.ExportTooLongNote), "and it says so");
        vm.ExportMb = 500;
        Assert.True(!vm.ExportTooLong, "500 MB holds it");
        vm.ExportIsGif = true;
        Assert.True(!vm.ExportHasPictureChoices, "a GIF has no such choices");
    }
}
