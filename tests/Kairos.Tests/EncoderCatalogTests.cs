using Kairos.App;
using Kairos.Engine;
using Kairos.Engine.Edit;
using Kairos.Settings;

namespace Kairos.Tests;

public static class EncoderCatalogTests
{
    static EncoderPlan PlanFor(VideoCodec c) =>
        EncoderPresets.Plan(c, QualityPreset.Ultra, 2560, 1440, 60, 22, 40);

    [Test]
    public static void Amd_only_machine_gets_amf_av1()
    {
        var pick = EncoderCatalog.Pick(VideoCodec.Av1, ["av1_texture_amf", "h265_texture_amf", "h264_texture_amf", "obs_x264"]);
        Assert.Equal("av1_texture_amf", pick.Id, "id");
        Assert.Equal(EncoderVendor.Amd, pick.Vendor, "vendor");
        Assert.Equal(VideoCodec.Av1, pick.Codec, "codec");
    }

    [Test]
    public static void Missing_codec_falls_back_to_the_next_one()
    {
        var pick = EncoderCatalog.Pick(VideoCodec.Av1, ["obs_nvenc_hevc_tex", "obs_nvenc_h264_tex"]);
        Assert.Equal("obs_nvenc_h264_tex", pick.Id, "H.264 next: it plays everywhere (HEVC only when asked for, SmartSetup.ManualCodec)");
        var h264Only = EncoderCatalog.Pick(VideoCodec.Hevc, ["obs_qsv11_v2"]);
        Assert.Equal("obs_qsv11_v2", h264Only.Id, "h264 qsv");
        Assert.Equal(VideoCodec.H264, h264Only.Codec, "codec");
    }

    [Test]
    public static void No_hardware_encoder_uses_x264()
    {
        var pick = EncoderCatalog.Pick(VideoCodec.Av1, ["obs_x264", "ffmpeg_aac"]);
        Assert.Equal("obs_x264", pick.Id, "id");
        Assert.Equal(EncoderVendor.Software, pick.Vendor, "vendor");
    }

    [Test]
    public static void Software_encoding_is_limited_to_1080p30()
    {
        Assert.Equal(((1920, 1080), 30), EncoderCatalog.LimitForSoftware((2560, 1440), 60), "1440p60");
        Assert.Equal(((1280, 720), 24), EncoderCatalog.LimitForSoftware((1280, 720), 24), "small stays");
        Assert.Equal(((2580, 1080), 30), EncoderCatalog.LimitForSoftware((3440, 1440), 60), "ultrawide keeps aspect");
    }

    /// <summary>
    /// NVENC, AMF and Quick Sync refuse H.264 wider than 4096: a 32:9 screen (5120x1440) at the default 1440p failed every
    /// card's H.264 start and walked down to HEVC or the CPU. Only Automatic had the cap.
    /// </summary>
    [Test]
    public static void Card_h264_is_narrowed_to_4096_wide()
    {
        var nvenc = EncoderCatalog.ById("obs_nvenc_h264_tex");
        Assert.Equal((4096, 1152), EncoderCatalog.LimitForH264((5120, 1440), nvenc), "32:9 at 1440p: 4096 wide, its shape kept");
        Assert.Equal((4096, 1728), EncoderCatalog.LimitForH264((5120, 2160), EncoderCatalog.ById("h264_texture_amf")), "AMD too, both sides even");
        Assert.Equal((3840, 2160), EncoderCatalog.LimitForH264((3840, 2160), nvenc), "4K: within the limit");
        Assert.Equal((4096, 1152), EncoderCatalog.LimitForH264((4096, 1152), EncoderCatalog.ById("obs_qsv11_v2")), "exactly the limit");
        Assert.Equal((5120, 1440), EncoderCatalog.LimitForH264((5120, 1440), EncoderCatalog.ById("obs_nvenc_hevc_tex")), "HEVC goes wider");
        Assert.Equal((5120, 1440), EncoderCatalog.LimitForH264((5120, 1440), EncoderCatalog.ById(EncoderCatalog.X264)), "x264: any width");
    }

