using FFmpeg.AutoGen;
using Kairos.Engine;
using Kairos.Engine.Audio;
using Kairos.Engine.Edit;
using Kairos.Engine.Share;
using Kairos.Settings;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

/// <summary>Real exports of edits with the FFmpeg that OBS ships (fixtures only, never the user's clips).</summary>
public static unsafe class EditExportTests
{
    static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Share");
    static string Av1 => Path.Combine(Fixtures, "clip-av1-2tracks.mp4");
    static string H264 => Path.Combine(Fixtures, "clip-h264.mp4");
    /// <summary>
    /// A separate-sources clip: Mix, Game (440 Hz from 1 s), Discord (660 Hz before 1 s), Microphone (880 Hz from 1 s) and
    /// Other sounds (1100 Hz from 2 s), 3 seconds.
    /// </summary>
    static string Five => Path.Combine(Fixtures, "clip-h264-5tracks.mp4");

    static EncoderPlan Plan(MediaInfo info) =>
        EncoderPresets.Plan(VideoCodec.Av1, QualityPreset.High, info.Width, info.Height, (int)Math.Round(info.Fps), 22, 40, nvencAvailable: true);

    internal static ShareResult Export(string source, EditProject p, string target, IReadOnlyDictionary<Guid, Overlay>? pngs = null,
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var info = ClipTranscoder.Probe(source);
        var (width, height) = p.OutputSize(info.Width, info.Height); // the picture the edit is made on: a quarter turn swaps the clip's
        var graph = EditGraph.Build(p, width, height, info.Fps, info.AudioStreams, pngs ?? new Dictionary<Guid, Overlay>(),
            TrackLayout.Of(info));
        return EditExporter.Export(source, target, graph, Plan(info), progress, ct);
    }

    /// <summary>The loudest sample of a sound track between two moments, 0..1.</summary>
    static double Peak(string clip, int track, double from, double to)
    {
        using var playback = new ClipPlayback(clip, 64, 36, track);
        playback.Seek(from);
        int peak = 0;
        while (playback.NextSound() && playback.SoundTime < to)
        {
            var bytes = playback.Sound;
            for (int i = 0; i + 1 < bytes.Length; i += 2)
                peak = Math.Max(peak, Math.Abs((int)(short)(bytes[i] | bytes[i + 1] << 8)));
        }
        return peak / 32768.0;
    }

    [Test]
    public static void An_edit_keeps_the_clips_own_tracks_with_their_names()
    {
        TestFfmpeg.Load();
        string dir = Folder();
        var info = ClipTranscoder.Probe(Five);
        Assert.Equal("Mix,Game,Discord,Microphone,Other sounds", string.Join(",", TrackLayout.Of(info).Labels), "the fixture's names");
        var p = EditProject.For(Five, info.Duration) with { Sound = new SoundLevels { Tracks = default(TrackLevels).WithMuted(1, true) } };
        string saved = Export(Five, p, Path.Combine(dir, "five.mp4")).Path;
        Assert.Equal(5, ClipTranscoder.Probe(saved).AudioStreams, "the mix and the four tracks");
        Assert.Equal("Mix,Game,Discord,Microphone,Other sounds", string.Join(",", TrackLayout.Of(ClipTranscoder.Probe(saved)).Labels), "saved with their names");
        Assert.True(Peak(saved, 0, 0.1, 0.9) < 0.01, "Discord muted: the mix is silent while only Discord spoke");
        Assert.True(Peak(saved, 2, 0.1, 0.9) < 0.01, "and its own track");
        Assert.True(Peak(saved, 1, 1.2, 2.5) > 0.1, "the game plays");
        Assert.True(Peak(saved, 0, 1.2, 2.5) > 0.1, "in the mix too");
        Assert.True(Peak(Five, 0, 0.1, 0.9) > 0.1, "(the clip's mix has Discord there)");
    }

    [Test]
    public static void Cutting_shortens_the_clip()
    {
        TestFfmpeg.Load();
        string dir = Folder();
        var info = ClipTranscoder.Probe(Av1);
        var p = EditProject.For(Av1, info.Duration).SplitAt(1.5).SplitAt(3).DeleteSegmentAt(2);
        var result = Export(Av1, p, Path.Combine(dir, "cut.mp4"));
        var output = ClipTranscoder.Probe(result.Path);
        Assert.Near(info.Duration - 1.5, output.Duration, 0.15, "the middle is gone");
        Assert.Equal(1, output.AudioStreams, "one sound track: the mix");
        Assert.True(output.Width == info.Width && output.Height == info.Height, "same size");
    }

    /// <summary>
    /// Saving a short part of a long clip reads only that part: the export jumps to the first kept moment, stops soon
    /// after the last, and its progress runs over the part (a 10-second end of a 5-minute clip took over a minute).
    /// </summary>
    [Test]
    public static void Saving_a_short_part_reads_only_that_part()
    {
        TestFfmpeg.Load();
        string dir = Folder();
        foreach (string source in new[] { H264, Av1 })
        {
            var info = ClipTranscoder.Probe(source);
            int total = (int)Math.Round(info.Duration * info.Fps);
            string name = Path.GetFileNameWithoutExtension(source);

            var first = EditProject.For(source, info.Duration) with { Kept = [new ClipSpan(0, 1)] };
            var start = Export(source, first, Path.Combine(dir, name + "-first.mp4"));
            Assert.Near(1, ClipTranscoder.Probe(start.Path).Duration, 0.1, $"{name}: the first second");
            Assert.True(EditExporter.LastDecodedFrames < total * 0.6,
                $"{name}: reading stops after the part ({EditExporter.LastDecodedFrames} of {total} pictures decoded)");

            var values = new List<double>();
            var last = EditProject.For(source, info.Duration) with { Kept = [new ClipSpan(info.Duration - 1, info.Duration)] };
            var end = Export(source, last, Path.Combine(dir, name + "-last.mp4"), progress: new InlineProgress(values.Add));
            Assert.Near(1, ClipTranscoder.Probe(end.Path).Duration, 0.1, $"{name}: the last second");
            // From a keyframe 2 s before the part (so its sound is all there): on a 6-second fixture, under 80%.
            Assert.True(EditExporter.LastDecodedFrames < total * 0.8,
                $"{name}: reading starts near the part ({EditExporter.LastDecodedFrames} of {total} pictures decoded)");
            Assert.True(values.Count > 2 && values[0] < 0.3,
                $"{name}: progress runs over the part, from 0 ({string.Join(", ", values.Select(v => v.ToString("0.00")))})");
        }
    }

    /// <summary>
    /// NVENC on the decoder's D3D11 device (no second, CUDA, context: about a quarter of a gigabyte less while saving)
    /// writes exactly the same file as before.
    /// </summary>
    [Test]
    public static void The_encoder_on_the_decoders_device_writes_the_same_file()
    {
        TestFfmpeg.Load();
        string dir = Folder();
        var info = ClipTranscoder.Probe(Av1);
        var p = EditProject.For(Av1, info.Duration).SplitAt(2) with { Look = ColourLook.Vivid, LookStrength = 1 };
        string shared, own;
        try
        {
            ClipTranscoder.UseDecoderDevice = true;
            shared = Export(Av1, p, Path.Combine(dir, "shared.mp4")).Path;
            ClipTranscoder.UseDecoderDevice = false;
            own = Export(Av1, p, Path.Combine(dir, "own.mp4")).Path;
        }
        finally
        {
            ClipTranscoder.UseDecoderDevice = true;
        }
        Assert.True(File.ReadAllBytes(shared).SequenceEqual(File.ReadAllBytes(own)), "byte for byte the same edit");
    }

