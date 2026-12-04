using Kairos.Engine;
using Kairos.Settings;

namespace Kairos.Tests;

/// <summary>"Automatic": what the hardware can record best, from the reports people sent.</summary>
public static class SmartSetupTests
{
    static HardwareProfile Pc(string gpu, string cpu, int threads, int width = 1920, int height = 1080, int hz = 144, bool battery = false,
        params string[] others) =>
        new(gpu, [gpu, .. others], null, threads, cpu, hz, width, height, battery);

    static readonly string[] Rtx40 = ["obs_nvenc_av1_tex", "obs_nvenc_hevc_tex", "obs_nvenc_h264_tex", "obs_x264"];
    static readonly string[] Nvenc = ["obs_nvenc_hevc_tex", "obs_nvenc_h264_tex", "obs_x264"];

    static string Line(SmartChoice c) => $"{c.Encoder.Id} {c.Resolution} {c.Fps} {c.Quality}{(c.Encoder.NoBFrames ? " noB" : "")}";

    [Test]
    public static void An_rtx_3050_records_h264()
    {
        var c = SmartSetup.Choose(Pc("NVIDIA GeForce RTX 3050", "Intel(R) Core(TM) i5-10400F", 12), Nvenc);
        Assert.Equal("obs_nvenc_h264_tex Native 60 High", Line(c), "H.264: it plays everywhere");
    }

    [Test]
    public static void Automatic_records_h264_on_every_card()
    {
        // H.264 for everyone, the most stable and it plays everywhere; AV1 and HEVC are a choice.
        // A user (GTX 1660 Ti, 1.0.1) had HEVC clips black in Windows' player without the HEVC extension.
        Assert.Equal("obs_nvenc_h264_tex Native 60 High",
            Line(SmartSetup.Choose(Pc("NVIDIA GeForce GTX 1660 Ti", "AMD Ryzen 5 5600GT with Radeon Graphics", 12, hz: 180), Nvenc)), "a card without AV1");
        Assert.Equal("obs_nvenc_h264_tex Native 60 High",
            Line(SmartSetup.Choose(Pc("NVIDIA GeForce RTX 4070 Ti", "Intel Core i7-13700K", 24, 2560, 1440), Rtx40)), "a card with AV1: still H.264");
        Assert.Equal("h264_texture_amf Native 60 High",
            Line(SmartSetup.Choose(Pc("AMD Radeon RX 7800 XT", "AMD Ryzen 7 7800X3D", 16), ["av1_texture_amf", "h265_texture_amf", "h264_texture_amf", "obs_x264"])),
            "AMD too");
    }

    [Test]
    public static void A_chosen_format_the_card_lacks_falls_to_h264()
    {
        // A 1.0.1 updater on manual AV1 with a GTX 1660 Ti: H.264, never HEVC by itself.
        Assert.Equal(VideoCodec.H264, SmartSetup.ManualCodec(VideoCodec.Av1, Nvenc), "no AV1 on the card: H.264");
        Assert.Equal(VideoCodec.Hevc, SmartSetup.ManualCodec(VideoCodec.Hevc, Nvenc), "a format the card has: kept as chosen");
        Assert.Equal(VideoCodec.Av1, SmartSetup.ManualCodec(VideoCodec.Av1, Rtx40), "AV1 chosen on a card with it: AV1");
        Assert.Equal(VideoCodec.H264, SmartSetup.ManualCodec(VideoCodec.Av1, ["obs_x264"]), "no card encoder at all: H.264 on the CPU");
        var pc = Pc("NVIDIA GeForce GTX 1660 Ti", "AMD Ryzen 5 5600GT with Radeon Graphics", 12);
        Assert.Equal("obs_nvenc_h264_tex", SmartSetup.PickChosen(VideoCodec.Av1, Nvenc, pc).Id, "the engine's pick: H.264");
    }

