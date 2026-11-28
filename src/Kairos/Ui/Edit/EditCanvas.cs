using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Kairos.Engine.Edit;
using Kairos.Settings;
using TextEffect = Kairos.Engine.Edit.TextEffect;

namespace Kairos.Ui.Edit;

/// <summary>
/// The surface over the preview where items are made and changed. With no mode a click chooses an item (Shift or Ctrl
/// adds it to the chosen ones), a drag moves the chosen ones, a corner resizes the one chosen, a double click types a
/// text. Draw mode draws lines (each its own item), Shapes and Blur drag one box, Crop (pictures) the crop. Every
/// finished gesture is one step to undo. Never mirrored: the picture reads the same in Arabic.
/// </summary>
public sealed class EditCanvas : Canvas
{
    /// <summary>HandlePx: how near a corner a press takes it; HandleDrawn: the white square shown there.</summary>
    const double HandlePx = 9, HandleDrawn = 8, HitMarginPx = 8, PointStep = 0.004, DragPx = 3;
    /// <summary>A blur box's edge: thin and dashed, so the real blur inside shows as it will be saved.</summary>
    static readonly Pen BlurEdge = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(0xD0, 0xFF, 0xFF, 0xFF)), 1.25) { DashStyle = DashStyles.Dash });
    static readonly Brush Dim = Freeze(new SolidColorBrush(Color.FromArgb(0x8C, 0, 0, 0)));

    readonly EditorViewModel _vm;
    Pen _selection = null!, _handleEdge = null!;
    readonly Brush _handleFill;
    Gesture _gesture;
    Point _start, _startPx;
    bool _moved;
    readonly List<EditItem> _originals = [];
    readonly List<EditItem> _transients = [];
    EditItem? _transient;
    Rect? _transientCrop;
    Corner _corner;
    readonly List<Point> _points = [];
    TextBox? _editor;
    Guid _editing;

    enum Gesture { None, Move, Resize, Turn, Draw, Box, CropResize, ZoomMove }

    /// <summary>How far above the chosen item's top edge its turn handle is, its radius, and how near a quarter turn it snaps (degrees).</summary>
    const double TurnReach = 26, TurnRadius = 5, TurnSnap = 3;

    /// <summary>The sizes a corner can drag an item to.</summary>
    internal const double MinScale = 0.05, MaxScale = 8;

    /// <summary>An item that is sized, turned and faded as a whole (a blur box is part of the picture, a sound is not on it).</summary>
    internal static bool Poses(EditItem item) => item is not (BlurItem or SoundItem or EffectItem);

    /// <summary>The selection's pens in the theme's accent for the picture (they lie on it), made again when the theme changes.</summary>
    void ReadTheme()
    {
        var accent = ThemeAccent.Brush(ThemeColors.OnVideoAccent);
        _selection = Freeze(new Pen(accent, 1.5));
        _handleEdge = Freeze(new Pen(accent, 1.5));
    }

    public EditCanvas(EditorViewModel vm)
    {
        _vm = vm;
        Background = Brushes.Transparent;
        ClipToBounds = true;
        Focusable = true;
        FlowDirection = FlowDirection.LeftToRight;
        Cursor = CursorFor(vm.EditMode);
        ReadTheme();
        _handleFill = Brushes.White;
        void ThemeChanged()
        {
            if (!CheckAccess())
                return;
            ReadTheme();
            InvalidateVisual();
        }
        Loaded += (_, _) =>
        {
            ThemeColors.Changed += ThemeChanged;
            ThemeChanged(); // a theme chosen while it was away
        };
        Unloaded += (_, _) => ThemeColors.Changed -= ThemeChanged;
        // A video over the picture: its picture is read on a thread of its own, and drawn when it has come.
        void Arrived() => Dispatcher.BeginInvoke(() =>
        {
            InvalidateVisual();
            if (ForCard().Any(i => i is VideoItem))
                _vm.TellBlendedMoved(); // its picture is the card's to draw
        });
        Loaded += (_, _) => OverVideo.Arrived += Arrived;
        Unloaded += (_, _) => OverVideo.Arrived -= Arrived;
        vm.BlendedNow = ForCard;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(EditorViewModel.Project))
                OverVideo.Keep(_vm.Project); // a video that went lets go of its file (nothing to do in an edit without one)
            if (e.PropertyName == nameof(EditorViewModel.CardMixes))
                InvalidateVisual(); // the blended items come to the canvas, or leave it for the card
            // The playhead moving (60 times a second while playing) changes the overlay only when an item comes or goes.
            if (e.PropertyName == nameof(EditorViewModel.PlayheadOutput) && !ShownChanged() && !ChangesAsItPlays())
                return;
            if (e.PropertyName is nameof(EditorViewModel.Project) or nameof(EditorViewModel.PlayheadOutput) or nameof(EditorViewModel.SelectedItems)
                or nameof(EditorViewModel.EditMode) or nameof(EditorViewModel.SelectedParts))
            {
                if (e.PropertyName == nameof(EditorViewModel.EditMode))
                {
                    CloseEditor();
                    Cursor = CursorFor(_vm.EditMode);
                }
                InvalidateVisual();
            }
        };
        vm.TypeRequested += text => Dispatcher.BeginInvoke(() =>
        {
            if (_vm.Project.Items.FirstOrDefault(i => i.Id == text.Id) is TextItem now)
                OpenEditor(now);
        }, System.Windows.Threading.DispatcherPriority.Loaded);
        SizeChanged += (_, _) =>
        {
            PlaceEditor();
            InvalidateVisual();
        };
    }

    Rect Picture => EditGeometry.PictureRect(RenderSize, _vm.FrameAspect);

    double SourceNow => _vm.Project.ToSource(_vm.PlayheadOutput) ?? 0;

    /// <summary>What shows at the playhead, the bottom track first; a hidden track's items left out.</summary>
    IReadOnlyList<EditItem> Visible() => Showing(_vm.Project, SourceNow);

    internal static IReadOnlyList<EditItem> Showing(EditProject p, double source) =>
        Tracks.InDrawOrder(p).Where(i => EditGeometry.ShowsAt(p, i, source) && Tracks.Shown(p, i)).ToList();

    /// <summary>
    /// What the card draws of the items showing at a source moment, bottom first: everything drawn on the picture from the
    /// bottom up to the top-most blended item, so that one mixes with all that lies under it, as the saved clip does. The
    /// card takes <see cref="Blending.MostOnCard"/>: a blended item with more than that up to it, and all above it, are the
    /// canvas's (it shows as Normal there). None with nothing blended.
    /// </summary>
    internal static IReadOnlyList<EditItem> OnCard(EditProject p, double source)
    {
        var drawn = Showing(p, source).Where(Poses).Take(Blending.MostOnCard).ToList();
        return drawn.GetRange(0, drawn.FindLastIndex(i => i.Blend != Blend.Normal) + 1);
    }

    /// <summary>
    /// The items showing now that the card draws into the picture (<see cref="OnCard"/>), as they are held while dragged.
    /// The canvas leaves these out, but for their frames and handles; none without a card or in a 9:16 frame (the page puts
    /// that together, not the card), where every item is drawn here as Normal.
    /// </summary>
    internal IReadOnlyList<EditItem> ForCard() => !_vm.CardMixes || _vm.Project.Frame != null || _vm.Project.Items.All(i => i.Blend == Blend.Normal) ? []
        : [.. OnCard(_vm.Project, SourceNow).Where(i => i.Id != _editing).Select(Shown)];

    /// <summary>Something showing moves with the playhead (keys, a text coming in or going out, an animated picture): drawn again as it moves.</summary>
    bool ChangesAsItPlays() => Visible().Any(i => i.Moves || i is VideoItem
        || (i is ImageItem image && ImageCache.IsAnimated(image.File))
        || (i is TextItem { Effect: Engine.Edit.TextEffect.Words } words && (!_lit.TryGetValue(words.Id, out int lit) || lit != TextWords.At(words, SourceNow))));

    /// <summary>The word lit in each "word by word" text when last drawn: drawn again only when another word is said (a few times a second).</summary>
    readonly Dictionary<Guid, int> _lit = [];

    // ---------------------------------------------------------------- drawing

    /// <summary>The items on the picture when it was last drawn (in order): the playhead moving changes nothing else on it.</summary>
    readonly List<Guid> _shown = [];

    /// <summary>Whether the items showing at the playhead now differ from those last drawn.</summary>
    bool ShownChanged()
    {
        int i = 0;
        foreach (var item in Visible())
        {
            if (i >= _shown.Count || _shown[i] != item.Id)
                return true;
            i++;
        }
        return i != _shown.Count;
    }

    /// <summary>How many times the overlay was drawn (tests: it is not drawn again while nothing on it changes).</summary>
    internal int Renders { get; private set; }

    protected override void OnRender(DrawingContext dc)
    {
        Renders++;
        base.OnRender(dc);
        var picture = Picture;
        var p = _vm.Project;
        _shown.Clear();
        _shown.AddRange(Visible().Select(i => i.Id));
        _lit.Clear();
        foreach (var words in Visible().OfType<TextItem>().Where(t => t.Effect == Engine.Edit.TextEffect.Words))
            _lit[words.Id] = TextWords.At(words, SourceNow);
        var onCard = ForCard();
        foreach (var item in Visible())
        {
            var shown = Shown(item);
            if (shown.Id != _editing && onCard.All(i => i.Id != shown.Id))
                DrawItem(dc, shown, picture);
        }
        if (_transient is { } fresh && p.Items.All(i => i.Id != fresh.Id))
            DrawItem(dc, fresh, picture);

        if ((_transientCrop ?? (_vm.IsZoomMode ? _vm.ZoomShown : p.Crop)) is { } crop)
            DrawCrop(dc, crop, picture);

        // Every chosen item on screen has a rose frame; the one chosen alone has corners to resize it.
        var single = _vm.SelectedItem;
        foreach (var chosen in _vm.SelectedItems)
        {
            var shown = Shown(chosen);
            if (shown.Id == _editing || !EditGeometry.ShowsAt(p, shown, SourceNow))
                continue;
            if (EditGeometry.Bounds(shown).IsEmpty)
                continue;
            // The frame lies as the item does: moved, sized and turned with it.
            var (corners, turn) = FrameOf(shown, SourceNow, picture);
            var outline = new StreamGeometry();
            using (var open = outline.Open())
            {
                open.BeginFigure(corners[0], false, true);
                open.PolyLineTo([corners[1], corners[3], corners[2]], true, false);
            }
            dc.DrawGeometry(null, _selection, outline);
            if (single != null && single.Id == shown.Id && !Tracks.Locked(p, shown))
            {
                foreach (var corner in corners)
                    dc.DrawRectangle(_handleFill, _handleEdge, new Rect(corner.X - HandleDrawn / 2, corner.Y - HandleDrawn / 2, HandleDrawn, HandleDrawn));
                if (Poses(shown))
                {
                    dc.DrawLine(_selection, Mid(corners[0], corners[1]), turn);
                    dc.DrawEllipse(_handleFill, _handleEdge, turn, TurnRadius, TurnRadius);
                }
            }
        }
    }

    static Point Mid(Point a, Point b) => new((a.X + b.X) / 2, (a.Y + b.Y) / 2);

    /// <summary>
    /// An item's frame on screen at a source moment, lying as the item is drawn: its corners (as <see cref="Corners"/>
    /// orders them) and its turn handle, above the middle of its top edge.
    /// </summary>
    internal static (Point[] Corners, Point Turn) FrameOf(EditItem item, double source, Rect picture)
    {
        var pose = item.PoseAt(source);
        var matrix = EditGeometry.PoseMatrix(item, pose, picture.Size);
        matrix.Translate(picture.X, picture.Y);
        var corners = Corners(EditGeometry.ToPixels(EditGeometry.Bounds(item), new Rect(picture.Size))).Select(matrix.Transform).ToArray();
        var top = Mid(corners[0], corners[1]);
        var up = top - Mid(corners[0], corners[3]);
        if (up.Length < 1e-6)
            up = new Vector(Math.Sin(pose.Rotation * Math.PI / 180), -Math.Cos(pose.Rotation * Math.PI / 180)); // a level line has no height
        up.Normalize();
        return (corners, top + up * TurnReach);
    }

    /// <summary>An item as it is drawn now: moved or resized while the mouse is down.</summary>
    EditItem Shown(EditItem item) =>
        _transients.FirstOrDefault(t => t.Id == item.Id) ?? (_transient is { } t2 && t2.Id == item.Id ? t2 : item);

    void DrawItem(DrawingContext dc, EditItem item, Rect picture)
    {
        if (item is BlurItem blur)
        {
            // The real blur is drawn into the preview picture; here only its edge shows where it is.
            dc.DrawRectangle(null, BlurEdge, EditGeometry.ToPixels(blur.Box, picture));
            return;
        }
        dc.PushTransform(new TranslateTransform(picture.X, picture.Y));
        ItemRenderer.DrawAt(dc, item, picture.Size, SourceNow);
        dc.Pop();
    }

    void DrawCrop(DrawingContext dc, Rect crop, Rect picture)
    {
        var box = EditGeometry.ToPixels(crop, picture);
        var outside = new GeometryGroup { FillRule = FillRule.EvenOdd };
        outside.Children.Add(new RectangleGeometry(picture));
        outside.Children.Add(new RectangleGeometry(box));
        dc.DrawGeometry(Dim, null, outside);
        if (_vm.IsCropMode || _vm.IsZoomMode)
            dc.DrawRectangle(null, _selection, box);
        if (_vm.IsCropMode)
            DrawCorners(dc, box);
    }

    void DrawCorners(DrawingContext dc, Rect box)
    {
        foreach (var corner in Corners(box))
            dc.DrawRectangle(_handleFill, _handleEdge, new Rect(corner.X - HandleDrawn / 2, corner.Y - HandleDrawn / 2, HandleDrawn, HandleDrawn));
    }

    static Point[] Corners(Rect r) => [r.TopLeft, r.TopRight, r.BottomLeft, r.BottomRight];

    static Corner? CornerAt(Rect box, Point at) => CornerAt(Corners(box), at);

    static Corner? CornerAt(Point[] corners, Point at)
    {
        for (int i = 0; i < corners.Length; i++)
            if (Math.Abs(corners[i].X - at.X) <= HandlePx && Math.Abs(corners[i].Y - at.Y) <= HandlePx)
                return (Corner)i;
        return null;
    }

    // ---------------------------------------------------------------- gestures

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (_editor != null && !_editor.IsMouseOver)
            CloseEditor();
        Focus();
        if (Press(e.GetPosition(this), (Keyboard.Modifiers & (ModifierKeys.Shift | ModifierKeys.Control)) != 0, e.ClickCount))
            CaptureMouse();
        e.Handled = true;
    }

    /// <summary>A press at a point of the canvas: whether something is now held (to be dragged and let go).</summary>
    internal bool Press(Point at, bool add = false, int clicks = 1)
    {
        var picture = Picture;
        _startPx = at;
        _moved = false;
        _start = EditGeometry.Normalize(at, picture);
        double margin = HitMarginPx / Math.Max(1, picture.Width);
        if (_vm.PicksChroma)
        {
            _vm.PickChroma(_start, picture.Size); // the colour under the press is the one removed; nothing is held or chosen
            return false;
        }

        switch (_vm.EditMode)
        {
            case EditMode.Draw:
                _points.Clear();
                _points.Add(_start);
                _gesture = Gesture.Draw;
                break;
            case EditMode.Zoom when _vm.ZoomShown is { } zoom && zoom.Contains(_start):
                _gesture = Gesture.ZoomMove; // in the box: it moves; outside: a new one is drawn
                break;
            case EditMode.Shapes or EditMode.Blur or EditMode.Zoom:
                _gesture = Gesture.Box;
                break;
            case EditMode.Crop:
                if (_vm.Project.Crop is { } crop && CornerAt(EditGeometry.ToPixels(crop, picture), at) is { } cropCorner)
                {
                    _corner = cropCorner;
                    _gesture = Gesture.CropResize;
                }
                else
                    _gesture = Gesture.Box;
                break;
            default:
                var held = !add && _vm.SelectedItem is { } selected && EditGeometry.ShowsAt(_vm.Project, selected, SourceNow)
                           && !Tracks.Locked(_vm.Project, selected) && !EditGeometry.Bounds(selected).IsEmpty ? selected : null;
                var frame = held == null ? default : FrameOf(held, SourceNow, picture);
                if (held != null && Poses(held) && (frame.Turn - at).Length <= HandlePx)
                {
                    _gesture = Gesture.Turn;
                    _originals.Clear();
                    _originals.Add(held);
                }
                else if (held != null && CornerAt(frame.Corners, at) is { } corner)
                {
                    _gesture = Gesture.Resize;
                    _originals.Clear();
                    _originals.Add(held);
                    _corner = corner;
                }
                else if (EditGeometry.HitTest(Pickable(), _start, margin, SourceNow, picture.Size) is { } hit)
                {
                    if (add)
                    {
                        _vm.Select(hit, add: true);
                        return false;
                    }
                    if (clicks == 2 && hit is TextItem text)
                    {
                        _vm.Select(hit);
                        OpenEditor(text);
                        return false;
                    }
                    // A press on one of the chosen moves them all; on another item, that one alone.
                    if (!_vm.IsChosen(hit))
                        _vm.Select(hit);
                    _originals.Clear();
                    _originals.AddRange(_vm.SelectedItems.Where(i => EditGeometry.ShowsAt(_vm.Project, i, SourceNow)));
                    _gesture = Gesture.Move;
                }
                else
                {
                    if (!add)
                    {
                        _vm.CloseSheet(); // Simple: a press where nothing is closes the sheet too (an item pressed never does)
                        _vm.ClearChoice();
                    }
                    return false;
                }
                break;
        }
        return true;
    }

    /// <summary>What a press can land on: what shows, but not what lies on a locked track (the press goes through to what is under it).</summary>
    IReadOnlyList<EditItem> Pickable() => Visible().Where(i => !Tracks.Locked(_vm.Project, i)).ToList();

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_gesture == Gesture.None)
        {
            Cursor = HoverAt(_vm, Picture, e.GetPosition(this));
            return;
        }
        Drag(e.GetPosition(this));
    }

    /// <summary>What is held, dragged to a point of the canvas.</summary>
    internal void Drag(Point px)
    {
        if (_gesture == Gesture.None || (!_moved && (px - _startPx).Length < DragPx))
            return; // a click, not a drag yet
        _moved = true;
        var picture = Picture;
        var now = EditGeometry.Normalize(px, picture);
        switch (_gesture)
        {
            case Gesture.Move:
                _transients.Clear();
                // An item whose place has keys gets its place at the playhead set (a key there); any other moves as a whole.
                _transients.AddRange(_originals.Select(o => o.Keys.Any(k => k.Prop == KeyProp.Position) && o.OwnPoseAt(SourceNow) is var was
                    ? EditGeometry.WithPose(o, KeyProp.Position, was.Dx + now.X - _start.X, was.Dy + now.Y - _start.Y, SourceNow)
                    : EditGeometry.Move(o, now - _start)));
                break;
            case Gesture.Resize:
            {
                var original = _originals[0];
                var (pose, own) = (original.PoseAt(SourceNow), original.OwnPoseAt(SourceNow));
                if (Poses(original) && (Math.Abs(pose.Rotation) > 1e-9 || Math.Abs(pose.Scale - 1) > 1e-9 || original.Keys.Any(k => k.Prop == KeyProp.Scale)))
                {
                    // Turned or sized: a corner sizes it as a whole about its middle, by how far the pointer is from it.
                    var corners = FrameOf(original, SourceNow, picture).Corners;
                    var middle = Mid(corners[0], corners[3]);
                    double reach = (_startPx - middle).Length;
                    if (reach > 1)
                        _transient = EditGeometry.WithPose(original, KeyProp.Scale, Math.Clamp(own.Scale * (px - middle).Length / reach, MinScale, MaxScale), 0, SourceNow);
                }
                else
                    _transient = EditGeometry.WithBounds(original, EditGeometry.Resize(EditGeometry.Bounds(original), _corner,
                        EditGeometry.Unposed(original, pose, now, picture.Size)));
                break;
            }
            case Gesture.Turn:
            {
                var corners = FrameOf(_originals[0], SourceNow, picture).Corners;
                var middle = Mid(corners[0], corners[3]);
                // Straight up is no turn; near a quarter turn it snaps to it.
                double degrees = EditGeometry.Turned(Math.Atan2(px.X - middle.X, -(px.Y - middle.Y)) * 180 / Math.PI);
                double quarter = Math.Round(degrees / 90) * 90;
                if (Math.Abs(degrees - quarter) <= TurnSnap)
                    degrees = EditGeometry.Turned(quarter);
                _transient = EditGeometry.WithPose(_originals[0], KeyProp.Rotation, degrees, 0, SourceNow);
                break;
            }
            case Gesture.Draw:
                if ((now - _points[^1]).Length >= PointStep)
                    _points.Add(now);
                _transient = Stroke(Guid.Empty);
                break;
            case Gesture.Box:
                if (_vm.IsCropMode)
                    _transientCrop = new Rect(_start, now);
                else if (_vm.IsZoomMode)
                    _transientCrop = VideoZoom.Fit(new Rect(_start, now)); // the video's shape as it is drawn
                else
                    _transient = BoxItem(Guid.Empty, _start, now);
                break;
            case Gesture.CropResize:
                _transientCrop = EditGeometry.Resize(_vm.Project.Crop!.Value, _corner, now);
                break;
            case Gesture.ZoomMove when _vm.ZoomShown is { } zoom:
                _transientCrop = VideoZoom.Fit(Rect.Offset(zoom, now - _start)); // the same size, inside the picture
                break;
        }
        InvalidateVisual();
        if (ForCard().Count > 0)
            _vm.TellBlendedMoved(); // what the card mixes in is drawn where it is held
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        Release(e.GetPosition(this));
    }

    /// <summary>What is held, let go at a point of the canvas: the whole drag is one step to undo.</summary>
    internal void Release(Point at)
    {
        if (_gesture == Gesture.None)
            return;
        var end = EditGeometry.Normalize(at, Picture);
        var p = _vm.Project;
        switch (_gesture)
        {
            case Gesture.Move when _transients.Count > 0:
                var moved = p;
                foreach (var item in _transients)
                    moved = moved.With(item);
                _vm.Apply(moved);
                break;
            case Gesture.Resize or Gesture.Turn when _transient != null:
                _vm.Apply(p.With(_transient));
                break;
            case Gesture.Draw when _points.Count >= 2:
                _vm.AddStroke(_points.ToList()); // its own line: the brush stays for the next one
                break;
            case Gesture.Box when _vm.IsZoomMode:
                var drawn = new Rect(_start, end);
                if (drawn.Width >= EditGeometry.MinSize || drawn.Height >= EditGeometry.MinSize)
                    _vm.ZoomTo(drawn);
                break;
            case Gesture.Box:
                var box = new Rect(_start, end);
                if (box.Width >= EditGeometry.MinSize && box.Height >= EditGeometry.MinSize)
                {
                    if (_vm.IsCropMode)
                        _vm.Apply(p with { Crop = box });
                    else if (BoxItem(Guid.NewGuid(), _start, end) is { } item)
                        _vm.AddMade(item);
                }
                break;
            case Gesture.CropResize when _transientCrop is { } crop:
                _vm.Apply(p with { Crop = crop });
                break;
            case Gesture.ZoomMove when _transientCrop is { } slid:
                _vm.ZoomTo(slid);
                break;
        }
        EndGesture();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_gesture != Gesture.None)
            EndGesture();
    }

    void EndGesture()
    {
        _gesture = Gesture.None;
        _transient = null;
        _transientCrop = null;
        _transients.Clear();
        _originals.Clear();
        if (IsMouseCaptured)
            ReleaseMouseCapture();
        InvalidateVisual();
        if (ForCard().Count > 0)
            _vm.TellBlendedMoved();
    }

    StrokeItem Stroke(Guid id)
    {
        var (start, end) = EditGeometry.NewItemTime(_vm.Project, _vm.PlayheadOutput);
        return new StrokeItem(id, start, end, [_points.ToList()], _vm.PenColor, _vm.PenThickness);
    }

    EditItem? BoxItem(Guid id, Point a, Point b)
    {
        var (start, end) = EditGeometry.NewItemTime(_vm.Project, _vm.PlayheadOutput);
        if (_vm.IsBlurMode)
            return new BlurItem(id, start, end, new Rect(a, b));
        return new ShapeItem(id, start, end, _vm.ShapeKind, a, b, _vm.ShapeColor, _vm.ShapeThickness);
    }

    // ---------------------------------------------------------------- text in place

    /// <summary>The text's box fitted to its words at the picture's size, centred where it was, kept on the picture.</summary>
    TextItem Fit(TextItem text)
    {
        var size = ItemRenderer.BoxSize(text, new Size(Math.Max(1, Picture.Width), Math.Max(1, Picture.Height)));
        double w = size.Width, h = size.Height;
        double x = Math.Clamp(text.Box.X + text.Box.Width / 2 - w / 2, 0, Math.Max(0, 1 - w));
        double y = Math.Clamp(text.Box.Y, 0, Math.Max(0, 1 - h));
        return text with { Box = new Rect(x, y, w, h) };
    }

    void OpenEditor(TextItem text)
    {
        CloseEditor();
        bool onCard = ForCard().Any(i => i.Id == text.Id);
        _editing = text.Id;
        if (onCard)
            _vm.TellBlendedMoved(); // the card drew it (it lies under a blended item): while it is typed in, the box alone shows it
        var picture = Picture;
        _editor = TextEditor(text, Math.Max(10, text.SizeRel * picture.Height));
        _editor.TextChanged += (_, _) =>
        {
            if (_vm.Project.Items.FirstOrDefault(i => i.Id == _editing) is TextItem current)
            {
                var next = Fit(current with { Text = _editor.Text });
                _vm.Amend("text:" + next.Id, _vm.Project.With(next));
                PlaceEditor();
            }
        };
        _editor.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Escape)
            {
                CloseEditor();
                e.Handled = true;
            }
        };
        // The keyboard went elsewhere (a style, a colour, the font list, the words): typing ends, the text stays chosen and
        // takes what is pressed; left empty, it goes when it is let go (EditorViewModel.ChoiceChanged).
        var editor = _editor;
        _editor.LostKeyboardFocus += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (_editor == editor)
                CloseEditor(movedOn: true);
        });
        Children.Add(_editor);
        PlaceEditor();
        Dispatcher.BeginInvoke(() =>
        {
            _editor?.Focus();
            _editor?.SelectAll();
        }, System.Windows.Threading.DispatcherPriority.Input);
        InvalidateVisual();
    }

    /// <summary>A plain look for typing in place: no field frame, fill or clear button (the app's text fields have them).</summary>
    static readonly Style PlainEditor = MakePlainEditor();

    static Style MakePlainEditor()
    {
        var host = new FrameworkElementFactory(typeof(ScrollViewer)) { Name = "PART_ContentHost" };
        host.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
        host.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
        border.AppendChild(host);
        var style = new Style(typeof(TextBox));
        style.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(TextBox)) { VisualTree = border }));
        style.Seal();
        return style;
    }

    /// <summary>The box a text is typed in: the text's own font, colour and style, so typing looks like the result.</summary>
    internal static TextBox TextEditor(TextItem text, double fontPx)
    {
        var font = TextFonts.For(text.Font);
        var editor = new TextBox
        {
            Style = PlainEditor,
            OverridesDefaultStyle = true,
            Text = text.Text,
            FontSize = fontPx,
            FontFamily = font.Family,
            FontWeight = font.Weight,
            Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(text.ColorHex)),
            Background = text.Effect is TextEffect.Box or TextEffect.Pill ? new SolidColorBrush(Color.FromArgb(0xB8, 0x14, 0x10, 0x10)) : Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(fontPx * 0.25, 0, fontPx * 0.25, 0),
            TextAlignment = TextAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            AcceptsReturn = false,
            CaretBrush = Brushes.White,
            MinWidth = 40,
        };
        // Shadow and outline while typing: a dark halo close enough to show the style; glow and neon, a light one in the colour.
        if (text.Effect is TextEffect.Shadow or TextEffect.Outline)
            editor.Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = Colors.Black,
                ShadowDepth = text.Effect == TextEffect.Shadow ? Math.Max(1, fontPx * 0.07) : 0,
                BlurRadius = text.Effect == TextEffect.Outline ? Math.Max(2, fontPx * 0.12) : 0,
                Opacity = 0.95,
            };
        else if (text.Effect is TextEffect.Glow or TextEffect.Neon)
            editor.Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = (Color)ColorConverter.ConvertFromString(text.ColorHex),
                ShadowDepth = 0,
                BlurRadius = Math.Max(4, fontPx * 0.45),
                Opacity = text.Effect == TextEffect.Neon ? 1 : 0.8,
            };
        return editor;
    }

    void PlaceEditor()
    {
        if (_editor == null || _vm.Project.Items.FirstOrDefault(i => i.Id == _editing) is not TextItem text)
            return;
        var box = EditGeometry.ToPixels(text.Box, Picture);
        double width = Math.Max(40, box.Width);
        SetLeft(_editor, box.X + box.Width / 2 - width / 2);
        SetTop(_editor, box.Y);
        _editor.Width = width;
        _editor.Height = box.Height;
    }

    /// <summary>A text is being typed on the picture now.</summary>
    internal bool Typing => _editor != null;

    /// <summary>
    /// Ends typing: an empty text is removed (with the same step that made it) and the canvas takes the keyboard back;
    /// unless the keyboard <paramref name="movedOn"/> to another control (a style, the words), which keeps it and the text.
    /// </summary>
    internal void CloseEditor(bool movedOn = false)
    {
        if (_editor == null)
            return;
        var editor = _editor;
        _editor = null;
        Children.Remove(editor);
        var id = _editing;
        _editing = Guid.Empty;
        // Gone from the edit, it is no longer chosen either (whatever was chosen meanwhile stays chosen).
        if (!movedOn && _vm.Project.Items.FirstOrDefault(i => i.Id == id) is TextItem { Text.Length: 0 })
            _vm.Amend("text:" + id, _vm.Project.Without(id));
        InvalidateVisual();
        if (ForCard().Any(i => i.Id == id))
            _vm.TellBlendedMoved(); // typed: the card draws it again
        if (!movedOn)
            Keyboard.Focus(this);
    }

    /// <summary>The pointer over the picture: the usual arrow to choose and move; each tool its own (a pen to draw…).</summary>
    internal static Cursor CursorFor(EditMode mode) => mode switch
    {
        EditMode.Draw => ThemeCursors.Get(ThemeCursors.Shape.Pen),
        EditMode.Shapes => ThemeCursors.Get(ThemeCursors.Shape.ShapeTool),
        EditMode.Blur => ThemeCursors.Get(ThemeCursors.Shape.BlurTool),
        EditMode.Crop or EditMode.Zoom => ThemeCursors.Get(ThemeCursors.Shape.CropTool),
        _ => Cursors.Arrow,
    };

    /// <summary>
    /// What a press here would do, as the pointer shows it: slanted arrows on a corner of the chosen item (or the crop),
    /// four arrows on an item (drag it), the tool's own pointer in a mode (a pen to draw…), the arrow elsewhere.
    /// </summary>
    internal static Cursor HoverAt(EditorViewModel vm, Rect picture, Point at)
    {
        if (vm.PicksChroma)
            return Cursors.Cross; // a press takes the colour under it
        var p = vm.Project;
        double source = p.ToSource(vm.PlayheadOutput) ?? 0;
        switch (vm.EditMode)
        {
            case EditMode.Crop when p.Crop is { } crop && CornerAt(EditGeometry.ToPixels(crop, picture), at) is { } cropCorner:
                return CornerCursor(cropCorner);
            case EditMode.Zoom when vm.ZoomShown is { } zoom && zoom.Contains(EditGeometry.Normalize(at, picture)):
                return Cursors.SizeAll; // the zoom's box: drag it
            case EditMode.None:
                if (vm.SelectedItem is { } chosen && EditGeometry.ShowsAt(p, chosen, source) && !Tracks.Locked(p, chosen) && !EditGeometry.Bounds(chosen).IsEmpty)
                {
                    var (corners, turn) = FrameOf(chosen, source, picture);
                    if (Poses(chosen) && (turn - at).Length <= HandlePx)
                        return Cursors.Hand;
                    if (CornerAt(corners, at) is { } corner)
                        return CornerCursor(corner);
                }
                var visible = Showing(p, source).Where(i => !Tracks.Locked(p, i)).ToList();
                return EditGeometry.HitTest(visible, EditGeometry.Normalize(at, picture), HitMarginPx / Math.Max(1, picture.Width), source, picture.Size) != null
                    ? Cursors.SizeAll : Cursors.Arrow;
            default:
                return CursorFor(vm.EditMode);
        }
    }

    static Cursor CornerCursor(Corner corner) => corner is Corner.TopLeft or Corner.BottomRight ? Cursors.SizeNWSE : Cursors.SizeNESW;

    static T Freeze<T>(T f) where T : Freezable
    {
        f.Freeze();
        return f;
    }
}
