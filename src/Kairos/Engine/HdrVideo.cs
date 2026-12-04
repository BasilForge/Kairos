using System.Globalization;
using System.Text;
using FFmpeg.AutoGen;
using Kairos.Settings;

namespace Kairos.Engine;

/// <summary>
/// HDR clips. With HDR clips on (<see cref="VideoSettings.Hdr"/>, off by default) and Windows HDR on, the clip records as
/// HDR10 (Rec. 2100 PQ, 10-bit HEVC or AV1); every picture shown or shared from one is turned to SDR by one tone curve:
/// <see cref="ToSdr"/> for the stills and the share copies (<see cref="SdrFilter"/>), Picture.hlsl's PqToSdr (the same
/// steps) for the player.
/// </summary>
public static class HdrVideo
{
    /// <summary>
    /// The 10-bit encoder an HDR clip records with: the chosen one when it is HEVC or AV1, else AV1 then HEVC on the same
    /// card; null for SDR in the chosen format (HDR clips off, the screen not in HDR, the processor, no 10-bit codec on
    /// the card). <paramref name="noHdr"/>: the encoders that could not start in HDR (<see cref="App.HardwareState.NoHdr"/>), skipped.
    /// </summary>
    public static EncoderChoice? TenBit(EncoderChoice choice, IEnumerable<string> usable, bool screenHdr, bool hdrClips,
        IReadOnlyCollection<string>? noHdr = null)
    {
        if (!hdrClips || !screenHdr || choice.Vendor == EncoderVendor.Software)
            return null;
        if (choice.Codec != VideoCodec.H264)
            return noHdr?.Contains(choice.Id) == true ? null : choice;
        var sameCard = usable.Where(id => noHdr?.Contains(id) != true && EncoderCatalog.ById(id) is { Codec: not VideoCodec.H264 } c && c.Vendor == choice.Vendor).ToList();
        var pick = EncoderCatalog.Pick(VideoCodec.Av1, sameCard);
        return pick.Vendor == EncoderVendor.Software ? null : pick;
    }

    /// <summary>
    /// The clip is SDR only because the card's 10-bit encoders could not start in HDR (<paramref name="noHdr"/>): HDR clips on,
    /// the screen in HDR, and without them it would be HDR (the Status page's <c>status.noHdr</c>).
    /// </summary>
    public static bool CardRefused(EncoderChoice choice, IEnumerable<string> usable, bool screenHdr, bool hdrClips, IReadOnlyCollection<string> noHdr) =>
        noHdr.Count > 0 && TenBit(choice, usable, screenHdr, hdrClips, noHdr) == null && TenBit(choice, usable, screenHdr, hdrClips) != null;

    /// <summary>
    /// A hooked game's picture under Windows HDR that the screen copy (Windows's own conversion) records instead: a 10-bit
    /// one, whose hook never says whether it is PQ or SDR; and in an SDR clip an scRGB (HDR) one, which libobs's tone map
    /// records grey (SDR white near 191 of 255) where Windows's puts it at white, as the screen shows it.
    /// </summary>
    public static bool LeftToScreen(bool screenHdr, bool tenBit, bool scRgb, bool hdrClip) => screenHdr && (tenBit || scRgb && !hdrClip);

    // ITU-R BT.2100 PQ.
    const double M1 = 0.1593017578125, M2 = 78.84375, C1 = 0.8359375, C2 = 18.8515625, C3 = 18.6875;

    /// <summary>The nits of a PQ signal (0..1).</summary>
    public static double Nits(double signal)
    {
        double p = Math.Pow(Math.Clamp(signal, 0, 1), 1 / M2);
        return 10000 * Math.Pow(Math.Max(p - C1, 0) / (C2 - C3 * p), 1 / M1);
    }

    /// <summary>The PQ signal (0..1) of <paramref name="nits"/>.</summary>
    public static double Signal(double nits)
    {
        double y = Math.Pow(Math.Clamp(nits / 10000, 0, 1), M1);
        return Math.Pow((C1 + C2 * y) / (1 + C3 * y), M2);
    }

