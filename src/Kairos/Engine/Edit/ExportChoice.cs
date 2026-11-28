using System.IO;
using Kairos.Settings;

namespace Kairos.Engine.Edit;

/// <summary>How good the saved clip looks: as the recorder is set, one of three steps down from it (never its size or frames), or a rate the user picks.</summary>
public enum ExportQuality { AsRecorded, High, Balanced, Small, Custom }

/// <summary>What the export page asked for.</summary>
/// <param name="Format">"h264", "hevc", "av1" or "gif".</param>
/// <param name="Height">The picture's height; 0: the clip's own.</param>
/// <param name="Fps">Frames a second; 0: the clip's own.</param>
/// <param name="MaxMb">The most megabytes the file may take; 0: no limit.</param>
/// <param name="LastSeconds">Only the end of the edit this long (a clip too long for its size); 0: all of it.</param>
/// <param name="Cover">The picture at the playhead is saved beside the clip as "name cover.png".</param>
/// <param name="CoverAt">Where the playhead was, in the edit's seconds.</param>
/// <param name="Mbps">The picture's rate in megabits a second, with <see cref="ExportQuality.Custom"/>.</param>
public sealed record ExportChoice(string Name, string Folder, string Format = "h264", int Height = 0, int Fps = 0, int MaxMb = 0, bool Replace = false, double LastSeconds = 0,
    ExportQuality Quality = ExportQuality.AsRecorded, bool Cover = false, double CoverAt = 0, int Mbps = 0)
{
    public bool IsGif => Format == "gif";

    /// <summary>The picture is written as the clip's: nothing asks for it to change.</summary>
    public bool KeepsPicture => Height == 0 && Fps == 0 && MaxMb == 0 && !IsGif && Quality == ExportQuality.AsRecorded;

    /// <summary>The cover's moment in the saved clip of an edit <paramref name="outputSeconds"/> long: with only its end kept, that much earlier (before it: the first picture).</summary>
    public double CoverSeconds(double outputSeconds) => Math.Max(0, CoverAt - (LastSeconds > 0 ? Math.Max(0, outputSeconds - LastSeconds) : 0));

    public string Extension => IsGif ? ".gif" : ".mp4";

    /// <summary>The file it goes to, the name made safe for Windows (nothing left: <paramref name="fallback"/>).</summary>
    public string TargetPath(string fallback)
    {
        string name = string.Concat(Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? ' ' : c)).Trim().TrimEnd('.');
        return Path.Combine(Folder, (name.Length > 0 ? name : fallback) + Extension);
    }
}

public static class ExportRules
{
    /// <summary>The longest part played backwards: its pictures are all held in memory while it is saved (3 GB of them).</summary>
    public static double MaxReverseSeconds(int width, int height, double fps) => 3e9 / Math.Max(1, width * (double)height * 1.5 * Math.Max(1, fps));

    /// <summary>How much smaller each format is for the same look than H.264 (the same shares the Quality page shows).</summary>
    static double Share(string format) => format switch { "av1" => 0.65, "hevc" => 0.75, _ => 1 };

    /// <summary>
    /// Whether a plain trim of a <paramref name="sourceCodec"/> clip can be copied as it is (no new encode): the page asks
    /// for nothing but the clip's own picture, in its own format.
    /// </summary>
    public static bool CopiesAsItIs(ExportChoice? export, string sourceCodec) =>
        sourceCodec is "h264" or "hevc" or "av1" && (export == null || (export.KeepsPicture && export.LastSeconds == 0 && export.Format == sourceCodec));

    /// <summary>The recorder's level a step of the page's quality is written at.</summary>
    static QualityPreset Level(ExportQuality quality) => quality switch
    {
        ExportQuality.High => QualityPreset.High,
        ExportQuality.Balanced => QualityPreset.Balanced,
        _ => QualityPreset.Light,
    };

    /// <summary>
    /// The encoder's plan for an edit <paramref name="width"/> by <paramref name="height"/>: as recorded, the recorder's own
    /// (what an edit was always written with); a step, that level's constant quality and rate cap, never better than the recorder's;
    /// Custom, the recorder's own too (its rate is <see cref="WithRate"/>'s).
    /// </summary>
    public static EncoderPlan Plan(ExportQuality quality, VideoCodec codec, QualityPreset recorded, int width, int height, int fps, int customCq, int customMbps)
    {
        var own = EncoderPresets.Plan(codec, recorded, width, height, fps, customCq, customMbps, nvencAvailable: true);
        if (quality is ExportQuality.AsRecorded or ExportQuality.Custom)
            return own;
        var step = EncoderPresets.Plan(codec, Level(quality), width, height, fps, 0, 0, nvencAvailable: true);
        return own with { Cq = Math.Max(own.Cq, step.Cq), MaxBitrateKbps = Math.Min(own.MaxBitrateKbps, step.MaxBitrateKbps) };
    }