    [Test]
    public static void A_laptop_whose_integrated_chip_has_av1_asks_the_card_that_records()
    {
        // An RTX 3060 laptop with a Radeon 780M: NVIDIA records (it comes first), and it has no AV1.
        string[] laptop = ["obs_nvenc_hevc_tex", "obs_nvenc_h264_tex", "av1_texture_amf", "h264_texture_amf", "obs_x264"];
        var pc = Pc("NVIDIA GeForce RTX 3060 Laptop GPU", "AMD Ryzen 7 7840HS", 16);
        Assert.Equal("obs_nvenc_h264_tex", SmartSetup.Choose(pc, laptop).Encoder.Id, "Automatic: H.264 on the NVIDIA card");
        Assert.Equal(VideoCodec.H264, SmartSetup.ManualCodec(VideoCodec.Av1, laptop), "manual AV1: no AV1 on the card that records");
        Assert.Equal("obs_nvenc_h264_tex", SmartSetup.PickChosen(VideoCodec.Av1, laptop, pc).Id, "and that card records it");
    }

    [Test]
    public static void A_gtx_960_with_an_old_driver_records_on_the_cpu()
    {
        // NVENC did not load (outdated driver); the HD 4600 is a Haswell iGPU and the screen is on the GTX 960.
        var pc = Pc("NVIDIA GeForce GTX 960", "Intel(R) Core(TM) i7-4790 CPU", 8, others: "Intel(R) HD Graphics 4600");
        var c = SmartSetup.Choose(pc, ["obs_qsv11_v2", "obs_qsv11_hevc", "obs_x264"]);
        Assert.Equal("obs_x264 P720 30 Balanced", Line(c), "no Quick Sync off a screen it does not drive: x264 at 720p30");
        Assert.Equal("veryfast", c.Encoder.X264Preset, "eight threads: veryfast");
    }

    [Test]
    public static void A_weak_nvenc_chip_starts_on_the_next_encoder()
    {
        // An MX150 laptop whose Intel chip libobs draws on: Quick Sync; a GT 1030 desktop: the CPU at its light settings.
        var laptop = Pc("NVIDIA GeForce MX150", "Intel(R) Core(TM) i5-8250U", 8, others: "Intel(R) UHD Graphics 620") with { RenderGpu = "Intel(R) UHD Graphics 620" };
        Assert.Equal("obs_qsv11_v2", SmartSetup.Choose(laptop, ["obs_nvenc_h264_tex", "obs_qsv11_v2", "obs_x264"]).Encoder.Id, "MX150: Quick Sync");
        Assert.Equal("obs_x264 P720 30 Balanced", Line(SmartSetup.Choose(Pc("NVIDIA GeForce GT 1030", "Intel(R) Core(TM) i5-9400F", 6), Nvenc)), "GT 1030: the CPU");
        Assert.Equal("obs_x264", SmartSetup.Choose(Pc("NVIDIA GeForce 940MX", "Intel(R) Core(TM) i5-7200U", 4), Nvenc).Encoder.Id, "940MX");
        Assert.Equal("obs_nvenc_h264_tex", SmartSetup.Choose(Pc("NVIDIA GeForce GTX 980M", "Intel(R) Core(TM) i7-4720HQ", 8), Nvenc).Encoder.Id, "980M: the GTX 970's encoder, kept");
        Assert.True(Gpus.WeakNvenc("NVIDIA GeForce MX110") && Gpus.WeakNvenc("NVIDIA GeForce MX130") && Gpus.WeakNvenc("NVIDIA GeForce GTX 960M")
                    && Gpus.WeakNvenc("NVIDIA GeForce 920M"), "the list");
        Assert.True(!Gpus.WeakNvenc("NVIDIA GeForce MX450") && !Gpus.WeakNvenc("NVIDIA GeForce GTX 965M")                    && !Gpus.WeakNvenc("NVIDIA GeForce GTX 960") && !Gpus.WeakNvenc(null), "not on it");
        Assert.Equal("obs_nvenc_h264_tex", SmartSetup.PickChosen(VideoCodec.H264, Nvenc, Pc("NVIDIA GeForce MX150", "Intel(R) Core(TM) i5-8250U", 8)).Id,
            "a format chosen by hand: as chosen (its start falls back by itself when the chip has no NVENC)");
    }

