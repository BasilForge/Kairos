using FFmpeg.AutoGen;
using Kairos.App;
using Kairos.Engine;
using Kairos.Engine.Audio;
using Kairos.Engine.Edit;
using Kairos.Engine.Replay;
using Kairos.Engine.Share;
using Kairos.Settings;

namespace Kairos.Tests;

/// <summary>
/// HDR clips (R31): with the switch on, recorded in HDR10 under Windows HDR when the card has a 10-bit HEVC or AV1 encoder,
/// SDR otherwise; every copy that leaves Kairos and every picture it shows is SDR through one tone curve.
/// </summary>
public static unsafe class HdrVideoTests
{
    static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Share");

    static readonly EncoderChoice NvidiaH264 = EncoderCatalog.ById("obs_nvenc_h264_tex");

    [Test]
    public static void Under_Windows_HDR_the_clip_records_on_a_10_bit_codec_of_the_same_card()
    {
        string[] rtx40 = ["obs_nvenc_h264_tex", "obs_nvenc_hevc_tex", "obs_nvenc_av1_tex", "h264_texture_amf", EncoderCatalog.X264];
        Assert.True(HdrVideo.TenBit(NvidiaH264, rtx40, screenHdr: false, hdrClips: true) == null, "an SDR screen: SDR as before");
        Assert.Equal("obs_nvenc_av1_tex", HdrVideo.TenBit(NvidiaH264, rtx40, true, true)?.Id, "H.264 chosen: AV1 first (it plays in Windows for free)");
        Assert.Equal("obs_nvenc_hevc_tex", HdrVideo.TenBit(EncoderCatalog.ById("obs_nvenc_hevc_tex"), rtx40, true, true)?.Id, "HEVC chosen: kept");
        Assert.Equal("obs_nvenc_hevc_tex", HdrVideo.TenBit(NvidiaH264, ["obs_nvenc_h264_tex", "obs_nvenc_hevc_tex"], true, true)?.Id, "no AV1 on the card: HEVC");
        Assert.True(HdrVideo.TenBit(NvidiaH264, ["obs_nvenc_h264_tex", "av1_texture_amf"], true, true) == null, "never another card's encoder");
        Assert.True(HdrVideo.TenBit(EncoderCatalog.ById(EncoderCatalog.X264), rtx40, true, true) == null, "the processor: SDR");
        Assert.True(HdrVideo.TenBit(NvidiaH264, ["obs_nvenc_h264_tex"], true, true) == null, "H.264 only: SDR");
    }

    /// <summary>
    /// A user's SDR desktop and games under Windows HDR recorded as HDR10 by themselves and looked washed out in Kairos's
    /// player and most others (a report on 1.2.3): HDR10 is a switch now, off by default.
    /// </summary>
    [Test]
    public static void Under_Windows_HDR_the_clip_is_SDR_in_the_chosen_format_unless_HDR_clips_is_on()
    {
        string[] rtx40 = ["obs_nvenc_h264_tex", "obs_nvenc_hevc_tex", "obs_nvenc_av1_tex", EncoderCatalog.X264];
        var hevc = EncoderCatalog.ById("obs_nvenc_hevc_tex");
        Assert.True(!new AppSettings().Video.Hdr, "off on a new install");
        Assert.True(HdrVideo.TenBit(NvidiaH264, rtx40, screenHdr: true, hdrClips: false) == null, "off under Windows HDR: SDR, H.264 as chosen (no AV1 in its place)");
        Assert.True(HdrVideo.TenBit(hevc, rtx40, true, false) == null, "off: HEVC records SDR too");
        Assert.Equal("obs_nvenc_av1_tex", HdrVideo.TenBit(NvidiaH264, rtx40, true, true)?.Id, "on: HDR10 as before");
        Assert.True(HdrVideo.TenBit(NvidiaH264, rtx40, false, true) == null, "on, the screen not in HDR: SDR");
    }

