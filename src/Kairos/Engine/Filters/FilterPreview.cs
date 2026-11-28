namespace Kairos.Engine.Filters;

/// <summary>
/// The look drawn on a picture of the game, the same steps Kairos.fx takes in the game (Smooth edges left out: it only
/// shows up close), so each tile shows what the game will look like. Pictures are 32-bit BGRA, top row first.
/// </summary>
public static class FilterPreview
{
    const float R = 0.2126f, G = 0.7152f, B = 0.0722f;
    static readonly float[] BlurWeights = [0.2042f, 0.1802f, 0.1238f, 0.0663f, 0.0276f];

    /// <summary>The picture through the look, a new array (the one given is not changed).</summary>
    public static byte[] Apply(byte[] bgra, int width, int height, FilterValues values)
    {
        var v = values.Clamped();
        float sharpness = v.Sharpness / 100f, clarity = v.Clarity / 100f, contrast = v.Contrast / 100f, brightness = v.Brightness / 100f,
            vibrance = v.Vibrance / 100f, warmth = v.Warmth / 100f, fade = v.Fade / 100f, vignette = v.Vignette / 100f,
            filmic = v.Filmic / 100f, glow = v.Glow / 100f, dehaze = v.Dehaze / 100f, tone = v.Tone / 100f, grain = v.Grain / 100f;
        int n = width * height;
        var red = new float[n];
        var green = new float[n];
        var blue = new float[n];
        var luma = new float[n];
        for (int i = 0; i < n; i++)
        {
            blue[i] = bgra[i * 4] / 255f;
            green[i] = bgra[i * 4 + 1] / 255f;
            red[i] = bgra[i * 4 + 2] / 255f;
            luma[i] = red[i] * R + green[i] * G + blue[i] * B;
        }
        var (wide, qw, qh) = Wide(luma, width, height);
        // Dehaze: the picture's brightness over a very wide area (an eighth size, blurred), what the veil is measured against
        var (haze, hw, hh) = dehaze > 0f ? Gauss(Down(luma, width, height, 8), 0.06f) : (Array.Empty<float>(), 0, 0);
        // Glow: the bright parts only, a near halo on a quarter-size grid and a far one on a sixteenth (so the game needs few taps)
        float[][] nearHalo = [[], [], []], farHalo = [[], [], []];
        int nw = 0, nh = 0, fw = 0, fh = 0;
        if (glow > 0f)
            for (int c = 0; c < 3; c++)
            {
                var channel = c == 0 ? red : c == 1 ? green : blue;
                var bright = new float[n];
                for (int i = 0; i < n; i++)
                    bright[i] = channel[i] * SmoothStep(0.55f, 0.95f, luma[i]);
                (nearHalo[c], nw, nh) = Gauss(Down(bright, width, height, 4), 0.025f);
                (farHalo[c], fw, fh) = Gauss(Down(bright, width, height, 16), 0.08f);
            }
        float power = MathF.Pow(2f, -brightness * 0.6f);
        var result = new byte[bgra.Length];
        Parallel.For(0, height, y =>
        {
            for (int x = 0; x < width; x++)
            {
                int i = y * width + x;
                float r = red[i], g = green[i], b = blue[i];
                if (sharpness > 0f)
                {
                    r = Sharpen(red, width, height, x, y, sharpness);
                    g = Sharpen(green, width, height, x, y, sharpness);
                    b = Sharpen(blue, width, height, x, y, sharpness);
                }

                float u = (x + 0.5f) / width, w = (y + 0.5f) / height;
                float l = r * R + g * G + b * B;
                float detail = l - Bilinear(wide, qw, qh, u * qw - 0.5f, w * qh - 0.5f);
                detail /= 1f + MathF.Abs(detail) * 10f;
                float midtones = 1f - MathF.Pow(MathF.Abs(l * 2f - 1f), 2f);
                float lift = detail * clarity * 1.5f * midtones;
                r += lift; g += lift; b += lift;

                if (dehaze > 0f)
                {
                    // The grey veil over bright flat areas taken off, then the wide shapes given back their depth; neither
                    // takes a pixel below half of what it was, so a shadow in a bright place keeps its detail
                    float around = Bilinear(haze, hw, hh, u * hw - 0.5f, w * hh - 0.5f);
                    float veil = dehaze * 0.18f * around;
                    r = MathF.Max((r - veil) / (1f - veil), r * 0.5f);
                    g = MathF.Max((g - veil) / (1f - veil), g * 0.5f);
                    b = MathF.Max((b - veil) / (1f - veil), b * 0.5f);
                    float depth = (r * R + g * G + b * B - around) * dehaze * 0.5f;
                    r = MathF.Max(r + depth, r * 0.5f); g = MathF.Max(g + depth, g * 0.5f); b = MathF.Max(b + depth, b * 0.5f);
                }

                l = Sat(r * R + g * G + b * B);
                float curve = (l * l * (3f - 2f * l) - l) * contrast;
                r += curve; g += curve; b += curve;

                if (filmic > 0f)
                {
                    // A film's curve on the brightness (deeper blacks, but never below half, so dark detail stays; a firmer
                    // middle; white kept), the colour carried along and drawn back towards grey only where it would clip
                    float before = Sat(r * R + g * G + b * B);
                    float a = 1f + 0.5f * filmic, low = MathF.Pow(before, a), high = MathF.Pow(1f - before, a);
                    float after = MathF.Max(low / (low + high + 1e-6f), before * 0.5f);
                    float ratio = after / MathF.Max(before, 1e-4f);
                    r *= ratio; g *= ratio; b *= ratio;
                    float top = MathF.Max(r, MathF.Max(g, b));
                    if (top > 1f)
                    {
                        float fit = (1f - after) / MathF.Max(top - after, 1e-4f);
                        r = after + (r - after) * fit; g = after + (g - after) * fit; b = after + (b - after) * fit;
                    }
                }

                r = MathF.Pow(Sat(r), power); g = MathF.Pow(Sat(g), power); b = MathF.Pow(Sat(b), power);

                l = r * R + g * G + b * B;
                float saturation = MathF.Max(r, MathF.Max(g, b)) - MathF.Min(r, MathF.Min(g, b));
                float more = 1f + vibrance * (1f - saturation);
                r = l + (r - l) * more; g = l + (g - l) * more; b = l + (b - l) * more;

                r = Sat(r) * (1f + 0.12f * warmth); g = Sat(g) * (1f + 0.02f * warmth); b = Sat(b) * (1f - 0.12f * warmth);

                if (tone != 0f)
                {
                    // Split toning: warm light and cool shade (or the other way round), too little to read as a tint, and
                    // fading out at black and white so those stay neutral
                    float t = Sat(r * R + g * G + b * B), split = tone * 0.07f * (t * t - (1f - t) * (1f - t)) * MathF.Min(1f, 8f * t * (1f - t));
                    r += split; b -= split;
                }

                if (glow > 0f)
                {
                    // The halo laid over as light (screen), at most 0.72 (Dreamy's most at the bar's middle), so a big bright
                    // area keeps its shades instead of turning flat white
                    float Halo(int c) => MathF.Min((0.6f * Bilinear(nearHalo[c], nw, nh, u * nw - 0.5f, w * nh - 0.5f)
                        + 0.4f * Bilinear(farHalo[c], fw, fh, u * fw - 0.5f, w * fh - 0.5f)) * glow * 1.2f, 0.72f);
                    r = 1f - (1f - Sat(r)) * (1f - Halo(0));
                    g = 1f - (1f - Sat(g)) * (1f - Halo(1));
                    b = 1f - (1f - Sat(b)) * (1f - Halo(2));
                }

                r = Sat(r) * (1f - 0.12f * fade) + 0.10f * fade;
                g = Sat(g) * (1f - 0.12f * fade) + 0.10f * fade;
                b = Sat(b) * (1f - 0.12f * fade) + 0.10f * fade;

                float far = MathF.Sqrt((u - 0.5f) * (u - 0.5f) + (w - 0.5f) * (w - 0.5f)) * 1.4142f;
                float dark = 1f - vignette * 0.55f * SmoothStep(0.35f, 1f, far);
                r *= dark; g *= dark; b *= dark;

                if (grain > 0f)
                {
                    // Fine grain, most in the middle tones, its mean nothing
                    float t = Sat(r * R + g * G + b * B), speck = (Noise(x, y) - 0.5f) * grain * 0.07f * (0.4f + 0.6f * (1f - MathF.Abs(2f * t - 1f)));
                    r += speck; g += speck; b += speck;
                }

                result[i * 4] = Byte(b);
                result[i * 4 + 1] = Byte(g);
                result[i * 4 + 2] = Byte(r);
                result[i * 4 + 3] = bgra[i * 4 + 3];
            }
        });
        return result;
    }

