using Kairos.Settings;

namespace Kairos.Engine;

public enum EncoderVendor { Nvidia, Amd, Intel, Software }

public sealed record EncoderChoice(string Id, EncoderVendor Vendor, VideoCodec Codec)
{
    /// <summary>
    /// The card cannot take B-frames for this codec (NVENC HEVC before Turing), or a start with them failed (AMD's: with its
    /// bitrate cap too, <see cref="EncoderCatalog.RetriesLighter"/>).
    /// </summary>
    public bool NoBFrames { get; init; }

    /// <summary>x264's speed: faster on a CPU with fewer threads (it records while the game runs).</summary>
    public string X264Preset { get; init; } = "veryfast";

    /// <summary>Each picture encoded in two strips on the card's two NVENCs (<see cref="EncoderCatalog.SplitsFrames"/>).</summary>
    public bool SplitEncode { get; init; }
}

/// <summary>Hardware encoders from every GPU vendor libobs supports, and how to configure each one.</summary>
public static class EncoderCatalog
{
    public const string X264 = "obs_x264";

    /// <summary>
    /// Each vendor's texture encoder first (the picture stays on the card), then the one that copies it over: what a PC gets
    /// whose picture is drawn on another card than the one that encodes (a laptop that cannot draw on its graphics card, a
    /// desktop whose first screen is on its own chip; <see cref="GpuAdapters.Pick"/>).
    /// </summary>
    static readonly (VideoCodec Codec, EncoderVendor Vendor, string Id)[] Table =
    [
        (VideoCodec.Av1, EncoderVendor.Nvidia, "obs_nvenc_av1_tex"),
        (VideoCodec.Av1, EncoderVendor.Nvidia, "obs_nvenc_av1_soft"),
        (VideoCodec.Av1, EncoderVendor.Amd, "av1_texture_amf"),
        (VideoCodec.Av1, EncoderVendor.Amd, "av1_fallback_amf"),
        (VideoCodec.Av1, EncoderVendor.Intel, "obs_qsv11_av1"),
        (VideoCodec.Hevc, EncoderVendor.Nvidia, "obs_nvenc_hevc_tex"),
        (VideoCodec.Hevc, EncoderVendor.Nvidia, "obs_nvenc_hevc_soft"),
        (VideoCodec.Hevc, EncoderVendor.Amd, "h265_texture_amf"),
        (VideoCodec.Hevc, EncoderVendor.Amd, "h265_fallback_amf"),
        (VideoCodec.Hevc, EncoderVendor.Intel, "obs_qsv11_hevc"),
        (VideoCodec.H264, EncoderVendor.Nvidia, "obs_nvenc_h264_tex"),
        (VideoCodec.H264, EncoderVendor.Nvidia, "obs_nvenc_h264_soft"),
        (VideoCodec.H264, EncoderVendor.Amd, "h264_texture_amf"),
        (VideoCodec.H264, EncoderVendor.Amd, "h264_fallback_amf"),
        (VideoCodec.H264, EncoderVendor.Intel, "obs_qsv11_v2"),
    ];

    /// <summary>
    /// Best available encoder: the card first (NVIDIA, AMD, then Intel: a dedicated card before the integrated one),
    /// on it the wanted codec, then H.264 (it plays everywhere; HEVC only when asked for, as Windows may not play it), HEVC,
    /// AV1; x264 last.
    /// </summary>
    public static EncoderChoice Pick(VideoCodec wanted, IReadOnlyCollection<string> available)
    {
        foreach (var vendor in new[] { EncoderVendor.Nvidia, EncoderVendor.Amd, EncoderVendor.Intel })
            foreach (VideoCodec codec in new[] { wanted, VideoCodec.H264, VideoCodec.Hevc, VideoCodec.Av1 }.Distinct())
                foreach (var row in Table.Where(r => r.Vendor == vendor && r.Codec == codec))
                    if (available.Contains(row.Id))
                        return new EncoderChoice(row.Id, row.Vendor, row.Codec);
        return new EncoderChoice(X264, EncoderVendor.Software, VideoCodec.H264);
    }

    /// <summary>An encoder as the Status page names it: "HEVC (AMD)", "H.264 (CPU)".</summary>
    public static string Describe(EncoderChoice choice) =>
        $"{CodecName(choice.Codec)} ({(choice.Vendor == EncoderVendor.Software ? "CPU" : choice.Vendor == EncoderVendor.Nvidia ? "NVIDIA" : choice.Vendor == EncoderVendor.Amd ? "AMD" : "Intel")})";