    [Test]
    public static void A_gtx_1060_records_h264_at_its_screen_size()
    {
        var c = SmartSetup.Choose(Pc("NVIDIA GeForce GTX 1060 6GB", "AMD Ryzen 5 3600", 12, 2560, 1440), Nvenc);
        Assert.Equal("obs_nvenc_h264_tex Native 60 High", Line(c), "Pascal: H.264, 1440p kept");
    }

    [Test]
    public static void A_240_hz_screen_still_records_60()
    {
        var c = SmartSetup.Choose(Pc("NVIDIA GeForce RTX 3070 Ti", "AMD Ryzen 7 5800X", 16, hz: 240), Nvenc);
        Assert.Equal("obs_nvenc_h264_tex Native 60 High", Line(c), "1080p at 60: what every site plays");
        var slow = SmartSetup.Choose(Pc("NVIDIA GeForce RTX 3070 Ti", "AMD Ryzen 7 5800X", 16, hz: 50), Nvenc);
        Assert.Equal(50, slow.Fps, "never above the screen's own rate");
    }

    [Test]
    public static void A_4k_screen_records_up_to_1440p_and_an_apu_less()
    {
        Assert.Equal("obs_nvenc_h264_tex P1440 60 High", Line(SmartSetup.Choose(Pc("NVIDIA GeForce RTX 4070 Ti", "Intel Core i7-13700K", 24, 3840, 2160), Rtx40)),
            "Ada on a 4K screen: 1440p (H.264 at 4K would be huge)");
        Assert.Equal("obs_nvenc_h264_tex P1440 60 High", Line(SmartSetup.Choose(Pc("NVIDIA GeForce GTX 1070", "Intel Core i7-8700", 12, 3840, 2160), Nvenc)),
            "Pascal on a 4K screen: the same");
        var ally = Pc("AMD Radeon(TM) Graphics", "AMD Ryzen Z2 A", 8, hz: 120, battery: true);
        Assert.Equal("h264_texture_amf Native 60 Light", Line(SmartSetup.Choose(ally, ["h264_texture_amf", "obs_x264"])),
            "an APU (1080p, balanced) on battery: one step lighter");
    }

    [Test]
    public static void The_card_comes_before_the_codec()
    {
        var pick = EncoderCatalog.Pick(VideoCodec.Av1, ["obs_nvenc_hevc_tex", "obs_qsv11_av1"]);
        Assert.Equal("obs_nvenc_hevc_tex", pick.Id, "NVIDIA's HEVC before Intel's AV1");
    }

    [Test]
    public static void Old_intel_graphics_are_told_apart()
    {
        Assert.True(Gpus.IsOldIntel("Intel(R) HD Graphics 4600"), "HD 4600");
        Assert.True(Gpus.IsOldIntel("Intel(R) HD Graphics"), "HD Graphics");
        Assert.True(Gpus.IsOldIntel("Intel(R) Iris(TM) Pro Graphics 5200"), "Iris Pro 5200");
        Assert.True(!Gpus.IsOldIntel("Intel(R) HD Graphics 530") && !Gpus.IsOldIntel("Intel(R) UHD Graphics 770") && !Gpus.IsOldIntel("Intel(R) Iris(R) Xe Graphics")
                    && !Gpus.IsOldIntel("Intel(R) Arc(TM) A770 Graphics") && !Gpus.IsOldIntel("NVIDIA GeForce RTX 4070 Ti"), "Skylake and after");
    }