    [Test]
    public static void Nvidia_settings_use_cqvbr()
    {
        var s = EncoderCatalog.Settings(PlanFor(VideoCodec.Av1), new EncoderChoice("obs_nvenc_av1_tex", EncoderVendor.Nvidia, VideoCodec.Av1));
        Assert.Equal("CQVBR", (string)s["rate_control"], "rc");
        Assert.Equal(22L, (long)s["target_quality"], "cq");
        Assert.Equal(60000L, (long)s["max_bitrate"], "max");
        Assert.Equal(false, (bool)s["lookahead"], "no cuda lookahead");
    }

    [Test]
    public static void The_light_step_makes_AMD_balanced_and_Intel_faster()
    {
        var amd = new EncoderChoice("h265_texture_amf", EncoderVendor.Amd, VideoCodec.Hevc);
        var intel = new EncoderChoice("obs_qsv11_v2", EncoderVendor.Intel, VideoCodec.H264);
        var cpu = new EncoderChoice("obs_x264", EncoderVendor.Software, VideoCodec.H264);
        var (plan, h264) = (PlanFor(VideoCodec.Hevc), PlanFor(VideoCodec.H264));
        var (amdFull, amdLight) = (EncoderCatalog.Settings(plan, amd), EncoderCatalog.Settings(plan, amd, light: true));
        Assert.Equal(("quality", "balanced"), ((string)amdFull["preset"], (string)amdLight["preset"]), "AMD: one preset faster");
        Assert.Equal((amdFull["cqp"], amdFull["bitrate"]), (amdLight["cqp"], amdLight["bitrate"]), "the same quality number and ceiling");
        var (intelFull, intelLight) = (EncoderCatalog.Settings(h264, intel), EncoderCatalog.Settings(h264, intel, light: true));
        Assert.Equal(("TU4", "TU6"), ((string)intelFull["target_usage"], (string)intelLight["target_usage"]), "Intel: two speeds faster");
        Assert.Equal(intelFull["icq_quality"], intelLight["icq_quality"], "the same quality number");
        Assert.Equal(EncoderCatalog.Settings(h264, cpu)["preset"], EncoderCatalog.Settings(h264, cpu, light: true)["preset"], "the CPU's encoder has no light step");
    }

    [Test]
    public static void Amd_settings_use_qvbr_quality_level()
    {
        var s = EncoderCatalog.Settings(PlanFor(VideoCodec.Hevc), new EncoderChoice("h265_texture_amf", EncoderVendor.Amd, VideoCodec.Hevc));
        Assert.Equal("QVBR", (string)s["rate_control"], "rc");
        Assert.Equal(34L, (long)s["cqp"], "Ultra: AMF's level runs the other way (cq 18 was a low level)");
        Assert.Equal("quality", (string)s["preset"], "preset");
        Assert.Equal("HevcPeakBitrate=69000000 HevcVBVBufferSize=69000000 HevcTargetBitrate=69000000", (string)s["ffmpeg_opts"], "the plan's cap on AMF's own HEVC properties");
    }

    /// <summary>
    /// AMF's QVBR level runs 1 (worst) to 51 (best, AMD's default 23): the NVENC-style CQ sent as it was made Ultra AMD's
    /// lowest preset and every one blocky (two users' reports, RX 9060 XT and 9070 XT).
    /// </summary>
    [Test]
    public static void Amd_quality_level_is_highest_at_ultra()
    {
        foreach (var codec in new[] { VideoCodec.H264, VideoCodec.Hevc, VideoCodec.Av1 })
        {
            long Level(QualityPreset q) => EncoderCatalog.AmfQvbrLevel(EncoderPresets.Plan(codec, q, 2560, 1440, 60, 22, 40).Cq, codec);
            Assert.Equal((34L, 31L, 28L, 24L), (Level(QualityPreset.Ultra), Level(QualityPreset.High), Level(QualityPreset.Balanced), Level(QualityPreset.Light)),
                $"{codec} at 1440p60: Ultra the highest, Light about AMD's default");
        }
        Assert.Equal(51L, EncoderCatalog.AmfQvbrLevel(1, VideoCodec.H264), "the sharpest CQ: AMF's best");
        Assert.Equal(1L, EncoderCatalog.AmfQvbrLevel(63, VideoCodec.Av1), "AV1's worst CQ: AMF's worst");
        Assert.Equal((42L, 16L), (EncoderCatalog.AmfQvbrLevel(12, VideoCodec.Av1), EncoderCatalog.AmfQvbrLevel(45, VideoCodec.Av1)),
            "Custom's 12-45 on AV1: inside AMF's 1-51 (45 was sent as 45 before)");
        Assert.Equal((51L, 1L), (EncoderCatalog.AmfQvbrLevel(0, VideoCodec.Hevc), EncoderCatalog.AmfQvbrLevel(60, VideoCodec.H264)), "kept inside 1-51");
    }