    /// <summary>
    /// Kairos.fx's quarter-size blur of the brightness: across (taps 4 pixels apart on the whole picture, each read
    /// between pixels as the GPU does), then down (taps a quarter-size texel apart).
    /// </summary>
    static (float[] Wide, int Width, int Height) Wide(float[] luma, int width, int height)
    {
        int qw = Math.Max(1, width / 4), qh = Math.Max(1, height / 4);
        var across = new float[qw * qh];
        var down = new float[qw * qh];
        Parallel.For(0, qh, qy =>
        {
            float fy = (qy + 0.5f) / qh * height - 0.5f;
            for (int qx = 0; qx < qw; qx++)
            {
                float fx = (qx + 0.5f) / qw * width - 0.5f;
                float sum = Bilinear(luma, width, height, fx, fy) * BlurWeights[0];
                for (int t = 1; t < 5; t++)
                    sum += (Bilinear(luma, width, height, fx + 4 * t, fy) + Bilinear(luma, width, height, fx - 4 * t, fy)) * BlurWeights[t];
                across[qy * qw + qx] = sum;
            }
        });
        float step = 4f * qh / height;
        Parallel.For(0, qh, qy =>
        {
            for (int qx = 0; qx < qw; qx++)
            {
                float sum = across[qy * qw + qx] * BlurWeights[0];
                for (int t = 1; t < 5; t++)
                    sum += (Bilinear(across, qw, qh, qx, qy + step * t) + Bilinear(across, qw, qh, qx, qy - step * t)) * BlurWeights[t];
                down[qy * qw + qx] = sum;
            }
        });
        return (down, qw, qh);
    }