    /// <summary>
    /// Under Windows HDR a hooked game's 10-bit picture is recorded from the screen copy; in an SDR clip its scRGB (HDR)
    /// picture is too (libobs's tone map put its white near 191 of 255: grey), while an HDR10 clip keeps that hook.
    /// </summary>
    [Test]
    public static void An_HDR_games_picture_in_an_SDR_clip_is_recorded_as_the_screen_shows_it()
    {
        Assert.True(HdrVideo.LeftToScreen(screenHdr: true, tenBit: false, scRgb: true, hdrClip: false), "scRGB, SDR clip: the screen copy");
        Assert.True(!HdrVideo.LeftToScreen(true, false, scRgb: true, hdrClip: true), "scRGB, HDR10 clip: the hook (libobs keeps its HDR)");
        Assert.True(HdrVideo.LeftToScreen(true, tenBit: true, false, hdrClip: false) && HdrVideo.LeftToScreen(true, true, false, true), "10-bit: the screen copy either way");
        Assert.True(!HdrVideo.LeftToScreen(true, false, false, false) && !HdrVideo.LeftToScreen(true, false, false, true), "an 8-bit SDR game: its hook");
        Assert.True(!HdrVideo.LeftToScreen(screenHdr: false, true, true, false), "Windows HDR off: always the hook");
    }

    /// <summary>
    /// A game whose screen copy recorded black went back to its hook (washed out beats black); a rebuild (a lighter step
    /// after a save, an encoder tried again) made a pipeline that forgot it and left the game to the black copy again.
    /// </summary>
    [Test]
    public static void A_rebuild_keeps_an_HDR_game_on_the_hook_its_black_screen_copy_sent_it_to()
    {
        var engine = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // the engine's, kept across rebuilds (no libobs here)
        var game = new FullscreenApp("Game:Class:Game.exe", 42, "Game.exe", @"\\.\DISPLAY1");
        var first = new CapturePipeline(new AppSettings()) { HdrHookAnyway = engine };
        first.HdrLookForTest(42, "Game.exe", left: true); // scRGB under Windows HDR in an SDR clip
        Assert.True(first.LeftForHdrForTest(game), "left to the screen copy");
        Assert.True(first.HookHdrGameAfterAll("Game.exe") && !first.LeftForHdrForTest(game), "its screen copy black: back to its hook");
        var second = new CapturePipeline(new AppSettings()) { HdrHookAnyway = engine };
        second.HdrLookForTest(42, "Game.exe", left: true); // the rebuilt pipeline's own look
        Assert.True(!second.LeftForHdrForTest(game), "after a rebuild it stays on its hook, not on the black screen copy");
    }

    /// <summary>
    /// Back in a game already on its hook, the black check reads the hidden screen copy (no picture: black): the clip is
    /// the hook's, so no Borderless tip pops up over the game. A later process of that game that takes no hook (run as
    /// administrator, its tries given up) records that black screen copy: the tip, though the game went back to its hook
    /// earlier in the run.
    /// </summary>
    [Test]
    public static void An_HDR_game_already_back_on_its_hook_gets_no_Borderless_tip()
    {
        var p = new CapturePipeline(new AppSettings());
        p.HdrLookForTest(42, "Game.exe", left: true);
        Assert.True(p.HookHdrGameAfterAll("Game.exe"), "the first black look: back to its hook");
        p.GivesPictureForTest = true;
        Assert.True(p.HookHdrGameAfterAll("GAME.EXE"), "a later visit reads the hidden screen copy as black: its hook records, no tip");
        p.GivesPictureForTest = false;
        Assert.True(!p.HookHdrGameAfterAll("Game.exe"), "a later process that took no hook: the black screen copy is the clip, the tip");
        Assert.True(!new CapturePipeline(new AppSettings()).HookHdrGameAfterAll("Game.exe"), "a game never left for HDR: its black is the clip's, the tip");
    }

    /// <summary>HDR clips record AV1 or HEVC in place of the chosen H.264: the switch's tip says so in every language.</summary>
    [Test]
    public static void The_HDR_clips_tip_names_the_formats_it_records()
    {
        foreach (var language in Text.Languages)
        {
            string tip = Text.Load(language.Code)["quality.hdrTip"];
            Assert.True(tip.Contains("AV1", StringComparison.Ordinal) && tip.Contains("HEVC", StringComparison.Ordinal), $"{language.Code}: {tip}");
        }
    }

    [Test]
    public static void The_hdr_self_tests_record_with_HDR_clips_on()
    {
        var s = new AppSettings();
        try
        {
            SelfTest.AsUnderHdr(s);
            Assert.True(s.Video.Hdr && CapturePipeline.HdrScreenForTest == true, "--hdr: HDR clips on and the screen in HDR, so the clip is HDR10");
        }
        finally
        {
            CapturePipeline.HdrScreenForTest = null;
        }
    }

