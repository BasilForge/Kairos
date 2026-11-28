using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Kairos.Engine.Edit;
using TextEffect = Kairos.Engine.Edit.TextEffect;

namespace Kairos.Ui.Edit;

/// <summary>
/// Draws an edit's items. The editor's preview and the export use this same drawing (the export as one transparent PNG
/// per item at the clip's size), so what is seen is what is saved. Blur boxes are not drawn here: FFmpeg blurs them.
/// </summary>
public static class ItemRenderer
{
    static readonly Brush Backing = Freeze(new SolidColorBrush(Color.FromArgb(0xB8, 0x14, 0x10, 0x10)));

    /// <param name="at">The source moment drawn (an animated picture's frame); null: its first.</param>
    public static void Draw(DrawingContext dc, EditItem item, Size frame, double? at = null)
    {
        switch (item)
        {
            case ImageItem image when ImageCache.At(image.File, (at ?? image.Start) - image.Start) is { } picture:
                Fitted(dc, picture, Scale(image.Box, frame), image);
                break;
            case VideoItem video when OverVideo.FrameAt(video, at ?? video.Start, Scale(video.Box, frame).Size) is { } shown:
                Fitted(dc, shown, Scale(video.Box, frame), video); // the picture its reader hands for this moment (none yet: nothing)
                break;
            case TextItem text:
                DrawText(dc, text, frame, at);
                break;
            case StrokeItem drawing:
                foreach (var stroke in drawing.Strokes.Where(s => s.Count > 0))
                    DrawStroke(dc, stroke, drawing.ColorHex, drawing.ThicknessRel, frame);
                break;
            case ShapeItem shape:
                DrawShape(dc, shape, frame);
                break;
        }
    }

    /// <summary>Where a picture goes in a box: in its own shape, as big as fits, in the middle of it.</summary>
    internal static Rect Fit(BitmapSource picture, Rect box)
    {
        double s = Math.Min(box.Width / Math.Max(1, picture.PixelWidth), box.Height / Math.Max(1, picture.PixelHeight));
        double w = picture.PixelWidth * s, h = picture.PixelHeight * s;
        return new Rect(box.X + (box.Width - w) / 2, box.Y + (box.Height - h) / 2, w, h);
    }

    /// <summary>
    /// An item's picture fitted in its box: with its colour taken out (worked out once a picture, <see cref="ImageCache.Keyed"/>;
    /// a video's comes from its reader with it already out) and cut to its mask's shape in the box, a clip for a hard edge
    /// and an opacity mask for a feathered one. An item with neither is drawn as it always was.
    /// </summary>
    static void Fitted(DrawingContext dc, BitmapSource picture, Rect box, EditItem item)
    {
        var (key, mask, feather) = LayerLook.Of(item);
        if (key != null && item is not VideoItem)
            picture = ImageCache.Keyed(picture, key);
        if (mask == MaskKind.None)
        {
            dc.DrawImage(picture, Fit(picture, box));
            return;
        }
        if (feather > 0)
            dc.PushOpacityMask(Freeze(new ImageBrush(Soft(mask, feather, box.Size)) { ViewportUnits = BrushMappingMode.Absolute, Viewport = box, Stretch = Stretch.Fill }));
        else
        {
            // The shape Masks.Alpha describes: a circle as wide as the shorter side, or the box with round corners.
            double radius = Masks.Radius(mask, box.Width, box.Height);
            var middle = new Point(box.X + box.Width / 2, box.Y + box.Height / 2);
            dc.PushClip(mask == MaskKind.Circle ? new EllipseGeometry(middle, radius, radius) : new RectangleGeometry(box, radius, radius));
        }
        dc.DrawImage(picture, Fit(picture, box));
        dc.Pop();
    }

    /// <summary>The feathered masks made, by shape, feather and size: a few (the ones on the picture now).</summary>
    static readonly Dictionary<(MaskKind, double, int, int), BitmapSource> Softs = [];