    [Test]
    public static void Double_speed_halves_it()
    {
        TestFfmpeg.Load();
        string dir = Folder();
        var info = ClipTranscoder.Probe(Av1);
        var p = EditProject.For(Av1, info.Duration).SetSpeed(0, info.Duration, 2);
        var output = ClipTranscoder.Probe(Export(Av1, p, Path.Combine(dir, "fast.mp4")).Path);
        Assert.Near(info.Duration / 2, output.Duration, 0.15, "half as long");
        Assert.Near(info.Fps, output.Fps, 1, "same frame rate");
    }

    [Test]
    public static void A_text_item_is_in_the_picture()
    {
        TestFfmpeg.Load();
        string dir = Folder();
        var info = ClipTranscoder.Probe(Av1);
        var text = new TextItem(Guid.NewGuid(), 0, info.Duration, "WWWW", new System.Windows.Rect(0.05, 0.05, 0.6, 0.3), "#FFFFFF", 0.25, TextEffect.Plain);
        Overlay? png = null;
        var sta = new Thread(() => png = ItemRenderer.RenderPng(text, info.Width, info.Height, dir));
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();
        var result = Export(Av1, EditProject.For(Av1, info.Duration).With(text), Path.Combine(dir, "text.mp4"),
            new Dictionary<Guid, Overlay> { [text.Id] = png! });
        double before = Brightness(Av1), after = Brightness(result.Path);
        Assert.True(after > before + 20, $"white text in the top-left: {before:0} -> {after:0}");
    }

    /// <summary>
    /// Blur boxes of any size save (a gamertag or one chat line is small), at the picture's edge too, and the blurred area
    /// keeps its colours (the decoded picture may be NV12).
    /// </summary>
    [Test]
    public static void Small_blur_boxes_save_blurred_in_their_colours()
    {
        TestFfmpeg.Load();
        string dir = Folder();
        var info = ClipTranscoder.Probe(H264);
        var small = new BlurItem(Guid.NewGuid(), 0, info.Duration, new System.Windows.Rect(0.30, 0.40, 0.04, 0.04));
        var edge = new BlurItem(Guid.NewGuid(), 0, info.Duration, new System.Windows.Rect(0.97, 0.0, 0.03, 0.2));
        var big = new BlurItem(Guid.NewGuid(), 0, info.Duration, new System.Windows.Rect(0.45, 0.25, 0.3, 0.5));
        var result = Export(H264, EditProject.For(H264, info.Duration).With(small).With(edge).With(big), Path.Combine(dir, "blur.mp4"));
        var before = Frame(H264);
        var after = Frame(result.Path);
        var box = new System.Windows.Int32Rect((int)(before.Width * 0.47), (int)(before.Height * 0.3), (int)(before.Width * 0.26), (int)(before.Height * 0.4));
        double sharpBefore = Sharpness(before, box), sharpAfter = Sharpness(after, box);
        Assert.True(sharpAfter < sharpBefore * 0.6, $"blurred: edges {sharpBefore:0.0} -> {sharpAfter:0.0}");
        var (b0, g0, r0) = Mean(before, box);
        var (b1, g1, r1) = Mean(after, box);
        Assert.True(Math.Abs(b0 - b1) < 14 && Math.Abs(g0 - g1) < 14 && Math.Abs(r0 - r1) < 14,
            $"same colours: {r0:0},{g0:0},{b0:0} -> {r1:0},{g1:0},{b1:0}");
    }

    /// <summary>A part's own look is on only in that part (FFmpeg switches it on and off with its time).</summary>
    [Test]
    public static void A_part_look_colours_only_that_part()
    {
        TestFfmpeg.Load();
        string dir = Folder();
        var info = ClipTranscoder.Probe(H264);
        double half = info.Duration / 2;
        var p = EditProject.For(H264, info.Duration).SplitAt(half).WithParts([1], k => k with { Look = ColourLook.Mono });
        var result = Export(H264, p, Path.Combine(dir, "look.mp4"));
        using var grabber = new FrameGrabber(result.Path);
        var early = grabber.Grab(half * 0.4, 320, exact: true)!;
        var late = grabber.Grab(half + (info.Duration - half) * 0.6, 320, exact: true)!;
        Assert.True(Colourful(early) > 40, $"the first part keeps its colours ({Colourful(early):0})");
        Assert.True(Colourful(late) < 8, $"the second is black and white ({Colourful(late):0})");
    }

    /// <summary>How far a picture's pixels are from grey, on average (0 for black and white).</summary>
    static double Colourful(GrabbedFrame f)
    {
        double sum = 0;
        for (int i = 0; i < f.Bgra.Length; i += 4)
            sum += Math.Max(f.Bgra[i], Math.Max(f.Bgra[i + 1], f.Bgra[i + 2])) - Math.Min(f.Bgra[i], Math.Min(f.Bgra[i + 1], f.Bgra[i + 2]));
        return sum / (f.Bgra.Length / 4);
    }

    static GrabbedFrame Frame(string clip)
    {
        using var grabber = new FrameGrabber(clip);
        return grabber.Grab(1.0, ClipTranscoder.Probe(clip).Width, exact: true)!;
    }

    /// <summary>How much neighbouring pixels differ across the box, squared (a softened edge spreads its step thin).</summary>
    static double Sharpness(GrabbedFrame f, System.Windows.Int32Rect box)
    {
        double sum = 0;
        int count = 0;
        for (int y = box.Y; y < box.Y + box.Height; y++)
            for (int x = box.X; x < box.X + box.Width - 1; x++)
            {
                int i = (y * f.Width + x) * 4;
                for (int c = 0; c < 3; c++)
                    sum += Math.Pow(f.Bgra[i + c] - f.Bgra[i + 4 + c], 2);
                count++;
            }
        return sum / count;
    }

    static (double B, double G, double R) Mean(GrabbedFrame f, System.Windows.Int32Rect box)
    {
        double b = 0, g = 0, r = 0;
        int count = 0;
        for (int y = box.Y; y < box.Y + box.Height; y++)
            for (int x = box.X; x < box.X + box.Width; x++)
            {
                int i = (y * f.Width + x) * 4;
                b += f.Bgra[i];
                g += f.Bgra[i + 1];
                r += f.Bgra[i + 2];
                count++;
            }
        return (b / count, g / count, r / count);
    }