    /// <summary>
    /// An Optimus laptop drawing on its NVIDIA card (<see cref="GpuAdapters.Pick"/>): its screen is still on the Intel chip,
    /// which used to turn Quick Sync on and HEVC's B-frames off on an RTX card.
    /// </summary>
    [Test]
    public static void A_laptop_encodes_on_the_card_libobs_draws_on()
    {
        var laptop = Pc("Intel(R) UHD Graphics 620", "Intel(R) Core(TM) i7-10750H", 12, others: "NVIDIA GeForce RTX 3060 Laptop GPU")
            with { RenderGpu = "NVIDIA GeForce RTX 3060 Laptop GPU" };
        string[] ids = ["obs_nvenc_hevc_tex", "obs_nvenc_h264_tex", "obs_qsv11_v2", "obs_qsv11_hevc", "obs_x264"];
        Assert.Equal("NVIDIA GeForce RTX 3060 Laptop GPU", laptop.EncodeGpu, "the card libobs draws on");
        Assert.Equal("obs_nvenc_hevc_tex,obs_nvenc_h264_tex,obs_x264", string.Join(",", SmartSetup.Usable(ids, laptop)), "no Quick Sync off the card libobs draws on");
        Assert.True(!SmartSetup.Pick(VideoCodec.Hevc, ids, laptop).NoBFrames, "an RTX card: HEVC with B-frames");
        Assert.Equal("obs_nvenc_h264_tex Native 60 High", Line(SmartSetup.Choose(laptop, ids)), "a card, not a chip");
        Assert.Equal("Intel(R) UHD Graphics 620", (laptop with { RenderGpu = null }).EncodeGpu, "before libobs starts: the screen's");
    }

    /// <summary>
    /// HDR clips switch H.264 to the card's HEVC (<see cref="HdrVideo.TenBit"/>), which came without the rule a card before
    /// Turing needs: its first start failed with B-frames, and that failure is kept for the run only now.
    /// </summary>
    [Test]
    public static void Hdr_clips_on_a_card_before_turing_switch_to_hevc_without_b_frames()
    {
        string[] ids = ["obs_nvenc_hevc_tex", "obs_nvenc_h264_tex", "obs_x264"];
        var h264 = EncoderCatalog.ById("obs_nvenc_h264_tex");
        var pascal = HdrVideo.TenBit(h264, ids, screenHdr: true, hdrClips: true)!;
        Assert.True(SmartSetup.Limited(pascal, Pc("NVIDIA GeForce GTX 1060 6GB", "AMD Ryzen 5 3600", 12)) is { Id: "obs_nvenc_hevc_tex", NoBFrames: true },
            "Pascal: HEVC without B-frames from the start");
        Assert.True(!SmartSetup.Limited(pascal, Pc("NVIDIA GeForce RTX 3060", "AMD Ryzen 5 3600", 12)).NoBFrames, "an RTX card keeps them");
        Assert.True(!SmartSetup.Limited(h264, Pc("NVIDIA GeForce GTX 1060 6GB", "AMD Ryzen 5 3600", 12)).NoBFrames, "H.264 on Pascal keeps them");
    }

    /// <summary>
    /// Every Intel encoder counted as a chip (an Arc A770 recorded 1080p Balanced) and AMD as a card only with " RX " in the
    /// name (a Radeon PRO W7800 a chip, "RX Vega 11 Graphics" chips a card). Names as Windows reports them.
    /// </summary>
    [Test]
    public static void Gpu_names_tell_integrated_chips_from_cards()
    {
        foreach (string card in new[] { "Intel(R) Arc(TM) A770 Graphics", "Intel(R) Arc(TM) A380 Graphics", "Intel(R) Arc(TM) A770M Graphics",
                     "Intel(R) Arc(TM) B580 Graphics", "Intel(R) Arc(TM) Pro A60" })
            Assert.True(!Gpus.Integrated(EncoderVendor.Intel, card), $"{card}: a card");
        foreach (string chip in new[] { "Intel(R) Arc(TM) Graphics", "Intel(R) Arc(TM) 140V GPU (16GB)", "Intel(R) Arc(TM) B390 GPU",
                     "Intel(R) UHD Graphics 770", "Intel(R) Iris(R) Xe Graphics" })
            Assert.True(Gpus.Integrated(EncoderVendor.Intel, chip), $"{chip}: a chip");
        foreach (string card in new[] { "AMD Radeon RX 7900 XTX", "AMD Radeon PRO W7800", "AMD Radeon VII", "AMD Radeon RX 7600M XT",
                     "AMD Radeon RX 9070 XT", "AMD Radeon RX 6750 XT" }) // the last two from users' reports
            Assert.True(!Gpus.Integrated(EncoderVendor.Amd, card), $"{card}: a card");
        foreach (string chip in new[] { "AMD Radeon(TM) Graphics", "AMD Radeon 780M Graphics", "AMD Radeon RX Vega 11 Graphics", "AMD Radeon(TM) 610M",
                     "AMD Radeon 8060S Graphics" })
            Assert.True(Gpus.Integrated(EncoderVendor.Amd, chip), $"{chip}: a chip");
        Assert.True(Gpus.Integrated(EncoderVendor.Intel, null) && Gpus.Integrated(EncoderVendor.Amd, null), "no name: a chip, as before");
        Assert.True(!Gpus.Integrated(EncoderVendor.Nvidia, "NVIDIA GeForce MX150"), "NVIDIA: always a card");
    }

