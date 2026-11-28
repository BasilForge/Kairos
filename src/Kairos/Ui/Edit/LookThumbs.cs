using System.Windows.Media;
using System.Windows.Media.Imaging;
using Kairos.Engine.Edit;
using Kairos.Engine.Share;

namespace Kairos.Ui.Edit;

/// <summary>
/// The colour look tiles' pictures: the frame at the playhead, small, through each look (the same filters the saved clip
/// gets), so a look is chosen by what it does to this clip. Made in the background; a look that fails shows its name only.
/// </summary>
public static class LookThumbs
{
    public const int Width = 112, Height = 64;

    /// <summary>A BGRA picture shrunk to the tile size (each tile pixel the average of the pixels it covers).</summary>
    public static byte[] Shrink(ReadOnlySpan<byte> bgra, int width, int height)
    {
        var small = new byte[Width * Height * 4];
        for (int y = 0; y < Height; y++)
        {
            int y0 = y * height / Height, y1 = Math.Max(y0 + 1, (y + 1) * height / Height);
            for (int x = 0; x < Width; x++)
            {
                int x0 = x * width / Width, x1 = Math.Max(x0 + 1, (x + 1) * width / Width);
                // A few samples per tile pixel are enough at this size.
                int b = 0, g = 0, r = 0, n = 0;
                for (int sy = y0; sy < y1; sy += Math.Max(1, (y1 - y0) / 3))
                    for (int sx = x0; sx < x1; sx += Math.Max(1, (x1 - x0) / 3))
                    {
                        int i = (sy * width + sx) * 4;
                        b += bgra[i];
                        g += bgra[i + 1];
                        r += bgra[i + 2];
                        n++;
                    }
                int d = (y * Width + x) * 4;
                small[d] = (byte)(b / n);
                small[d + 1] = (byte)(g / n);
                small[d + 2] = (byte)(r / n);
                small[d + 3] = 255;
            }
        }
        return small;
    }

    /// <summary>
    /// One small picture per effect (none where its filter failed), made on a background thread: the still through the
    /// effect's own filter at a moment it shows well. The three that need time to show (a shake, a zoom punch, a motion
    /// blur) are drawn as what they do: a doubled picture, a closer one, a smeared one.
    /// </summary>
    public static Task<IReadOnlyDictionary<EffectKind, ImageSource?>> Effects(byte[] small) => Task.Run(() =>
    {
        var made = new Dictionary<EffectKind, ImageSource?>();
        foreach (var kind in Enum.GetValues<EffectKind>())
        {
            try
            {
                var effect = new EffectItem(Guid.NewGuid(), 0, 2, kind);
                var pixels = (byte[])small.Clone();
                if (kind == EffectKind.ZoomPunch)
                    pixels = Closer(small, Engine.Edit.Effects.ZoomAt(effect, 0.4));
                else if (kind is EffectKind.Shake or EffectKind.MotionBlur)
                    pixels = Doubled(small, kind == EffectKind.Shake ? [0, 5] : [0, 1, 2, 3, 4, 5, 6]);
                else
                {
                    // A glitch at one of its jumps, a flash a third of the way out.
                    double at = Enumerable.Range(0, 24).Select(k => (k + 0.5) / 12).First(t => kind != EffectKind.Glitch || Engine.Edit.Effects.ShiftAt(effect, t).R != 0);
                    using var frame = new FrameFilter(Width, Height, Engine.Edit.Effects.Filter(effect, Width, Height, at: kind == EffectKind.Flash ? 0.7 : at));
                    frame.Apply(pixels);
                }
                var bitmap = BitmapSource.Create(Width, Height, 96, 96, PixelFormats.Bgra32, null, pixels, Width * 4);
                bitmap.Freeze();
                made[kind] = bitmap;
            }
            catch (Exception e) when (e is ShareException or InvalidOperationException or DllNotFoundException)
            {
                made[kind] = null;
            }
        }
        return (IReadOnlyDictionary<EffectKind, ImageSource?>)made;
    });

    /// <summary>The part of the picture an area shows, at the picture's size.</summary>
    static byte[] Closer(byte[] small, System.Windows.Rect area)
    {
        var made = new byte[small.Length];
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
            {
                int sx = Math.Clamp((int)((area.X + (x + 0.5) / Width * area.Width) * Width), 0, Width - 1);
                int sy = Math.Clamp((int)((area.Y + (y + 0.5) / Height * area.Height) * Height), 0, Height - 1);
                small.AsSpan((sy * Width + sx) * 4, 4).CopyTo(made.AsSpan((y * Width + x) * 4, 4));
            }
        return made;
    }

    /// <summary>The picture mixed with copies of itself moved along the row by each of <paramref name="shifts"/> pixels.</summary>
    static byte[] Doubled(byte[] small, int[] shifts)
    {
        var made = new byte[small.Length];
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
                for (int c = 0; c < 4; c++)
                    made[(y * Width + x) * 4 + c] = (byte)(shifts.Sum(s => small[(y * Width + Math.Clamp(x - s, 0, Width - 1)) * 4 + c]) / shifts.Length);
        return made;
    }

    /// <summary>One small picture per look (null where the filter failed), made on a background thread.</summary>
    public static Task<IReadOnlyList<BitmapSource?>> Make(byte[] small, IReadOnlyList<ColourLook> looks) => Task.Run(() =>
    {
        var made = new List<BitmapSource?>();
        foreach (var look in looks)
        {
            try
            {
                var pixels = (byte[])small.Clone();
                if (ColourLooks.Filter(look, 1) is { } filter)
                {
                    using var frame = new FrameFilter(Width, Height, filter);
                    frame.Apply(pixels);
                }
                var bitmap = BitmapSource.Create(Width, Height, 96, 96, PixelFormats.Bgra32, null, pixels, Width * 4);
                bitmap.Freeze();
                made.Add(bitmap);
            }
            catch (Exception e) when (e is ShareException or InvalidOperationException or DllNotFoundException)
            {
                made.Add(null);
            }
        }
        return (IReadOnlyList<BitmapSource?>)made;
    });
}
