using Kairos.Engine;
using Kairos.Engine.Audio;
using Kairos.Engine.Edit;
using Kairos.Engine.Share;
using Kairos.Settings;

namespace Kairos.Tests;

/// <summary>An edit opens everywhere by default: H.264, and any HEVC written carries the tag iPhones need.</summary>
public static class EditCodecTests
{
    static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Share");

    /// <summary>The sample entry written in the MP4: "hvc1" plays on an iPhone, "hev1" does not.</summary>
    static bool Holds(string file, string tag)
    {
        byte[] bytes = File.ReadAllBytes(file), wanted = System.Text.Encoding.ASCII.GetBytes(tag);
        return bytes.AsSpan().IndexOf(wanted) >= 0;
    }

    [Test]
    public static void An_edit_starts_with_H264_whatever_the_clip_is()
    {
        Assert.Equal("h264_nvenc", EditExporter.Encoders("av1", 2560).First(), "AV1 clip");
        Assert.Equal("h264_nvenc", EditExporter.Encoders("hevc", 2560).First(), "HEVC clip");
        Assert.Equal("h264_nvenc", EditExporter.Encoders("h264", 1920).First(), "H.264 clip");
    }

    [Test]
    public static void A_picture_too_wide_for_H264_keeps_its_own_codec()
    {
        Assert.Equal("hevc_nvenc", EditExporter.Encoders("hevc", 5120).First(), "ultrawide HEVC");
        Assert.Equal("av1_nvenc", EditExporter.Encoders("av1", 5120).First(), "ultrawide AV1");
        Assert.Equal("h264_nvenc", EditExporter.Encoders("hevc", EditExporter.H264MaxWidth).First(), "exactly the limit");
    }

    [Test]
    public static void A_chosen_format_comes_first_and_falls_back_to_H264()
    {
        var hevc = EditExporter.Encoders("h264", 1920, "hevc").ToList();
        Assert.Equal("hevc_nvenc", hevc[0], "chosen");
        Assert.True(hevc.Contains("h264_nvenc"), "H.264 is still there when the card has no HEVC");
    }

    [Test]
    public static void Only_a_trim_alone_counts_as_a_plain_trim()
    {
        var clip = EditProject.For("a.mp4", 10);
        var trim = clip with { Kept = [new ClipSpan(2, 8)] };
        Assert.Equal(new ClipSpan(2, 8), trim.PlainTrim, "a trim");
        Assert.Equal(new ClipSpan(0, 10), clip.PlainTrim, "no change is still one plain part");
        Assert.True((trim with { Kept = [new ClipSpan(1, 2), new ClipSpan(4, 5)] }).PlainTrim == null, "a part cut out of the middle");
        Assert.True((trim with { Kept = [new ClipSpan(2, 8, 2)] }).PlainTrim == null, "a speed");
        Assert.True((trim with { Look = ColourLook.Vivid }).PlainTrim == null, "a look");
        Assert.True((trim with { Sound = new SoundLevels(0.5) }).PlainTrim == null, "a sound level");
        Assert.True((trim with { Items = [new BlurItem(Guid.NewGuid(), 2, 3, new System.Windows.Rect(0, 0, 1, 1))] }).PlainTrim == null, "an item");
    }