    /// <summary>
    /// The CPU records because a graphics card's encoder could not start (<paramref name="excluded"/>: what failed, this run or
    /// before); not when the card has none, nor when lag relief chose the CPU (<paramref name="reliefOnCpu"/>: the card works,
    /// though another of its encoders may be left out).
    /// </summary>
    public static bool CardFailed(EncoderChoice? choice, IEnumerable<string>? excluded, bool reliefOnCpu) =>
        !reliefOnCpu && choice?.Vendor == EncoderVendor.Software && excluded?.Any(id => ById(id).Vendor != EncoderVendor.Software) == true;

    /// <summary>The choice an encoder id is (x264 for an unknown one).</summary>
    public static EncoderChoice ById(string id) =>
        Table.FirstOrDefault(r => r.Id == id) is { Id: not null } row ? new EncoderChoice(row.Id, row.Vendor, row.Codec)
            : new EncoderChoice(X264, EncoderVendor.Software, VideoCodec.H264);

    /// <summary>
    /// Split encoding: HEVC or AV1 on NVIDIA at 4K (2160 lines) and 120 fps or more, on a card with two NVENCs
    /// (<see cref="Gpus.TwoNvencs"/>), where one NVENC cannot keep up.
    /// </summary>
    public static bool SplitsFrames(EncoderChoice choice, int height, int fps, string? gpu) =>
        choice.Vendor == EncoderVendor.Nvidia && choice.Codec != VideoCodec.H264 && height >= 2160 && fps >= 120 && Gpus.TwoNvencs(gpu);

    public static string CodecName(VideoCodec codec) => codec switch { VideoCodec.Av1 => "AV1", VideoCodec.Hevc => "HEVC", _ => "H.264" };

    /// <summary>
    /// The encoders of the card <see cref="Pick"/> records on (NVIDIA, AMD, then Intel): a laptop's integrated chip with AV1
    /// beside an NVIDIA card without it must not make AV1 look available. Empty when there is no card encoder.
    /// </summary>
    public static IReadOnlyCollection<string> FirstCard(IReadOnlyCollection<string> available) =>
        new[] { EncoderVendor.Nvidia, EncoderVendor.Amd, EncoderVendor.Intel }
            .Select(v => Table.Where(r => r.Vendor == v && available.Contains(r.Id)).Select(r => r.Id).ToArray())
            .FirstOrDefault(ids => ids.Length > 0) ?? [];

    /// <summary>Every card's encoders of <paramref name="codec"/>.</summary>
    public static IEnumerable<string> IdsOf(VideoCodec codec) => Table.Where(r => r.Codec == codec).Select(r => r.Id);

    /// <summary>Whether a hardware encoder exists for <paramref name="codec"/>.</summary>
    public static bool HasHardware(VideoCodec codec, IReadOnlyCollection<string> available) =>
        Table.Any(r => r.Codec == codec && available.Contains(r.Id));

    /// <summary>CPU encoding is kept to 1080p at 30 fps so it stays usable while gaming.</summary>
    public static ((int W, int H) Size, int Fps) LimitForSoftware((int W, int H) size, int fps)
    {
        var (w, h) = size;
        if (h > 1080)
        {
            w = (int)Math.Round(w * 1080.0 / h) & ~1;
            h = 1080;
        }
        return ((w, h), Math.Min(fps, 30));
    }

    /// <summary>
    /// The cards' encoders refuse H.264 wider than 4096 (a 32:9 screen at 1440p is 5120 wide): narrowed to 4096, its shape
    /// and both sides even kept (5120x1440 records 4096x1152). x264 takes any width; HEVC and AV1 go wider.
    /// </summary>
    public static (int W, int H) LimitForH264((int W, int H) size, EncoderChoice choice) =>
        choice is { Codec: VideoCodec.H264, Vendor: not EncoderVendor.Software } && size.W > Edit.EditExporter.H264MaxWidth
            ? (Edit.EditExporter.H264MaxWidth, (int)Math.Round(size.H * (double)Edit.EditExporter.H264MaxWidth / size.W) & ~1)
            : size;