    [Test]
    public static void An_intel_arc_card_records_like_any_card()
    {
        string[] qsv = ["obs_qsv11_v2", "obs_qsv11_hevc", "obs_qsv11_av1", "obs_x264"];
        Assert.Equal("obs_qsv11_v2 Native 60 High", Line(SmartSetup.Choose(Pc("Intel(R) Arc(TM) A770 Graphics", "Intel Core i5-13400F", 16, 2560, 1440), qsv)),
            "an Arc card: as a card");
        Assert.Equal("obs_qsv11_v2 P1080 60 Balanced", Line(SmartSetup.Choose(Pc("Intel(R) Arc(TM) Graphics", "Intel Core Ultra 7 155H", 22, 2560, 1440), qsv)),
            "Meteor Lake's Arc chip: as a chip");
    }

    /// <summary>
    /// A 5120x1440 screen kept 5120 wide in H.264, over the 4096 that NVENC, AMF and Quick Sync take: the first start failed
    /// and the fallback walked to the next encoder.
    /// </summary>
    [Test]
    public static void A_32_by_9_screen_records_h264_no_wider_than_4096()
    {
        Assert.Equal("obs_nvenc_h264_tex P1080 60 High", Line(SmartSetup.Choose(Pc("NVIDIA GeForce RTX 4080", "AMD Ryzen 7 7800X3D", 16, 5120, 1440), Rtx40)),
            "32:9 at 1440: 1080p, 3840 wide");
        Assert.Equal((3840, 1080), VideoMath.OutputSize(5120, 1440, OutputResolution.P1080), "the size it records");
        Assert.Equal("obs_nvenc_h264_tex P1080 60 High", Line(SmartSetup.Choose(Pc("NVIDIA GeForce RTX 4090", "AMD Ryzen 9 7950X", 32, 7680, 2160), Rtx40)),
            "32:9 at 2160: down to 1080p too");
        Assert.Equal("obs_nvenc_h264_tex Native 60 High", Line(SmartSetup.Choose(Pc("NVIDIA GeForce RTX 4080", "AMD Ryzen 7 7800X3D", 16, 3440, 1440), Rtx40)),
            "21:9 at 1440 is 3440 wide: its own size");
    }

    [Test]
    public static void Quick_sync_only_when_it_drives_the_screen()
    {
        string[] ids = ["obs_nvenc_hevc_tex", "obs_qsv11_hevc", "obs_x264"];
        Assert.Equal("obs_nvenc_hevc_tex,obs_x264", string.Join(",", SmartSetup.Usable(ids, Pc("NVIDIA GeForce RTX 4070 Ti", "i7", 24, others: "Intel(R) UHD Graphics 770"))),
            "the screen is on the NVIDIA card");
        Assert.Equal("obs_nvenc_hevc_tex,obs_qsv11_hevc,obs_x264", string.Join(",", SmartSetup.Usable(ids, Pc("Intel(R) UHD Graphics 620", "i5", 8, others: "NVIDIA GeForce MX150"))),
            "a laptop's screen on the Intel GPU");
    }
}
