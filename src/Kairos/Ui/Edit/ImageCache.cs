using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Kairos.Ui.Edit;

/// <summary>
/// The pictures put over a video, read once while the editor is open (cleared when it closes): a still at most
/// <see cref="MaxStill"/> px, or an animated GIF's frames composed as a browser shows them, at most <see cref="MaxGif"/> px and
/// <see cref="MaxFrames"/> frames (about 70 MB at the very most).
/// </summary>
public static class ImageCache
{
    const int MaxStill = 2048, MaxGif = 384, MaxFrames = 120;
    /// <summary>A GIF frame without a delay shows for this long (as browsers do).</summary>
    const double DefaultDelay = 0.1;

    /// <summary>The pictures the image picker offers.</summary>
    public static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".bmp", ".gif"];

    sealed record Picture(IReadOnlyList<BitmapSource> Frames, IReadOnlyList<double> Ends, int Width, int Height);

    static readonly Dictionary<string, Picture?> Read = new(StringComparer.OrdinalIgnoreCase);
    static readonly object Lock = new();

    /// <summary>The picture's own size in pixels; null when it cannot be read.</summary>
    public static Size? PixelSize(string file) => Get(file) is { } p ? new Size(p.Width, p.Height) : null;

    /// <summary>It moves (a GIF of more than one frame).</summary>
    public static bool IsAnimated(string file) => Get(file) is { Frames.Count: > 1 };

    /// <summary>The picture at <paramref name="seconds"/> after it appears (a GIF loops); null when it cannot be read.</summary>
    public static BitmapSource? At(string file, double seconds)
    {
        if (Get(file) is not { } p)
            return null;
        if (p.Frames.Count == 1)
            return p.Frames[0];
        double t = seconds <= 0 ? 0 : seconds % p.Ends[^1];
        for (int i = 0; i < p.Ends.Count; i++)
            if (t < p.Ends[i])
                return p.Frames[i];
        return p.Frames[^1];
    }

    /// <summary>The editor closed: what was read goes.</summary>
    public static void Clear()
    {
        lock (Lock)
            Read.Clear();
    }

    /// <summary>The pictures with a colour taken out, held as long as the picture they were made from (a still, a GIF's frame; a video's is keyed by its reader).</summary>
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<BitmapSource, Dictionary<Engine.Edit.ColourKey, BitmapSource>> Keyeds = [];

    /// <summary>How many pictures have had a colour taken out (each once: the tests count).</summary>
    internal static int Keyings { get; private set; }

    /// <summary>
    /// The picture with the key's colour taken out (<see cref="Engine.Edit.Keying.Apply"/>): worked out once for a picture and
    /// a key, then kept with the picture. Two keys a picture at most (a slider dragged leaves none of its steps behind).
    /// </summary>
    public static BitmapSource Keyed(BitmapSource picture, Engine.Edit.ColourKey key)
    {
        lock (Lock)
        {
            var made = Keyeds.GetOrCreateValue(picture);
            if (made.TryGetValue(key, out var keyed))
                return keyed;
            var straight = new FormatConvertedBitmap(picture, PixelFormats.Bgra32, null, 0);
            int stride = straight.PixelWidth * 4;
            var pixels = new byte[stride * straight.PixelHeight];
            straight.CopyPixels(pixels, stride, 0);
            Engine.Edit.Keying.Apply(pixels, key);
            keyed = BitmapSource.Create(straight.PixelWidth, straight.PixelHeight, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
            keyed.Freeze();
            if (made.Count >= 2)
                made.Clear();
            Keyings++;
            return made[key] = keyed;
        }
    }

    static Picture? Get(string file)
    {
        lock (Lock)
        {
            if (!Read.TryGetValue(file, out var p))
                Read[file] = p = Load(file);
            return p;
        }
    }

    static Picture? Load(string file)
    {
        // One of Kairos's stickers is kept by its name; a name of that form that is not one opens nothing (a draft is a file anyone can write).
        file = Engine.Edit.Stickers.Resolve(file);
        if (file.StartsWith("kairos:", StringComparison.Ordinal))
            return null;
        try
        {
            if (Path.GetExtension(file).Equals(".gif", StringComparison.OrdinalIgnoreCase))
            {
                using var stream = File.OpenRead(file);
                var gif = new GifBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                if (gif.Frames.Count > 1)
                    return Animated(gif);
            }
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(file);
            image.EndInit();
            BitmapSource still = image;
            if (Math.Max(still.PixelWidth, still.PixelHeight) > MaxStill)
            {
                double s = MaxStill / (double)Math.Max(still.PixelWidth, still.PixelHeight);
                still = new TransformedBitmap(still, new ScaleTransform(s, s));
            }
            still.Freeze();
            return new Picture([still], [DefaultDelay], image.PixelWidth, image.PixelHeight);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException
                                      or InvalidOperationException or FileFormatException or UriFormatException)
        {
            return null; // not a picture we can read
        }
    }

    /// <summary>
    /// Each frame laid over what was there (at its place), what it leaves for the next as its disposal says: kept (0, 1),
    /// its rectangle cleared (2), or the picture from before it (3).
    /// </summary>
    static Picture Animated(GifBitmapDecoder gif)
    {
        int width = Query(gif.Metadata, "/logscrdesc/Width") is > 0 and var w ? w : gif.Frames[0].PixelWidth;
        int height = Query(gif.Metadata, "/logscrdesc/Height") is > 0 and var h ? h : gif.Frames[0].PixelHeight;
        double scale = Math.Min(1, MaxGif / (double)Math.Max(width, height));
        int pw = Math.Max(1, (int)Math.Round(width * scale)), ph = Math.Max(1, (int)Math.Round(height * scale));
        var full = new Rect(0, 0, width, height);
        var frames = new List<BitmapSource>();
        var ends = new List<double>();
        BitmapSource? under = null;
        Rect? cleared = null;
        double end = 0;
        foreach (var frame in gif.Frames.Take(MaxFrames))
        {
            var meta = frame.Metadata as BitmapMetadata;
            var place = new Rect(Query(meta, "/imgdesc/Left"), Query(meta, "/imgdesc/Top"), frame.PixelWidth, frame.PixelHeight);
            int delay = Query(meta, "/grctlext/Delay"), disposal = Query(meta, "/grctlext/Disposal");
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.PushTransform(new ScaleTransform(scale, scale));
                if (under != null)
                {
                    if (cleared is { } gone)
                        dc.PushClip(new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(full), new RectangleGeometry(gone)));
                    dc.DrawImage(under, full);
                    if (cleared != null)
                        dc.Pop();
                }
                dc.DrawImage(frame, place);
                dc.Pop();
            }
            var composed = new RenderTargetBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32);
            composed.Render(visual);
            composed.Freeze();
            frames.Add(composed);
            ends.Add(end += delay > 0 ? delay / 100.0 : DefaultDelay);
            (under, cleared) = disposal switch
            {
                2 => (composed, place),
                3 => (under, cleared),
                _ => (composed, (Rect?)null),
            };
        }
        return new Picture(frames, ends, width, height);
    }

    static int Query(BitmapMetadata? meta, string query)
    {
        try
        {
            return meta?.GetQuery(query) switch { ushort u => u, byte b => b, int i => i, _ => 0 };
        }
        catch (Exception e) when (e is NotSupportedException or InvalidOperationException or ArgumentException)
        {
            return 0;
        }
    }
}