    /// <summary>obs-ffmpeg sends QVBR no bitrate, so AMF kept its own 30 Mbps peak: the plan's cap goes on AMF's properties, never under that.</summary>
    [Test]
    public static void Amd_gets_the_cap_through_its_own_options()
    {
        string Opts(VideoCodec codec, QualityPreset q, int w, int h, int mbps = 40) =>
            (string)EncoderCatalog.Settings(EncoderPresets.Plan(codec, q, w, h, 60, 22, mbps),
                new EncoderChoice("amf", EncoderVendor.Amd, codec))["ffmpeg_opts"];
        Assert.Equal("PeakBitrate=90000000 VBVBufferSize=90000000 TargetBitrate=90000000", Opts(VideoCodec.H264, QualityPreset.Ultra, 2560, 1440), "H.264 Ultra 1440p60: no prefix");
        Assert.Equal("PeakBitrate=100000000 VBVBufferSize=100000000 TargetBitrate=100000000", Opts(VideoCodec.H264, QualityPreset.Custom, 2560, 1440, 200),
            "AMF's H.264 takes 100 Mbps at most");
        Assert.Equal("Av1PeakBitrate=200000000 Av1VBVBufferSize=200000000 Av1TargetBitrate=200000000", Opts(VideoCodec.Av1, QualityPreset.Custom, 2560, 1440, 200), "AV1: no such limit");
        Assert.Equal("PeakBitrate=30000000 VBVBufferSize=30000000 TargetBitrate=30000000", Opts(VideoCodec.H264, QualityPreset.Light, 1920, 1080),
            "Light 1080p60 (a 14.6 Mbps plan): never under AMF's own 30 Mbps peak");
        Assert.Equal("HevcPeakBitrate=30000000 HevcVBVBufferSize=30000000 HevcTargetBitrate=30000000", Opts(VideoCodec.Hevc, QualityPreset.Balanced, 1920, 1080), "HEVC too");
    }

    /// <summary>
    /// A start that fails with the cap is tried once more without it (and without B-frames, as NVIDIA's retry) before
    /// another encoder or the CPU; NVIDIA's retry as before.
    /// </summary>
    [Test]
    public static void A_failed_amd_start_retries_without_its_cap_first()
    {
        var plan = PlanFor(VideoCodec.H264);
        var amd = new EncoderChoice("h264_texture_amf", EncoderVendor.Amd, VideoCodec.H264);
        var fallback = new EncoderFallback();
        Assert.True(fallback.Failed(amd.Id, withBFrames: EncoderCatalog.RetriesLighter(amd, plan)), "try again");
        Assert.True(fallback.NoBFrames(amd.Id) && fallback.Excluded.Count == 0, "the same encoder");
        var retry = amd with { NoBFrames = true }; // as CapturePipeline.Build makes it
        var s = EncoderCatalog.Settings(plan, retry);
        Assert.True(!s.ContainsKey("ffmpeg_opts") && s["bf"] is 0L && s["cqp"] is 34L, "without the cap and B-frames, at the same level");
        Assert.True(fallback.Failed(amd.Id, withBFrames: EncoderCatalog.RetriesLighter(retry, plan)) && fallback.Excluded.Contains(amd.Id), "failed again: the next encoder");
        var nvenc = new EncoderChoice("obs_nvenc_h264_tex", EncoderVendor.Nvidia, VideoCodec.H264);
        Assert.True(EncoderCatalog.RetriesLighter(nvenc, plan) && !EncoderCatalog.RetriesLighter(nvenc, plan with { BFrames = 0 }) && !EncoderCatalog.RetriesLighter(nvenc, null),
            "NVIDIA: only when it had B-frames");
        Assert.True(!EncoderCatalog.RetriesLighter(new EncoderChoice("obs_qsv11_v2", EncoderVendor.Intel, VideoCodec.H264), plan)
                    && !EncoderCatalog.RetriesLighter(EncoderCatalog.ById(EncoderCatalog.X264), plan), "Intel and the CPU: the next encoder at once");
    }