    /// <summary>Kairos.fx's Sharpen for one channel at one pixel (the edges of the picture repeat its last pixels).</summary>
    static float Sharpen(float[] c, int width, int height, int x, int y, float amount)
    {
        float At(int dx, int dy) => c[Math.Clamp(y + dy, 0, height - 1) * width + Math.Clamp(x + dx, 0, width - 1)];
        float a = At(-1, -1), b = At(0, -1), cc = At(1, -1), d = At(-1, 0), e = At(0, 0), f = At(1, 0), g = At(-1, 1), h = At(0, 1), i = At(1, 1);
        float low = MathF.Min(MathF.Min(MathF.Min(d, e), MathF.Min(f, b)), h);
        low += MathF.Min(low, MathF.Min(MathF.Min(a, cc), MathF.Min(g, i)));
        float high = MathF.Max(MathF.Max(MathF.Max(d, e), MathF.Max(f, b)), h);
        high += MathF.Max(high, MathF.Max(MathF.Max(a, cc), MathF.Max(g, i)));
        float room = MathF.Sqrt(Sat(MathF.Min(low, 2f - high) / MathF.Max(high, 1e-5f)));
        float w = room * (-1f / (8f + (5f - 8f) * amount));
        float sharp = Sat((b * w + d * w + f * w + h * w + e) / (1f + 4f * w));
        return e + (sharp - e) * Sat(amount * 4f);
    }

    /// <summary>A grid read between its cells (x, y in cells, the edges repeating), as a GPU's linear sampler does.</summary>
    static float Bilinear(float[] grid, int width, int height, float x, float y)
    {
        x = Math.Clamp(x, 0, width - 1);
        y = Math.Clamp(y, 0, height - 1);
        int x0 = (int)x, y0 = (int)y, x1 = Math.Min(x0 + 1, width - 1), y1 = Math.Min(y0 + 1, height - 1);
        float fx = x - x0, fy = y - y0;
        float top = grid[y0 * width + x0] + (grid[y0 * width + x1] - grid[y0 * width + x0]) * fx;
        float bottom = grid[y1 * width + x0] + (grid[y1 * width + x1] - grid[y1 * width + x0]) * fx;
        return top + (bottom - top) * fy;
    }

    /// <summary>A grid made <paramref name="factor"/> times smaller, each cell the mean of its block.</summary>
    static (float[] Grid, int Width, int Height) Down(float[] grid, int width, int height, int factor)
    {
        int w = Math.Max(1, width / factor), h = Math.Max(1, height / factor);
        var small = new float[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float sum = 0f;
                int count = 0;
                for (int dy = 0; dy < factor && y * factor + dy < height; dy++)
                    for (int dx = 0; dx < factor && x * factor + dx < width; dx++, count++)
                        sum += grid[(y * factor + dy) * width + x * factor + dx];
                small[y * w + x] = sum / Math.Max(1, count);
            }
        return (small, w, h);
    }

