using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Kairos.Engine.Edit;
using Kairos.Engine.Gpu;

namespace Kairos.Ui.Edit;

/// <summary>
/// The drawings on the graphics card of the items it mixes into the picture (the blended ones and what lies under them).
/// Each is drawn as it lies at rest (the canvas's own drawing), about its middle, and sent to the card only when that
/// drawing changes; its pose (place, size, turn, opacity) is a few numbers handed over with every picture. A video's own
/// picture goes as its reader hands it. On the window's thread, like the canvas.
/// </summary>
sealed class CardLayers(GpuDevice gpu) : IDisposable
{
    /// <summary>
    /// A drawing on the card and what it was made from: the item itself, the item wherever it lies and however it is posed
    /// (<see cref="Still"/>), the size it was drawn for, and what of it changes as it plays. <paramref name="Off"/> is how far
    /// the drawing's middle is from the item's, in pixels: it was drawn on whole pixels, so at rest it is as sharp as on the canvas.
    /// <paramref name="Size"/> is what it covers of the picture at rest, in pixels (a video's own picture is not as big as it is shown).
    /// </summary>
    sealed record Made(EditItem Item, EditItem Still, int Width, int Height, object? Playing, FrameTexture? Texture, Vector Off, Size Size);

    readonly Dictionary<Guid, Made> _made = [];

    /// <summary>How many drawings were sent to the card (tests: one that only moves is not sent again).</summary>
    internal int Uploads { get; private set; }

    /// <summary>How many of them the processor drew first (tests: a video's own picture goes to the card as it is).</summary>
    internal int Rendered { get; private set; }

    /// <summary>
    /// The layers of <paramref name="items"/> (bottom first) at a source moment, for a picture <paramref name="width"/> by
    /// <paramref name="height"/> pixels. The drawings of items no longer among them are let go.
    /// </summary>
    public IReadOnlyList<PictureLayer> For(IReadOnlyList<EditItem> items, double source, int width, int height)
    {
        var frame = new Size(width, height);
        var layers = new List<PictureLayer>();
        foreach (var gone in _made.Keys.Where(id => items.All(i => i.Id != id)).ToList())
        {
            _made[gone].Texture?.Dispose();
            _made.Remove(gone);
        }
        foreach (var item in items)
        {
            var playing = Playing(item, source, frame);
            EditItem? still = null;
            _made.TryGetValue(item.Id, out var made);
            bool same = made != null && made.Width == width && made.Height == height && Equals(made.Playing, playing)
                && (ReferenceEquals(made.Item, item) || made.Still.Equals(still = Still(item)));
            if (!same)
            {
                var (drawn, off, size) = playing is BitmapSource own && item is VideoItem { Mask: MaskKind.None } video
                    ? Send(video, own, frame, made?.Texture) : Draw(item, source, frame, made?.Texture);
                _made[item.Id] = made = new Made(item, still ?? Still(item), width, height, playing, drawn, off, size);
            }
            else if (!ReferenceEquals(made!.Item, item))
                _made[item.Id] = made = made with { Item = item };
            if (made!.Texture is not { } texture)
                continue; // nothing of it to draw yet (a video whose picture has not come)
            var pose = item.PoseAt(source);
            var middle = PoseExpr.Middle(item);
            double w = made.Size.Width * pose.Scale / width, h = made.Size.Height * pose.Scale / height;
            double x = middle.X + pose.Dx + made.Off.X * pose.Scale / width, y = middle.Y + pose.Dy + made.Off.Y * pose.Scale / height;
            layers.Add(new PictureLayer(texture, new Rect(x - w / 2, y - h / 2, w, h), pose.Rotation, pose.Opacity, item.Blend));
        }
        return layers;
    }

    /// <summary>The item as its drawing sees it: at the picture's corner, unposed, on no track, with no blend.</summary>
    static EditItem Still(EditItem item)
    {
        var bounds = EditGeometry.Bounds(item);
        return EditGeometry.Move(item, new Vector(-bounds.X, -bounds.Y)) with { Scale = 1, Rotation = 0, Opacity = 1, Keys = [], Track = default, Blend = default };
    }

