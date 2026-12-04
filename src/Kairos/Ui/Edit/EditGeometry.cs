using System.Windows;
using System.Windows.Media;
using Kairos.Engine.Edit;

namespace Kairos.Ui.Edit;

public enum Corner { TopLeft, TopRight, BottomLeft, BottomRight }

/// <summary>
/// Where things are on the preview. Items keep 0..1 coordinates of the picture; the preview shows the picture centred
/// and scaled to fit (bars on the sides or above and below), so a point on screen is first placed on the picture.
/// </summary>
public static class EditGeometry
{
    /// <summary>The smallest box (a share of each side) a resize or a new box can make.</summary>
    public const double MinSize = 0.03;

    /// <summary>A new text, drawing, shape or blur shows this long from the playhead.</summary>
    public const double NewItemSeconds = 5;

    /// <summary>Where a picture of <paramref name="aspect"/> (width / height) sits in a view of <paramref name="view"/>.</summary>
    public static Rect PictureRect(Size view, double aspect)
    {
        if (view.Width <= 0 || view.Height <= 0 || aspect <= 0)
            return new Rect(0, 0, Math.Max(0, view.Width), Math.Max(0, view.Height));
        double width = view.Width, height = width / aspect;
        if (height > view.Height)
        {
            height = view.Height;
            width = height * aspect;
        }
        return new Rect((view.Width - width) / 2, (view.Height - height) / 2, width, height);
    }

    /// <summary>A point of the view as 0..1 of the picture, kept on the picture.</summary>
    public static Point Normalize(Point view, Rect picture) => picture.Width <= 0 || picture.Height <= 0
        ? new Point(0, 0)
        : new Point(Math.Clamp((view.X - picture.X) / picture.Width, 0, 1), Math.Clamp((view.Y - picture.Y) / picture.Height, 0, 1));

    public static Point ToPixels(Point normalized, Rect picture) =>
        new(picture.X + normalized.X * picture.Width, picture.Y + normalized.Y * picture.Height);

    public static Rect ToPixels(Rect normalized, Rect picture) =>
        new(picture.X + normalized.X * picture.Width, picture.Y + normalized.Y * picture.Height,
            normalized.Width * picture.Width, normalized.Height * picture.Height);

    /// <summary>The box an item covers, in 0..1 of the picture.</summary>
    public static Rect Bounds(EditItem item) => item switch
    {
        TextItem t => t.Box,
        BlurItem b => b.Box,
        ImageItem i => i.Box,
        VideoItem v => v.Box,
        ShapeItem s => new Rect(s.From, s.To),
        StrokeItem s when s.AllPoints.Any() => new Rect(
            new Point(s.AllPoints.Min(p => p.X), s.AllPoints.Min(p => p.Y)),
            new Point(s.AllPoints.Max(p => p.X), s.AllPoints.Max(p => p.Y))),
        _ => Rect.Empty,
    };

    /// <summary>The item under a point (the last drawn wins), with a margin for thin lines.</summary>
    public static EditItem? HitTest(IReadOnlyList<EditItem> items, Point at, double margin)
    {
        for (int i = items.Count - 1; i >= 0; i--)
        {
            var box = Bounds(items[i]);
            if (box.IsEmpty)
                continue;
            box.Inflate(margin, margin);
            if (box.Contains(at))
                return items[i];
        }
        return null;
    }

    /// <summary>A pose in a frame's pixels: sized and turned about the item's middle, then moved.</summary>
    public static Matrix PoseMatrix(EditItem item, Pose pose, Size frame)
    {
        var middle = PoseExpr.Middle(item);
        var matrix = new Matrix();
        matrix.ScaleAt(pose.Scale, pose.Scale, middle.X * frame.Width, middle.Y * frame.Height);
        matrix.RotateAt(pose.Rotation, middle.X * frame.Width, middle.Y * frame.Height);
        matrix.Translate(pose.Dx * frame.Width, pose.Dy * frame.Height);
        return matrix;
    }

    /// <summary>Where a point of the picture (0..1) falls on the item as it lies at rest: its pose undone (nowhere, sized to nothing).</summary>
    public static Point Unposed(EditItem item, Pose pose, Point at, Size frame)
    {
        if (pose.IsRest)
            return at;
        var matrix = PoseMatrix(item, pose, frame);
        if (!matrix.HasInverse || frame.Width <= 0 || frame.Height <= 0)
            return new Point(double.NaN, double.NaN);
        matrix.Invert();
        var on = matrix.Transform(new Point(at.X * frame.Width, at.Y * frame.Height));
        return new Point(on.X / frame.Width, on.Y / frame.Height);
    }

    /// <summary>The item under a point as the items lie at a source moment (moved, sized, turned): the last drawn wins.</summary>
    public static EditItem? HitTest(IReadOnlyList<EditItem> items, Point at, double margin, double source, Size frame)
    {
        for (int i = items.Count - 1; i >= 0; i--)
        {
            var box = Bounds(items[i]);
            if (box.IsEmpty)
                continue;
            box.Inflate(margin, margin);
            if (box.Contains(Unposed(items[i], items[i].PoseAt(source), at, frame)))
                return items[i];
        }
        return null;
    }

    /// <summary>
    /// The item with one property set at a source moment: a key there when the property has keys (with the ease of the key
    /// it follows), else the item's own value; a place without keys moves the item itself by that much.
    /// </summary>
    public static EditItem WithPose(EditItem item, KeyProp prop, double a, double b, double source)
    {
        if (item.Keys.Any(k => k.Prop == prop))
        {
            double at = Math.Clamp(source - item.Start, 0, Math.Max(0, item.End - item.Start));
            return item.WithKey(new PoseKey(at, prop, a, b, (item.KeyNear(prop, at) ?? item.KeyBefore(prop, at))?.Ease ?? Ease.Smooth));
        }
        return prop switch
        {
            KeyProp.Scale => item with { Scale = a },
            KeyProp.Rotation => item with { Rotation = a },
            KeyProp.Opacity => item with { Opacity = a },
            _ => Move(item, new Vector(a, b)),
        };
    }

