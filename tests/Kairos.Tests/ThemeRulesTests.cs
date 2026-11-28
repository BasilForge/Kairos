using Kairos.Settings;

namespace Kairos.Tests;

public static class ThemeRulesTests
{
    [Test]
    public static void Oklch_round_trips_srgb()
    {
        foreach (uint rgb in new uint[] { 0x000000, 0xFFFFFF, 0xF48BA4, 0x1E1E2E, 0x3A3130 })
        {
            var (l, c, h) = Oklch.FromRgb(rgb);
            uint back = Oklch.ToRgb(l, c, h);
            for (int shift = 16; shift >= 0; shift -= 8)
                Assert.True(Math.Abs((int)((rgb >> shift) & 0xFF) - (int)((back >> shift) & 0xFF)) <= 1, $"{rgb:X6} came back as {back:X6}");
        }
    }

    [Test]
    public static void Kairos_itself_passes_every_readability_rule()
    {
        var failures = Failures(ThemePalette.From(ThemePalette.KairosSeed));
        Assert.True(failures.Count == 0, string.Join("; ", failures));
    }

    /// <summary>The readability rules every theme must meet (WCAG AA), on the plain background and on both gradient ends.</summary>
    static List<string> Failures(ThemePalette p)
    {
        var failures = new List<string>();
        var ends = new List<uint> { p["Bg"] & 0xFFFFFF };
        if (p.BgEnd is uint end) ends.Add(end & 0xFFFFFF);

        // A card colour with alpha lies over the background, so it is judged over each end.
        static uint Over(uint argb, uint bg) => ThemeColors.Mix(bg, argb & 0xFFFFFF, (argb >> 24) / 255.0);
        void Check(string what, uint a, uint b, double min)
        {
            double ratio = ThemeColors.Contrast(a, b);
            if (ratio < min) failures.Add($"{p.Id}: {what} is {ratio:0.00}:1, needs {min}");
        }

        uint text = p["TextPrimary"] & 0xFFFFFF, subtext = p["TextSecondary"] & 0xFFFFFF;
        foreach (uint bg in ends)
        {
            uint surface = Over(p["Surface"], bg), hover = Over(p["CardHover"], bg);
            string at = ends.Count > 1 ? $" (background #{bg:X6})" : "";
            Check("TextPrimary on Bg" + at, text, bg, 4.5);
            Check("TextPrimary on Surface" + at, text, surface, 4.5);
            Check("TextPrimary on CardHover" + at, text, hover, 4.5);
            Check("TextSecondary on Surface" + at, subtext, surface, 4.5);
            Check("Accent on Surface" + at, p["Accent"] & 0xFFFFFF, surface, 3.0);
            Check("ControlStroke on Surface" + at, p["ControlStroke"] & 0xFFFFFF, surface, 3.0);
        }
        Check("OnAccent on Accent", p["OnAccent"] & 0xFFFFFF, p["Accent"] & 0xFFFFFF, 4.5);
        return failures;
    }

    [Test]
    public static void A_seed_without_pins_derives_its_own_keys()
    {
        // Kairos pins every key, so only a plain seed exercises the derivation.
        ThemeSeed Seed(uint accent) => new("t", Base: 0x202020, Surface: 0x2A2A2A, SurfaceHover: 0x333333, Stroke: 0x444444,
            Text: 0xEEEEEE, Subtext: 0xAAAAAA, Accent: accent, Success: 0x00FF00, Warning: 0xFFAA00, Danger: 0xFF0000);
        var light = ThemePalette.From(Seed(0xFFFF00));
        Assert.Equal(0xFF1B1B1Bu, light["OnAccent"], "dark text on a light accent");
        Assert.Equal(0xFFEEEEEEu, ThemePalette.From(Seed(0x202080))["OnAccent"], "light text on a dark accent");
        Assert.Equal(0x14FFFFFFu, light["HoverFill"], "HoverFill");
        Assert.Equal(0x0FFFFFFFu, light["PressFill"], "PressFill");
        Assert.Equal(0xE81B1B1Bu, light["FloatingBar"], "FloatingBar");
        Assert.Equal(0xFF1D1D1Du, light["NavBg"], "Mantle: 8% toward black");
        Assert.Equal(0xFF1B1B1Bu, light["Hero"], "Crust: 16% toward black");
    }
}
