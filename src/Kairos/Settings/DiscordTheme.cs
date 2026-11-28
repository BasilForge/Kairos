namespace Kairos.Settings;

/// <summary>
/// Discord's profile-theme colour rules (dark or light, the 60% overlay, the contrast-7 button, the modal background and
/// the picker's suggestions), ported from the bundled client and chroma-js 2.4.2 so Kairos shows the colours Discord does.
/// Pure maths on 0xRRGGBB values, no UI. Where chroma rounds or clips differently from the framework, chroma's way is kept.
/// </summary>
public static class DiscordTheme
{
    /// <summary>The theme is dark when the first pick's luma is under half (0.299R + 0.587G + 0.114B &lt; 127.5).</summary>
    public static bool IsDark(uint first) => 0.299 * Ch(first, 16) + 0.587 * Ch(first, 8) + 0.114 * Ch(first, 0) < 127.5;

    /// <summary>A pick under Discord's 60% overlay: black over it when dark, white when light.</summary>
    public static uint Overlaid(uint pick, bool dark)
    {
        uint Channel(int shift) => (uint)Round(0.4 * Ch(pick, shift) + (dark ? 0 : 153)) << shift;
        return Channel(16) | Channel(8) | Channel(0);
    }

    /// <summary>
    /// The button colour: the pick moved in Lab lightness, 18 per step (at most 100), until it sits 7 to 10 times lighter or
    /// darker than white. Discord's loop does not always settle (white asks for 10.05 and stops at the step limit); the result
    /// is the colour it ends on.
    /// </summary>
    public static uint Button(uint first)
    {
        double[] white = [255, 255, 255], c = [Ch(first, 16), Ch(first, 8), Ch(first, 0)];
        double cur = Contrast(white, c);
        for (int i = 0; i < 100; i++)
        {
            bool low = cur < 7, high = cur > 10;
            if (!low && !high) break;
            bool brighter = Luminance(c) > Luminance(white);
            c = Darken(c, (high && brighter) || (low && !brighter) ? 1 : -1);
            cur = Contrast(white, c);
        }
        return Pack(c.Select(v => (double)Round(v)).ToArray());
    }

    /// <summary>Mouse-over and held shades of the button: 10% and 20% toward black (dark) or white (light).</summary>
    public static (uint Hover, uint Pressed) ButtonStates(uint button, bool dark)
    {
        uint end = dark ? 0x000000u : 0xFFFFFFu;
        return (ThemeColors.Mix(button, end, 0.1), ThemeColors.Mix(button, end, 0.2));
    }

    /// <summary>
    /// The card background behind a modal: the two picks mixed half and half in Lab, then its HSL lightness limited to
    /// 0 to 0.1 (dark) or 0.8 to 1 (light), after rounding to whole percent.
    /// </summary>
    public static uint ModalBackground(uint first, uint second, bool dark)
    {
        var a = ToLab(Rgb(first));
        var b = ToLab(Rgb(second));
        var mix = FromLab([a[0] + 0.5 * (b[0] - a[0]), a[1] + 0.5 * (b[1] - a[1]), a[2] + 0.5 * (b[2] - a[2])]);
        var (h, s, l) = ToHsl(mix);
        l = Math.Floor(100 * l + 0.5) / 100;
        l = dark ? Math.Clamp(l, 0, 0.1) : Math.Clamp(l, 0.8, 1);
        return Pack(FromHsl(h, s, l));
    }

    // ---- chroma-js 2.4.2 ----

    const double Xn = 0.95047, Yn = 1.0, Zn = 1.08883;
    const double T0 = 0.137931034, T1 = 0.206896552, T2 = 0.12841855, T3 = 0.008856452;

    static double Ch(uint rgb, int shift) => (rgb >> shift) & 0xFF;
    static double[] Rgb(uint rgb) => [Ch(rgb, 16), Ch(rgb, 8), Ch(rgb, 0)];
    /// <summary>JavaScript's Math.round: halves go up.</summary>
    static int Round(double v) => (int)Math.Floor(v + 0.5);
    /// <summary>chroma's num(): the channels cut to whole numbers (a grey from HSL is not rounded, so this matters).</summary>
    static uint Pack(double[] c) => ((uint)c[0] << 16) | ((uint)c[1] << 8) | (uint)c[2];