    /// <summary>
    /// The encoder speed (p1-p5) reaches every encoder as three speeds; at p5 each is as it was (AMD "quality", Intel TU4, x264
    /// the thread count's preset), and the light step is one faster on AMD and Intel.
    /// </summary>
    [Test]
    public static void Encoder_speed_reaches_every_encoder()
    {
        string[] presets = ["p1", "p2", "p3", "p4", "p5"];
        string Key(EncoderChoice c, string key, bool light = false) =>
            string.Join(",", presets.Select(p => (string)EncoderCatalog.Settings(PlanFor(c.Codec) with { Preset = p }, c, light)[key]));
        var amd = new EncoderChoice("h264_texture_amf", EncoderVendor.Amd, VideoCodec.H264);
        var intel = new EncoderChoice("obs_qsv11_v2", EncoderVendor.Intel, VideoCodec.H264);
        var nvenc = new EncoderChoice("obs_nvenc_h264_tex", EncoderVendor.Nvidia, VideoCodec.H264);
        var cpu = EncoderCatalog.ById(EncoderCatalog.X264);
        Assert.Equal("speed,speed,balanced,balanced,quality", Key(amd, "preset"), "AMD");
        Assert.Equal("speed,speed,speed,speed,balanced", Key(amd, "preset", light: true), "AMD, light: one faster");
        Assert.Equal("TU7,TU7,TU6,TU6,TU4", Key(intel, "target_usage"), "Intel");
        Assert.Equal("TU7,TU7,TU7,TU7,TU6", Key(intel, "target_usage", light: true), "Intel, light: one faster");
        Assert.Equal("p1,p2,p3,p4,p5", Key(nvenc, "preset"), "NVIDIA: its own presets, as before");
        Assert.Equal("ultrafast,ultrafast,superfast,superfast,veryfast", Key(cpu, "preset"), "x264: the thread count's preset at best, faster below it");
        Assert.Equal(Key(cpu, "preset"), Key(cpu, "preset", light: true), "x264: no light step");
        Assert.Equal("ultrafast,ultrafast,ultrafast,ultrafast,superfast", Key(cpu with { X264Preset = "superfast" }, "preset"), "4-5 threads: never past ultrafast");
        Assert.Equal("ultrafast,ultrafast,ultrafast,ultrafast,ultrafast", Key(cpu with { X264Preset = "ultrafast" }, "preset"), "fewer: ultrafast throughout");
        Assert.Equal("quality", (string)EncoderCatalog.Settings(PlanFor(VideoCodec.H264) with { Preset = "p7" }, amd)["preset"], "p6-p7: as p5");
        Assert.Equal((2, 2, 1), (EncoderCatalog.SpeedStep("junk", false), EncoderCatalog.SpeedStep("", false), EncoderCatalog.SpeedStep("p5", true)), "anything else: as p5; light: one faster");
        var x264Plan = EncoderPresets.Plan(VideoCodec.H264, QualityPreset.Ultra, 1920, 1080, 30, 22, 40, preset: "p3");
        Assert.Equal("superfast", (string)EncoderCatalog.Settings(x264Plan, cpu)["preset"], "the CPU's plan carries the speed");
    }

