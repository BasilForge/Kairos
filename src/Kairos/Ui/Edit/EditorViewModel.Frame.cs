using System.IO;
using System.Windows;
using Kairos.App;
using Kairos.Engine.Edit;

namespace Kairos.Ui.Edit;

public sealed partial class EditorViewModel
{
    // ---------------------------------------------------------------- the 9:16 frame

    /// <summary>The clip's camera file, saved beside it (null: none; the camera layout is not offered).</summary>
    public string? CameraFile { get; }

    /// <summary>The shape of the picture the edit is made on (where things are placed): 9:16 with a vertical layout, else the clip's.</summary>
    public double FrameAspect => Project.Frame != null ? FrameLayout.Aspect : Aspect;

    /// <summary>A wide clip can be made 9:16.</summary>
    public bool CanShape => HasTimeline && _aspect > 1;

    /// <summary>The shape drop-down: original, crop, blurred background, and camera on top when the clip has its camera file.</summary>
    public IReadOnlyList<Option> Shapes =>
    [
        new(Text.Get("editor.shape.original"), "original"),
        new(Text.Get("editor.shape.fill"), "fill"),
        new(Text.Get("editor.shape.blur"), "blur"),
        .. CameraFile != null && !IsJoined ? [new Option(Text.Get("editor.shape.camera"), "camera")] : Array.Empty<Option>(),
    ];

    public string ShapeKey
    {
        get => Project.Frame?.Kind switch { FrameKind.Fill => "fill", FrameKind.Blur => "blur", FrameKind.Camera => "camera", _ => "original" };
        set
        {
            if (value == ShapeKey || value == null)
                return;
            double position = Project.Frame?.Position ?? 0.5;
            FrameLayout? next = value switch
            {
                "fill" => new FrameLayout(FrameKind.Fill, position),
                "blur" => new FrameLayout(FrameKind.Blur, position),
                "camera" when CameraFile != null && !IsJoined => new FrameLayout(FrameKind.Camera, position, CameraFile, CameraOffset()),
                _ => null,
            };
            Apply(Remap(Project, next, Aspect, FrameAspectOf(next)) with { Frame = next }); // one step: undo puts every item back
        }
    }

    /// <summary>Where the window sits across the clip, 0..1 (crop and camera layouts).</summary>
    public double ShapePosition
    {
        get => Project.Frame?.Position ?? 0.5;
        set
        {
            if (Project.Frame is not { } frame || Math.Abs(value - frame.Position) < 1e-9)
                return;
            var next = frame with { Position = Math.Clamp(value, 0, 1) };
            Amend("shape-position", Remap(Project, next, Aspect, FrameLayout.Aspect, onlyBlurs: true) with { Frame = next });
        }
    }

    public bool ShowsShapePosition => Project.Frame is { Kind: FrameKind.Fill or FrameKind.Camera };

    void RaiseFrame()
    {
        foreach (string name in new[] { nameof(FrameAspect), nameof(ShapeKey), nameof(ShapePosition), nameof(ShowsShapePosition), nameof(Shapes),
                     nameof(ShowsFollow), nameof(PartFollows) })
            Raise(name);
    }

    double FrameAspectOf(FrameLayout? frame) => frame != null ? FrameLayout.Aspect : Aspect;

    double? _cameraOffset;

    /// <summary>
    /// How far the camera file is ahead of the clip: both end at the moment of the save, so the difference of their lengths.
    /// shortcut: aligned by the files' ends (within a frame or two), until a clip shows the face out of step; then align by the shared mix sound.
    /// </summary>
    double CameraOffset()
    {
        if (_cameraOffset is { } known)
            return known;
        try
        {
            _cameraOffset = Engine.Share.ClipTranscoder.Probe(CameraFile!).Duration - Engine.Share.ClipTranscoder.Probe(OriginalSource).Duration;
        }
        catch (Exception e) when (e is Engine.Share.ShareException or IOException or InvalidOperationException)
        {
            _cameraOffset = 0;
        }
        return _cameraOffset.Value;
    }

    // ---------------------------------------------------------------- smart zoom

    /// <summary>A zoomed part of a clip that knows where the pointer was: its zoom can follow it.</summary>
    public bool ShowsFollow => PartZoomed && Project.Pointer != null;