    /// <summary>
    /// libobs encoder settings for <paramref name="choice"/>, from the quality numbers and encoder speed in <paramref name="plan"/>
    /// (<see cref="SpeedStep"/>); <paramref name="light"/>: NVIDIA's encoder kept off the shader cores a game fills, AMD's and
    /// Intel's one speed faster at the same quality number (<see cref="LagRelief.LightEncoder"/>);
    /// <paramref name="tenBit"/>: an HDR clip's (P010): HEVC Main10 on NVIDIA (AMD and Intel take their 10-bit profile from the picture).
    /// </summary>
    public static Dictionary<string, object> Settings(EncoderPlan plan, EncoderChoice choice, bool light = false, bool tenBit = false)
    {
        // plan.Cq is on the 1-63 scale for AV1 and the 1-51 scale for HEVC/H.264 (see EncoderPresets).
        long cq = plan.Cq;
        long cq51 = Cq51(plan.Cq, choice.Codec);
        string profile = choice.Codec == VideoCodec.H264 ? "high" : "main";

        var s = new Dictionary<string, object> { ["keyint_sec"] = (long)plan.KeyintSec };
        switch (choice.Vendor)
        {
            case EncoderVendor.Nvidia:
                s["rate_control"] = "CQVBR";
                s["target_quality"] = cq;
                s["max_bitrate"] = (long)plan.MaxBitrateKbps;
                s["bitrate"] = (long)plan.MaxBitrateKbps;
                s["preset"] = Kairos.Settings.VideoSettings.Capped(plan.Preset); // p6/p7 turn look-ahead on whatever "lookahead" says
                s["tune"] = "hq";
                // The light encoder: NVIDIA runs the quarter-size pass and the adaptive quantization on CUDA. At the same CQ
                // its gameplay VMAF came out as high or higher (H.264 95.8 -> 96.5, HEVC 95.6 -> 96.3, AV1 96.3 -> 96.7),
                // the clips about 5 % larger.
                s["multipass"] = light ? "disabled" : "qres";
                s["profile"] = tenBit && choice.Codec == VideoCodec.Hevc ? "main10" : profile;
                s["bf"] = choice.NoBFrames ? 0L : (long)plan.BFrames;
                // HEVC: the middle B-frame is a reference too (measured at 1440p60: VMAF 95.42 -> 95.55, 0.8 % smaller, no
                // slower). AV1 came out 0.15 VMAF lower with it, so it is left off there.
                if (choice.Codec == VideoCodec.Hevc && !choice.NoBFrames && plan.BFrames > 0)
                    s["bframe_ref_mode"] = 2L; // NV_ENC_BFRAME_REF_MODE_MIDDLE
                // 4K at 120 fps: one NVENC keeps up with ~90 (HEVC) or ~80 (AV1) on an RTX 4070 Ti; two strips on its two
                // NVENCs ~155, about the same VMAF (HEVC +0.2, AV1 -0.3).
                if (choice.SplitEncode)
                    s["split_encode"] = 2L; // NV_ENC_SPLIT_TWO_FORCED_MODE
                s["lookahead"] = false;
                s["adaptive_quantization"] = !light;
                break;
            case EncoderVendor.Amd:
                s["rate_control"] = "QVBR";
                s["cqp"] = AmfQvbrLevel(plan.Cq, choice.Codec);
                s["bitrate"] = (long)plan.MaxBitrateKbps;
                s["preset"] = new[] { "speed", "balanced", "quality" }[SpeedStep(plan.Preset, light)]; // obs-ffmpeg's AMF presets
                s["profile"] = profile;
                s["bf"] = choice.Codec == VideoCodec.Hevc || choice.NoBFrames ? 0L : 2L;
                if (!choice.NoBFrames)
                {
                    // obs-ffmpeg gives QVBR no bitrate (AMF kept its own 30 Mbps peak): the plan's cap goes on AMF's own
                    // properties (AmfCapBps), the peak first (HEVC's and AV1's may not be under the target).
                    long bps = AmfCapBps(plan, choice.Codec);
                    string p = choice.Codec switch { VideoCodec.Hevc => "Hevc", VideoCodec.Av1 => "Av1", _ => "" };
                    s["ffmpeg_opts"] = $"{p}PeakBitrate={bps} {p}VBVBufferSize={bps} {p}TargetBitrate={bps}";
                }
                break;
            case EncoderVendor.Intel:
                s["rate_control"] = "ICQ";
                s["icq_quality"] = cq51;
                s["max_bitrate"] = (long)plan.MaxBitrateKbps;
                s["target_usage"] = new[] { "TU7", "TU6", "TU4" }[SpeedStep(plan.Preset, light)]; // obs-qsv11: TU1 (slowest) to TU7
                s["profile"] = profile;
                break;
            default:
                // The thread count's preset at best quality, one or two faster below it; no light step (LagRelief). A faster
                // preset writes more at the same CRF, so below best quality the plan's max the replay is sized for caps it
                // (obs-x264's VBR: CRF with that cap, a second's buffer).
                int step = SpeedStep(plan.Preset, false);
                s["rate_control"] = step < 2 ? "VBR" : "CRF";
                if (step < 2)
                    s["bitrate"] = (long)plan.MaxBitrateKbps;
                s["crf"] = Math.Max(cq51, 20);
                int at = Array.IndexOf(X264Presets, choice.X264Preset);
                s["preset"] = at < 0 ? choice.X264Preset : X264Presets[Math.Max(0, at - 2 + step)];
                s["profile"] = "high";
                break;
        }
        return s;
    }