    [Test]
    public static void A_copied_trim_keeps_every_track_with_its_name()
    {
        TestFfmpeg.Load();
        string dir = Folder(), source = Path.Combine(Fixtures, "clip-h264-5tracks.mp4"), target = Path.Combine(dir, "out.mp4");
        try
        {
            var from = ClipTranscoder.Probe(source);
            var result = ClipCutter.Cut(source, target, 0, 2, null, CancellationToken.None, allTracks: true);
            var to = ClipTranscoder.Probe(result.Path);
            Assert.Equal(from.AudioStreams, to.AudioStreams, "tracks");
            Assert.Equal(string.Join("|", from.AudioNames ?? []), string.Join("|", to.AudioNames ?? []), "names");
            Assert.Equal("h264", to.VideoCodec, "copied");
            Assert.True(to.Duration is > 1.5 and <= 2.2, $"length {to.Duration}");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void Only_a_start_on_a_key_frame_can_be_copied_exactly()
    {
        TestFfmpeg.Load();
        string source = Path.Combine(Fixtures, "clip-h264.mp4");
        double fps = ClipTranscoder.Probe(source).Fps;
        Assert.True(ClipCutter.StartsOnKeyFrame(source, 0, fps), "the first picture");
        Assert.True(!ClipCutter.StartsOnKeyFrame(source, 3 / fps, fps), "a few pictures in");
        Assert.True(!ClipCutter.StartsOnKeyFrame("missing.mp4", 2, fps), "no file");
    }

    /// <summary>An HEVC edit, and a cut of one, are tagged hvc1 (what Apple's players open), never hev1.</summary>
    [Test]
    public static void HEVC_edits_and_cuts_are_tagged_hvc1()
    {
        TestFfmpeg.Load();
        string dir = Folder(), source = Path.Combine(Fixtures, "clip-h264.mp4"), hevc = Path.Combine(dir, "hevc.mp4"), cut = Path.Combine(dir, "cut.mp4");
        try
        {
            var info = ClipTranscoder.Probe(source);
            var graph = EditGraph.Build(EditProject.For(source, info.Duration), info.Width, info.Height, info.Fps, info.AudioStreams, new Dictionary<Guid, Overlay>(), TrackLayout.Of(info));
            var plan = EncoderPresets.Plan(VideoCodec.Hevc, QualityPreset.High, info.Width, info.Height, (int)Math.Round(info.Fps), 22, 40, nvencAvailable: true);
            var made = EditExporter.Export(source, hevc, graph, plan, null, CancellationToken.None, "hevc");
            if (!made.Encoder.StartsWith("hevc", StringComparison.Ordinal))
            {
                Assert.Skip($"this PC has no HEVC encoder, {made.Encoder} made the edit");
            }
            foreach (string path in new[] { made.Path, ClipCutter.Cut(made.Path, cut, 0, info.Duration / 2, null, CancellationToken.None).Path })
            {
                Assert.True(Holds(path, "hvc1"), $"{Path.GetFileName(path)} tagged hvc1");
                Assert.True(!Holds(path, "hev1"), $"{Path.GetFileName(path)} not hev1");
            }
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void Media_Foundation_formats_follow_the_graphics_cards()
    {
        foreach (string format in new[] { "hevc", "av1" })
        {
            var list = EditExporter.Encoders("h264", 1920, format).ToList();
            Assert.Equal($"{format}_nvenc,{format}_amf,{format}_mf,h264_nvenc", string.Join(",", list.Take(4)), format + ": Intel and others through Media Foundation, before H.264");
            Assert.True(!list.Any(e => e.EndsWith("_qsv", StringComparison.Ordinal)), "no QSV names (OBS's FFmpeg has none)");
        }
    }

    /// <summary>A Media Foundation export runs at a mean bitrate (half the plan's cap), not at an unset quality.</summary>
    [Test]
    public static void A_Media_Foundation_export_has_a_bitrate()
    {
        TestFfmpeg.Load();
        string dir = Folder(), source = Path.Combine(Fixtures, "clip-h264.mp4");
        try
        {
            var info = ClipTranscoder.Probe(source);
            var graph = EditGraph.Build(EditProject.For(source, info.Duration), info.Width, info.Height, info.Fps, info.AudioStreams, new Dictionary<Guid, Overlay>(), TrackLayout.Of(info));
            var plan = EncoderPresets.Plan(VideoCodec.H264, QualityPreset.High, info.Width, info.Height, (int)Math.Round(info.Fps), 22, 40, nvencAvailable: true);
            foreach (string encoder in new[] { "h264_mf", "hevc_mf" })
            {
                ShareResult made;
                try
                {
                    made = EditExporter.Export(source, Path.Combine(dir, encoder + ".mp4"), graph, plan, null, CancellationToken.None, encoders: [encoder]);
                }
                catch (ShareException e)
                {
                    Console.WriteLine($"  note: {encoder} does not open on this PC ({e.Message})");
                    continue;
                }
                var saved = ClipTranscoder.Probe(made.Path);
                Assert.Equal(encoder[..4], saved.VideoCodec, encoder + ": its codec");
                double mbps = made.Bytes * 8 / saved.Duration / 1e6, mean = plan.MaxBitrateKbps / 2000.0;
                Console.WriteLine($"  {encoder}: {mbps:0.00} Mb/s for a mean of {mean:0.00}");
                Assert.True(mbps > 0 && mbps < 2 * mean, $"{encoder}: within its bitrate ({mbps:0.00} Mb/s, mean {mean:0.00})");
            }
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void A_trim_alone_is_copied_in_the_clips_own_format()
    {
        foreach (string codec in new[] { "av1", "hevc", "h264" })
        {
            Assert.True(ExportRules.CopiesAsItIs(null, codec), codec + ": nothing asked");
            Assert.True(ExportRules.CopiesAsItIs(new ExportChoice("a", "f", codec), codec), codec + ": its own format");
        }
        Assert.True(!ExportRules.CopiesAsItIs(new ExportChoice("a", "f", "h264"), "av1"), "another format is written");
        Assert.True(!ExportRules.CopiesAsItIs(new ExportChoice("a", "f", "av1", Height: 720), "av1"), "a height");
        Assert.True(!ExportRules.CopiesAsItIs(new ExportChoice("a", "f", "av1", MaxMb: 20), "av1"), "a size");
        Assert.True(!ExportRules.CopiesAsItIs(new ExportChoice("a", "f", "av1", LastSeconds: 10), "av1"), "only its end");
        Assert.True(!ExportRules.CopiesAsItIs(new ExportChoice("a", "f", "gif"), "av1"), "a GIF");
        Assert.True(!ExportRules.CopiesAsItIs(null, "vp9"), "a codec Kairos does not write");
    }

    [Test]
    public static void A_trim_alone_opens_the_export_page_on_the_clips_format()
    {
        TestFfmpeg.Load();
        string source = Path.Combine(Fixtures, "clip-av1-2tracks.mp4");
        var info = ClipTranscoder.Probe(source);
        var vm = new Kairos.Ui.Edit.EditorViewModel(EditProject.For(source, info.Duration), false, Kairos.Ui.Edit.EditorMode.Library, 16.0 / 9, info.AudioStreams, null, null, info.Width, info.Fps);
        vm.Apply(vm.Project with { Kept = [new ClipSpan(0, info.Duration / 2)] });
        vm.PrepareExport();
        Assert.True(vm.ExportIsAv1, "a trim: the clip's own AV1");
        vm.Apply(vm.Project with { Look = ColourLook.Vivid });
        vm.PrepareExport();
        Assert.True(vm.ExportIsH264, "any other edit: H.264 first, as before");
    }

    [Test]
    public static void An_AV1_trim_is_a_copy()
    {
        TestFfmpeg.Load();
        string dir = Folder(), source = Path.Combine(Fixtures, "clip-av1-2tracks.mp4");
        try
        {
            var info = ClipTranscoder.Probe(source);
            Assert.True(ClipCutter.StartsOnKeyFrame(source, 0, info.Fps), "starts on its first key frame");
            var result = ClipCutter.Cut(source, Path.Combine(dir, "cut.mp4"), 0, info.Duration / 2, null, CancellationToken.None, allTracks: true);
            Assert.Equal("copy", result.Encoder, "no new encode");
            var cut = ClipTranscoder.Probe(result.Path);
            Assert.Equal("av1", cut.VideoCodec, "the same codec");
            Assert.Equal(info.AudioStreams, cut.AudioStreams, "every track");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
