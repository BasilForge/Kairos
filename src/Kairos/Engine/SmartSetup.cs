using Kairos.Settings;

namespace Kairos.Engine;

/// <summary>
/// What this PC has, as far as recording goes: the GPU that drives the captured screen and every GPU's name, NVIDIA's
/// driver version, the CPU's threads and name, the screen's size and refresh rate, and whether it runs on a battery now.
/// </summary>
public sealed record HardwareProfile(string? CaptureGpu, IReadOnlyList<string> Gpus, string? NvidiaDriver, int CpuThreads, string Cpu,
    int RefreshHz, int ScreenWidth, int ScreenHeight, bool OnBattery)
{
    /// <summary>The card libobs draws on (<see cref="ObsHost.AdapterName"/>); null before libobs starts.</summary>
    public string? RenderGpu { get; init; }

    /// <summary>
    /// The card the picture is on when it is encoded: libobs's, else the screen's. On a laptop that draws on its graphics card
    /// (<see cref="GpuAdapters.Pick"/>) the screen is on the Intel chip, which neither encodes nor says what NVENC takes.
    /// </summary>
    public string? EncodeGpu => RenderGpu ?? CaptureGpu;

    /// <summary>Every graphics card's driver version, joined ("32.0.21045.29003"): a new one may start an encoder that failed.</summary>
    public string Drivers { get; init; } = "";

    /// <summary>Changes when the hardware, NVIDIA's driver or the screen changes (what an encoder's result is kept for).</summary>
    public string Fingerprint => $"{string.Join("+", Gpus)}|{NvidiaDriver}|{Cpu}|{ScreenWidth}x{ScreenHeight}@{RefreshHz}";

    /// <summary>The profile now, for the screen libobs captures as <paramref name="monitorId"/> (no process opened).</summary>
    public static HardwareProfile Read(string? monitorId)
    {
        var screen = App.Displays.For(monitorId);
        var (width, height, hz) = App.Displays.Mode(screen?.Device);
        var adapters = App.Displays.Adapters();
        return new HardwareProfile(screen?.Gpu, [.. adapters.Select(a => a.Name)],
            adapters.FirstOrDefault(a => a.Name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)).Driver,
            Environment.ProcessorCount, App.Displays.CpuName(), hz, width, height, App.Displays.OnBattery())
        {
            RenderGpu = ObsHost.AdapterName,
            Drivers = string.Join("+", adapters.Select(a => a.Driver)),
        };
    }
}

/// <summary>"Automatic": the encoder, picture size, frame rate and quality this PC records best with.</summary>
public sealed record SmartChoice(EncoderChoice Encoder, OutputResolution Resolution, int Fps, QualityPreset Quality);

/// <summary>
/// Picks what to record with from the hardware and the encoders libobs has (which already says what the card encodes):
/// the card before the codec (NVIDIA, AMD, Intel, then the CPU), its best codec, a size and rate the encoder keeps up
/// with, never above the screen's own rate, and 60 at most (what every site plays). Frames lost while recording make it
/// lighter for that game, or for the desktop with none in front (<see cref="LagRelief"/>).
/// </summary>
public static class SmartSetup
{
    /// <summary>
    /// Intel Quick Sync only on the GPU libobs draws on (<see cref="HardwareProfile.EncodeGpu"/>), and newer than Haswell: on
    /// another GPU libobs falls back to its old encoder, which fails on many PCs ("MFX_ERR_NOT_FOUND").
    /// </summary>
    public static IReadOnlyList<string> Usable(IReadOnlyList<string> ids, HardwareProfile hw)
    {
        bool intel = ObsHost.WantsQsv(hw.EncodeGpu);
        return [.. ids.Where(id => intel || !id.StartsWith("obs_qsv11", StringComparison.Ordinal))];
    }

    /// <summary>The best encoder for <paramref name="codec"/> this card can use (<see cref="Usable"/>), with its limits.</summary>
    public static EncoderChoice Pick(VideoCodec codec, IReadOnlyList<string> ids, HardwareProfile hw) =>
        Limited(EncoderCatalog.Pick(codec, Usable(ids, hw)), hw);

    /// <summary>
    /// <paramref name="encoder"/> with its card's limits: NVENC HEVC before Turing has no B-frames (the GPU the picture is
    /// encoded on). Also for HDR clips' switch to HEVC (<see cref="HdrVideo.TenBit"/>), which would fail a start first.
    /// </summary>
    public static EncoderChoice Limited(EncoderChoice encoder, HardwareProfile hw) =>
        encoder.Vendor == EncoderVendor.Nvidia && encoder.Codec == VideoCodec.Hevc && !Gpus.NvencHevcBFrames(hw.EncodeGpu)
            ? encoder with { NoBFrames = true }
            : encoder;