    /// <summary>A plan's mean rate in bits a second: half its cap, as the encoders that take a rate are given it.</summary>
    static long MeanRate(EncoderPlan plan) => plan.MaxBitrateKbps * 500L;

    /// <summary>A size and a quality both asked: the smaller of the two rates is written (as recorded: the size's, as it always was).</summary>
    public static SizeTarget Within(SizeTarget size, ExportQuality quality, EncoderPlan plan) =>
        quality is ExportQuality.AsRecorded or ExportQuality.Custom ? size : size with { VideoBitrate = Math.Min(size.VideoBitrate, MeanRate(plan)) };

    /// <summary>
    /// Custom's rate: alone, the picture written at it in the page's format (<see cref="SizeTarget.NoLimit"/>); with a size
    /// asked too, the size's target at the smaller of the two rates. Any other level: <paramref name="size"/> as it is.
    /// </summary>
    public static SizeTarget? WithRate(ExportChoice? export, SizeTarget? size, long audioBitrate)
    {
        if (export is not { Quality: ExportQuality.Custom, Mbps: > 0 })
            return size;
        long rate = export.Mbps * 1_000_000L;
        return size != null ? size with { VideoBitrate = Math.Min(size.VideoBitrate, rate) } : new SizeTarget(rate, audioBitrate, SizeTarget.NoLimit);
    }

    /// <summary>A GIF's own limits: longer ones are huge and nobody plays them.</summary>
    public const double GifSeconds = 20;

    public const int GifFps = 30, GifShortSide = 480;

    /// <summary>
    /// A rough size in bytes for what the page shows: the clip's own rate, scaled by picture, frames and format; with a step of
    /// quality (and the clip's <paramref name="sourceWidth"/> known), that step's mean rate when it is less.
    /// </summary>
    public static long EstimateBytes(ExportChoice c, long sourceBytes, double sourceSeconds, string sourceCodec, int sourceHeight, double sourceFps, double outputSeconds,
        int sourceWidth = 0)
    {
        double seconds = c.LastSeconds > 0 ? Math.Min(c.LastSeconds, outputSeconds) : outputSeconds;
        if (c.Quality == ExportQuality.Custom && c.Mbps > 0 && !c.IsGif)
        {
            long rated = (long)((c.Mbps * 1_000_000L + 192_000) / 8.0 * seconds); // the picture's rate and the sound's
            return c.MaxMb > 0 ? Math.Min(rated, c.MaxMb * 1_000_000L) : rated;
        }
        if (c.MaxMb > 0)
            return c.MaxMb * 1_000_000L;
        if (c.IsGif)
            return (long)(Math.Min(seconds, GifSeconds) * 1_500_000);
        double rate = sourceSeconds > 0 ? sourceBytes / sourceSeconds : 0;
        double height = c.Height > 0 && sourceHeight > 0 ? c.Height / (double)sourceHeight : 1;
        double frames = c.Fps > 0 && sourceFps > 0 ? Math.Min(1, c.Fps / sourceFps) : 1;
        double bytes = rate * seconds * height * height * (0.5 + frames / 2) * Share(c.Format) / Share(sourceCodec);
        if (c.Quality != ExportQuality.AsRecorded && sourceWidth > 0 && sourceHeight > 0)
        {
            var codec = c.Format switch { "av1" => VideoCodec.Av1, "hevc" => VideoCodec.Hevc, _ => VideoCodec.H264 };
            var step = EncoderPresets.Plan(codec, Level(c.Quality), (int)(sourceWidth * height), (int)(sourceHeight * height), (int)Math.Round(sourceFps * frames), 0, 0, nvencAvailable: true);
            bytes = Math.Min(bytes, MeanRate(step) / 8.0 * seconds);
        }
        return (long)bytes;
    }

    /// <summary>Frame rates to offer: the clip's own first, then the usual ones below it.</summary>
    public static IReadOnlyList<int> FrameRates(double sourceFps)
    {
        var list = new List<int> { 0 };
        foreach (int fps in new[] { 120, 60, 30 })
            if (fps + 1 < sourceFps)
                list.Add(fps);
        return list;
    }

    /// <summary>Heights to offer: the clip's own first, then the usual ones below it.</summary>
    public static IReadOnlyList<int> Heights(int sourceHeight)
    {
        var list = new List<int> { 0 };
        foreach (int height in new[] { 2160, 1440, 1080, 720, 480 })
            if (height < sourceHeight)
                list.Add(height);
        return list;
    }
}
