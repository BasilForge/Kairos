using System.Buffers.Binary;
using System.Diagnostics;
using FFmpeg.AutoGen;
using Kairos.Engine.Share;

namespace Kairos.Tests;

/// <summary>Copying part of a clip as it is: no conversion, so it takes about as long as the disk needs.</summary>
public static class ClipCutterTests
{
    static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Share");

    static string Temp(string name)
    {
        string dir = Path.Combine(Path.GetTempPath(), "kairos-cut-tests");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, name);
        File.Delete(path);
        return path;
    }

    /// <summary>Top-level MP4 boxes in file order.</summary>
    internal static List<string> Boxes(string path)
    {
        var boxes = new List<string>();
        using var f = File.OpenRead(path);
        Span<byte> head = stackalloc byte[16];
        while (f.Position + 8 <= f.Length)
        {
            long at = f.Position;
            f.ReadExactly(head[..8]);
            long size = BinaryPrimitives.ReadUInt32BigEndian(head);
            if (size == 1)
            {
                f.ReadExactly(head[8..16]);
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(head[8..16]);
            }
            else if (size == 0)
                size = f.Length - at;
            boxes.Add(System.Text.Encoding.ASCII.GetString(head[4..8]));
            f.Position = at + size;
        }
        return boxes;
    }

    [Test]
    public static void A_part_is_copied_as_it_is_from_the_key_frame_before_its_start()
    {
        TestFfmpeg.Load();
        foreach (var (clip, codec) in new[] { ("clip-h264.mp4", "h264"), ("clip-av1-2tracks.mp4", "av1") })
        {
            string output = Temp("cut-" + clip);
            var result = ClipCutter.Cut(Path.Combine(Fixtures, clip), output, 2.4, 4.0, null, CancellationToken.None);
            var o = ClipTranscoder.Probe(result.Path);
            Assert.Equal((codec, "aac", 1), (o.VideoCodec, o.AudioCodec, o.AudioStreams), clip + ": same codec, the full mix only");
            Assert.True(o.Duration >= 1.55 && o.Duration <= 4.05, $"{clip}: from a key frame at or before 2.4 s to 4.0 s, got {o.Duration:F2} s");
            Assert.Equal((640, 360), (o.Width, o.Height), clip + ": same picture");
            var boxes = Boxes(result.Path);
            Assert.True(boxes.IndexOf("moov") < boxes.IndexOf("mdat"), clip + ": plays while it downloads (" + string.Join(",", boxes) + ")");
            Assert.Equal(new FileInfo(result.Path).Length, result.Bytes, clip + ": size");
        }
    }

    /// <summary>
    /// An imported clip whose times start past 0 (a stream recording, a phone's file): a cut counts from its first picture,
    /// as the player and the editor do, not from the file's own 0, where it would end before it began.
    /// </summary>
    [Test]
    public static void A_cut_of_a_clip_that_starts_late_counts_from_its_first_picture()
    {
        TestFfmpeg.Load();
        string late = Late(Path.Combine(Fixtures, "clip-h264.mp4"), Temp("late.mkv"), 10);
        var result = ClipCutter.Cut(late, Temp("cut-late.mp4"), 2.0, 4.0, null, CancellationToken.None);
        double duration = ClipTranscoder.Probe(result.Path).Duration;
        Assert.True(duration >= 1.9 && duration <= 4.1, $"from the key frame at or before 2 s to 4 s, got {duration:F2} s");
    }

    /// <summary>A copy of <paramref name="source"/> whose every time is <paramref name="seconds"/> later (Matroska keeps them as they are).</summary>
    static unsafe string Late(string source, string target, double seconds)
    {
        AVFormatContext* input = null;
        ffmpeg.avformat_open_input(&input, source, null, null);
        ffmpeg.avformat_find_stream_info(input, null);
        AVFormatContext* output = null;
        ffmpeg.avformat_alloc_output_context2(&output, null, "matroska", target);
        for (int i = 0; i < input->nb_streams; i++)
        {
            AVStream* s = ffmpeg.avformat_new_stream(output, null);
            ffmpeg.avcodec_parameters_copy(s->codecpar, input->streams[i]->codecpar);
            s->codecpar->codec_tag = 0;
            s->time_base = input->streams[i]->time_base;
        }
        ffmpeg.avio_open(&output->pb, target, ffmpeg.AVIO_FLAG_WRITE);
        ffmpeg.avformat_write_header(output, null);
        AVPacket* packet = ffmpeg.av_packet_alloc();
        while (ffmpeg.av_read_frame(input, packet) >= 0)
        {
            AVRational from = input->streams[packet->stream_index]->time_base;
            long shift = (long)(seconds / ffmpeg.av_q2d(from));
            if (packet->pts != ffmpeg.AV_NOPTS_VALUE)
                packet->pts += shift;
            if (packet->dts != ffmpeg.AV_NOPTS_VALUE)
                packet->dts += shift;
            packet->pos = -1;
            ffmpeg.av_packet_rescale_ts(packet, from, output->streams[packet->stream_index]->time_base);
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

    /// <summary>The video packets' times (seconds, in the file's order: decode order).</summary>
    static unsafe List<double> VideoTimes(string path)
    {
        AVFormatContext* input = null;
        AVPacket* packet = ffmpeg.av_packet_alloc();
        var times = new List<double>();
        try
        {
            ffmpeg.avformat_open_input(&input, path, null, null);
            ffmpeg.avformat_find_stream_info(input, null);
            int video = ffmpeg.av_find_best_stream(input, AVMediaType.AVMEDIA_TYPE_VIDEO, -1, -1, null, 0);
            double tb = ffmpeg.av_q2d(input->streams[video]->time_base);
            while (ffmpeg.av_read_frame(input, packet) >= 0)
            {
                if (packet->stream_index == video)
                    times.Add(packet->pts * tb);
                ffmpeg.av_packet_unref(packet);
            }
        }
        finally
        {
            ffmpeg.av_packet_free(&packet);
            ffmpeg.avformat_close_input(&input);
        }
        return times;
    }

    /// <summary>
    /// A cut keeps the clip's pictures in decode order up to the first one past its end: a B-frame decoded after that one
    /// needs it, so it goes too (kept, the last pictures came out grey or smeared).
    /// </summary>
    [Test]
    public static void A_cut_leaves_no_picture_whose_reference_was_cut_away()
    {
        TestFfmpeg.Load();
        string source = Path.Combine(Fixtures, "clip-h264.mp4");
        var whole = VideoTimes(source);
        Assert.True(whole.Zip(whole.Skip(1)).Any(p => p.Second < p.First), "the clip has B-frames (shown before a picture decoded earlier)");
        var shown = whole.Order().ToList();
        double step = shown[1] - shown[0];
        for (int k = 20; k < 26; k++)
        {
            double end = shown[k] + step / 2;
            var cut = VideoTimes(ClipCutter.Cut(source, Temp($"bframes-{k}.mp4"), 0, end, null, CancellationToken.None).Path);
            var was = whole.Take(cut.Count).Select(t => t - whole[0]).ToList();
            var now = cut.Select(t => t - cut[0]).ToList();
            Assert.True(was.Zip(now).All(p => Math.Abs(p.First - p.Second) < 1e-3),
                $"end {end:F3}: the copy is the clip's first {cut.Count} pictures in decode order ({string.Join(" ", now.TakeLast(4).Select(t => t.ToString("F3")))})");
        }
    }

    [Test]
    public static void Cutting_without_converting_is_much_faster_than_converting()
    {
        TestFfmpeg.Load();
        string source = Path.Combine(Fixtures, "clip-av1-2tracks.mp4");
        var cut = Stopwatch.StartNew();
        ClipCutter.Cut(source, Temp("fast.mp4"), 0.5, 5.5, null, CancellationToken.None);
        cut.Stop();
        var convert = Stopwatch.StartNew();
        ClipTranscoder.Transcode(source, Temp("slow.mp4"), new SharePlan(0.5, 5, 640, 360, null, 60, 1_500_000), long.MaxValue, null, CancellationToken.None);
        convert.Stop();
        Assert.True(cut.Elapsed < convert.Elapsed / 3, $"cut {cut.ElapsedMilliseconds} ms, convert {convert.ElapsedMilliseconds} ms");
    }

    [Test]
    public static void The_phrase_cut_runs_from_the_phrase_to_the_save()
    {
        const ulong t = 7_000_000_000_000;
        Assert.Near(2.2, PhraseCut.Seconds(t, t + 2_200_000_000), 1e-9, "the phrase began 2.2 s before the save");
    }

    [Test]
    public static void Impossible_times_cut_nothing()
    {
        const ulong t = 7_000_000_000_000;
        Assert.Equal(0.0, PhraseCut.Seconds(0, t), "no time from the microphone");
        Assert.Equal(0.0, PhraseCut.Seconds(t + 1, t), "after the save");
        Assert.Equal(0.0, PhraseCut.Seconds(t - 9_000_000_000, t), "9 s: a clock problem");
        Assert.Equal(0.0, PhraseCut.Seconds(t - 200_000_000, t), "0.2 s: too short for a phrase");
    }

    [Test]
    public static void Only_the_save_that_asked_for_the_cut_is_cut()
    {
        Assert.Near(2.5, PhraseCut.For(2, (2, 2.5)), 1e-9, "the voice save's own clip");
        Assert.Equal(0.0, PhraseCut.For(1, (2, 2.5)), "the hotkey clip written while the phrase came");
        Assert.Equal(0.0, PhraseCut.For(3, (2, 2.5)), "a later clip after the voice save failed");
        Assert.Equal(0.0, PhraseCut.For(2, null), "no phrase");
    }

    [Test]
    public static void Cutting_the_phrase_keeps_every_track_and_its_name()
    {
        TestFfmpeg.Load();
        string copy = Temp("phrase-5tracks.mp4");
        File.Copy(Path.Combine(Fixtures, "clip-h264-5tracks.mp4"), copy);
        var before = ClipTranscoder.Probe(copy);
        Assert.True(PhraseCut.Apply(copy, 1.5), "cut");
        var after = ClipTranscoder.Probe(copy);
        Assert.Near(before.Duration - 1.5, after.Duration, 0.1, $"1.5 s shorter ({before.Duration:F2} → {after.Duration:F2} s)");
        Assert.Equal((before.AudioStreams, string.Join("|", before.AudioNames ?? [])), (after.AudioStreams, string.Join("|", after.AudioNames ?? [])),
            "the same tracks, named");
        Assert.Equal(0, Directory.GetFiles(Path.GetDirectoryName(copy)!, ".phrase-5tracks.*").Length, "no part file left");
        var boxes = Boxes(copy);
        Assert.True(boxes.IndexOf("mdat") < boxes.IndexOf("moov"), "the index at the end, as the replay writes it: one pass (" + string.Join(",", boxes) + ")");
    }

    [Test]
    public static void A_clip_in_use_is_left_whole()
    {
        TestFfmpeg.Load();
        string copy = Temp("phrase-held.mp4");
        File.Copy(Path.Combine(Fixtures, "clip-h264.mp4"), copy);
        long bytes = new FileInfo(copy).Length;
        using (new FileStream(copy, FileMode.Open, FileAccess.Read, FileShare.Read)) // a player has it open
            Assert.Equal(false, PhraseCut.Apply(copy, 1.5), "not cut");
        Assert.Equal(bytes, new FileInfo(copy).Length, "unchanged");
        Assert.Equal(0, Directory.GetFiles(Path.GetDirectoryName(copy)!, ".phrase-held.*").Length, "nothing left behind");
        Assert.Equal(false, PhraseCut.Apply(copy, 99), "longer than the clip: not cut");
    }

    [Test]
    public static void Probe_tells_the_clips_file_size()
    {
        TestFfmpeg.Load();
        string clip = Path.Combine(Fixtures, "clip-h264.mp4");
        Assert.Equal(new FileInfo(clip).Length, ClipTranscoder.Probe(clip).Bytes, "bytes");
    }

    /// <summary>A save of another length from a replay in RAM: the whole replay comes, and only its last seconds stay.</summary>
    [Test]
    public static void A_save_of_another_length_keeps_only_its_last_seconds()
    {
        TestFfmpeg.Load();
        string copy = Temp("length-last.mp4");
        File.Copy(Path.Combine(Fixtures, "clip-h264-5tracks.mp4"), copy);
        var before = ClipTranscoder.Probe(copy);
        Assert.True(PhraseCut.Apply(copy, 0, last: 3), "cut");
        var after = ClipTranscoder.Probe(copy);
        Assert.True(after.Duration >= 2.9 && after.Duration <= 4.5, $"the last 3 s, from the key frame before ({before.Duration:F2} → {after.Duration:F2} s)");
        Assert.Equal(before.AudioStreams, after.AudioStreams, "every track kept");
    }

    [Test]
    public static void A_length_save_on_the_disk_takes_its_own_seconds_up_to_the_replays()
    {
        Assert.Equal(300.0, Kairos.Engine.Replay.DiskReplayOutput.ClipSeconds(300, 0), "a plain save: the replay's own");
        Assert.Equal(60.0, Kairos.Engine.Replay.DiskReplayOutput.ClipSeconds(300, 60), "a minute asked");
        Assert.Equal(300.0, Kairos.Engine.Replay.DiskReplayOutput.ClipSeconds(300, 600), "never more than the replay holds");
    }
}