    static double Linear(double c8)
    {
        double c = c8 / 255;
        return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
    }
    static double Gamma(double r) => 255 * (r <= 0.00304 ? 12.92 * r : 1.055 * Math.Pow(r, 1 / 2.4) - 0.055);
    static double ToLabAxis(double t) => t > T3 ? Math.Cbrt(t) : t / T2 + T0;
    static double FromLabAxis(double t) => t > T1 ? t * t * t : T2 * (t - T0);

    static double[] ToLab(double[] rgb)
    {
        double r = Linear(rgb[0]), g = Linear(rgb[1]), b = Linear(rgb[2]);
        double x = ToLabAxis((0.4124564 * r + 0.3575761 * g + 0.1804375 * b) / Xn);
        double y = ToLabAxis((0.2126729 * r + 0.7151522 * g + 0.072175 * b) / Yn);
        double z = ToLabAxis((0.0193339 * r + 0.119192 * g + 0.9503041 * b) / Zn);
        return [Math.Max(116 * y - 16, 0), 500 * (x - y), 200 * (y - z)];
    }

    /// <summary>Lab to sRGB with every channel clipped to 0-255 (chroma clips after each step, which the button loop depends on).</summary>
    static double[] FromLab(double[] lab)
    {
        double y = (lab[0] + 16) / 116, x = y + lab[1] / 500, z = y - lab[2] / 200;
        y = Yn * FromLabAxis(y);
        x = Xn * FromLabAxis(x);
        z = Zn * FromLabAxis(z);
        return
        [
            Math.Clamp(Gamma(3.2404542 * x - 1.5371385 * y - 0.4985314 * z), 0, 255),
            Math.Clamp(Gamma(-0.969266 * x + 1.8760108 * y + 0.041556 * z), 0, 255),
            Math.Clamp(Gamma(0.0556434 * x - 0.2040259 * y + 1.0572252 * z), 0, 255),
        ];
    }

    /// <summary>chroma's darken (amount 1) and brighten (-1): Lab L minus or plus 18.</summary>
    static double[] Darken(double[] rgb, int amount)
    {
        var lab = ToLab(rgb);
        lab[0] -= 18 * amount;
        return FromLab(lab);
    }

    /// <summary>
    /// WCAG luminance with chroma's 0.03928 knee, on unrounded channels (the button loop walks through fractions, which
    /// <see cref="ThemeColors.Luminance"/> takes only as whole numbers).
    /// </summary>
    static double Luminance(double[] rgb)
    {
        static double Lin(double c8)
        {
            double c = c8 / 255;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Lin(rgb[0]) + 0.7152 * Lin(rgb[1]) + 0.0722 * Lin(rgb[2]);
    }

    static double Contrast(double[] a, double[] b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    /// <summary>Hue in degrees (0 for a grey, where chroma has none), saturation and lightness 0-1.</summary>
    static (double H, double S, double L) ToHsl(double[] rgb)
    {
        double r = rgb[0] / 255, g = rgb[1] / 255, b = rgb[2] / 255;
        double mn = Math.Min(r, Math.Min(g, b)), mx = Math.Max(r, Math.Max(g, b));
        double l = (mx + mn) / 2;
        if (mx == mn) return (0, 0, l);
        double s = l < 0.5 ? (mx - mn) / (mx + mn) : (mx - mn) / (2 - mx - mn);
        double h = r == mx ? (g - b) / (mx - mn) : g == mx ? 2 + (b - r) / (mx - mn) : 4 + (r - g) / (mx - mn);
        h *= 60;
        return (h < 0 ? h + 360 : h, s, l);
    }

    /// <summary>chroma's hsl to rgb: channels rounded, except a grey (s = 0), which it leaves as l * 255.</summary>
    static double[] FromHsl(double h, double s, double l)
    {
        if (s == 0) return [l * 255, l * 255, l * 255];
        double t2 = l < 0.5 ? l * (1 + s) : l + s - l * s, t1 = 2 * l - t2;
        double Channel(double t)
        {
            if (t < 0) t += 1;
            if (t > 1) t -= 1;
            double c = 6 * t < 1 ? t1 + (t2 - t1) * 6 * t
                : 2 * t < 1 ? t2
                : 3 * t < 2 ? t1 + (t2 - t1) * (2.0 / 3 - t) * 6
                : t1;
            return Round(c * 255);
        }
        double hh = h / 360;
        return [Channel(hh + 1.0 / 3), Channel(hh), Channel(hh - 1.0 / 3)];
    }
}