    /// <summary>A Gaussian blur of a grid, its width a share of the grid's height (so a smaller picture blurs alike).</summary>
    static (float[] Grid, int Width, int Height) Gauss((float[] Grid, int Width, int Height) source, float share)
    {
        var (grid, width, height) = source;
        float sigma = Math.Max(0.5f, share * height);
        int reach = (int)MathF.Ceiling(sigma * 3f);
        var weights = Enumerable.Range(-reach, reach * 2 + 1).Select(d => MathF.Exp(-d * d / (2f * sigma * sigma))).ToArray();
        float total = weights.Sum();
        var across = new float[grid.Length];
        var down = new float[grid.Length];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                float sum = 0f;
                for (int d = -reach; d <= reach; d++)
                    sum += grid[y * width + Math.Clamp(x + d, 0, width - 1)] * weights[d + reach];
                across[y * width + x] = sum / total;
            }
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                float sum = 0f;
                for (int d = -reach; d <= reach; d++)
                    sum += across[Math.Clamp(y + d, 0, height - 1) * width + x] * weights[d + reach];
                down[y * width + x] = sum / total;
            }
        return (down, width, height);
    }

    /// <summary>A fixed pattern of 0..1 per pixel (the grass blades, and the grain the game moves).</summary>
    static float Noise(int x, int y)
    {
        uint h = (uint)(x * 374761393 + y * 668265263);
        h = (h ^ (h >> 13)) * 1274126177;
        return ((h ^ (h >> 16)) & 0xFFFF) / 65535f;
    }

    static float Sat(float v) => Math.Clamp(v, 0f, 1f);

    static float SmoothStep(float from, float to, float v)
    {
        float t = Sat((v - from) / (to - from));
        return t * t * (3f - 2f * t);
    }

    static byte Byte(float v) => (byte)MathF.Round(Sat(v) * 255f);

    /// <summary>
    /// A made-up outdoor scene (sky, sun, far hills, a meadow with grass, a house and a dim corner) for a game Kairos has
    /// no picture of, and for the renders: every look shows on it, and it gives nothing of any game away.
    /// </summary>
    public static byte[] Sample(int width, int height)
    {
        var bgra = new byte[width * height * 4];
        Parallel.For(0, height, y =>
        {
            float v = y / (float)height;
            for (int x = 0; x < width; x++)
            {
                float u = x / (float)width;
                float r, g, b;
                float hills = 0.55f + 0.06f * MathF.Sin(u * 9f) + 0.03f * MathF.Sin(u * 23f + 1f);
                float meadow = 0.68f + 0.04f * MathF.Sin(u * 5f + 2f);
                if (v < hills)
                {
                    // Sky: deep blue above, a dull warm haze at the horizon, the sun on the right
                    float t = v / hills;
                    (r, g, b) = (0.30f + 0.38f * t, 0.42f + 0.28f * t, 0.62f + 0.04f * t);
                    float sun = MathF.Sqrt((u - 0.78f) * (u - 0.78f) * 3.2f + (v - 0.22f) * (v - 0.22f));
                    float glow = MathF.Max(0f, 1f - sun * 6f);
                    (r, g, b) = sun < 0.05f ? (0.97f, 0.93f, 0.80f) : (r + glow * 0.25f, g + glow * 0.18f, b + glow * 0.05f);
                }
                else if (v < meadow)
                    (r, g, b) = (0.36f, 0.44f, 0.50f); // far hills, washed out by the air
                else
                {
                    // Meadow: green with blades of grass (fine detail for sharpness), darker towards the bottom
                    float blade = Noise(x, y / 3) * 0.16f;
                    float t = (v - meadow) / (1f - meadow);
                    (r, g, b) = (0.30f - 0.10f * t + blade * 0.4f, 0.46f - 0.12f * t + blade, 0.20f - 0.06f * t + blade * 0.3f);
                }
                // A house: a dull red wall with windows, a grey roof
                if (u is > 0.16f and < 0.36f && v > 0.52f && v < 0.80f)
                {
                    bool window = (int)((u - 0.16f) * 60f) % 3 == 1 && (int)((v - 0.52f) * 40f) % 3 == 1;
                    (r, g, b) = v < 0.60f ? (0.40f, 0.38f, 0.38f) : window ? (0.86f, 0.80f, 0.55f) : (0.58f, 0.27f, 0.22f);
                }
                // A dim corner bottom left, where a dark game hides things
                float corner = MathF.Max(0f, 1f - MathF.Sqrt(u * u + (1f - v) * (1f - v)) * 2.2f);
                r *= 1f - corner * 0.7f; g *= 1f - corner * 0.7f; b *= 1f - corner * 0.6f;
                int i = (y * width + x) * 4;
                bgra[i] = Byte(b);
                bgra[i + 1] = Byte(g);
                bgra[i + 2] = Byte(r);
                bgra[i + 3] = 255;
            }
        });
        return bgra;
    }
}
