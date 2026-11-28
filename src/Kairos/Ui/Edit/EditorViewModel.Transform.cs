using System.Windows;
using System.Windows.Input;
using Kairos.Engine.Edit;

namespace Kairos.Ui.Edit;

public sealed partial class EditorViewModel
{
    // ---------------------------------------------------------------- position and size (Advanced's TransformSection)

    readonly int _pictureWidth;

    /// <summary>The one chosen item with a box (a text, shape, blur, image or video); null with a stroke, several items or none.</summary>
    EditItem? Boxed => SelectedItem is { } item and (TextItem or ShapeItem or BlurItem or ImageItem or VideoItem) ? item : null;

    /// <summary>The frame in the output's pixels: 9:16 at the share sites' size, else the clip's or the picture's own (items sit on the whole picture).</summary>
    Size OutputSize
    {
        get
        {
            if (Project.Frame != null)
            {
                var (w, h) = FrameLayout.Size();
                return new Size(w, h);
            }
            // Neither width known (a model made without one): 1920 wide.
            double width = SourceWidth > 0 ? SourceWidth : _pictureWidth > 0 ? _pictureWidth : 1920;
            var (shownWidth, shownHeight) = Project.OutputSize((int)width, (int)Math.Round(width / Math.Max(0.01, _aspect))); // a quarter turn: the other way round
            return new Size(shownWidth, shownHeight);
        }
    }

    /// <summary>The chosen box in the output's pixels.</summary>
    Rect? PixelBox
    {
        get
        {
            if (Boxed is not { } item)
                return null;
            var (box, frame) = (EditGeometry.Bounds(item), OutputSize);
            return new Rect(box.X * frame.Width, box.Y * frame.Height, box.Width * frame.Width, box.Height * frame.Height);
        }
    }

    /// <summary>The choice has a box: the position and size fields show.</summary>
    public bool HasTransform => Boxed != null;

    /// <summary>The box has a width (an upright arrow has none: its W field is off).</summary>
    public bool HasWidth => PixelBox is { Width: > 0 };

    /// <summary>The box has a height (a level arrow has none: its H field is off).</summary>
    public bool HasHeight => PixelBox is { Height: > 0 };

    /// <summary>The box's centre across, in the output's pixels (null: nothing with a box is chosen).</summary>
    public double? TransformX
    {
        get => PixelBox is { } b ? b.X + b.Width / 2 + PoseOffset.X : null;
        set => MoveTo(value, across: true);
    }

    /// <summary>The box's centre down, in the output's pixels.</summary>
    public double? TransformY
    {
        get => PixelBox is { } b ? b.Y + b.Height / 2 + PoseOffset.Y : null;
        set => MoveTo(value, across: false);
    }

    /// <summary>The box's width in the output's pixels: a text grows as a whole (its letters, so its height too).</summary>
    public double? TransformW
    {
        get => PixelBox?.Width;
        set => Resize(value, width: true);
    }

    /// <summary>The box's height in the output's pixels.</summary>
    public double? TransformH
    {
        get => PixelBox?.Height;
        set => Resize(value, width: false);
    }

    void MoveTo(double? value, bool across)
    {
        if (value is not { } v || !double.IsFinite(v) || Boxed is not { } item || PixelBox is not { } b)
            return;
        var frame = OutputSize;
        var by = across ? new Vector((v - b.X - b.Width / 2 - PoseOffset.X) / frame.Width, 0) : new Vector(0, (v - b.Y - b.Height / 2 - PoseOffset.Y) / frame.Height);
        if (HasKeys(KeyProp.Position) && item.OwnPoseAt(SourceNow) is var pose)
            SetPose(KeyProp.Position, pose.Dx + by.X, pose.Dy + by.Y); // its place has keys: a key at the playhead
        else
            Transform(item, EditGeometry.Move(item, by)); // kept whole on the frame, as a drag on the picture is
    }

    /// <summary>How far its place's keys have it from its box at the playhead, in the output's pixels (no keys: nowhere).</summary>
    Vector PoseOffset => Posed is { } item && HasKeys(KeyProp.Position) && item.OwnPoseAt(SourceNow) is var pose
        ? new Vector(pose.Dx * OutputSize.Width, pose.Dy * OutputSize.Height) : default;

    /// <summary>The box made so wide (or high) round its centre: no smaller than a box can be, no bigger than the frame.</summary>
    void Resize(double? value, bool width)
    {
        if (value is not { } v || !double.IsFinite(v) || Boxed is not { } item || PixelBox is not { } b)
            return;
        var frame = OutputSize;
        v = Math.Clamp(v, EditGeometry.MinSize * (width ? frame.Width : frame.Height), width ? frame.Width : frame.Height);
        bool whole = item is TextItem && b.Width > 0 && b.Height > 0;
        double w = width ? v : whole ? b.Width * v / b.Height : b.Width, h = !width ? v : whole ? b.Height * v / b.Width : b.Height;
        var box = new Rect((b.X + (b.Width - w) / 2) / frame.Width, (b.Y + (b.Height - h) / 2) / frame.Height, w / frame.Width, h / frame.Height);
        Transform(item, Inside(EditGeometry.WithBounds(item, box)));
    }

    /// <summary>A drag of a field: one step to undo (the same key for all four, so one drag's moves merge).</summary>
    void Transform(EditItem item, EditItem next)
    {
        if (next != item)
            Amend("transform:" + item.Id, Project.With(next));
    }

