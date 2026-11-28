using System.Globalization;

namespace Kairos.Engine.Edit;

/// <summary>
/// A colour taken out of a picture (<see cref="ColourKey"/>) by the rule of FFmpeg's <c>chromakey</c>, which the save uses
/// for what FFmpeg reads itself (a video, an animated GIF): how far a pixel's colour (its U and V, never its brightness) is
/// from the key's decides how much of it stays. The preview and a still picture's PNG use <see cref="Apply"/> (a video's
/// pictures on their reader's thread).
/// shortcut: chromakey takes the mean distance of a pixel and its eight neighbours, this takes the pixel's own, so the saved edge of a video is a pixel softer. Upgrade (a width for Apply) if a keyed edge looks different in the saved clip.
/// </summary>
public static class Keying
{
    /// <summary>
    /// chromakey's similarity and blend for a key: half its tolerance and softness. On chromakey's own scale white is only
    /// 0.38 from pure green, so the sliders' whole length would be past everything useful.
    /// </summary>
    public static (double Similarity, double Blend) Reach(ColourKey key) => (Math.Clamp(key.Tolerance, 0.01, 1) / 2, Math.Clamp(key.Softness, 0, 1) / 2);

    /// <summary>The key's colour (one that cannot be read: green).</summary>
    public static (byte R, byte G, byte B) Colour(ColourKey key) =>
        key.ColorHex is { Length: 7 } hex && hex[0] == '#' && int.TryParse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb)
            ? ((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb) : ((byte)0, (byte)255, (byte)0);

    /// <summary>The key as the save's graph writes it.</summary>
    public static string Filter(ColourKey key)
    {
        var (r, g, b) = Colour(key);
        var (similarity, blend) = Reach(key);
        return FormattableString.Invariant($"chromakey=color=0x{r:X2}{g:X2}{b:X2}:similarity={similarity:0.######}:blend={blend:0.######}");
    }

    /// <summary>How many look-up tables were worked out (tests: one a key, not one a picture).</summary>
    internal static int Tables { get; private set; }

    /// <summary>The tables of the keys used last (a few: a slider dragged leaves none of its steps behind).</summary>
    static readonly Dictionary<ColourKey, byte[]> Stays = [];

    /// <summary>
    /// What stays of a pixel (0..255) by its U and V under a key, worked out once a key: a picture then costs a look-up a
    /// pixel, and a video's pictures share the one table. Any thread.
    /// </summary>
    static byte[] Table(ColourKey key)
    {
        lock (Stays)
        {
            if (Stays.TryGetValue(key, out var stays))
                return stays;
            if (Stays.Count >= 8)
                Stays.Clear();
            var (kr, kg, kb) = Colour(key);
            var (similarity, blend) = Reach(key);
            // The key's U and V as chromakey works them out (full range)...
            int ku = ((-173 * kr - 339 * kg + 512 * kb + 511) >> 10) + 128, kv = ((512 * kr - 429 * kg - 83 * kb + 511) >> 10) + 128;
            stays = new byte[65536];
            for (int u = 0; u < 256; u++)
                for (int v = 0; v < 256; v++)
                {
                    double far = Math.Sqrt(((u - ku) * (u - ku) + (v - kv) * (v - kv)) / (255.0 * 255.0 * 2));
                    stays[u << 8 | v] = (byte)(255 * (blend > 0.0001 ? Math.Clamp((far - similarity) / blend, 0, 1) : far > similarity ? 1 : 0));
                }
            Tables++;
            return Stays[key] = stays;
        }
    }

    /// <summary>Takes the key's colour out of straight-alpha BGRA pixels: each pixel's alpha is multiplied by what the rule leaves of it.</summary>
    public static void Apply(Span<byte> bgra, ColourKey key)
    {
        var stays = Table(key);
        for (int i = 0; i + 3 < bgra.Length; i += 4)
        {
            int b = bgra[i], g = bgra[i + 1], r = bgra[i + 2];
            // ...and the pixel's as FFmpeg hands them to it (BT.601, video range: 16..240, so the casts round down).
            int pu = (int)(128.5 - 0.148223 * r - 0.290993 * g + 0.439216 * b), pv = (int)(128.5 + 0.439216 * r - 0.367788 * g - 0.071427 * b);
            bgra[i + 3] = (byte)(bgra[i + 3] * stays[pu << 8 | pv] / 255);
        }
    }
}

/// <summary>
/// A mask's shape in a box: a circle as wide as the box's shorter side in its middle, or the box with its corners rounded.
/// One formula for the preview's soft masks, a still picture's PNG and the mask picture the save multiplies into a video's alpha.
/// </summary>
public static class Masks
{
    /// <summary>A rounded box's corners turn over this share of its shorter side (as a text's backing box).</summary>
    public const double Corner = 0.18;

    /// <summary>The radius of the shape's corners in a box (a circle: half its shorter side).</summary>
    public static double Radius(MaskKind kind, double w, double h) => Math.Min(w, h) * (kind == MaskKind.Circle ? 0.5 : Corner);

    /// <summary>
    /// How much shows (0..1) at a point of a <paramref name="w"/> by <paramref name="h"/> box. Without feather the edge is
    /// one anti-aliased pixel; with it, the picture comes in from nothing at the edge to whole
    /// <paramref name="feather"/> of the way to the middle (of half the shorter side).
    /// </summary>
    public static double Alpha(MaskKind kind, double feather, double w, double h, double x, double y)
    {
        if (kind == MaskKind.None)
            return 1;
        double half = Math.Min(w, h) / 2, radius = Radius(kind, w, h);
        // How far outside the shape (inside: negative): a box with round corners; a circle is a square of the shorter side whose corners are all round.
        double qx = Math.Abs(x - w / 2) - ((kind == MaskKind.Circle ? half : w / 2) - radius), qy = Math.Abs(y - h / 2) - ((kind == MaskKind.Circle ? half : h / 2) - radius);
        double outside = Math.Sqrt(Math.Max(qx, 0) * Math.Max(qx, 0) + Math.Max(qy, 0) * Math.Max(qy, 0)) + Math.Min(Math.Max(qx, qy), 0) - radius;
        return Math.Clamp((0.5 - outside) / Math.Max(1, Math.Clamp(feather, 0, 1) * half), 0, 1);
    }

    /// <summary>The mask as a white picture, as solid at each pixel as <see cref="Alpha"/> says (straight-alpha BGRA).</summary>
    public static byte[] Bgra(MaskKind kind, double feather, int w, int h)
    {
        var pixels = new byte[w * h * 4];
        pixels.AsSpan().Fill(255);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                pixels[(y * w + x) * 4 + 3] = (byte)Math.Round(255 * Alpha(kind, feather, w, h, x + 0.5, y + 0.5));
        return pixels;
    }
}