    /// <summary>x264's presets, fastest first.</summary>
    static readonly string[] X264Presets = ["ultrafast", "superfast", "veryfast", "faster", "fast", "medium", "slow", "slower", "veryslow", "placebo"];

    /// <summary>
    /// The encoder speed (p1-p5, <see cref="VideoSettings.Capped"/>) as the three speeds every encoder takes: 0 fastest (p1-2),
    /// 1 balanced (p3-4), 2 best quality (p5); <paramref name="light"/> (<see cref="LagRelief.LightEncoder"/>) one faster.
    /// </summary>
    public static int SpeedStep(string preset, bool light)
    {
        int n = VideoSettings.Level(preset);
        return Math.Max(0, (n <= 2 ? 0 : n < VideoSettings.MaxPreset ? 1 : 2) - (light ? 1 : 0));
    }

    /// <summary>
    /// Whether the light step (<see cref="LagRelief.LightEncoder"/>) asks less of this encoder at <paramref name="preset"/>:
    /// NVIDIA's always (its CUDA passes), AMD's and Intel's unless already at their fastest, the CPU's never.
    /// </summary>
    public static bool LightStepHelps(EncoderVendor vendor, string preset) =>
        vendor == EncoderVendor.Nvidia || (vendor != EncoderVendor.Software && SpeedStep(preset, false) > 0);

    /// <summary>
    /// A start that failed is tried once more on the same encoder with less (<see cref="EncoderChoice.NoBFrames"/>) before the
    /// next encoder: NVIDIA's without its B-frames, AMD's without its bitrate cap and B-frames.
    /// </summary>
    public static bool RetriesLighter(EncoderChoice choice, EncoderPlan? plan) =>
        !choice.NoBFrames && (choice.Vendor == EncoderVendor.Amd || (choice.Vendor == EncoderVendor.Nvidia && plan?.BFrames > 0));

    /// <summary>
    /// AMF's QVBR level for a CQ (AV1's on its 1-63 scale): the level runs the other way (1 worst, 51 best, AMD's default 23),
    /// so the CQ on the 1-51 scale, mirrored.
    /// </summary>
    public static long AmfQvbrLevel(int cq, VideoCodec codec) => 52 - Math.Clamp(Cq51(cq, codec), 1, 51);

    /// <summary>
    /// The cap AMF gets for <paramref name="plan"/>, in bits a second: never under its own 30 Mbps peak, H.264's 100 Mbps at
    /// most (AMF takes no more), and each a 32-bit int (as obs-ffmpeg reads it).
    /// </summary>
    public static long AmfCapBps(EncoderPlan plan, VideoCodec codec) =>
        Math.Clamp(plan.MaxBitrateKbps * 1000L, 30_000_000L, codec == VideoCodec.H264 ? 100_000_000L : int.MaxValue);

    /// <summary>A CQ on the 1-51 scale: AV1's 1-63 scaled down.</summary>
    internal static long Cq51(int cq, VideoCodec codec) =>
        codec == VideoCodec.Av1 ? (long)Math.Round(cq * 51.0 / 63.0, MidpointRounding.AwayFromZero) : cq;
}
