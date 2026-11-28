namespace Kairos.Settings;

/// <summary>OKLCH (Björn Ottosson's OKLab) for sRGB: colours that keep the same lightness across hues.</summary>
public static class Oklch
{
    static double ToLinear(double c) => c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
    static double FromLinear(double c) => c <= 0.0031308 ? c * 12.92 : 1.055 * Math.Pow(c, 1 / 2.4) - 0.055;

    public static (double L, double C, double H) FromRgb(uint rgb)
    {
        double r = ToLinear(((rgb >> 16) & 0xFF) / 255.0), g = ToLinear(((rgb >> 8) & 0xFF) / 255.0), b = ToLinear((rgb & 0xFF) / 255.0);
        double l = Math.Cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b);
        double m = Math.Cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b);
        double s = Math.Cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b);
        double bigL = 0.2104542553 * l + 0.7936177850 * m - 0.0040720468 * s;
        double a = 1.9779984951 * l - 2.4285922050 * m + 0.4505937099 * s;
        double bb = 0.0259040371 * l + 0.7827717662 * m - 0.8086757660 * s;
        return (bigL, Math.Sqrt(a * a + bb * bb), (Math.Atan2(bb, a) * 180 / Math.PI + 360) % 360);
    }

    /// <summary>The colour as RGB; when it is outside sRGB the chroma is lowered (lightness and hue stay).</summary>
    public static uint ToRgb(double l, double c, double h)
    {
        if (!TryRgb(l, c, h, out uint rgb))
        {
            double lo = 0, hi = c;
            for (int i = 0; i < 24; i++)
            {
                double mid = (lo + hi) / 2;
                if (TryRgb(l, mid, h, out _)) lo = mid; else hi = mid;
            }
            TryRgb(l, lo, h, out rgb);
        }
        return rgb;
    }

    static bool TryRgb(double bigL, double c, double h, out uint rgb)
    {
        double a = c * Math.Cos(h * Math.PI / 180), b = c * Math.Sin(h * Math.PI / 180);
        double l = Math.Pow(bigL + 0.3963377774 * a + 0.2158037573 * b, 3);
        double m = Math.Pow(bigL - 0.1055613458 * a - 0.0638541728 * b, 3);
        double s = Math.Pow(bigL - 0.0894841775 * a - 1.2914855480 * b, 3);
        double[] lin = { 4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s,
                         -1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s,
                         -0.0041960863 * l - 0.7034186147 * m + 1.7076147010 * s };
        rgb = 0;
        bool inside = true;
        foreach (double v in lin)
        {
            inside &= v >= -0.0001 && v <= 1.0001;
            rgb = (rgb << 8) | (uint)Math.Round(Math.Clamp(FromLinear(Math.Clamp(v, 0, 1)), 0, 1) * 255);
        }
        return inside;
    }
}