    /// <summary>
    /// The light step is taken only where it records lighter: NVIDIA's always, AMD's and Intel's not at their fastest
    /// already (it would rebuild, and empty the replay, for nothing), the CPU's never.
    /// </summary>
    [Test]
    public static void The_light_step_only_where_it_changes_something()
    {
        Assert.True(EncoderCatalog.LightStepHelps(EncoderVendor.Nvidia, "p1") && EncoderCatalog.LightStepHelps(EncoderVendor.Nvidia, "p5"), "NVIDIA: its CUDA passes");
        Assert.True(!EncoderCatalog.LightStepHelps(EncoderVendor.Amd, "p1") && !EncoderCatalog.LightStepHelps(EncoderVendor.Intel, "p2"), "AMD and Intel at their fastest: nothing lighter");
        Assert.True(EncoderCatalog.LightStepHelps(EncoderVendor.Amd, "p3") && EncoderCatalog.LightStepHelps(EncoderVendor.Intel, "p5"), "else one faster");
        Assert.True(!EncoderCatalog.LightStepHelps(EncoderVendor.Software, "p5"), "the CPU: none");
        var p1080 = new VideoSettings { Fps = 60, Resolution = OutputResolution.P1080, Preset = "p1" };
        Assert.Equal(LagRelief.HalfRate, LagRelief.Next(p1080, 0, LagRelief.Cpu, EncoderCatalog.LightStepHelps(EncoderVendor.Amd, p1080.Preset)), "AMD at p1: 30 fps first");
    }

    /// <summary>CapturePipeline passes strings, longs and bools to libobs and drops anything else (an int would be lost).</summary>
    [Test]
    public static void Every_setting_is_a_string_a_long_or_a_bool()
    {
        foreach (var codec in new[] { VideoCodec.H264, VideoCodec.Hevc, VideoCodec.Av1 })
            foreach (var choice in EncoderCatalog.IdsOf(codec).Select(EncoderCatalog.ById).Append(EncoderCatalog.ById(EncoderCatalog.X264)))
                foreach (var s in new[] { EncoderCatalog.Settings(PlanFor(codec), choice), EncoderCatalog.Settings(PlanFor(codec), choice with { NoBFrames = true }, light: true) })
                    Assert.True(s.Values.All(v => v is string or long or bool), $"{choice.Id}: " + string.Join(", ", s.Select(p => $"{p.Key}={p.Value.GetType().Name}")));
    }

    /// <summary>The editor's export through AMF takes the same level as a recording (it had the same inversion).</summary>
    [Test]
    public static void The_editors_amd_export_takes_the_same_level()
    {
        string Option(string name, VideoCodec codec, string key) => EditExporter.Pass.Options(name, PlanFor(codec)).Single(o => o.Item1 == key).Item2;
        Assert.Equal("34", Option("av1_amf", VideoCodec.Av1, "qvbr_quality_level"), "AV1's 1-63 CQ scaled first");
        Assert.Equal("34", Option("hevc_amf", VideoCodec.Hevc, "qvbr_quality_level"), "HEVC");
        Assert.Equal("34", Option("h264_amf", VideoCodec.H264, "qvbr_quality_level"), "H.264");
        Assert.Equal("18", Option("h264_nvenc", VideoCodec.H264, "cq"), "NVIDIA's CQ as it was");
    }

    /// <summary>
    /// The export page offers AV1 on any card; on one without it (RX 6000, RTX 30) the export falls to the H.264 encoders,
    /// which read the AV1 plan's CQ (1-63) on their own 1-51 scale: Light's 34 gave AMF level 18 and NVENC cq 34, both far
    /// softer than the same export in H.264.
    /// </summary>
    [Test]
    public static void An_av1_export_that_falls_to_h264_keeps_its_quality()
    {
        var av1 = EncoderPresets.Plan(VideoCodec.Av1, QualityPreset.Light, 2560, 1440, 60, 22, 40);
        var h264 = EncoderPresets.Plan(VideoCodec.H264, QualityPreset.Light, 2560, 1440, 60, 22, 40);
        string Option(string name, string key) => EditExporter.Pass.Options(name, EditExporter.ForEncoder(av1, av1Plan: true, name)).Single(o => o.Item1 == key).Item2;
        Assert.Equal("24", Option("h264_amf", "qvbr_quality_level"), "AV1's CQ 34 is H.264's 28: AMF level 24, not 18");
        Assert.Equal(Option("av1_amf", "qvbr_quality_level"), Option("h264_amf", "qvbr_quality_level"), "the same level whichever AMF encoder opens");
        Assert.Equal(h264.Cq.ToString(System.Globalization.CultureInfo.InvariantCulture), Option("h264_nvenc", "cq"), "NVIDIA's H.264: H.264's own CQ");
        Assert.Equal("34", Option("av1_nvenc", "cq"), "an AV1 encoder: the plan as it is");
        Assert.True(EditExporter.ForEncoder(h264, av1Plan: false, "h264_amf") == h264, "an H.264 plan: as it is");
    }