    [Test]
    public static void A_card_that_cannot_start_HDR_records_SDR_after_its_B_frame_try()
    {
        var fallback = new EncoderFallback();
        Assert.True(fallback.Failed("obs_nvenc_hevc_tex", withBFrames: true, hdr: true) && !fallback.NoHdr("obs_nvenc_hevc_tex"), "B-frames first (Pascal has 10-bit HEVC, no HEVC B-frames)");
        Assert.True(fallback.Failed("obs_nvenc_hevc_tex", hdr: true) && fallback.NoHdr("obs_nvenc_hevc_tex"), "then SDR");
        Assert.True(!fallback.Excluded.Contains("obs_nvenc_hevc_tex"), "the encoder itself stays for SDR");
        Assert.True(fallback.Failed("obs_nvenc_hevc_tex", hdr: false) && fallback.Excluded.Contains("obs_nvenc_hevc_tex"), "a failure in SDR leaves it out as before");
    }

    [Test]
    public static void An_HDR_clip_asks_NVIDIA_for_Main10_HEVC_and_nothing_else_changes()
    {
        var plan = EncoderPresets.Plan(VideoCodec.Hevc, QualityPreset.High, 2560, 1440, 60, 0, 0);
        var hevc = EncoderCatalog.ById("obs_nvenc_hevc_tex");
        var sdr = EncoderCatalog.Settings(plan, hevc);
        var hdr = EncoderCatalog.Settings(plan, hevc, tenBit: true);
        Assert.Equal("main", sdr["profile"], "SDR: Main");
        Assert.Equal("main10", hdr["profile"], "HDR: Main10");
        Assert.True(sdr.Where(p => p.Key != "profile").SequenceEqual(hdr.Where(p => p.Key != "profile")), "the same p5, CQ and 1 s keyframes");
        Assert.Equal("main", EncoderCatalog.Settings(plan, EncoderCatalog.ById("obs_nvenc_av1_tex"), tenBit: true)["profile"], "AV1's Main has 10 bits");
    }

    [Test]
    public static void The_tone_curve_keeps_SDR_light_and_rolls_off_the_highlights()
    {
        foreach (double nits in new[] { 0.1, 1, 100, 203, 1000, 4000 })
            Assert.True(Math.Abs(HdrVideo.Nits(HdrVideo.Signal(nits)) - nits) < nits * 1e-6, $"PQ both ways at {nits} nits");
        Assert.Equal(0.5, HdrVideo.Shoulder(0.5), "below the knee: the same");
        double last = 0;
        for (double x = 0; x < 6; x += 0.01)
        {
            double y = HdrVideo.Shoulder(x);
            Assert.True(y >= last && y <= 1, $"rising, never past white ({x:F2})");
            last = y;
        }
        Assert.True(Math.Abs((HdrVideo.Shoulder(0.801) - HdrVideo.Shoulder(0.8)) / 0.001 - 1) < 0.01, "no bend where the shoulder starts");
        Assert.Equal(1.0, HdrVideo.Shoulder(1000 / HdrVideo.ReferenceWhite), "the clip's peak is SDR's white");

        static double Grey(double nits) => HdrVideo.ToSdr(HdrVideo.Signal(nits), HdrVideo.Signal(nits), HdrVideo.Signal(nits)).R;
        Assert.Equal(0.0, Grey(0), "black stays black");
        Assert.True(Math.Abs(Grey(100) - 0.73) < 0.01, $"100 nits as SDR's half light: {Grey(100):F3}");
        Assert.True(Grey(203) is > 0.94 and < 0.97, $"the reference white near SDR's: {Grey(203):F3}");
        Assert.True(Grey(1000) > 0.999 && Grey(4000) > 0.999, "highlights at white");
        var red = HdrVideo.ToSdr(HdrVideo.Signal(300), 0, 0);
        Assert.True(red.R > 0.9 && red.G < 0.01 && red.B < 0.01, $"BT.2020 red is red ({red})");
        var (gr, gg, gb) = HdrVideo.ToSdr(HdrVideo.Signal(600), HdrVideo.Signal(300), HdrVideo.Signal(150));
        Assert.True(gr > gg && gg > gb, "a bright warm colour keeps its hue");
    }