    /// <summary>What of its drawing changes as it plays: a video's or a GIF's picture, a typed or a lit word.</summary>
    static object? Playing(EditItem item, double source, Size frame) => item switch
    {
        ImageItem image => ImageCache.At(image.File, source - image.Start),
        VideoItem video => OverVideo.FrameAt(video, source, new Size(video.Box.Width * frame.Width, video.Box.Height * frame.Height)),
        TextItem text when ItemRenderer.HasStates(text) => (text.LettersAt(source), TextWords.At(text, source)),
        _ => null,
    };

    /// <summary>A video's picture on its way to the card: kept from one picture to the next.</summary>
    byte[] _pixels = [];

    /// <summary>
    /// A video's own picture (no mask) as its reader hands it, its colour already out: sent to the card as it is (in
    /// <paramref name="old"/> when that fits), with no drawing by the processor; it covers what the canvas would fit it to
    /// in its box, about its middle.
    /// </summary>
    (FrameTexture? Texture, Vector Off, Size Size) Send(VideoItem video, BitmapSource picture, Size frame, FrameTexture? old)
    {
        int w = picture.PixelWidth, h = picture.PixelHeight, bytes = w * h * 4;
        if (_pixels.Length < bytes)
            _pixels = new byte[bytes];
        picture.CopyPixels(_pixels, w * 4, 0);
        if (video.Key != null)
            for (int i = 0; i < bytes; i += 4) // the card's layers hold colours times alpha
            {
                int alpha = _pixels[i + 3];
                if (alpha < 255)
                    (_pixels[i], _pixels[i + 1], _pixels[i + 2]) = ((byte)(_pixels[i] * alpha / 255), (byte)(_pixels[i + 1] * alpha / 255), (byte)(_pixels[i + 2] * alpha / 255));
            }
        if (old == null || old.Width != w || old.Height != h)
        {
            old?.Dispose();
            old = FrameTexture.Bgra(gpu, w, h);
        }
        old.Fill(_pixels);
        Uploads++;
        return (old, default, ItemRenderer.Fit(picture, new Rect(0, 0, video.Box.Width * frame.Width, video.Box.Height * frame.Height)).Size);
    }

    /// <summary>
    /// The item at rest on a see-through picture about its middle (the nearest whole pixel to it), on the card (in
    /// <paramref name="old"/> when that fits), how far that pixel is from its middle, and the drawing's size.
    /// </summary>
    (FrameTexture? Texture, Vector Off, Size Size) Draw(EditItem item, double source, Size frame, FrameTexture? old)
    {
        DrawingVisual At(Vector offset)
        {
            var visual = new DrawingVisual();
            using var dc = visual.RenderOpen();
            dc.PushTransform(new TranslateTransform(offset.X, offset.Y));
            ItemRenderer.Draw(dc, item, frame, at: source);
            dc.Pop();
            return visual;
        }
        var bounds = At(default).ContentBounds;
        if (bounds.IsEmpty)
        {
            old?.Dispose();
            return default;
        }
        // A pixel of room for anti-aliasing; never more than twice the picture each way (past that it is cut).
        var middle = PoseExpr.Middle(item);
        var centre = new Point(Math.Round(middle.X * frame.Width), Math.Round(middle.Y * frame.Height));
        int halfW = Math.Clamp((int)Math.Ceiling(Math.Max(centre.X - bounds.Left, bounds.Right - centre.X)) + 1, 1, (int)frame.Width);
        int halfH = Math.Clamp((int)Math.Ceiling(Math.Max(centre.Y - bounds.Top, bounds.Bottom - centre.Y)) + 1, 1, (int)frame.Height);
        Rendered++;
        var bitmap = new RenderTargetBitmap(halfW * 2, halfH * 2, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(At(new Vector(halfW - centre.X, halfH - centre.Y)));
        var pixels = new byte[halfW * 2 * halfH * 2 * 4];
        bitmap.CopyPixels(pixels, halfW * 2 * 4, 0);
        if (old == null || old.Width != halfW * 2 || old.Height != halfH * 2)
        {
            old?.Dispose();
            old = FrameTexture.Bgra(gpu, halfW * 2, halfH * 2);
        }
        old.Fill(pixels);
        Uploads++;
        return (old, new Vector(centre.X - middle.X * frame.Width, centre.Y - middle.Y * frame.Height), new Size(halfW * 2, halfH * 2));
    }

    public void Dispose()
    {
        foreach (var made in _made.Values)
            made.Texture?.Dispose();
        _made.Clear();
    }
}