    /// <summary>
    /// x264 at a faster speed writes more at the same CRF (ultrafast about twice veryfast) and CRF alone has no cap, past
    /// the max the replay is sized for (its oldest seconds dropped): below best quality it is held to the plan's max
    /// (obs-x264's VBR: CRF with that cap); at best quality as before.
    /// </summary>
    [Test]
    public static void A_faster_x264_is_held_to_the_cap_the_replay_is_sized_for()
    {
        var cpu = EncoderCatalog.ById(EncoderCatalog.X264);
        var plan = EncoderPresets.Plan(VideoCodec.H264, QualityPreset.High, 1920, 1080, 30, 22, 40, preset: "p1");
        var fast = EncoderCatalog.Settings(plan, cpu);
        Assert.True(fast["preset"] is "ultrafast" && fast["rate_control"] is "VBR" && fast["bitrate"] is long b && b == plan.MaxBitrateKbps && fast["crf"] is long,
            "p1: ultrafast at its CRF, under the plan's cap");
        Assert.True(EncoderCatalog.Settings(plan with { Preset = "p4" }, cpu)["rate_control"] is "VBR", "p4: capped too");
        var best = EncoderCatalog.Settings(plan with { Preset = "p5" }, cpu);
        Assert.True(best["rate_control"] is "CRF" && !best.ContainsKey("bitrate") && best["preset"] is "veryfast", "p5: as before");
    }

    [Test]
    public static void Intel_settings_use_icq()
    {
        var s = EncoderCatalog.Settings(PlanFor(VideoCodec.H264), new EncoderChoice("obs_qsv11_v2", EncoderVendor.Intel, VideoCodec.H264));
        Assert.Equal("ICQ", (string)s["rate_control"], "rc");
        Assert.Equal(18L, (long)s["icq_quality"], "quality");
        Assert.Equal("TU4", (string)s["target_usage"], "usage");
    }

    [Test]
    public static void Software_settings_use_crf_veryfast()
    {
        var plan = EncoderPresets.Plan(VideoCodec.H264, QualityPreset.Ultra, 1920, 1080, 30, 22, 40);
        var s = EncoderCatalog.Settings(plan, new EncoderChoice("obs_x264", EncoderVendor.Software, VideoCodec.H264));
        Assert.Equal("CRF", (string)s["rate_control"], "rc");
        Assert.Equal("veryfast", (string)s["preset"], "preset");
    }

    /// <summary>An encoder that could not start is left out of the next pick, down to x264, which runs anywhere.</summary>
    [Test]
    public static void A_failed_encoder_is_left_out_of_the_next_pick()
    {
        var fallback = new EncoderFallback();
        string[] amd = ["av1_texture_amf", "h265_texture_amf", "h264_texture_amf", "obs_x264"];
        Assert.Equal("h265_texture_amf", EncoderCatalog.Pick(VideoCodec.Hevc, fallback.Usable(amd)).Id, "the wanted one first");
        Assert.True(fallback.Failed("h265_texture_amf"), "noted: try the next");
        Assert.Equal("h264_texture_amf", EncoderCatalog.Pick(VideoCodec.Hevc, fallback.Usable(amd)).Id, "AMD's H.264 next");
        Assert.True(fallback.Failed("h264_texture_amf"), "noted again");
        Assert.Equal("av1_texture_amf", EncoderCatalog.Pick(VideoCodec.Hevc, fallback.Usable(amd)).Id, "AMD's AV1 where the card has it");
        Assert.True(fallback.Failed("av1_texture_amf"), "noted");
        var last = EncoderCatalog.Pick(VideoCodec.Hevc, fallback.Usable(amd));
        Assert.Equal("obs_x264", last.Id, "then the CPU");
        Assert.True(!fallback.Failed("obs_x264"), "x264 failing is the end: nothing left to try");
        Assert.True(!fallback.Failed("h265_texture_amf"), "an encoder already noted is not tried again");
        Assert.Equal("h265_texture_amf,h264_texture_amf,av1_texture_amf", string.Join(",", fallback.Excluded), "for the log and the status");
    }

