using System.Globalization;

namespace Kairos.Engine.Edit;

/// <summary>
/// The colour looks as FFmpeg filters. The same text runs on the preview pictures and in the export, so what is seen
/// is what is saved. Strength moves every value from neutral (eq 1, balance 0, no sharpening, full colour) to the look.
/// </summary>
public static class ColourLooks
{
    /// <summary>How far a full slider goes: warmth and tint, the bright and the dark quarter of the curve, the sharpening.</summary>
    internal const double WarmReach = 0.25, TintReach = 0.2, EndsReach = 0.15, SharpReach = 1.2;

    /// <summary>
    /// The colours moved by hand; null: as recorded. A slider left alone writes nothing, so an edit made before the
    /// later sliders reads as it always did. Warmer is more red and less blue, a tint goes from green to magenta, both
    /// on all but the darkest tones (black stays black); highlights and shadows bend the curve at its bright and its dark
    /// quarter, with black, the middle and white where they were.
    /// </summary>
    public static string? Filter(ColourAdjust a)
    {
        if (a.IsPlain)
            return null;
        var steps = new List<string>();
        if (a.Brightness != 0 || a.Contrast != 0 || a.Saturation != 0)
            steps.Add($"eq=brightness={N(a.Brightness * 0.3)}:contrast={N(1 + a.Contrast * 0.5)}:saturation={N(1 + a.Saturation)}");
        var balance = new List<string>();
        void Band(char band, double r, double g, double b)
        {
            foreach (var (name, value) in new[] { ('r', r), ('g', g), ('b', b) })
                if (value != 0)
                    balance.Add($"{name}{band}={N(value)}");
        }
        // FFmpeg's "mid-tones" end at a dark grey and its "highlights" start there: the two together are every tone but the darkest.
        Band('m', a.Temperature * WarmReach, -a.Tint * TintReach, -a.Temperature * WarmReach);
        Band('h', a.Temperature * WarmReach, -a.Tint * TintReach, -a.Temperature * WarmReach);
        if (balance.Count > 0)
            steps.Add("colorbalance=" + string.Join(':', balance));
        if (a.Shadows != 0 || a.Highlights != 0)
            steps.Add($"curves=all='0/0 0.25/{N(0.25 + a.Shadows * EndsReach)} 0.5/0.5 0.75/{N(0.75 + a.Highlights * EndsReach)} 1/1'");
        if (a.Sharpness != 0)
            steps.Add($"unsharp=5:5:{N(a.Sharpness * SharpReach)}:5:5:0");
        return string.Join(',', steps);
    }

    public static string? Filter(ColourLook look, double strength)
    {
        if (look == ColourLook.None || strength <= 0)
            return null;
        double k = Math.Min(strength, 1);
        string Eq(double full) => N(1 + (full - 1) * k);
        string Mix(double full) => N(full * k);
        return look switch
        {
            ColourLook.Vivid => $"eq=saturation={Eq(1.35)}:contrast={Eq(1.08)}",
            ColourLook.Cinematic => $"eq=contrast={Eq(1.12)}:saturation={Eq(0.85)},colorbalance=rs={Mix(-0.05)}:bs={Mix(0.07)}:rh={Mix(0.06)}:bh={Mix(-0.04)}",
            ColourLook.Warm => $"colorbalance=rs={Mix(0.08)}:gs={Mix(0.02)}:bs={Mix(-0.08)}:rm={Mix(0.05)}:bm={Mix(-0.05)}",
            ColourLook.Cool => $"colorbalance=rs={Mix(-0.07)}:bs={Mix(0.08)}:bm={Mix(0.05)}",
            ColourLook.Sharp => $"unsharp=5:5:{Mix(0.9)}:5:5:0",
            ColourLook.Mono => $"hue=s={N(1 - k)}",
            // Shadows toward teal, highlights toward orange: the film grade.
            ColourLook.Teal => $"colorbalance=rs={Mix(-0.10)}:gs={Mix(0.02)}:bs={Mix(0.14)}:rh={Mix(0.12)}:gh={Mix(0.04)}:bh={Mix(-0.14)},eq=saturation={Eq(1.1)}",
            // Lifted blacks, softened whites, faded warm colours.
            ColourLook.Retro => $"curves=all='0/{Mix(0.07)} 0.5/0.5 1/{N(1 - 0.06 * k)}',eq=saturation={Eq(0.82)}:contrast={Eq(0.95)},colorbalance=rm={Mix(0.05)}:bm={Mix(-0.05)}",
            ColourLook.Golden => $"colorbalance=rm={Mix(0.10)}:gm={Mix(0.04)}:bm={Mix(-0.12)}:rh={Mix(0.08)}:bh={Mix(-0.08)},eq=saturation={Eq(1.1)}:brightness={Mix(0.02)}",
            ColourLook.Night => $"eq=brightness={Mix(-0.05)}:contrast={Eq(1.08)}:saturation={Eq(0.9)},colorbalance=rs={Mix(-0.06)}:bs={Mix(0.14)}:bm={Mix(0.06)}",
            ColourLook.Pop => $"eq=contrast={Eq(1.25)}:saturation={Eq(1.5)},unsharp=5:5:{Mix(0.5)}:5:5:0",
            // Film grain: the same grain every time it is saved (a fixed seed), moving from picture to picture.
            ColourLook.Grain => $"noise=alls={N(Math.Round(16 * k))}:allf=t+u:all_seed=7",
            _ => null,
        };
    }

    static string N(double value) => Math.Round(value, 4).ToString("0.####", CultureInfo.InvariantCulture);
}