    /// <summary>HDR's reference white (ITU-R BT.2408): what becomes SDR's white, give or take the shoulder.</summary>
    public const double ReferenceWhite = 203;

    /// <summary>Where the shoulder starts (of the reference white), and the brightest kept: the clip's peak (<see cref="ObsHost.HdrPeak"/>).</summary>
    const double Knee = 0.8, Peak = ObsHost.HdrPeak / ReferenceWhite;

    /// <summary>
    /// The brightness kept (of the reference white): the same below the knee, then Reinhard's curve on the rest, the peak at
    /// SDR's white; the slope stays 1 at the knee, so nothing bends where the curve starts.
    /// </summary>
    public static double Shoulder(double x)
    {
        if (x <= Knee)
            return x;
        const double M = (Peak - Knee) / (1 - Knee);
        double e = (x - Knee) / (1 - Knee);
        return Math.Min(1, Knee + (1 - Knee) * e * (1 + e / (M * M)) / (1 + e));
    }

    /// <summary>
    /// An HDR colour (PQ, BT.2020, 0..1 each) as SDR (sRGB-coded BT.709, 0..1 each): to light, into BT.709's colours (the
    /// ones outside them clipped), the shoulder on the brightest channel (the hue stays), then coded as libobs codes SDR.
    /// </summary>
    public static (double R, double G, double B) ToSdr(double r, double g, double b)
    {
        var (r7, g7, b7) = Mapped(Nits(r) / ReferenceWhite, Nits(g) / ReferenceWhite, Nits(b) / ReferenceWhite);
        return (Srgb(r7), Srgb(g7), Srgb(b7));
    }

    /// <summary>BT.2020 light (1 = the reference white) as BT.709 light within SDR (0..1), still uncoded.</summary>
    internal static (double R, double G, double B) Mapped(double r, double g, double b)
    {
        double r7 = Math.Max(0, 1.660491 * r - 0.587641 * g - 0.072850 * b);
        double g7 = Math.Max(0, -0.124550 * r + 1.132900 * g - 0.008349 * b);
        double b7 = Math.Max(0, -0.018151 * r - 0.100579 * g + 1.118730 * b);
        double max = Math.Max(r7, Math.Max(g7, b7));
        double k = max > 0 ? Shoulder(max) / max : 0;
        return (r7 * k, g7 * k, b7 * k);
    }

    /// <summary>SDR light (0..1) coded as libobs codes SDR pictures (sRGB).</summary>
    internal static double Srgb(double c)
    {
        c = Math.Clamp(c, 0, 1);
        return c <= 0.0031308 ? 12.92 * c : 1.055 * Math.Pow(c, 1 / 2.4) - 0.055;
    }

    /// <summary><see cref="ToSdr"/> as a .cube 3D table of <paramref name="size"/> steps a side (red changing fastest).</summary>
    public static string Cube(int size)
    {
        var text = new StringBuilder($"LUT_3D_SIZE {size}\n");
        double step = 1.0 / (size - 1);
        for (int b = 0; b < size; b++)
            for (int g = 0; g < size; g++)
                for (int r = 0; r < size; r++)
                {
                    var (or, og, ob) = ToSdr(r * step, g * step, b * step);
                    text.Append(CultureInfo.InvariantCulture, $"{or:F6} {og:F6} {ob:F6}\n");
                }
        return text.ToString();
    }

    /// <summary>The table's file in the temp folder (FFmpeg's lut3d reads a file only), made again when a disk cleanup took it.</summary>
    static string CubeFile()
    {
        string path = Path.Combine(Path.GetTempPath(), "kairos-hdr-to-sdr-1.cube");
        if (!File.Exists(path))
        {
            string part = $"{path}.{Guid.NewGuid():N}.part";
            File.WriteAllText(part, Cube(33));
            File.Move(part, path, overwrite: true);
        }
        return path;
    }

