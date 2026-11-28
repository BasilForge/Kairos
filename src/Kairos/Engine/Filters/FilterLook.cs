using System.Globalization;
using System.Text;

namespace Kairos.Engine.Filters;

/// <summary>The looks a game's filters offer, each shown on a picture of the game to pick from (none: the game as it draws).</summary>
public enum FilterLook
{
    Vivid, Sharp, Cinematic, Warm, Cool, Bright, Retro,
    Realistic, Hdr, Clarity, Crisp, NaturalPlus, Deep, Remaster,
    Film, Blockbuster, Dramatic, Epic, Gritty, Moody, SoftFilm,
    Dreamy, Lush, Sunny, Misty, Gloomy, Night,
}

/// <summary>
/// What Kairos.fx gets, in percent: sharpness, clarity, fade and vignette 0..100, the others -100..100; Smooth edges
/// on or off. All 0 and edges off: the game looks as it draws itself. The effect gets each percent / 100.
/// </summary>
public readonly record struct FilterValues(int Sharpness, int Vibrance, int Clarity, int Contrast, int Brightness, bool Edges = false,
    int Warmth = 0, int Fade = 0, int Vignette = 0, int Filmic = 0, int Glow = 0, int Dehaze = 0, int Tone = 0, int Grain = 0)
{
    /// <summary>A new game's look (the owner's choice: Vivid).</summary>
    public const FilterLook Start = FilterLook.Vivid;

    /// <summary>The strength each look is made at (the strength bar's middle); 100 is twice as much, 0 nothing.</summary>
    public const int Middle = 50;

    /// <summary>A look at a strength (0..100, <see cref="Middle"/> as made), with Smooth edges on or off.</summary>
    public static FilterValues Of(FilterLook look, int strength = Middle, bool edges = false)
    {
        // Sharpness, vibrance, clarity, contrast, brightness, warmth, fade, vignette, filmic, glow, dehaze, tone, grain
        var (sh, vi, cl, co, br, wa, fa, vg, fi, gl, dh, to, gr) = look switch
        {
            FilterLook.Sharp => (70, 10, 35, 10, 0, 0, 0, 0, 0, 0, 0, 0, 0),
            FilterLook.Cinematic => (25, -15, 25, 35, -10, 10, 0, 35, 0, 0, 0, 0, 0),
            FilterLook.Warm => (35, 20, 15, 10, 0, 45, 0, 0, 0, 0, 0, 0, 0),
            FilterLook.Cool => (35, 10, 15, 10, 0, -45, 0, 0, 0, 0, 0, 0, 0),
            FilterLook.Bright => (40, 25, 30, -5, 40, 0, 0, 0, 0, 0, 0, 0, 0), // a dark game's shadows opened up
            FilterLook.Retro => (15, -35, 10, 20, 0, 30, 40, 40, 0, 0, 0, 0, 0),
            // Realism: the game as it is, richer
            FilterLook.Realistic => (30, 10, 20, 5, 0, 0, 0, 10, 40, 5, 25, 5, 0),
            FilterLook.Hdr => (35, 25, 35, 0, 5, 0, 0, 0, 50, 15, 30, 0, 0),
            FilterLook.Clarity => (40, 10, 40, 5, 0, 0, 0, 0, 15, 0, 50, 0, 0),
            FilterLook.Crisp => (60, 15, 30, 15, 0, 0, 0, 0, 20, 0, 15, 0, 0),
            FilterLook.NaturalPlus => (20, 15, 15, 5, 0, 0, 0, 0, 20, 5, 10, 0, 0),
            FilterLook.Deep => (30, 30, 20, 20, -10, 0, 0, 20, 45, 0, 20, 0, 0),
            FilterLook.Remaster => (45, 25, 30, 10, 0, 0, 0, 0, 35, 25, 25, 0, 0),
            // Cinematic: a film's light
            FilterLook.Film => (15, -5, 10, 5, 0, 0, 10, 20, 45, 15, 0, 25, 25),
            FilterLook.Blockbuster => (30, 15, 25, 25, 0, 0, 0, 25, 40, 30, 0, 35, 0),
            FilterLook.Dramatic => (30, -10, 35, 30, -15, 0, 0, 50, 45, 0, 0, 15, 0),
            FilterLook.Epic => (25, 20, 25, 10, 5, 0, 0, 20, 30, 45, 20, 15, 0),
            FilterLook.Gritty => (50, -40, 50, 25, 0, 0, 0, 25, 30, 0, 25, 0, 30),
            FilterLook.Moody => (15, -25, 20, 10, -20, 0, 5, 40, 35, 10, 0, -20, 0),
            FilterLook.SoftFilm => (10, 0, 5, -10, 5, 0, 20, 10, 25, 25, 0, 15, 15),
            // Atmosphere: the scene's air and light
            FilterLook.Dreamy => (0, 10, 0, -15, 15, 0, 15, 0, 10, 60, 0, 10, 0),
            FilterLook.Lush => (30, 50, 25, 10, 0, 0, 0, 0, 25, 10, 20, 0, 0),
            FilterLook.Sunny => (25, 30, 20, 5, 15, 20, 0, 0, 20, 35, 0, 20, 0),
            FilterLook.Misty => (0, -15, 0, -20, 10, 0, 30, 0, 10, 35, 0, -10, 0),
            FilterLook.Gloomy => (20, -45, 25, 15, -20, -10, 0, 45, 40, 0, 0, -15, 0),
            FilterLook.Night => (20, -20, 20, 20, -25, -25, 0, 35, 45, 30, 0, -25, 0),
            _ => (40, 45, 20, 15, 0, 0, 0, 0, 0, 0, 0, 0, 0),
        };
        double k = Math.Clamp(strength, 0, 100) / (double)Middle;
        int S(int percent) => (int)Math.Round(percent * k, MidpointRounding.AwayFromZero);
        return new FilterValues(S(sh), S(vi), S(cl), S(co), S(br), edges, S(wa), S(fa), S(vg), S(fi), S(gl), S(dh), S(to), S(gr)).Clamped();
    }

    /// <summary>Each value in its range.</summary>
    public FilterValues Clamped() => new(Math.Clamp(Sharpness, 0, 100), Math.Clamp(Vibrance, -100, 100), Math.Clamp(Clarity, 0, 100),
        Math.Clamp(Contrast, -100, 100), Math.Clamp(Brightness, -100, 100), Edges, Math.Clamp(Warmth, -100, 100), Math.Clamp(Fade, 0, 100),
        Math.Clamp(Vignette, 0, 100), Math.Clamp(Filmic, 0, 100), Math.Clamp(Glow, 0, 100), Math.Clamp(Dehaze, 0, 100),
        Math.Clamp(Tone, -100, 100), Math.Clamp(Grain, 0, 100));

    /// <summary>
    /// The preset file our ReShade copy reads (and reads again whenever Kairos writes it): the edge smoothing first when
    /// on, so sharpening never brings the jagged edges back, then the look.
    /// </summary>
    public string PresetText()
    {
        var v = Clamped();
        string techniques = v.Edges ? "KairosEdges@Kairos.fx,Kairos@Kairos.fx" : "Kairos@Kairos.fx";
        var text = new StringBuilder();
        text.Append("Techniques=").Append(techniques).Append("\r\n");
        text.Append("TechniqueSorting=KairosEdges@Kairos.fx,Kairos@Kairos.fx\r\n\r\n[Kairos.fx]\r\n");
        foreach (var (name, percent) in new[] { ("Brightness", v.Brightness), ("Clarity", v.Clarity), ("Contrast", v.Contrast), ("Dehaze", v.Dehaze),
                     ("Fade", v.Fade), ("Filmic", v.Filmic), ("Glow", v.Glow), ("Grain", v.Grain), ("Sharpness", v.Sharpness), ("Tone", v.Tone),
                     ("Vibrance", v.Vibrance), ("Vignette", v.Vignette), ("Warmth", v.Warmth) })
            text.Append(name).Append('=').Append((percent / 100.0).ToString("0.00", CultureInfo.InvariantCulture)).Append("\r\n");
        return text.ToString();
    }

    /// <summary>
    /// A screen colour level (50 % the screen's own, 100 % the driver's most) as the strength of Vivid, when a game's
    /// screen vibrance moves into its filters (the owner's choice): never below the look as made.
    /// </summary>
    public static int StrengthFromScreen(int level) => Math.Clamp(level, Middle, 100);
}