    void RaiseTransform()
    {
        foreach (string name in new[] { nameof(HasTransform), nameof(TransformX), nameof(TransformY), nameof(TransformW), nameof(TransformH), nameof(HasWidth), nameof(HasHeight) })
            Raise(name);
        RaisePose();
    }

    // ---------------------------------------------------------------- size, turn and opacity, and their keys

    /// <summary>The one chosen item that is sized, turned and faded as a whole; null with a blur box, a locked track's item, several or none.</summary>
    EditItem? Posed => SelectedItem is { } item && EditCanvas.Poses(item) && !Tracks.Locked(Project, item) ? item : null;

    /// <summary>The footage's moment under the playhead.</summary>
    double SourceNow => Project.ToSource(_playhead) ?? 0;

    /// <summary>The choice can be sized, turned and faded.</summary>
    public bool HasPose => Posed != null;

    /// <summary>Its size at the playhead in hundredths (100: as drawn); with size keys, setting it sets a key there.</summary>
    public double TransformScale
    {
        get => (Posed?.OwnPoseAt(SourceNow).Scale ?? 1) * 100;
        set => SetPose(KeyProp.Scale, Math.Clamp(value / 100, EditCanvas.MinScale, EditCanvas.MaxScale));
    }

    /// <summary>The degrees it is turned clockwise at the playhead (-180..180).</summary>
    public double TransformRotation
    {
        get => Posed?.OwnPoseAt(SourceNow).Rotation ?? 0;
        set => SetPose(KeyProp.Rotation, Math.Clamp(value, -180, 180));
    }

    /// <summary>How much of it shows at the playhead, in hundredths.</summary>
    public double TransformOpacity
    {
        get => (Posed?.OwnPoseAt(SourceNow).Opacity ?? 1) * 100;
        set => SetPose(KeyProp.Opacity, Math.Clamp(value / 100, 0, 1));
    }

    /// <summary>
    /// A property of the chosen item set at the playhead: a key there when the property has keys, else the item's own
    /// value. Repeated ones (a slider dragged) are one step to undo.
    /// </summary>
    public void SetPose(KeyProp prop, double a, double b = 0)
    {
        if (Posed is { } item && double.IsFinite(a) && double.IsFinite(b))
            Transform(item, EditGeometry.WithPose(item, prop, a, b, SourceNow));
    }

    /// <summary>The property has a key at the playhead (its diamond is filled).</summary>
    public bool HasKey(KeyProp prop) => Posed is { } item && item.KeyNear(prop, SourceNow - item.Start) != null;

    /// <summary>Each value's diamond in the properties is filled: it has a key at the playhead.</summary>
    public bool PositionKeyed => HasKey(KeyProp.Position);

    public bool ScaleKeyed => HasKey(KeyProp.Scale);

    public bool RotationKeyed => HasKey(KeyProp.Rotation);

    public bool OpacityKeyed => HasKey(KeyProp.Opacity);

    /// <summary>The property has keys: it changes over the item's time.</summary>
    public bool HasKeys(KeyProp prop) => Posed is { } item && item.Keys.Any(k => k.Prop == prop);

    RelayCommand? _toggleKey;

    /// <summary>A property's diamond: a key at the playhead with the value it has there, or that key taken away (parameter: the <see cref="KeyProp"/>).</summary>
    public ICommand ToggleKeyCommand => _toggleKey ??= new RelayCommand(p => ToggleKey((KeyProp)p!), _ => Posed != null);

    void ToggleKey(KeyProp prop)
    {
        if (Posed is not { } item)
            return;
        double at = Math.Clamp(SourceNow - item.Start, 0, Math.Max(0, item.End - item.Start));
        var pose = item.OwnPoseAt(item.Start + at);
        EditItem next;
        if (item.KeyNear(prop, at) is { } key)
            next = WithoutKeyKept(item, key);
        else
            next = item.WithKey(prop switch
            {
                KeyProp.Position => new PoseKey(at, prop, pose.Dx, pose.Dy),
                KeyProp.Scale => new PoseKey(at, prop, pose.Scale),
                KeyProp.Rotation => new PoseKey(at, prop, pose.Rotation),
                _ => new PoseKey(at, prop, pose.Opacity),
            });
        Apply(Project.With(next));
    }

    /// <summary>How the values leave the keys at or before the playhead (null: no key there); setting it sets every such key's.</summary>
    public Ease? KeyEase
    {
        get => Posed is { } item
            ? Enum.GetValues<KeyProp>().Select(p => item.KeyBefore(p, SourceNow - item.Start)).Where(k => k != null).MaxBy(k => k!.At)?.Ease
            : null;
        set
        {
            if (value is not { } ease || Posed is not { } item)
                return;
            var next = item;
            foreach (var prop in Enum.GetValues<KeyProp>())
                if (item.KeyBefore(prop, SourceNow - item.Start) is { } key && key.Ease != ease)
                    next = next.WithKey(key with { Ease = ease });
            if (!ReferenceEquals(next, item))
                Apply(Project.With(next));
        }
    }

    void RaisePose()
    {
        foreach (string name in new[] { nameof(HasPose), nameof(TransformX), nameof(TransformY), nameof(TransformScale), nameof(TransformRotation), nameof(TransformOpacity),
                     nameof(KeyEase), nameof(PositionKeyed), nameof(ScaleKeyed), nameof(RotationKeyed), nameof(OpacityKeyed) })
            Raise(name);
    }
}