    /// <summary>
    /// FFmpeg filters that turn an HDR clip's pictures to SDR (any size, any 4:2:0 format in; limited-range BT.709 out, to
    /// be put in the encoder's format next).
    /// </summary>
    public static string SdrFilter =>
        $"scale=in_color_matrix=bt2020:in_range=limited,format=gbrp16le,lut3d=file={Edit.EditGraph.MoviePath(CubeFile())}:interp=tetrahedral," +
        "setparams=color_primaries=bt709:color_trc=bt709:colorspace=bt709:range=limited,scale=out_color_matrix=bt709:out_range=limited";

    /// <summary>Whether a picture or stream with this transfer is HDR10 (PQ).</summary>
    public static bool IsPq(AVColorTransferCharacteristic trc) => trc == AVColorTransferCharacteristic.AVCOL_TRC_SMPTE2084;

    /// <summary>An SDR copy's encoder tags: limited-range BT.709, as Kairos's SDR clips are.</summary>
    internal static unsafe void TagSdr(AVCodecContext* encoder)
    {
        encoder->color_range = AVColorRange.AVCOL_RANGE_MPEG;
        encoder->color_primaries = AVColorPrimaries.AVCOL_PRI_BT709;
        encoder->color_trc = AVColorTransferCharacteristic.AVCOL_TRC_BT709;
        encoder->colorspace = AVColorSpace.AVCOL_SPC_BT709;
    }

    /// <summary>
    /// The HDR10 tags and light levels an HDR clip's MP4 carries (players and sites read them): BT.2020 PQ, mastered on a
    /// P3 screen of <see cref="ObsHost.HdrPeak"/> nits, as OBS writes its own; the content's levels unknown (0).
    /// </summary>
    internal static unsafe void TagHdr(AVCodecParameters* par)
    {
        par->color_range = AVColorRange.AVCOL_RANGE_MPEG;
        par->color_primaries = AVColorPrimaries.AVCOL_PRI_BT2020;
        par->color_trc = AVColorTransferCharacteristic.AVCOL_TRC_SMPTE2084;
        par->color_space = AVColorSpace.AVCOL_SPC_BT2020_NCL;
        AVMasteringDisplayMetadata* mastering = ffmpeg.av_mastering_display_metadata_alloc();
        if (mastering != null)
        {
            mastering->display_primaries[0] = Pair(0.680, 0.320); // red
            mastering->display_primaries[1] = Pair(0.265, 0.690); // green
            mastering->display_primaries[2] = Pair(0.150, 0.060); // blue
            mastering->white_point = Pair(0.3127, 0.3290);
            mastering->min_luminance = new AVRational { num = 0, den = 1 };
            mastering->max_luminance = new AVRational { num = (int)ObsHost.HdrPeak, den = 1 };
            mastering->has_primaries = 1;
            mastering->has_luminance = 1;
            if (ffmpeg.av_packet_side_data_add(&par->coded_side_data, &par->nb_coded_side_data, AVPacketSideDataType.AV_PKT_DATA_MASTERING_DISPLAY_METADATA,
                    mastering, (ulong)sizeof(AVMasteringDisplayMetadata), 0) == null)
                ffmpeg.av_free(mastering);
        }
        ulong size;
        AVContentLightMetadata* light = ffmpeg.av_content_light_metadata_alloc(&size);
        if (light != null && ffmpeg.av_packet_side_data_add(&par->coded_side_data, &par->nb_coded_side_data, AVPacketSideDataType.AV_PKT_DATA_CONTENT_LIGHT_LEVEL,
                light, size, 0) == null)
            ffmpeg.av_free(light);
    }

    static AVRational_array2 Pair(double x, double y)
    {
        var pair = new AVRational_array2();
        pair[0] = new AVRational { num = (int)Math.Round(x * 50000), den = 50000 };
        pair[1] = new AVRational { num = (int)Math.Round(y * 50000), den = 50000 };
        return pair;
    }
}