    /// <summary>
    /// Automatic's format, and what a choice the card lacks falls to: H.264, the most stable and it plays everywhere.
    /// AV1 and HEVC are the user's choice, on a card that records them.
    /// </summary>
    public const VideoCodec DefaultCodec = VideoCodec.H264;

    /// <summary>
    /// The format a manual choice records: as chosen when the recording card has it (<see cref="EncoderCatalog.FirstCard"/>),
    /// else <see cref="DefaultCodec"/>, so HEVC never comes in by itself where Windows may not play it.
    /// </summary>
    public static VideoCodec ManualCodec(VideoCodec chosen, IReadOnlyCollection<string> ids) =>
        EncoderCatalog.HasHardware(chosen, EncoderCatalog.FirstCard(ids)) ? chosen : DefaultCodec;

    /// <summary>The encoder a manual choice records with (<see cref="ManualCodec"/> on what this PC may use, then <see cref="Pick"/>).</summary>
    public static EncoderChoice PickChosen(VideoCodec chosen, IReadOnlyList<string> ids, HardwareProfile hw) =>
        Pick(ManualCodec(chosen, Usable(ids, hw)), ids, hw);

    public static SmartChoice Choose(HardwareProfile hw, IReadOnlyList<string> ids)
    {
        // Its NVIDIA chips all have no NVENC or a weak one (Gpus.WeakNvenc): the next encoder this PC has, at its own lighter
        // settings (NVENC runs on the NVIDIA chip wherever libobs draws).
        var nvidia = hw.Gpus.Where(g => g.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)).ToList();
        if (nvidia.Count > 0 && nvidia.All(Gpus.WeakNvenc))
            ids = [.. ids.Where(id => EncoderCatalog.ById(id).Vendor != EncoderVendor.Nvidia)];
        var encoder = Pick(DefaultCodec, ids, hw);
        int fps = Math.Min(60, hw.RefreshHz > 0 ? hw.RefreshHz : 60);
        OutputResolution size;
        QualityPreset quality;
        bool integrated = Gpus.Integrated(encoder.Vendor, hw.EncodeGpu);
        if (encoder.Vendor == EncoderVendor.Software)
        {
            int threads = hw.CpuThreads;
            size = Cap(hw, threads >= 12 ? 1080 : 720);
            fps = Math.Min(fps, 30);
            quality = threads < 4 ? QualityPreset.Light : QualityPreset.Balanced;
            encoder = encoder with { X264Preset = threads >= 6 ? "veryfast" : threads >= 4 ? "superfast" : "ultrafast" };
        }
        else if (integrated)
        {
            size = Cap(hw, 1080);
            quality = QualityPreset.Balanced;
        }
        else
        {
            // Up to 1440p: H.264 at 4K would be huge.
            size = Cap(hw, 1440);
            quality = QualityPreset.High;
        }
        if (hw.OnBattery)
            quality = Lighter(quality);
        if (encoder.Codec == VideoCodec.H264)
            size = NoWiderThan(size, hw, Edit.EditExporter.H264MaxWidth);
        return new SmartChoice(encoder, size, fps, quality);
    }

    static OutputResolution Cap(HardwareProfile hw, int height) =>
        hw.ScreenHeight > height ? ResolutionOptions.ForHeight(height) : OutputResolution.Native;

    /// <summary>One preset down at a time until the picture is no wider than the H.264 encoders take (a 32:9 screen at its own size is 5120 wide).</summary>
    static OutputResolution NoWiderThan(OutputResolution size, HardwareProfile hw, int maxWidth)
    {
        while (VideoMath.OutputSize(hw.ScreenWidth, hw.ScreenHeight, size).W > maxWidth && size != OutputResolution.P720)
            size = Smaller(size, hw);
        return size;
    }

    /// <summary>The next preset down (720p stays).</summary>
    static OutputResolution Smaller(OutputResolution size, HardwareProfile hw) =>
        ResolutionOptions.ForHeight(ResolutionOptions.Height(size, hw.ScreenHeight) - 1);

    internal static QualityPreset Lighter(QualityPreset q) => q switch
    {
        QualityPreset.Ultra => QualityPreset.High,
        QualityPreset.High => QualityPreset.Balanced,
        _ => QualityPreset.Light,
    };
}