    [Test]
    public static void An_encoder_is_described_by_codec_and_vendor()
    {
        Text.Language = "en";
        Assert.Equal("HEVC (AMD)", EncoderCatalog.Describe(new EncoderChoice("h265_texture_amf", EncoderVendor.Amd, VideoCodec.Hevc)), "hardware");
        Assert.Equal("H.264 (CPU)", EncoderCatalog.Describe(new EncoderChoice("obs_x264", EncoderVendor.Software, VideoCodec.H264)), "software");
        Assert.Equal("AV1 (NVIDIA)", EncoderCatalog.Describe(new EncoderChoice("obs_nvenc_av1_tex", EncoderVendor.Nvidia, VideoCodec.Av1)), "nvidia");
    }

    /// <summary>NVENC takes HEVC B-frames from Turing (RTX, GTX 16 but the 1650) on; older cards fail to start with them.</summary>
    [Test]
    public static void Hevc_b_frames_only_where_the_card_has_them()
    {
        Assert.True(Gpus.NvencHevcBFrames("NVIDIA GeForce RTX 3050") && Gpus.NvencHevcBFrames("NVIDIA GeForce GTX 1660 SUPER")
                    && Gpus.NvencHevcBFrames("NVIDIA GeForce GTX 1650 SUPER"), "Turing and newer");
        Assert.True(!Gpus.NvencHevcBFrames("NVIDIA GeForce GTX 1060 6GB") && !Gpus.NvencHevcBFrames("NVIDIA GeForce GTX 960")
                    && !Gpus.NvencHevcBFrames("NVIDIA GeForce MX450") && !Gpus.NvencHevcBFrames("NVIDIA GeForce GTX 1650"), "Pascal, Maxwell, MX, the 1650");
        var pascal = new EncoderChoice("obs_nvenc_hevc_tex", EncoderVendor.Nvidia, VideoCodec.Hevc) { NoBFrames = true };
        Assert.Equal(0L, (long)EncoderCatalog.Settings(PlanFor(VideoCodec.Hevc), pascal)["bf"], "no B-frames asked of a Pascal card");
        Assert.Equal(2L, (long)EncoderCatalog.Settings(PlanFor(VideoCodec.Hevc), pascal with { NoBFrames = false })["bf"], "an RTX card keeps them");
    }

    [Test]
    public static void Hevc_uses_its_middle_b_frame_as_a_reference_and_nothing_else_changes()
    {
        var hevc = new EncoderChoice("obs_nvenc_hevc_tex", EncoderVendor.Nvidia, VideoCodec.Hevc);
        var s = EncoderCatalog.Settings(PlanFor(VideoCodec.Hevc), hevc);
        Assert.Equal(2L, (long)s["bframe_ref_mode"], "HEVC: the middle B-frame (measured: no worse, a little smaller)");
        Assert.True((string)s["preset"] == "p5" && (long)s["keyint_sec"] == 1 && (string)s["rate_control"] == "CQVBR", "p5, 1 s key frames, CQ as before");
        Assert.True(!EncoderCatalog.Settings(PlanFor(VideoCodec.Hevc), hevc with { NoBFrames = true }).ContainsKey("bframe_ref_mode"), "no B-frames: nothing to refer to");
        Assert.True(!EncoderCatalog.Settings(PlanFor(VideoCodec.Av1), new EncoderChoice("obs_nvenc_av1_tex", EncoderVendor.Nvidia, VideoCodec.Av1)).ContainsKey("bframe_ref_mode"),
            "AV1: measured 0.15 VMAF lower with it: left off");
        Assert.True(!EncoderCatalog.Settings(PlanFor(VideoCodec.H264), new EncoderChoice("obs_nvenc_h264_tex", EncoderVendor.Nvidia, VideoCodec.H264)).ContainsKey("bframe_ref_mode"),
            "H.264: as before");
    }