/// <summary>The ReShade page's tabs: Kairos holds Original and the first 7 looks, the others the quality and mood looks.</summary>
public enum LookGroup { Kairos, Realism, Cinematic, Atmosphere }

/// <summary>Which looks each tab shows, in order (null is Original, the filters off).</summary>
public static class LookGroups
{
    static readonly Dictionary<LookGroup, FilterLook?[]> Groups = new()
    {
        [LookGroup.Kairos] = [null, FilterLook.Vivid, FilterLook.Sharp, FilterLook.Cinematic, FilterLook.Warm, FilterLook.Cool, FilterLook.Bright, FilterLook.Retro],
        [LookGroup.Realism] = [FilterLook.Realistic, FilterLook.Hdr, FilterLook.Clarity, FilterLook.Crisp, FilterLook.NaturalPlus, FilterLook.Deep, FilterLook.Remaster],
        [LookGroup.Cinematic] = [FilterLook.Film, FilterLook.Blockbuster, FilterLook.Dramatic, FilterLook.Epic, FilterLook.Gritty, FilterLook.Moody, FilterLook.SoftFilm],
        [LookGroup.Atmosphere] = [FilterLook.Dreamy, FilterLook.Lush, FilterLook.Sunny, FilterLook.Misty, FilterLook.Gloomy, FilterLook.Night],
    };

    public static IReadOnlyList<FilterLook?> In(LookGroup group) => Groups[group];

    public static LookGroup Of(FilterLook? look) => Groups.First(g => g.Value.Contains(look)).Key;
}