    [Test]
    public static void The_share_table_holds_the_curve()
    {
        string[] lines = HdrVideo.Cube(5).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("LUT_3D_SIZE 5", lines[0], "the table's size");
        Assert.Equal(1 + 125, lines.Length, "every step");
        Assert.Equal("0.000000 0.000000 0.000000", lines[1], "black first");
        Assert.Equal("1.000000 1.000000 1.000000", lines[^1], "white last");
        var (r, _, _) = HdrVideo.ToSdr(0.25, 0, 0);
        Assert.Equal(r.ToString("F6", System.Globalization.CultureInfo.InvariantCulture), lines[2].Split(' ')[0], "red changes fastest");
    }

    [Test]
    public static void An_HDR_clip_is_dragged_copied_and_sent_to_phones_as_SDR()
    {
        Assert.True(SharePlanner.PlaysEverywhere("av1") && !SharePlanner.PlaysEverywhere("av1", hdr: true), "an HDR AV1 drag: its SDR copy");
        Assert.True(SharePlanner.PlaysOnPhones("h264") && !SharePlanner.PlaysOnPhones("h264", hdr: true), "phones: SDR");
    }

    [Test]
    public static void Windows_HDR_turned_on_or_off_builds_the_pipeline_again()
    {
        var one = new Displays.Screen(@"\\.\DISPLAY1", "GPU", "mon-1", true);
        (int, int, int) Mode(string _) => (2560, 1440, 144);
        Assert.Equal(Displays.Key([one], Mode, null), Displays.Key([one], Mode, null, _ => false), "SDR: the key as before");
        Assert.True(Displays.Key([one], Mode, null) != Displays.Key([one], Mode, null, _ => true), "HDR on: another key");
    }

    /// <summary>A short lossless 10-bit clip of one grey at <paramref name="nits"/>, tagged HDR10 (PQ, BT.2020).</summary>
    static string PqClip(string path, double nits, int width = 128, int height = 72, int frames = 10, string encoder = "ffv1")
    {
        AVFormatContext* output = null;
        AVCodecContext* enc = null;
        AVFrame* frame = ffmpeg.av_frame_alloc();
        AVPacket* packet = ffmpeg.av_packet_alloc();
        try
        {
            ClipTranscoder.Check(ffmpeg.avformat_alloc_output_context2(&output, null, path.EndsWith(".mp4", StringComparison.Ordinal) ? "mp4" : "matroska", path), "a test clip");
            AVCodec* codec = ffmpeg.avcodec_find_encoder_by_name(encoder);
            enc = ffmpeg.avcodec_alloc_context3(codec);
            enc->width = width;
            enc->height = height;
            enc->pix_fmt = AVPixelFormat.AV_PIX_FMT_YUV420P10LE;
            enc->time_base = new AVRational { num = 1, den = 10 };
            enc->framerate = new AVRational { num = 10, den = 1 };
            enc->color_range = AVColorRange.AVCOL_RANGE_MPEG;
            enc->color_primaries = AVColorPrimaries.AVCOL_PRI_BT2020;
            enc->color_trc = AVColorTransferCharacteristic.AVCOL_TRC_SMPTE2084;
            enc->colorspace = AVColorSpace.AVCOL_SPC_BT2020_NCL;
            enc->flags |= ffmpeg.AV_CODEC_FLAG_GLOBAL_HEADER;
            AVDictionary* options = null;
            ffmpeg.av_dict_set(&options, "preset", "12", 0); // SVT-AV1 at its quickest (FFV1 has no such option)
            int opened = ffmpeg.avcodec_open2(enc, codec, &options);
            ffmpeg.av_dict_free(&options);
            ClipTranscoder.Check(opened, "a test encoder");
            AVStream* stream = ffmpeg.avformat_new_stream(output, null);
            ClipTranscoder.Check(ffmpeg.avcodec_parameters_from_context(stream->codecpar, enc), "a test stream");
            stream->time_base = enc->time_base;
            ClipTranscoder.Check(ffmpeg.avio_open(&output->pb, path, ffmpeg.AVIO_FLAG_WRITE), "a test file");
            ClipTranscoder.Check(ffmpeg.avformat_write_header(output, null), "a test header");

            frame->format = (int)enc->pix_fmt;
            frame->width = width;
            frame->height = height;
            ClipTranscoder.Check(ffmpeg.av_frame_get_buffer(frame, 0), "a test picture");
            ushort luma = (ushort)Math.Round(64 + 876 * HdrVideo.Signal(nits));
            for (int y = 0; y < height; y++)
                new Span<ushort>(frame->data[0] + y * frame->linesize[0], width).Fill(luma);
            for (int y = 0; y < height / 2; y++)
            {
                new Span<ushort>(frame->data[1] + y * frame->linesize[1], width / 2).Fill(512);
                new Span<ushort>(frame->data[2] + y * frame->linesize[2], width / 2).Fill(512);
            }
            frame->color_trc = enc->color_trc;
            frame->color_primaries = enc->color_primaries;
            frame->colorspace = enc->colorspace;
            frame->color_range = enc->color_range;
            for (int i = 0; i <= frames; i++)
            {
                if (i < frames)
                    frame->pts = i;
                ClipTranscoder.Check(ffmpeg.avcodec_send_frame(enc, i < frames ? frame : null), "a test frame");
                while (ffmpeg.avcodec_receive_packet(enc, packet) >= 0)
                {
                    ffmpeg.av_packet_rescale_ts(packet, enc->time_base, stream->time_base);
                    packet->stream_index = stream->index;
                    ClipTranscoder.Check(ffmpeg.av_interleaved_write_frame(output, packet), "a test packet");
                }
            }
            ClipTranscoder.Check(ffmpeg.av_write_trailer(output), "a test trailer");
            return path;
        }
        finally
        {
            ffmpeg.av_packet_free(&packet);
            ffmpeg.av_frame_free(&frame);
            ffmpeg.avcodec_free_context(&enc);
            if (output != null)
            {
                if (output->pb != null)
                    ffmpeg.avio_closep(&output->pb);
                ffmpeg.avformat_free_context(output);
            }
        }
    }