    /// <summary>The chosen zoomed parts follow the pointer (one step to undo).</summary>
    public bool PartFollows
    {
        get => _parts.Count > 0 && _parts.All(i => i < Project.Kept.Count && Project.Kept[i].FollowsPointer);
        set => Apply(Project.WithParts(_parts.Where(i => i < Project.Kept.Count && Project.Kept[i].Zoom != null), k => k with { FollowsPointer = value }));
    }

    /// <summary>
    /// The items moved onto another frame: each point stays on the same spot of the clip's picture, then kept inside the
    /// frame; texts keep their size (narrowed to fit) round their new centre. A slid window (<paramref name="onlyBlurs"/>)
    /// moves only the blur boxes, which hide something on the picture; texts and drawings stay where they are.
    /// </summary>
    internal static EditProject Remap(EditProject p, FrameLayout? to, double sourceAspect, double toAspect, bool onlyBlurs = false)
    {
        var from = p.Frame;
        return Moved(p, point =>
        {
            var source = from?.ToSource(point, sourceAspect) ?? point;
            return to?.ToFrame(source, sourceAspect) ?? source;
        }, toAspect, onlyBlurs);
    }

    /// <summary>The items with each point moved by <paramref name="map"/> (<see cref="Remap"/>'s rules), on a picture of <paramref name="toAspect"/>.</summary>
    static EditProject Moved(EditProject p, Func<Point, Point> map, double toAspect, bool onlyBlurs)
    {
        var items = new List<EditItem>(p.Items.Count);
        foreach (var item in p.Items)
        {
            if (onlyBlurs && item is not BlurItem)
            {
                items.Add(item);
                continue;
            }
            EditItem moved = item switch
            {
                BlurItem b => b with { Box = new Rect(map(b.Box.TopLeft), map(b.Box.BottomRight)) },
                ShapeItem s => s with { From = map(s.From), To = map(s.To) },
                StrokeItem s => s with { Strokes = s.Strokes.Select(l => (IReadOnlyList<Point>)l.Select(map).ToList()).ToList() },
                TextItem t => Refitted(t, map(new Point(t.Box.X + t.Box.Width / 2, t.Box.Y + t.Box.Height / 2)), toAspect),
                ImageItem i when map(new Point(i.Box.X + i.Box.Width / 2, i.Box.Y + i.Box.Height / 2)) is var c =>
                    i with { Box = new Rect(c.X - i.Box.Width / 2, c.Y - i.Box.Height / 2, i.Box.Width, i.Box.Height) }, // drawn in its own shape inside
                VideoItem v when map(new Point(v.Box.X + v.Box.Width / 2, v.Box.Y + v.Box.Height / 2)) is var c =>
                    v with { Box = new Rect(c.X - v.Box.Width / 2, c.Y - v.Box.Height / 2, v.Box.Width, v.Box.Height) }, // as an image
                _ => item,
            };
            items.Add(Inside(moved));
        }
        // Captions turned off move as the texts shown do: they come back onto the picture as it is then.
        IReadOnlyList<TextItem> off = onlyBlurs ? p.OffCaptions
            : [.. p.OffCaptions.Select(t => (TextItem)Inside(Refitted(t, map(new Point(t.Box.X + t.Box.Width / 2, t.Box.Y + t.Box.Height / 2)), toAspect)))];
        return p with { Items = items, OffCaptions = off };
    }

    static TextItem Refitted(TextItem t, Point centre, double aspect)
    {
        var frame = new Size(aspect * 1000, 1000);
        var size = ItemRenderer.BoxSize(t, frame);
        if (size.Width > Engine.Captions.Captions.MaxWidth)
        {
            t = t with { SizeRel = t.SizeRel * Engine.Captions.Captions.MaxWidth / size.Width };
            size = ItemRenderer.BoxSize(t, frame);
        }
        return t with { Box = new Rect(centre.X - size.Width / 2, centre.Y - size.Height / 2, size.Width, size.Height) };
    }

    /// <summary>An item made no bigger than the frame and moved back onto it.</summary>
    static EditItem Inside(EditItem item)
    {
        var box = EditGeometry.Bounds(item);
        if (box.IsEmpty)
            return item;
        if (box.Width > 1 || box.Height > 1)
        {
            double scale = 1 / Math.Max(box.Width, box.Height);
            item = EditGeometry.WithBounds(item, new Rect(box.X, box.Y, Math.Max(EditGeometry.MinSize, box.Width * scale), Math.Max(EditGeometry.MinSize, box.Height * scale)));
        }
        return EditGeometry.Move(item, new Vector(0, 0));
    }
}
