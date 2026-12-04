using System.Text.RegularExpressions;

namespace Kairos.Engine;

/// <summary>What a graphics card's name says about its video encoder (the names Windows gives the display adapters).</summary>
public static partial class Gpus
{
    /// <summary>
    /// NVENC takes B-frames in HEVC from Turing on: every RTX, and the GTX 16 cards but the 1650 (it has Volta's
    /// encoder). Pascal (GTX 10, MX), Maxwell (GTX 900) and older fail to start an HEVC encoder that asks for them.
    /// </summary>
    public static bool NvencHevcBFrames(string? gpu)
    {
        if (gpu == null || !gpu.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase))
            return false;
        if (gpu.Contains("RTX", StringComparison.OrdinalIgnoreCase))
            return true;
        var gtx16 = Gtx16().Match(gpu);
        return gtx16.Success && !(gtx16.Groups[1].Value == "50" && !gpu.Contains("SUPER", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Intel graphics too old for Quick Sync in libobs (Haswell, Broadwell and before: "HD Graphics", "HD Graphics
    /// 4600", "Iris Pro 5200"); Skylake's "HD Graphics 530" and newer ("UHD", "Iris Xe", "Arc", "Intel(R) Graphics") work.
    /// </summary>
    public static bool IsOldIntel(string? gpu)
    {
        if (gpu == null || !gpu.Contains("Intel", StringComparison.OrdinalIgnoreCase))
            return false;
        if (OldIris().IsMatch(gpu))
            return true;
        var hd = HdGraphics().Match(gpu);
        if (!hd.Success)
            return false;
        return hd.Groups[1].Value is not { Length: > 0 } number || int.Parse(number) is >= 1000 and < 6500 or < 500;
    }

    /// <summary>
    /// A chip that shares the PC's memory and power: Automatic records it at 1080p Balanced. Intel: all but the Arc cards
    /// (A3xx/A5xx/A7xx, B5xx/B7xx, their laptop "M" parts, Arc Pro A/B); "Arc(TM) Graphics", "140V", "B390" are chips.
    /// AMD: names ending in "Graphics" (780M Graphics, RX Vega 11 Graphics, Radeon(TM) Graphics) or a bare M/S part
    /// (Radeon(TM) 610M, 680M, 8060S); RX, PRO W and Radeon VII are cards. No name known: a chip, for both.
    /// </summary>
    public static bool Integrated(EncoderVendor vendor, string? gpu) => vendor switch
    {
        EncoderVendor.Intel => gpu == null || !ArcCard().IsMatch(gpu),
        EncoderVendor.Amd => gpu == null || gpu.TrimEnd().EndsWith("Graphics", StringComparison.OrdinalIgnoreCase) || AmdChip().IsMatch(gpu),
        _ => false,
    };

    /// <summary>
    /// <paramref name="adapter"/> (the card libobs draws on) when an encoder of <paramref name="vendor"/> runs on it, else null,
    /// so the Status badge names the encoder: libobs may draw on the motherboard's Intel chip while NVENC encodes on the RTX.
    /// </summary>
    public static string? EncoderCard(EncoderVendor? vendor, string? adapter) => adapter != null && vendor switch
    {
        EncoderVendor.Nvidia => adapter.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase),
        EncoderVendor.Amd => adapter.Contains("AMD", StringComparison.OrdinalIgnoreCase) || adapter.Contains("Radeon", StringComparison.OrdinalIgnoreCase),
        EncoderVendor.Intel => adapter.Contains("Intel", StringComparison.OrdinalIgnoreCase),
        _ => false,
    } ? adapter : null;

    /// <summary>
    /// NVIDIA chips with no NVENC or a weak first one (the list another recorder ships): GeForce MX110, MX130, MX150,
    /// GT 1030, and the 900M laptop chips up to the 960M. The 965M, 970M and 980M carry the GTX 970's encoder and stay.
    /// </summary>
    public static bool WeakNvenc(string? gpu) => gpu != null && gpu.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) && WeakNvencName().IsMatch(gpu);

    /// <summary>
    /// Desktop cards with two NVENCs (split encoding): GeForce RTX 4070 Ti (and SUPER), 4080, 4090, 5070 Ti, 5080, 5090
    /// (the 5090 has three; two strips use two). Laptop chips are left out: their counts differ by model.
    /// </summary>
    public static bool TwoNvencs(string? gpu) => gpu != null && !gpu.Contains("Laptop", StringComparison.OrdinalIgnoreCase) && TwoNvencName().IsMatch(gpu);

    [GeneratedRegex(@"\bRTX\s*(?:40|50)(?:70\s*Ti|80|90)\b", RegexOptions.IgnoreCase)]
    private static partial Regex TwoNvencName();

    [GeneratedRegex(@"\b(?:MX\s*1[135]0|GT\s*1030|9(?:[1-5]\d|60)MX?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex WeakNvencName();

    [GeneratedRegex(@"\bArc\b(?:\(TM\))?\s+(?:Pro\s+[AB]\d{2}|A[357]\d{2}|B[57]\d{2})", RegexOptions.IgnoreCase)]
    private static partial Regex ArcCard();

    [GeneratedRegex(@"\bRadeon(?:\s*\(TM\))?\s+\d{3,4}[MS]\b", RegexOptions.IgnoreCase)]
    private static partial Regex AmdChip();

    [GeneratedRegex(@"GTX\s*16(\d\d)", RegexOptions.IgnoreCase)]
    private static partial Regex Gtx16();

    [GeneratedRegex(@"(?<!U)HD Graphics\s*(\d*)", RegexOptions.IgnoreCase)]
    private static partial Regex HdGraphics();

    [GeneratedRegex(@"Iris.*[56]\d{3}", RegexOptions.IgnoreCase)]
    private static partial Regex OldIris();
}