    /// <summary>Auto captions on a talkative clip: many text items in one export, each a small picture.</summary>
    [Test]
    public static void Fifty_caption_items_export()
    {
        TestFfmpeg.Load();
        string dir = Folder();
        var info = ClipTranscoder.Probe(H264);
        var p = EditProject.For(H264, info.Duration);
        double step = info.Duration / 50;
        var items = Enumerable.Range(0, 50).Select(i => new TextItem(Guid.NewGuid(), i * step, (i + 1) * step, $"line {i} of what was said",
            new System.Windows.Rect(0.2, 0.8, 0.6, 0.1), "#FFFFFF", 0.05, TextEffect.Box)).ToList();
        foreach (var item in items)
            p = p.With(item);
        var pngs = new Dictionary<Guid, Overlay>();
        var sta = new Thread(() =>
        {
            foreach (var item in items)
                pngs[item.Id] = ItemRenderer.RenderPng(item, info.Width, info.Height, dir);
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();
        long pictures = pngs.Values.Sum(o => new FileInfo(o.Path).Length);
        var result = Export(H264, p, Path.Combine(dir, "captions.mp4"), pngs);
        var output = ClipTranscoder.Probe(result.Path);
        Assert.Near(info.Duration, output.Duration, 0.15, "the whole clip");
        Assert.True(pngs.Values.All(o => o.Y >= info.Height * 0.75), "each laid at the bottom");
        Console.WriteLine($"  50 captions: pictures {pictures / 1024} KB in all");
    }

    /// <summary>
    /// While a save runs, all of the window's process runs below normal (FFmpeg's own decode, filter and encode threads
    /// too, not only the thread that started it), so a game in front keeps its CPU; it is back to normal afterwards.
    /// </summary>
    [Test]
    public static void A_save_runs_below_normal_priority()
    {
        TestFfmpeg.Load();
        string dir = Folder();
        var info = ClipTranscoder.Probe(H264);
        var self = System.Diagnostics.Process.GetCurrentProcess();
        var before = self.PriorityClass;
        var seen = new List<System.Diagnostics.ProcessPriorityClass>();
        var progress = new InlineProgress(_ =>
        {
            self.Refresh();
            seen.Add(self.PriorityClass);
        });
        Export(H264, EditProject.For(H264, info.Duration).SplitAt(1).DeleteSegmentAt(0.5), Path.Combine(dir, "low.mp4"), progress: progress);
        self.Refresh();
        Assert.True(seen.Count > 0 && seen.All(p => p == System.Diagnostics.ProcessPriorityClass.BelowNormal),
            "below normal while saving: " + string.Join(",", seen.Distinct()));
        Assert.Equal(before, self.PriorityClass, "back as it was");
    }


    /// <summary>Mean brightness of the top-left area (where the test's text sits) at one second.</summary>
    static double Brightness(string clip)
    {
        using var grabber = new FrameGrabber(clip);
        var frame = grabber.Grab(1.0, 320, exact: true)!;
        double sum = 0;
        int count = 0;
        for (int y = (int)(frame.Height * 0.1); y < frame.Height * 0.3; y++)
            for (int x = (int)(frame.Width * 0.1); x < frame.Width * 0.6; x++)
            {
                int i = (y * frame.Width + x) * 4;
                sum += (frame.Bgra[i] + frame.Bgra[i + 1] + frame.Bgra[i + 2]) / 3.0;
                count++;
            }
        return sum / count;
    }

    [Test]
    public static void Cancelling_leaves_nothing()
    {
        TestFfmpeg.Load();
        string dir = Folder();
        var info = ClipTranscoder.Probe(Av1);
        using var cts = new CancellationTokenSource();
        bool cancelled = false;
        try
        {
            Export(Av1, EditProject.For(Av1, info.Duration).SetSpeed(0, 1, 0.5), Path.Combine(dir, "never.mp4"),
                progress: new SyncProgress(_ => cts.Cancel()), ct: cts.Token);
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        Assert.True(cancelled, "stopped");
        Assert.Equal(0, Directory.GetFiles(dir).Length, "no file and no part file left");
    }

    /// <summary>A one-track clip (not Kairos's) comes out whole, with its one track.</summary>
    [Test]
    public static void A_one_track_clip_exports()
    {
        TestFfmpeg.Load();
        string dir = Folder();
        var info = ClipTranscoder.Probe(H264);
        var p = EditProject.For(H264, info.Duration).SplitAt(2) with { Sound = new SoundLevels(All: 0.5) };
        var output = ClipTranscoder.Probe(Export(H264, p, Path.Combine(dir, "one.mp4")).Path);
        Assert.Near(info.Duration, output.Duration, 0.15, "whole clip");
        Assert.Equal(1, output.AudioStreams, "one track");
    }

    /// <summary>
    /// An edited Kairos clip keeps the clip's layout (track 1 the mix, 2 the game, 3 the mic), each cut and set like the
    /// mix, so it can be edited again with game and mic apart (it used to come out with the mix only).
    /// </summary>
    [Test]
    public static void Game_and_mic_tracks_are_mixed_and_kept_apart()
    {
        TestFfmpeg.Load();
        string dir = Folder();
        string threeTracks = ThreeTracks(Av1, Path.Combine(dir, "three.mp4"));
        var info = ClipTranscoder.Probe(threeTracks);
        Assert.Equal(3, info.AudioStreams, "fixture: mix, game, mic");
        var p = EditProject.For(threeTracks, info.Duration).SplitAt(2).SplitAt(4).DeleteSegmentAt(3)
            with { Sound = Sounds.Clip(game: 0.6, micMuted: true) };
        string path = Export(threeTracks, p, Path.Combine(dir, "mixed.mp4")).Path;
        var output = ClipTranscoder.Probe(path);
        Assert.Equal(3, output.AudioStreams, "mix, game and mic, like the clip");
        Assert.Near(info.Duration - 2, output.Duration, 0.15, "the middle is cut from every track");
        var tracks = Enumerable.Range(0, 3).Select(i => Kairos.Engine.Captions.TrackAudio.Read(path, i, null, default).Samples).ToList();
        float Peak(int i) => tracks[i].Length == 0 ? 0 : tracks[i].Max(Math.Abs);
        Assert.True(Peak(0) > 0.01, $"the mix sounds ({Peak(0):0.000})");
        Assert.True(Peak(1) > 0.01, $"the game track sounds ({Peak(1):0.000})");
        Assert.True(Peak(2) < 0.002, $"the muted mic track is silent ({Peak(2):0.0000})");
        foreach (var t in tracks)
            Assert.Near(output.Duration, t.Length / 16000.0, 0.15, "every track as long as the picture");
    }

    /// <summary>A copy of a two-track clip with its second track again as a third (Kairos's mix, game, mic layout).</summary>
    static string ThreeTracks(string source, string target)
    {
        AVFormatContext* input = null;
        ffmpeg.avformat_open_input(&input, source, null, null);
        ffmpeg.avformat_find_stream_info(input, null);
        AVFormatContext* output = null;
        ffmpeg.avformat_alloc_output_context2(&output, null, "mp4", target);
        var map = new List<(int From, int To)>();
        int lastAudio = -1;
        for (int i = 0; i < input->nb_streams; i++)
        {
            AVStream* s = ffmpeg.avformat_new_stream(output, null);
            ffmpeg.avcodec_parameters_copy(s->codecpar, input->streams[i]->codecpar);
            s->codecpar->codec_tag = 0;
            s->time_base = input->streams[i]->time_base;
            map.Add((i, s->index));
            if (input->streams[i]->codecpar->codec_type == AVMediaType.AVMEDIA_TYPE_AUDIO)
                lastAudio = i;
        }
        AVStream* extra = ffmpeg.avformat_new_stream(output, null);
        ffmpeg.avcodec_parameters_copy(extra->codecpar, input->streams[lastAudio]->codecpar);
        extra->codecpar->codec_tag = 0;
        extra->time_base = input->streams[lastAudio]->time_base;
        ffmpeg.avio_open(&output->pb, target, ffmpeg.AVIO_FLAG_WRITE);
        ffmpeg.avformat_write_header(output, null);
        AVPacket* packet = ffmpeg.av_packet_alloc();
        while (ffmpeg.av_read_frame(input, packet) >= 0)
        {
            int from = packet->stream_index;
            if (from == lastAudio)
            {
                AVPacket* copy = ffmpeg.av_packet_clone(packet);
                copy->stream_index = extra->index;
                copy->pos = -1;
                ffmpeg.av_packet_rescale_ts(copy, input->streams[from]->time_base, extra->time_base);
                ffmpeg.av_interleaved_write_frame(output, copy);
                ffmpeg.av_packet_free(&copy);
            }
            packet->stream_index = map[from].To;
            packet->pos = -1;
            ffmpeg.av_packet_rescale_ts(packet, input->streams[from]->time_base, output->streams[map[from].To]->time_base);
            ffmpeg.av_interleaved_write_frame(output, packet);
            ffmpeg.av_packet_unref(packet);
        }
        ffmpeg.av_write_trailer(output);
        ffmpeg.av_packet_free(&packet);
        ffmpeg.avio_closep(&output->pb);
        ffmpeg.avformat_free_context(output);
        ffmpeg.avformat_close_input(&input);
        return target;
    }

    /// <summary>How many pictures a clip's video holds.</summary>
    static int Pictures(string clip)
    {
        AVFormatContext* input = null;
        ClipTranscoder.Check(ffmpeg.avformat_open_input(&input, clip, null, null), "open");
        ffmpeg.avformat_find_stream_info(input, null);
        AVPacket* packet = ffmpeg.av_packet_alloc();
        int count = 0;
        while (ffmpeg.av_read_frame(input, packet) >= 0)
        {
            if (input->streams[packet->stream_index]->codecpar->codec_type == AVMediaType.AVMEDIA_TYPE_VIDEO)
                count++;
            ffmpeg.av_packet_unref(packet);
        }
        ffmpeg.av_packet_free(&packet);
        ffmpeg.avformat_close_input(&input);
        return count;
    }

    /// <summary>
    /// Effects in a real save: a flash lights only its own time, and a glitch's timed commands and a motion blur's held-back
    /// pictures (right up to the clip's end) cost the clip none of its pictures.
    /// </summary>
    [Test]
    public static void Effects_are_saved_in_their_time_and_the_clip_keeps_every_picture()
    {
        TestFfmpeg.Load();
        string dir = Folder();
        var info = ClipTranscoder.Probe(H264);
        double d = info.Duration;
        var plain = EditProject.For(H264, d);
        var p = plain.With(new EffectItem(Guid.NewGuid(), d * 0.2, d * 0.4, EffectKind.Flash, 2))
            .With(new EffectItem(Guid.NewGuid(), d * 0.5, d * 0.7, EffectKind.Glitch))
            .With(new EffectItem(Guid.NewGuid(), d * 0.75, d, EffectKind.MotionBlur));
        var before = Export(H264, plain, Path.Combine(dir, "plain.mp4"));
        var after = Export(H264, p, Path.Combine(dir, "effects.mp4"));
        Assert.Equal(Pictures(before.Path), Pictures(after.Path), "as many pictures as the plain save");
        using var was = new FrameGrabber(before.Path);
        using var now = new FrameGrabber(after.Path);
        static double Light(FrameGrabber grabber, double at)
        {
            var f = grabber.Grab(at, 320, exact: true)!;
            var (b, g, r) = Mean(f, new System.Windows.Int32Rect(0, 0, f.Width, f.Height));
            return (b + g + r) / 3;
        }
        Assert.Near(Light(was, d * 0.1), Light(now, d * 0.1), 3, "before the flash: the clip's own picture");
        Assert.True(Light(now, d * 0.22) > Light(was, d * 0.22) + 40, $"in the flash: lit ({Light(was, d * 0.22):0} to {Light(now, d * 0.22):0})");
        Assert.Near(Light(was, d * 0.45), Light(now, d * 0.45), 3, "after it: the clip's own picture again");
    }

    /// <summary>Reports on the exporting thread (Progress&lt;T&gt; would post to another thread, too late to cancel).</summary>
    sealed class SyncProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }

    [Test]
    public static void A_zoomed_part_shows_its_area_at_the_clips_size()
    {
        TestFfmpeg.Load();
        string dir = Folder();
        var info = ClipTranscoder.Probe(H264);
        var p = EditProject.For(H264, info.Duration).SplitAt(2).SplitAt(4)
            .WithParts([1], k => k with { Zoom = new System.Windows.Rect(0, 0, 0.5, 0.5) });
        var result = Export(H264, p, Path.Combine(dir, "zoom.mp4"));
        var o = ClipTranscoder.Probe(result.Path);
        Assert.Equal((info.Width, info.Height), (o.Width, o.Height), "the clip's size");
        using var output = new FrameGrabber(result.Path);
        using var source = new FrameGrabber(H264);
        var zoomed = output.Grab(3.0, info.Width / 2, exact: true)!;
        var whole = source.Grab(3.0, info.Width / 2, exact: true)!;
        var big = source.Grab(3.0, info.Width, exact: true)!;
        // The source's top-left quarter at full size is the zoomed picture at half size.
        var quarter = new byte[zoomed.Bgra.Length];
        int row = zoomed.Width * 4;
        for (int y = 0; y < zoomed.Height; y++)
            Array.Copy(big.Bgra, y * big.Width * 4, quarter, y * row, row);
        double toQuarter = Difference(zoomed.Bgra, quarter), toWhole = Difference(zoomed.Bgra, whole.Bgra);
        Assert.True(toQuarter < toWhole / 2, $"zoomed into the quarter ({toQuarter:0.0} vs {toWhole:0.0})");
        var before = output.Grab(1.0, info.Width / 2, exact: true)!;
        Assert.True(Difference(before.Bgra, source.Grab(1.0, info.Width / 2, exact: true)!.Bgra) < 12, "the part before is not zoomed");
    }

    static double Difference(byte[] a, byte[] b)
    {
        long sum = 0;
        int n = Math.Min(a.Length, b.Length);
        for (int i = 0; i < n; i++)
            sum += Math.Abs(a[i] - b[i]);
        return (double)sum / n;
    }

    [Test]
    public static void A_vertical_clip_exports_vertical()
    {
        // The camera's 9:16 layout saves clips like this one.
        TestFfmpeg.Load();
        string vertical = Path.Combine(Fixtures, "clip-vertical.mp4");
        var info = ClipTranscoder.Probe(vertical);
        var p = EditProject.For(vertical, info.Duration).SplitAt(1).WithParts([1], k => k with { Zoom = new System.Windows.Rect(0, 0, 0.5, 0.5) });
        var result = Export(vertical, p, Path.Combine(Folder(), "vertical.mp4"));
        var o = ClipTranscoder.Probe(result.Path);
        Assert.Equal((360, 640), (o.Width, o.Height), "still 9:16, zoomed part and all");
    }

    /// <summary>
    /// Every track of a clip at 200 %, and its part at 200 % of that, went past full scale and was clipped: every sound
    /// output now ends with the -1 dBFS limiter.
    /// </summary>
    [Test]
    public static void A_loud_edit_never_passes_minus_one_dbfs()
    {
        TestFfmpeg.Load();
        var info = ClipTranscoder.Probe(Five);
        double source = Peak(Five, 0, 0, info.Duration);
        Assert.True(source * 4 > 1.2, $"(the fixture's mix at 400 % passes full scale: it peaks at {source:0.000})");
        var loud = Enumerable.Range(0, TrackLevels.Count).Aggregate(default(TrackLevels), (levels, track) => levels.With(track, ClipSpan.MaxLevel));
        var p = EditProject.For(Five, info.Duration) with
        {
            Kept = [new ClipSpan(0, info.Duration) { Levels = loud }],
            Sound = new SoundLevels { Tracks = loud },
        };
        string saved = Export(Five, p, Path.Combine(Folder(), "loud.mp4")).Path;
        double peak = Peak(saved, 0, 0, info.Duration);
        Assert.True(peak <= 0.95, $"the mix held near -1 dBFS, not clipped ({peak:0.000})");
        Assert.True(peak > 0.5, $"and still loud ({peak:0.000})");
    }

    static void WhitePng(string path, int side)
    {
        var white = System.Windows.Media.Imaging.BitmapSource.Create(side, side, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null,
            Enumerable.Repeat((byte)255, side * side * 4).ToArray(), side * 4);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(white));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    [Test]
    public static void A_frozen_zoom_shows_the_area_in_the_saved_clip()
    {
        TestFfmpeg.Load();
        string dir = Folder();
        var info = ClipTranscoder.Probe(H264);
        var frozen = EditProject.For(H264, info.Duration).FreezeAt(1, 2, 2 / info.Fps);
        int still = frozen.Kept.ToList().FindIndex(k => k.Hold > 0);
        // A white square drawn at the top-left over everything: it keeps its size while the picture under it zooms.
        int side = info.Height / 8 & ~1;
        string png = Path.Combine(dir, "mark.png");
        WhitePng(png, side);
        var mark = new TextItem(Guid.NewGuid(), 0, info.Duration, "mark", new System.Windows.Rect(0, 0, 0.1, 0.1), "#FFFFFF", 0.1, TextEffect.Plain);
        var p = frozen.WithParts([still], k => k with { Zoom = new System.Windows.Rect(0, 0, 0.5, 0.5) }).With(mark);
        var result = Export(H264, p, Path.Combine(dir, "frozen.mp4"), new Dictionary<Guid, Overlay> { [mark.Id] = new Overlay(png, 0, 0) });
        Assert.True(Math.Abs(ClipTranscoder.Probe(result.Path).Duration - p.OutputDuration) < 0.25, $"as long as the edit ({ClipTranscoder.Probe(result.Path).Duration} / {p.OutputDuration})");
        using var output = new FrameGrabber(result.Path);
        using var source = new FrameGrabber(H264);
        double held = p.Kept[still].Start;
        var zoomed = output.Grab(2.0, info.Width / 2, exact: true)!; // a second into the still
        var whole = source.Grab(held, info.Width / 2, exact: true)!;
        var big = source.Grab(held, info.Width, exact: true)!;
        // The still's top-left quarter at full size is the picture a second into it, at half size.
        var quarter = new byte[zoomed.Bgra.Length];
        int row = zoomed.Width * 4;
        for (int y = 0; y < zoomed.Height; y++)
            Array.Copy(big.Bgra, y * big.Width * 4, quarter, y * row, row);
        double toQuarter = Difference(zoomed.Bgra, quarter), toWhole = Difference(zoomed.Bgra, whole.Bgra);
        Assert.True(toQuarter < toWhole / 2, $"zoomed into the quarter while it holds ({toQuarter:0.0} vs {toWhole:0.0})");
        // At half size the square is side/2 across: white in its middle, and the picture just past it (a zoomed square would cover that).
        int inside = (side / 4 * zoomed.Width + side / 4) * 4, past = (side * 3 / 4 * zoomed.Width + side * 3 / 4) * 4;
        Assert.True(zoomed.Bgra[inside + 1] > 235, $"the square is there ({zoomed.Bgra[inside + 1]})");
        Assert.True(Math.Abs(zoomed.Bgra[past + 1] - quarter[past + 1]) < 40, $"and its own size ({zoomed.Bgra[past + 1]} vs {quarter[past + 1]})");
        var start = output.Grab(1.02, info.Width / 2, exact: true)!;
        Assert.True(Difference(start.Bgra, whole.Bgra) < Difference(start.Bgra, quarter) , "it starts on the whole picture and eases in");
    }

    /// <summary>A track's samples (interleaved stereo, -1..1) whose times fall between two moments.</summary>
    internal static List<double> Samples(string clip, int track, double from, double to)
    {
        using var playback = new ClipPlayback(clip, 64, 36, track);
        playback.Seek(Math.Max(0, from - 0.2));
        var samples = new List<double>();
        while (playback.NextSound() && playback.SoundTime < to)
        {
            var pcm = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(playback.Sound);
            for (int i = 0; i < pcm.Length; i++)
                if (playback.SoundTime + i / 2 / (double)ClipPlayback.SampleRate is var t && t >= from && t < to)
                    samples.Add(pcm[i] / 32768.0);
        }
        return samples;
    }

    /// <summary>
    /// A cut through a steady tone eases the sound out and in (a hard edge in the waveform is heard as a click): the game's
    /// 440 Hz is cut near its crest on one side and its trough on the other, so a hard join would jump nearly twice its height
    /// in one sample.
    /// </summary>
    [Test]
    public static void No_click_at_a_cut()
    {
        TestFfmpeg.Load();
        string dir = Folder();
        var info = ClipTranscoder.Probe(Five);
        int game = TrackLayout.Of(info).Roles.ToList().IndexOf(TrackRole.Game);
        var p = EditProject.For(Five, info.Duration).SplitAt(1.2006).SplitAt(1.7336).DeleteSegmentAt(1.4);
        string saved = Export(Five, p, Path.Combine(dir, "cut.mp4")).Path;
        var around = Samples(saved, game, 1.12, 1.28);
        double height = around.Max(Math.Abs), step = 0;
        for (int i = 2; i < around.Count; i++)
            step = Math.Max(step, Math.Abs(around[i] - around[i - 2])); // the same channel's previous sample
        Assert.True(height > 0.05, "the tone is there: " + height);
        Assert.True(step < 0.2 * height, $"no jump at the join ({step:0.000} of {height:0.000})");
    }

    /// <summary>Three seconds from far apart in a long clip: the gaps between them are jumped over, not read.</summary>
    [Test]
    public static void Saving_far_apart_parts_reads_only_them()
    {
        TestFfmpeg.Load();
        string dir = Folder(), clip = LongClip.Of(H264, 60);
        var info = ClipTranscoder.Probe(clip);
        int total = (int)Math.Round(info.Duration * info.Fps);
        var p = EditProject.For(clip, info.Duration) with { Kept = [new ClipSpan(0, 1), new ClipSpan(29, 30), new ClipSpan(58, 59)] };
        var result = Export(clip, p, Path.Combine(dir, "apart.mp4"));
        Assert.Near(3, ClipTranscoder.Probe(result.Path).Duration, 0.15, "three seconds");
        Assert.True(EditExporter.LastDecodedFrames < total * 0.35, $"only around the parts ({EditExporter.LastDecodedFrames} of {total} pictures decoded)");
        Assert.True(EditExporter.LastSeeks >= 2, "both gaps jumped over: " + EditExporter.LastSeeks);
        using var output = new FrameGrabber(result.Path);
        using var source = new FrameGrabber(clip);
        double difference = Difference(output.Grab(1.0, 160, exact: true)!.Bgra, source.Grab(29.0, 160, exact: true)!.Bgra);
        Assert.True(difference < 6, $"the second part is the clip's 29th second ({difference:0.0})");
    }

    [Test]
    public static void Pictures_outside_the_parts_are_never_filtered()
    {
        TestFfmpeg.Load();
        var info = ClipTranscoder.Probe(H264);
        var p = EditProject.For(H264, info.Duration) with { Kept = [new ClipSpan(0, 1), new ClipSpan(3, 4)] };
        Export(H264, p, Path.Combine(Folder(), "parts.mp4"));
        double kept = 2 * info.Fps;
        Assert.True(EditExporter.LastFramesFiltered <= kept + 8, $"only the parts' pictures ({EditExporter.LastFramesFiltered} for {kept:0} kept)");
        Assert.True(EditExporter.LastDecodedFrames > EditExporter.LastFramesFiltered, "the ones between were decoded and dropped");
    }

    [Test]
    public static void A_size_target_is_written_in_one_pass_within_its_size()
    {
        TestFfmpeg.Load();
        var info = ClipTranscoder.Probe(Five);
        var graph = EditGraph.Build(EditProject.For(Five, info.Duration).SplitAt(1.5), info.Width, info.Height, info.Fps, info.AudioStreams,
            new Dictionary<Guid, Overlay>(), TrackLayout.Of(info)).MixOnly();
        var size = new SizeTarget(2_000_000, 128_000, 10_000_000);
        var result = EditExporter.Export(Five, Path.Combine(Folder(), "ten.mp4"), graph, Plan(info), null, CancellationToken.None, "av1", size);
        var saved = ClipTranscoder.Probe(result.Path);
        Assert.True(result.Bytes <= size.MaxBytes, "within its size: " + result.Bytes);
        Assert.Equal(1, EditExporter.LastPasses, "one pass");
        Assert.Equal("h264", saved.VideoCodec, "H.264, as a share copy (whatever format the page had)");
        Assert.Equal(1, saved.AudioStreams, "one sound track: the mix");
        Assert.True(saved.AudioBitrate is > 64_000 and < 192_000, "at the size's sound bitrate: " + saved.AudioBitrate);
    }

    [Test]
    public static void A_size_miss_is_written_once_more_strictly_and_never_a_third_time()
    {
        long next = ClipTranscoder.SizeRetry("h264_nvenc", 8_000_000, 12_000_000, 11_000_000, 10_000_000, 0);
        Assert.Equal((long)(8_000_000 * (0.95 * 9_000_000 / 11_000_000)), next, "lowered by the measured overshoot, with a margin");
        Assert.Equal((next, (int)next), ClipTranscoder.SizeVbv(next, strict: true), "the retry's buffer is one second at its bitrate");
        Assert.Equal((12_000_000L, 16_000_000), ClipTranscoder.SizeVbv(8_000_000, strict: false), "the first pass keeps the share copy's");
        Assert.True(GivesUp(() => ClipTranscoder.SizeRetry("h264_nvenc", next, 11_000_000, 10_000_000, 10_000_000, 1)), "no third pass");
        Assert.True(ClipTranscoder.SizeRetry("h264_mf", next, 11_000_000, 10_000_000, 10_000_000, 1) > 0, "Media Foundation ignores the buffer: it may try again");
        Assert.True(GivesUp(() => ClipTranscoder.SizeRetry("h264_nvenc", 8_000_000, 12_000_000, 1_000_000, 10_000_000, 0)), "the sound alone is over the size");
        Assert.Equal(325_714L, ClipTranscoder.SizeRetry("h264_nvenc", 8_000_000, 1_500_000, 1_400_000, 400_000, 0, seconds: 6),
            "a calm picture that used far less than it was asked gets the budget's own rate");
    }

    static bool GivesUp(Func<long> retry)
    {
        try
        {
            retry();
            return false;
        }
        catch (ShareException e)
        {
            Assert.Equal("share.err.tooLong", e.Key, "the user is told to choose a shorter part");
            return true;
        }
    }

    /// <summary>The plan an edit was written with before the page had a quality: what MainWindow.RenderEdit asked at 77f0556.</summary>
    static EncoderPlan Before(VideoCodec codec, QualityPreset recorded, int width, int height, int fps, int cq, int mbps) =>
        EncoderPresets.Plan(codec, recorded, width, height, fps, cq, mbps, nvencAvailable: true);

    [Test]
    public static void As_recorded_asks_for_the_plan_it_always_did()
    {
        // The numbers as they were at 77f0556 (run there before anything changed).
        Assert.Equal(new EncoderPlan(21, 38971, 1, "p5", 2), Before(VideoCodec.H264, QualityPreset.High, 1920, 1080, 60, 22, 40), "H.264, High, 1080p60");
        Assert.Equal(new EncoderPlan(20, 50000, 1, "p5", 2), Before(VideoCodec.Av1, QualityPreset.Custom, 2560, 1440, 60, 20, 50), "AV1, the recorder's own numbers");
        Assert.Equal(new EncoderPlan(28, 4000, 1, "p5", 2), Before(VideoCodec.Hevc, QualityPreset.Light, 1280, 720, 30, 22, 40), "HEVC, Light, 720p30");

        foreach (var codec in Enum.GetValues<VideoCodec>())
            foreach (var recorded in Enum.GetValues<QualityPreset>())
                Assert.Equal(Before(codec, recorded, 1920, 1080, 60, 24, 30), ExportRules.Plan(ExportQuality.AsRecorded, codec, recorded, 1920, 1080, 60, 24, 30), $"{codec}, {recorded}: as recorded");
        Assert.Equal(ExportQuality.AsRecorded, new ExportChoice("a", "f").Quality, "the page opens as recorded");
        Assert.True(!new ExportChoice("a", "f").Cover, "and with no cover");
        Assert.True(ExportRules.CopiesAsItIs(new ExportChoice("a", "f", "hevc"), "hevc"), "a plain trim is still copied");
        Assert.True(ExportRules.CopiesAsItIs(new ExportChoice("a", "f", "hevc", Cover: true, CoverAt: 2), "hevc"), "with a cover too");
        Assert.True(!ExportRules.CopiesAsItIs(new ExportChoice("a", "f", "hevc", Quality: ExportQuality.High), "hevc"), "a quality asks for a new encode");
        var old = System.Text.Json.JsonSerializer.Deserialize<ExportChoice>("""{"Name":"a","Folder":"f","Format":"hevc","Height":720}""")!;
        Assert.True(old is { Quality: ExportQuality.AsRecorded, Cover: false, Format: "hevc", Height: 720 }, "a choice written before the page had them: as recorded, no cover");

        // The three steps are the recorder's own High, Balanced and Light: constant quality 26 / 30 / 34 and at most 40 / 25 / 15 Mbps
        // (AV1 at 1440p60; H.264 here: 21 / 24 / 28 and 1.5 times the rate, for 1080p60's share of the pixels).
        var ultra = Before(VideoCodec.H264, QualityPreset.Ultra, 1920, 1080, 60, 22, 40);
        Assert.Equal((18, 58457), (ultra.Cq, ultra.MaxBitrateKbps), "recorded on Ultra");
        EncoderPlan Step(ExportQuality quality, QualityPreset recorded = QualityPreset.Ultra) => ExportRules.Plan(quality, VideoCodec.H264, recorded, 1920, 1080, 60, 22, 40);
        Assert.Equal(ultra with { Cq = 21, MaxBitrateKbps = 38971 }, Step(ExportQuality.High), "High");
        Assert.Equal(ultra with { Cq = 24, MaxBitrateKbps = 24357 }, Step(ExportQuality.Balanced), "Balanced");
        Assert.Equal(ultra with { Cq = 28, MaxBitrateKbps = 14614 }, Step(ExportQuality.Small), "Small");
        Assert.Equal(Before(VideoCodec.H264, QualityPreset.Light, 1920, 1080, 60, 22, 40), Step(ExportQuality.High, QualityPreset.Light), "never more than was recorded");

        // With a size too, the smaller of the two is written: the size's rate, or the quality's (half its cap, the mean the encoders take).
        var size = new SizeTarget(8_000_000, 128_000, 20_000_000);
        Assert.Equal(size, ExportRules.Within(size, ExportQuality.AsRecorded, ultra), "as recorded: the size alone, as it always was");
        Assert.Equal(size, ExportRules.Within(size, ExportQuality.High, Step(ExportQuality.High)), "High would take more than the size: the size");
        Assert.Equal(size with { VideoBitrate = 7_307_000 }, ExportRules.Within(size, ExportQuality.Small, Step(ExportQuality.Small)), "Small takes less than the size: Small");

        // The page's rough size: a 1080p60 clip of 8 Mbps is as it was as recorded and on High (which would take more), less on Small.
        var choice = new ExportChoice("a", "f");
        long same = ExportRules.EstimateBytes(choice, 100_000_000, 100, "h264", 1080, 60, 100);
        Assert.Equal(same, ExportRules.EstimateBytes(choice, 100_000_000, 100, "h264", 1080, 60, 100, 1920), "as recorded: the size it always said");
        Assert.Equal(same, ExportRules.EstimateBytes(choice with { Quality = ExportQuality.High }, 100_000_000, 100, "h264", 1080, 60, 100, 1920), "never more than the clip's own");
        Assert.Equal(91_337_500L, ExportRules.EstimateBytes(choice with { Quality = ExportQuality.Small }, 100_000_000, 100, "h264", 1080, 60, 100, 1920), "Small: its mean rate");
    }

    /// <summary>
    /// Custom (a user's ask, 2026-11-24, as CapCut has it): the picture written at the rate the user picked, in the
    /// format the page has; with a size asked too, the smaller of the two, as a share copy.
    /// </summary>
    [Test]
    public static void A_custom_rate_is_the_rate_picked()
    {
        var own = ExportRules.Plan(ExportQuality.AsRecorded, VideoCodec.H264, QualityPreset.Ultra, 1920, 1080, 60, 22, 40);
        var custom = ExportRules.Plan(ExportQuality.Custom, VideoCodec.H264, QualityPreset.Ultra, 1920, 1080, 60, 22, 40);
        Assert.Equal(own, custom, "the recorder's own plan, not a step down from it");
        var size = new SizeTarget(20_000_000, 128_000, 50_000_000);
        Assert.Equal(size, ExportRules.Within(size, ExportQuality.Custom, custom), "the plan does not lower a size: the rate does");

        var eight = new ExportChoice("a", "f", "hevc", Quality: ExportQuality.Custom, Mbps: 8);
        Assert.Equal(new SizeTarget(8_000_000, 160_000, SizeTarget.NoLimit), ExportRules.WithRate(eight, null, 160_000), "no size: the rate, and no size to hold to");
        Assert.Equal(size with { VideoBitrate = 8_000_000 }, ExportRules.WithRate(eight, size, 160_000), "a size too: the rate, under it");
        Assert.Equal(size with { VideoBitrate = 5_000_000 }, ExportRules.WithRate(eight, size with { VideoBitrate = 5_000_000 }, 160_000), "or the size's, when less");
        Assert.Equal(size, ExportRules.WithRate(eight with { Quality = ExportQuality.High }, size, 160_000), "another level: the size as it was");
        Assert.True(ExportRules.WithRate(eight with { Quality = ExportQuality.High }, null, 160_000) == null, "and no size made");
        Assert.True(!ExportRules.CopiesAsItIs(eight with { Format = "h264" }, "h264"), "a rate asks for a new encode");

        // The page's size: the rate over the edit (and the sound's), never more than a size asked too.
        Assert.Equal(102_400_000L, ExportRules.EstimateBytes(eight, 100_000_000, 100, "h264", 1080, 60, 100, 1920), "8 Mbps for 100 s");
        Assert.Equal(50_000_000L, ExportRules.EstimateBytes(eight with { MaxMb = 50 }, 100_000_000, 100, "h264", 1080, 60, 100, 1920), "50 MB asked too");
        Assert.Equal(102_400_000L, ExportRules.EstimateBytes(eight with { MaxMb = 500 }, 100_000_000, 100, "h264", 1080, 60, 100, 1920), "500 MB is more than the rate takes");
    }

    [Test]
    public static void A_custom_rate_is_written_in_the_chosen_format_at_that_rate()
    {
        TestFfmpeg.Load();
        string dir = Folder();
        try
        {
            (ShareResult Result, MediaInfo Made) Save(string clip, long bitrate)
            {
                var info = ClipTranscoder.Probe(clip);
                var graph = EditGraph.Build(EditProject.For(clip, info.Duration) with { Look = ColourLook.Mono, LookStrength = 1 }, info.Width, info.Height, info.Fps,
                    info.AudioStreams, new Dictionary<Guid, Overlay>(), TrackLayout.Of(info));
                var result = EditExporter.Export(clip, Path.Combine(dir, Path.GetFileNameWithoutExtension(clip) + bitrate + ".mp4"), graph, Plan(info), null,
                    CancellationToken.None, "hevc", new SizeTarget(bitrate, 64_000, SizeTarget.NoLimit));
                Assert.Equal(1, EditExporter.LastPasses, "one pass: no size to hold to");
                return (result, ClipTranscoder.Probe(result.Path));
            }
            var five = Save(Five, 150_000);
            Assert.Equal("hevc", five.Made.VideoCodec, "the page's format, not H.264 as a share copy");
            Assert.Equal(ClipTranscoder.Probe(Five).AudioStreams, five.Made.AudioStreams, "every sound track kept, as an export at its quality keeps them");

            // One sound track at 64 kb/s on top of the picture's rate.
            var (low, high) = (Save(H264, 150_000), Save(H264, 1_500_000));
            double Rate((ShareResult Result, MediaInfo Made) s) => s.Result.Bytes * 8.0 / s.Made.Duration;
            Console.WriteLine($"RATE low {Rate(low):0} b/s ({low.Result.Encoder}), high {Rate(high):0} b/s");
            Assert.True(Rate(low) < 150_000 * 1.3 + 64_000 * 1.2, "about the rate picked: " + Rate(low));
            Assert.True(Rate(high) > Rate(low) * 2, $"a higher rate writes more: {Rate(high):0} against {Rate(low):0}");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public static void Small_writes_fewer_bytes_than_high_for_the_same_edit()
    {
        TestFfmpeg.Load();
        string dir = Folder();
        try
        {
            var info = ClipTranscoder.Probe(H264);
            var p = EditProject.For(H264, info.Duration) with { Kept = [new ClipSpan(0, Math.Min(3, info.Duration))], Look = ColourLook.Mono, LookStrength = 1 };
            var graph = EditGraph.Build(p, info.Width, info.Height, info.Fps, info.AudioStreams, new Dictionary<Guid, Overlay>(), TrackLayout.Of(info));
            (long Bytes, MediaInfo Made) Save(ExportQuality quality)
            {
                var plan = ExportRules.Plan(quality, VideoCodec.H264, QualityPreset.Ultra, info.Width, info.Height, (int)Math.Round(info.Fps), 22, 40);
                var result = EditExporter.Export(H264, Path.Combine(dir, quality + ".mp4"), graph, plan, null, CancellationToken.None, "h264");
                return (result.Bytes, ClipTranscoder.Probe(result.Path));
            }
            var (high, small) = (Save(ExportQuality.High), Save(ExportQuality.Small));
            Console.WriteLine($"QUALITY high {high.Bytes} bytes, small {small.Bytes} bytes ({info.Width}x{info.Height} at {info.Fps:0.##})");
            Assert.True(small.Bytes < high.Bytes, $"Small is smaller: {small.Bytes} of {high.Bytes}");
            Assert.Equal((info.Width, info.Height), (small.Made.Width, small.Made.Height), "the picture's size is not the quality's to change");
            Assert.Near(high.Made.Fps, small.Made.Fps, 0.01, "nor its frames");
            Assert.Near(high.Made.Duration, small.Made.Duration, 0.05, "the same edit");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public static void A_cover_is_the_frame_at_the_playhead_saved_beside_the_clip()
    {
        TestFfmpeg.Load();
        string dir = TestKit.Folder();
        try
        {
            // A blue card with one white corner (top-left), turned a quarter to the right: the saved clip is tall, the corner top-right.
            string clip = EditMaskTests.Clip(dir, "Game.mp4", 640, 360, EditMaskTests.Blue + ",drawbox=x=0:y=0:w=iw/4:h=ih/4:color=white:t=fill");
            var p = EditProject.For(clip, ClipTranscoder.Probe(clip).Duration) with
            {
                Kept = [new ClipSpan(1, 2)], Turn = 90, Export = new ExportChoice("Ace", dir, Cover: true, CoverAt: 0.5),
            };
            File.WriteAllText(Path.Combine(dir, "Ace cover.png"), "mine"); // a file of the cover's name is already there
            var jobs = new EditJobs((edit, part, _, _) => Export(edit.Source, edit, part).Path, _ => throw new Exception("nothing is recycled"));
            string? saved = jobs.Start(p, replaceOriginal: false).Task.GetAwaiter().GetResult();
            Assert.Equal(Path.Combine(dir, "Ace.mp4"), saved, "the clip, under the page's name");
            Assert.Equal("mine", File.ReadAllText(Path.Combine(dir, "Ace cover.png")), "never over a file that is there");
            string cover = Path.Combine(dir, "Ace cover (2).png");
            Assert.True(File.Exists(cover), "beside the clip, named after it: " + string.Join(", ", Directory.GetFiles(dir).Select(Path.GetFileName)));
            var (width, height, bgra) = EditRenderTests.ReadPng(cover);
            Assert.Equal((360, 640), (width, height), "the edit's picture (turned: tall), not the clip's own");
            (int R, int G, int B) At(byte[] px, double x, double y) => (px[((int)(y * height) * width + (int)(x * width)) * 4 + 2], px[((int)(y * height) * width + (int)(x * width)) * 4 + 1], px[((int)(y * height) * width + (int)(x * width)) * 4]);
            Assert.True(At(bgra, 0.9, 0.1) is { R: > 200, G: > 200, B: > 200 } && At(bgra, 0.1, 0.1) is { B: > 180, R: < 70, G: < 70 }, "the white corner where the turn put it");
            using (var grabber = new FrameGrabber(saved!))
            {
                var frame = grabber.Grab(0.5, 360, exact: true)!;
                int off = 0;
                for (int i = 0; i < bgra.Length; i += 4)
                    off += Math.Abs(bgra[i] - frame.Bgra[i]) + Math.Abs(bgra[i + 1] - frame.Bgra[i + 1]) + Math.Abs(bgra[i + 2] - frame.Bgra[i + 2]) > 0 ? 1 : 0;
                Assert.Equal(0, off, "the saved clip's own picture at the playhead");
            }
            Assert.Equal(3, Directory.GetFiles(dir, "Ace*").Length, "the clip, the file that was there and the cover: nothing else left");

            // Where the playhead is in the saved clip when only the edit's end is kept.
            Assert.Near(0.5, new ExportChoice("a", "f", Cover: true, CoverAt: 0.5).CoverSeconds(30), 1e-9, "the whole edit: where it was");
            Assert.Near(5, new ExportChoice("a", "f", LastSeconds: 10, Cover: true, CoverAt: 25).CoverSeconds(30), 1e-9, "the last 10 s of 30: 5 s into them");
            Assert.Near(0, new ExportChoice("a", "f", LastSeconds: 10, Cover: true, CoverAt: 3).CoverSeconds(30), 1e-9, "before what is kept: its first picture");

            // No cover asked: none written.
            var none = jobs.Start(p with { Export = new ExportChoice("Plain", dir) }, replaceOriginal: false).Task.GetAwaiter().GetResult();
            Assert.True(none != null && Directory.GetFiles(dir, "Plain*").Length == 1, "no cover unless it is asked for");
        }
        finally
        {
            EditMaskTests.Remove(dir);
        }
    }
}