    /// <summary>
    /// A feathered mask as a picture for a box that size (<see cref="Masks.Bgra"/>), kept while it is drawn again.
    /// shortcut: at most 512 px on its longer side, stretched over the box (a soft edge loses nothing by it). Upgrade if a slight feather on a very large layer looks softer than it should.
    /// </summary>
    static BitmapSource Soft(MaskKind mask, double feather, Size box)
    {
        double scale = Math.Min(1, 512 / Math.Max(1, Math.Max(box.Width, box.Height)));
        int w = Math.Max(1, (int)Math.Round(box.Width * scale)), h = Math.Max(1, (int)Math.Round(box.Height * scale));
        lock (Softs)
        {
            if (Softs.TryGetValue((mask, feather, w, h), out var made))
                return made;
            if (Softs.Count >= 16)
                Softs.Clear();
            made = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, Masks.Bgra(mask, feather, w, h), w * 4);
            made.Freeze();
            return Softs[(mask, feather, w, h)] = made;
        }
    }

    /// <summary>
    /// The colour of an image's or a video's own picture (before any colour is taken out of it) under a point of the frame
    /// (0..1 of it), as the item lies at a source moment; null where the item's picture is not.
    /// </summary>
    public static Color? ColourAt(EditItem item, Size frame, Point at, double source)
    {
        var (picture, box) = item switch
        {
            ImageItem image => (ImageCache.At(image.File, source - image.Start), Scale(image.Box, frame)),
            VideoItem video => (OverVideo.FrameAt(video, source, Scale(video.Box, frame).Size), Scale(video.Box, frame)),
            _ => (null, default),
        };
        if (picture == null)
            return null;
        at = EditGeometry.Unposed(item, item.PoseAt(source), at, frame);
        at = new Point(at.X * frame.Width, at.Y * frame.Height);
        var drawn = Fit(picture, box);
        if (double.IsNaN(at.X) || !drawn.Contains(at) || drawn.Width <= 0 || drawn.Height <= 0)
            return null;
        int x = Math.Clamp((int)((at.X - drawn.X) / drawn.Width * picture.PixelWidth), 0, picture.PixelWidth - 1);
        int y = Math.Clamp((int)((at.Y - drawn.Y) / drawn.Height * picture.PixelHeight), 0, picture.PixelHeight - 1);
        var pixel = new byte[4];
        new FormatConvertedBitmap(new CroppedBitmap(picture, new Int32Rect(x, y, 1, 1)), PixelFormats.Bgra32, null, 0).CopyPixels(pixel, 4, 0);
        return Color.FromRgb(pixel[2], pixel[1], pixel[0]);
    }

    /// <summary>
    /// What the save needs for an item FFmpeg reads itself: an animated GIF (its file), and for a masked GIF or video its
    /// mask's shape as a PNG the size of its box, written into <paramref name="folder"/>. Null for every other item (a still
    /// picture's key and mask are drawn into its own PNG), and for a video without a mask.
    /// </summary>
    public static Overlay? Played(EditItem item, int width, int height, string folder)
    {
        bool gif = item is ImageItem image && ImageCache.IsAnimated(image.File);
        if (!gif && item is not VideoItem)
            return null;
        var (_, mask, feather) = LayerLook.Of(item);
        string? shape = null;
        if (mask != MaskKind.None)
        {
            var (_, _, w, h) = EditGraph.Pixels(EditGeometry.Bounds(item), width, height);
            Directory.CreateDirectory(folder);
            shape = Path.Combine(folder, item.Id.ToString("N") + "-mask.png");
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, Masks.Bgra(mask, feather, w, h), w * 4)));
            using var file = File.Create(shape);
            encoder.Save(file);
        }
        return gif ? new Overlay(((ImageItem)item).File, 0, 0) { Animated = true, Mask = shape } : shape == null ? null : new Overlay("", 0, 0) { Mask = shape };
    }

    /// <summary>The item as it shows at a source moment: its pose then (<see cref="EditItem.PoseAt"/>) about its middle.</summary>
    public static void DrawAt(DrawingContext dc, EditItem item, Size frame, double source) => Draw(dc, item, frame, item.PoseAt(source), source);

    /// <summary>The item in a pose: off its place, sized and turned about its middle, as see-through as the pose says.</summary>
    public static void Draw(DrawingContext dc, EditItem item, Size frame, Pose pose, double? at = null)
    {
        if (pose.IsRest)
        {
            Draw(dc, item, frame, at);
            return;
        }
        dc.PushOpacity(Math.Clamp(pose.Opacity, 0, 1));
        dc.PushTransform(new MatrixTransform(EditGeometry.PoseMatrix(item, pose, frame)));
        Draw(dc, item, frame, at);
        dc.Pop();
        dc.Pop();
    }

    /// <summary>A picture the graph sizes itself is drawn no bigger than this many times the frame.</summary>
    const double MostOfFrame = 2;

    /// <summary>
    /// One item on a transparent picture just big enough for it (drawn at the clip's size), written as PNG into
    /// <paramref name="folder"/>, with where it goes in the frame. Its own size, turn and opacity are drawn in. An item the
    /// graph places itself (<see cref="PoseExpr.InGraph"/>) is drawn whole, about its middle, at the largest size it reaches.
    /// </summary>
    public static Overlay RenderPng(EditItem item, int width, int height, string folder, double? at = null, string? name = null)
    {
        Directory.CreateDirectory(folder);
        var frame = new Size(width, height);
        bool free = PoseExpr.InGraph(item);
        var pose = PoseExpr.Baked(item);
        Rect Measure()
        {
            var measure = new DrawingVisual();
            using (var dc = measure.RenderOpen())
                Draw(dc, item, frame, pose, at);
            return measure.ContentBounds;
        }
        var bounds = Measure();
        int x0 = 0, y0 = 0, x1 = 2, y1 = 2;
        Point? middle = null;
        if (free)
        {
            var m = PoseExpr.Middle(item);
            middle = new Point(m.X * width, m.Y * height);
            if (!bounds.IsEmpty)
            {
                // Never a picture many times the frame: past that the graph sizes it up itself.
                double most = Math.Max(bounds.Width / (MostOfFrame * width), bounds.Height / (MostOfFrame * height));
                if (most > 1 || pose.Scale < 0.05)
                {
                    pose = pose with { Scale = Math.Max(0.05, pose.Scale / Math.Max(1, most)) };
                    bounds = Measure();
                }
            }
            // Its middle in the picture's middle, so the graph turns and sizes it about that; a pixel of room for anti-aliasing.
            int halfW = bounds.IsEmpty ? 1 : (int)Math.Ceiling(Math.Max(middle.Value.X - bounds.Left, bounds.Right - middle.Value.X)) + 1;
            int halfH = bounds.IsEmpty ? 1 : (int)Math.Ceiling(Math.Max(middle.Value.Y - bounds.Top, bounds.Bottom - middle.Value.Y)) + 1;
            halfW = Math.Max(1, halfW);
            halfH = Math.Max(1, halfH);
            (x0, y0, x1, y1) = (0, 0, halfW * 2, halfH * 2);
        }
        else if (!bounds.IsEmpty)
        {
            // A pixel of room for anti-aliasing, kept inside the frame.
            x0 = Math.Clamp((int)Math.Floor(bounds.Left) - 1, 0, width - 1);
            y0 = Math.Clamp((int)Math.Floor(bounds.Top) - 1, 0, height - 1);
            x1 = Math.Clamp((int)Math.Ceiling(bounds.Right) + 1, x0 + 1, width);
            y1 = Math.Clamp((int)Math.Ceiling(bounds.Bottom) + 1, y0 + 1, height);
        }
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(middle is { } centre ? new TranslateTransform(x1 / 2.0 - centre.X, y1 / 2.0 - centre.Y) : new TranslateTransform(-x0, -y0));
            Draw(dc, item, frame, pose, at);
            dc.Pop();
        }
        var bitmap = new RenderTargetBitmap(x1 - x0, y1 - y0, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        string path = Path.Combine(folder, (name ?? item.Id.ToString("N")) + ".png");
        using (var file = File.Create(path))
            encoder.Save(file);
        return middle is { } placed
            ? new Overlay(path, (int)Math.Round(placed.X - x1 / 2.0), (int)Math.Round(placed.Y - y1 / 2.0)) { Middle = placed, Scale = pose.Scale }
            : new Overlay(path, x0, y0) { Area = new Int32Rect(x0, y0, x1 - x0, y1 - y0) };
    }

    /// <summary>The text laid out at its size (its box is fitted to this by the editor).</summary>
    public static FormattedText Layout(TextItem text, Size frame) =>
        new(text.Text.Length == 0 ? " " : text.Text, CultureInfo.CurrentUICulture,
            IsRightToLeft(text.Text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, TextFonts.For(text.Font).Typeface,
            Math.Max(1, text.SizeRel * frame.Height), Brush(text.ColorHex), 1.0);

    /// <summary>The box a text needs at its size, with room around it, as shares of the picture (at most all of it).</summary>
    public static Size BoxSize(TextItem text, Size frame)
    {
        var layout = Layout(text with { Text = text.Text.Length == 0 ? "Aa" : text.Text }, frame);
        double pad = text.SizeRel * frame.Height * 0.5;
        return new Size(Math.Min(1, (layout.WidthIncludingTrailingWhitespace + pad * 2) / frame.Width),
            Math.Min(1, (layout.Height + pad) / frame.Height));
    }

    /// <summary>The word being said in a "word by word" text: the theme's accent for a picture (white on a text of that colour).</summary>
    internal static Brush Lit(string textHex)
    {
        var accent = (Application.Current?.TryFindResource("OnVideoAccent") as SolidColorBrush) ?? Brushes.HotPink;
        return Colour(textHex) == accent.Color ? Brushes.White : accent;
    }

    /// <summary>The text's picture changes as it plays (a word lit as it is said, letters typed): it is saved as pictures one after another.</summary>
    public static bool HasStates(TextItem text) => text.Effect == TextEffect.Words || text.In == TextMotion.Type || text.Out == TextMotion.Type;

    /// <summary>
    /// A text whose picture changes as it plays ("word by word", typed letters) as one picture for each stretch it stays
    /// the same, each with the time it shows (source seconds); the same place for all, so FFmpeg lays one after another.
    /// </summary>
    public static Overlay RenderStates(TextItem text, int width, int height, string folder)
    {
        var states = new List<(double Start, double End, string Path, int X, int Y)>();
        Overlay? first = null;
        Int32Rect? all = null;
        var marks = new SortedSet<double> { text.Start, text.End };
        if (text.Effect == TextEffect.Words)
            foreach (var (start, end, _) in TextWords.Windows(text))
            {
                marks.Add(start);
                marks.Add(end);
            }
        foreach (double moment in text.LetterMoments())
            marks.Add(moment);
        var times = marks.Where(m => m >= text.Start - 1e-9 && m <= text.End + 1e-9).ToList();
        for (int i = 0; i + 1 < times.Count; i++)
        {
            if (times[i + 1] - times[i] < 1e-6)
                continue;
            // Drawn as it is in the middle of the stretch: the word lit and the letters typed all through it.
            var state = RenderPng(text, width, height, folder, at: (times[i] + times[i + 1]) / 2, name: $"{text.Id:N}-{states.Count}");
            first ??= state;
            states.Add((times[i], times[i + 1], state.Path, state.X, state.Y));
            // The part of the frame all its pictures cover (none when one of them has no place of its own: the graph places it).
            if (all is { } before && state.Area is { } own)
            {
                int left = Math.Min(before.X, own.X), top = Math.Min(before.Y, own.Y);
                all = new Int32Rect(left, top, Math.Max(before.X + before.Width, own.X + own.Width) - left, Math.Max(before.Y + before.Height, own.Y + own.Height) - top);
            }
            else
                all = states.Count == 1 ? state.Area : null;
        }
        first ??= RenderPng(text, width, height, folder, at: text.Start, name: $"{text.Id:N}-0");
        return states.Count > 0 ? first with { States = states, Area = all } : first;
    }

    static void DrawText(DrawingContext dc, TextItem text, Size frame, double? at = null)
    {
        var box = Scale(text.Box, frame);
        if (text.Effect == TextEffect.Box)
            dc.DrawRoundedRectangle(Backing, null, box, box.Height * 0.18, box.Height * 0.18);
        else if (text.Effect == TextEffect.Pill)
            dc.DrawRoundedRectangle(Backing, null, box, box.Height / 2, box.Height / 2);
        var layout = Layout(text, frame);
        layout.TextAlignment = TextAlignment.Center;
        layout.MaxTextWidth = Math.Max(1, box.Width);
        // Both directions lay out inside MaxTextWidth from the box's left edge (Arabic is placed right-to-left within it).
        var origin = new Point(box.Left, box.Top + (box.Height - layout.Height) / 2);
        double size = Math.Max(1, text.SizeRel * frame.Height);
        // Typed letters: the line is laid out whole, so the typed ones are where they will stay; those not typed yet are
        // left out of the letters' shapes (what edges and lights them) and drawn see-through.
        int typed = -1;
        if (at is { } moment && (text.In == TextMotion.Type || text.Out == TextMotion.Type))
        {
            var starts = System.Globalization.StringInfo.ParseCombiningCharacters(layout.Text);
            int shown = Math.Clamp(text.LettersAt(moment), 0, starts.Length);
            if (shown < starts.Length)
            {
                typed = starts[shown];
                layout.SetForegroundBrush(Brushes.Transparent, typed, layout.Text.Length - typed);
            }
        }
        Geometry Shapes(Point from)
        {
            var all = layout.BuildGeometry(from);
            if (typed < 0)
                return all;
            return typed > 0 && layout.BuildHighlightGeometry(from, 0, typed) is { } part ? Geometry.Combine(all, part, GeometryCombineMode.Intersect, null) : Geometry.Empty;
        }
        // Dark round light letters, light round dark ones.
        var edge = IsLight(text.ColorHex) ? Colors.Black : Colors.White;
        switch (text.Effect)
        {
            case TextEffect.Shadow:
                double offset = Math.Max(1, size * 0.07);
                dc.DrawGeometry(Freeze(new SolidColorBrush(Color.FromArgb(0xD8, edge.R, edge.G, edge.B))), null,
                    Shapes(new Point(origin.X + offset, origin.Y + offset)));
                break;
            case TextEffect.Words:
                // White letters on a dark edge, the word being said in the accent.
                var ranges = TextWords.Ranges(text.Text);
                int lit = TextWords.At(text, at ?? text.Start);
                if (lit >= 0 && lit < ranges.Count)
                    layout.SetForegroundBrush(Lit(text.ColorHex), ranges[lit].Start, ranges[lit].Length);
                goto case TextEffect.Outline;
            case TextEffect.Outline:
                var pen = new Pen(Freeze(new SolidColorBrush(edge)), Math.Max(1, size * 0.14)) { LineJoin = PenLineJoin.Round };
                pen.Freeze();
                dc.DrawGeometry(null, pen, Shapes(origin));
                break;
            case TextEffect.Glow:
                Halo(dc, Shapes(origin), Colour(text.ColorHex), size, 0.6);
                break;
            case TextEffect.Neon:
            {
                // A tube of light: the colour's halo around letters lit from inside, edged in the colour.
                var colour = Colour(text.ColorHex);
                var letters = Shapes(origin);
                Halo(dc, letters, colour, size, 1);
                var tube = new Pen(Freeze(new SolidColorBrush(colour)), Math.Max(1, size * 0.05)) { LineJoin = PenLineJoin.Round };
                tube.Freeze();
                dc.DrawGeometry(Freeze(new SolidColorBrush(Lighten(colour, 0.6))), tube, letters);
                break;
            }
        }
        if (text.Effect != TextEffect.Neon)
            dc.DrawText(layout, origin);
    }

    /// <summary>
    /// A soft light around the letters in their colour: strokes of widening width, each fainter. Drawn, not an effect,
    /// so the export's pictures match the preview exactly.
    /// </summary>
    static void Halo(DrawingContext dc, Geometry letters, Color colour, double size, double strength)
    {
        foreach (var (width, alpha) in new[] { (0.44, 0.10), (0.32, 0.16), (0.21, 0.24), (0.11, 0.34) })
        {
            var pen = new Pen(Freeze(new SolidColorBrush(Color.FromArgb((byte)(255 * alpha * strength), colour.R, colour.G, colour.B))),
                Math.Max(1, size * width)) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            pen.Freeze();
            dc.DrawGeometry(null, pen, letters);
        }
    }

    static Color Lighten(Color c, double amount) =>
        Color.FromRgb((byte)(c.R + (255 - c.R) * amount), (byte)(c.G + (255 - c.G) * amount), (byte)(c.B + (255 - c.B) * amount));

    static Color Colour(string colorHex)
    {
        try
        {
            return (Color)ColorConverter.ConvertFromString(colorHex);
        }
        catch (FormatException)
        {
            return Colors.White;
        }
    }

    static void DrawStroke(DrawingContext dc, IReadOnlyList<Point> stroke, string colorHex, double thicknessRel, Size frame)
    {
        var pen = Pen(colorHex, thicknessRel, frame);
        var points = stroke.Select(p => new Point(p.X * frame.Width, p.Y * frame.Height)).ToList();
        if (points.Count == 1)
        {
            dc.DrawEllipse(pen.Brush, null, points[0], pen.Thickness / 2, pen.Thickness / 2);
            return;
        }
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(points[0], false, false);
            g.PolyLineTo(points.Skip(1).ToList(), true, true);
        }
        geometry.Freeze();
        dc.DrawGeometry(null, pen, geometry);
    }

    static void DrawShape(DrawingContext dc, ShapeItem shape, Size frame)
    {
        var pen = Pen(shape.ColorHex, shape.ThicknessRel, frame);
        var from = new Point(shape.From.X * frame.Width, shape.From.Y * frame.Height);
        var to = new Point(shape.To.X * frame.Width, shape.To.Y * frame.Height);
        switch (shape.Kind)
        {
            case ShapeKind.Rectangle:
                dc.DrawRectangle(null, pen, new Rect(from, to));
                break;
            case ShapeKind.Ellipse:
                var r = new Rect(from, to);
                dc.DrawEllipse(null, pen, new Point(r.X + r.Width / 2, r.Y + r.Height / 2), r.Width / 2, r.Height / 2);
                break;
            default:
                DrawArrow(dc, pen, from, to);
                break;
        }
    }

    /// <summary>A line with a filled head at <paramref name="to"/>, about five line widths long.</summary>
    static void DrawArrow(DrawingContext dc, Pen pen, Point from, Point to)
    {
        var direction = to - from;
        if (direction.Length < 1e-6)
            return;
        direction.Normalize();
        double length = pen.Thickness * 5, half = length * 0.6; // a share of the picture: the preview and the export draw the same head
        var baseCentre = to - direction * length;
        var side = new Vector(-direction.Y, direction.X) * half;
        dc.DrawLine(pen, from, baseCentre);
        var head = new StreamGeometry();
        using (var g = head.Open())
        {
            g.BeginFigure(to, true, true);
            g.PolyLineTo([baseCentre + side, baseCentre - side], true, true);
        }
        head.Freeze();
        dc.DrawGeometry(pen.Brush, null, head);
    }

    static Pen Pen(string colorHex, double thicknessRel, Size frame)
    {
        var pen = new Pen(Brush(colorHex), Math.Max(1, thicknessRel * frame.Height))
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round,
        };
        pen.Freeze();
        return pen;
    }

    static Brush Brush(string colorHex)
    {
        try
        {
            return Freeze(new SolidColorBrush((Color)ColorConverter.ConvertFromString(colorHex)));
        }
        catch (FormatException)
        {
            return Brushes.White;
        }
    }

    static Rect Scale(Rect box, Size frame) => new(box.X * frame.Width, box.Y * frame.Height, box.Width * frame.Width, box.Height * frame.Height);

    static bool IsLight(string hex)
    {
        var c = (Color)ColorConverter.ConvertFromString(hex);
        return 0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B > 110;
    }

    static bool IsRightToLeft(string text) => text.Any(c => c is >= '֐' and <= 'ࣿ' or >= 'יִ' and <= 'ﻼ');

    static T Freeze<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