    [Test]
    public static void Split_encoding_only_for_4k_at_120_on_a_card_with_two_nvencs()
    {
        var hevc = new EncoderChoice("obs_nvenc_hevc_tex", EncoderVendor.Nvidia, VideoCodec.Hevc);
        var av1 = new EncoderChoice("obs_nvenc_av1_tex", EncoderVendor.Nvidia, VideoCodec.Av1);
        const string Card = "NVIDIA GeForce RTX 4070 Ti";
        Assert.True(EncoderCatalog.SplitsFrames(hevc, 2160, 120, Card) && EncoderCatalog.SplitsFrames(av1, 2160, 144, Card), "4K at 120 and more");
        Assert.True(!EncoderCatalog.SplitsFrames(hevc, 2160, 60, Card) && !EncoderCatalog.SplitsFrames(hevc, 1440, 240, Card), "one NVENC keeps up");
        Assert.True(!EncoderCatalog.SplitsFrames(new EncoderChoice("obs_nvenc_h264_tex", EncoderVendor.Nvidia, VideoCodec.H264), 2160, 120, Card), "H.264: never");
        Assert.True(!EncoderCatalog.SplitsFrames(hevc, 2160, 120, "NVIDIA GeForce RTX 4070") && !EncoderCatalog.SplitsFrames(hevc, 2160, 120, "NVIDIA GeForce RTX 4090 Laptop GPU"),
            "one NVENC, or a laptop chip");
        Assert.True(Gpus.TwoNvencs("NVIDIA GeForce RTX 4070 Ti SUPER") && Gpus.TwoNvencs("NVIDIA GeForce RTX 4080 SUPER") && Gpus.TwoNvencs("NVIDIA GeForce RTX 5090")
                    && Gpus.TwoNvencs("NVIDIA GeForce RTX 5070 Ti"), "the cards with two");
        Assert.True(!Gpus.TwoNvencs("NVIDIA GeForce RTX 5070") && !Gpus.TwoNvencs("NVIDIA GeForce RTX 3090") && !Gpus.TwoNvencs(null), "the cards with one");
        Assert.Equal(2L, (long)EncoderCatalog.Settings(PlanFor(VideoCodec.Hevc), hevc with { SplitEncode = true })["split_encode"], "two strips");
        Assert.True(!EncoderCatalog.Settings(PlanFor(VideoCodec.Hevc), hevc).ContainsKey("split_encode"), "else NVIDIA's own choice, as before");
    }

    /// <summary>
    /// Intel's plugin took about half a second of the engine's thread after every start (479-494 ms in real logs) on
    /// PCs where Quick Sync may never record: it loads only where libobs draws on an Intel chip that has it.
    /// </summary>
    [Test]
    public static void Quick_sync_loads_only_where_intel_draws()
    {
        Assert.True(!ObsHost.WantsQsv("NVIDIA GeForce RTX 4070 Ti") && !ObsHost.WantsQsv("AMD Radeon RX 7800 XT"), "NVIDIA and AMD: never loaded");
        Assert.True(ObsHost.WantsQsv("Intel(R) UHD Graphics 770") && ObsHost.WantsQsv("Intel(R) Arc(TM) A770 Graphics"), "an Intel chip or card: loaded");
        Assert.True(!ObsHost.WantsQsv("Intel(R) HD Graphics 4600") && !ObsHost.WantsQsv(null), "Haswell, or no adapter known: never");
    }

    /// <summary>A start that fails with B-frames is tried once more on the same encoder without them.</summary>
    [Test]
    public static void A_failed_start_with_b_frames_retries_without_them_first()
    {
        var fallback = new EncoderFallback();
        Assert.True(fallback.Failed("obs_nvenc_hevc_tex", withBFrames: true), "try again");
        Assert.True(fallback.NoBFrames("obs_nvenc_hevc_tex") && fallback.Excluded.Count == 0, "the same encoder, without B-frames");
        Assert.True(fallback.Failed("obs_nvenc_hevc_tex", withBFrames: false), "failed again: the next encoder");
        Assert.Equal("obs_nvenc_hevc_tex", string.Join(",", fallback.Excluded), "left out now");
    }
}