    /// <summary>Degrees as a turn is kept: over -180, up to 180.</summary>
    public static double Turned(double degrees)
    {
        degrees %= 360;
        return degrees > 180 ? degrees - 360 : degrees <= -180 ? degrees + 360 : degrees;
    }

    /// <summary>The box with one corner dragged to <paramref name="to"/>; the opposite corner stays, all inside the picture.</summary>
    public static Rect Resize(Rect box, Corner corner, Point to)
    {
        double x = Math.Clamp(to.X, 0, 1), y = Math.Clamp(to.Y, 0, 1);
        double left = box.Left, top = box.Top, right = box.Right, bottom = box.Bottom;
        switch (corner)
        {
            case Corner.TopLeft:
                left = Math.Min(x, right - MinSize);
                top = Math.Min(y, bottom - MinSize);
                break;
            case Corner.TopRight:
                right = Math.Max(x, left + MinSize);
                top = Math.Min(y, bottom - MinSize);
                break;
            case Corner.BottomLeft:
                left = Math.Min(x, right - MinSize);
                bottom = Math.Max(y, top + MinSize);
                break;
            default:
                right = Math.Max(x, left + MinSize);
                bottom = Math.Max(y, top + MinSize);
                break;
        }
        left = Math.Max(0, left);
        top = Math.Max(0, top);
        right = Math.Min(1, right);
        bottom = Math.Min(1, bottom);
        return new Rect(left, top, Math.Max(MinSize, right - left), Math.Max(MinSize, bottom - top));
    }

    /// <summary>The item moved by <paramref name="delta"/> (0..1 units), kept whole on the picture.</summary>
    public static EditItem Move(EditItem item, Vector delta)
    {
        var box = Bounds(item);
        if (box.IsEmpty)
            return item;
        // A box as wide as the picture: its two limits meet, and rounding can put them a hair the wrong way round.
        double dx = Math.Clamp(delta.X, -box.Left, Math.Max(-box.Left, 1 - box.Right)), dy = Math.Clamp(delta.Y, -box.Top, Math.Max(-box.Top, 1 - box.Bottom));
        var d = new Vector(dx, dy);
        return item switch
        {
            TextItem t => t with { Box = Offset(t.Box, d) },
            BlurItem b => b with { Box = Offset(b.Box, d) },
            ImageItem i => i with { Box = Offset(i.Box, d) },
            VideoItem v => v with { Box = Offset(v.Box, d) },
            ShapeItem s => s with { From = s.From + d, To = s.To + d },
            StrokeItem s => s with { Strokes = s.Strokes.Select(l => (IReadOnlyList<Point>)l.Select(p => p + d).ToList()).ToList() },
            _ => item,
        };
    }

    /// <summary>The item fitted into <paramref name="box"/> (shapes and drawings scale with it).</summary>
    public static EditItem WithBounds(EditItem item, Rect box)
    {
        var old = Bounds(item);
        // Each side on its own: a level arrow (no height) keeps its length, only its height has nothing to scale.
        Point Map(Point p) => new(old.Width > 0 ? box.X + (p.X - old.X) / old.Width * box.Width : box.X + box.Width / 2,
            old.Height > 0 ? box.Y + (p.Y - old.Y) / old.Height * box.Height : box.Y + box.Height / 2);
        return item switch
        {
            TextItem t => t with { Box = box, SizeRel = old.Height > 0 ? t.SizeRel * box.Height / old.Height : t.SizeRel },
            BlurItem b => b with { Box = box },
            ImageItem i => i with { Box = box },
            VideoItem v => v with { Box = box },
            ShapeItem s => s with { From = Map(s.From), To = Map(s.To) },
            StrokeItem s => s with { Strokes = s.Strokes.Select(l => (IReadOnlyList<Point>)l.Select(Map).ToList()).ToList() },
            _ => item,
        };
    }

    /// <summary>
    /// A new item's time: from the playhead, <paramref name="seconds"/> (five), stopping at the clip's end; the playhead at the
    /// edit's end (where playing stops), over its last seconds instead (from there it had none to show). A screenshot: none.
    /// </summary>
    public static (double Start, double End) NewItemTime(EditProject p, double playheadOutput, double seconds = NewItemSeconds)
    {
        if (p.Duration <= 0)
            return (0, 0);
        if (playheadOutput >= p.OutputDuration - TimelineMath.MinItemSeconds)
            playheadOutput = Math.Max(0, p.OutputDuration - seconds);
        double start = p.ToSource(playheadOutput) ?? 0;
        // In a still the saved video holds its first picture only: an item from later in its frame would never show.
        if (p.Kept.FirstOrDefault(k => k.Hold > 0 && start >= k.Start && start < k.End) is { } still)
            start = still.Start;
        return (start, Math.Min(p.Duration, start + seconds));
    }

    /// <summary>Whether an item shows at a source time (a screenshot's items always show).</summary>
    public static bool ShowsAt(EditProject p, EditItem item, double source) =>
        item is not (SoundItem or EffectItem) && (p.Duration <= 0 || (source >= item.Start && source <= item.End));

    static Rect Offset(Rect r, Vector d) => new(r.X + d.X, r.Y + d.Y, r.Width, r.Height);
}