    static int Middle(GrabbedFrame f) => f.Bgra[((f.Height / 2) * f.Width + f.Width / 2) * 4 + 1];

    static int Expected(double nits) => (int)Math.Round(HdrVideo.ToSdr(HdrVideo.Signal(nits), HdrVideo.Signal(nits), HdrVideo.Signal(nits)).G * 255);

    [Test]
    public static void The_player_and_the_stills_show_an_HDR_clip_through_the_curve()
    {
        TestFfmpeg.Load();
        string dir = Folder();
        try
        {
            foreach (double nits in new[] { 100.0, 203, 600 })
            {
                string clip = PqClip(Path.Combine(dir, $"{nits}.mkv"), nits);
                using var grabber = new FrameGrabber(clip);
                var shown = grabber.Grab(0.3, 128, exact: true)!;
                Assert.True(Math.Abs(Middle(shown) - Expected(nits)) <= 3, $"{nits} nits shown as {Middle(shown)}, the curve gives {Expected(nits)}");
            }
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void The_player_on_the_card_shows_an_HDR_clip_through_the_same_curve()
    {
        GpuPictureTests.WithGpu(gpu =>
        {
            string dir = Folder();
            try
            {
                foreach (double nits in new[] { 100.0, 203, 600 })
                {
                    // 10-bit AV1: what the card decodes to P010 (a card without AV1 decoding draws the processor's picture).
                    string clip = PqClip(Path.Combine(dir, $"{nits}.mp4"), nits, 256, 144, encoder: "libsvtav1"); // NVDEC takes 144 lines up
                    using var frame = GpuPictureTests.FrameAt(gpu, clip, 0.3);
                    var drawn = GpuPictureTests.Draw(gpu, frame, Engine.Gpu.PictureRecipe.Plain, 256, 144);
                    int middle = drawn[(72 * 256 + 128) * 4 + 1];
                    Console.WriteLine($"HDR picture drawn from {frame.Format}: {middle}");
                    Assert.True(Math.Abs(middle - Expected(nits)) <= 4, $"{nits} nits drawn as {middle} ({frame.Format}), the curve gives {Expected(nits)}");
                }
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        });
    }

    [Test]
    public static void An_HDR_clip_is_shared_as_SDR_that_looks_as_it_is_shown()
    {
        TestFfmpeg.Load();
        string dir = Folder();
        try
        {
            foreach (double nits in new[] { 100.0, 203, 600 })
            {
                string clip = PqClip(Path.Combine(dir, $"{nits}.mkv"), nits);
                var info = ClipTranscoder.Probe(clip);
                Assert.True(info.Hdr, "the test clip reads as HDR");
                var copy = ClipTranscoder.Transcode(clip, Path.Combine(dir, $"{nits}.mp4"), SharePlanner.CopyPlan(0, info, 0, info.Duration), long.MaxValue, null, CancellationToken.None);
                var shared = ClipTranscoder.Probe(copy.Path);
                Assert.True(!shared.Hdr && shared.VideoCodec == "h264", $"the copy is SDR H.264 ({shared.VideoCodec}, hdr={shared.Hdr})");
                using var grabber = new FrameGrabber(copy.Path);
                var seen = grabber.Grab(0.3, 128, exact: true)!;
                Assert.True(Math.Abs(Middle(seen) - Expected(nits)) <= 6, $"{nits} nits shared as {Middle(seen)}, the curve gives {Expected(nits)}");
            }
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void An_edit_of_an_HDR_clip_is_saved_in_SDR()
    {
        TestFfmpeg.Load();
        string dir = Folder();
        try
        {
            string clip = PqClip(Path.Combine(dir, "hdr.mkv"), 203);
            var info = ClipTranscoder.Probe(clip);
            var graph = EditGraph.Build(EditProject.For(clip, info.Duration), info.Width, info.Height, info.Fps, 0, new Dictionary<Guid, Overlay>(), null);
            var plan = EncoderPresets.Plan(VideoCodec.H264, QualityPreset.High, info.Width, info.Height, 10, 22, 40);
            var made = EditExporter.Export(clip, Path.Combine(dir, "edit.mp4"), graph, plan, null, CancellationToken.None);
            Assert.True(!ClipTranscoder.Probe(made.Path).Hdr, "the edit is SDR");
            using var grabber = new FrameGrabber(made.Path);
            var seen = grabber.Grab(0.3, 128, exact: true)!;
            Assert.True(Math.Abs(Middle(seen) - Expected(203)) <= 6, $"as the editor showed it: {Middle(seen)} for {Expected(203)}");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void A_clip_from_an_HDR_ring_carries_HDR10_tags_and_levels()
    {
        TestFfmpeg.Load();
        var (ring, video, audio) = RingMuxerTests.Feed(Path.Combine(Fixtures, "clip-av1-2tracks.mp4"));
        string dir = Folder();
        using (ring)
        {
            try
            {
                string sdr = RingMuxer.Write(Path.Combine(dir, "sdr.mp4"), video, audio, ring.Take(3)!);
                string hdr = RingMuxer.Write(Path.Combine(dir, "hdr.mp4"), video with { Hdr = true }, audio, ring.Take(3)!);
                Assert.True(!ClipTranscoder.Probe(sdr).Hdr, "an SDR ring: Rec. 709 as before");
                Assert.True(ClipTranscoder.Probe(hdr).Hdr, "an HDR ring: PQ");
                AVFormatContext* input = null;
                ClipTranscoder.Check(ClipTranscoder.OpenInput(&input, hdr), "the clip");
                try
                {
                    ClipTranscoder.Check(ClipTranscoder.ReadStreams(input), "the clip");
                    var par = input->streams[0]->codecpar;
                    Assert.Equal(AVColorPrimaries.AVCOL_PRI_BT2020, par->color_primaries, "BT.2020");
                    Assert.Equal(AVColorSpace.AVCOL_SPC_BT2020_NCL, par->color_space, "BT.2020 matrix");
                    var mastering = ffmpeg.av_packet_side_data_get(par->coded_side_data, par->nb_coded_side_data, AVPacketSideDataType.AV_PKT_DATA_MASTERING_DISPLAY_METADATA);
                    Assert.True(mastering != null, "the mastering screen's levels");
                    Assert.Equal(1000.0, ffmpeg.av_q2d(((AVMasteringDisplayMetadata*)mastering->data)->max_luminance), "mastered to 1000 nits");
                }
                finally
                {
                    ffmpeg.avformat_close_input(&input);
                }
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }
    }
}
