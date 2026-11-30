using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Kairos.App;
using Kairos.Engine.Edit;
using Kairos.Engine.Share;
using Kairos.Settings;

namespace Kairos.Ui.Edit;

/// <summary>
/// The edited clip from left to right in rows: its name on the left of each row, a ruler on top, a layer for each thing
/// drawn over the video (the newest on top), the clip's parts with frames (each part's speed and sound shown on it), its
/// sound tracks when it is open, then the added sounds.
/// A press moves the playhead and chooses what is under it (Shift or Ctrl adds it); a layer's name chooses it; a bar drags
/// in time and snaps to what is near (Alt: it does not), its ends trim it. Ctrl+wheel zooms; the wheel scrolls up and down
/// when the layers are taller than the view, Shift+wheel or a zoomed view with few layers sideways. Time runs left to right
/// in both languages.
/// In Simple (<see cref="Shape"/>) there are no names: the parts are cards, then the items as chips packed into rows; a
/// picture's list (NamesOnly) has the names alone, and a press on one chooses it. The gestures are the same code in all.
/// </summary>
public sealed partial class EditTimeline : FrameworkElement
{
    const double Radius = 6, BarRadius = 5, ChipRadius = 9;

    readonly EditorViewModel _vm;
    // The theme's colours, read again by ReadTheme when the theme changes.
    Brush _surface = null!, _panel = null!, _stroke = null!, _accent = null!, _fill = null!, _accentSoft = null!, _text = null!, _text2 = null!,
        _onAccent = null!, _chosenTint = null!, _pictureTint = null!, _caretFill = null!, _trackPieceChosen = null!, _boxFill = null!;
    Pen _playhead = null!, _chosen = null!, _chosenPart = null!, _partEdge = null!, _rowLine = null!, _tick = null!, _cut = null!,
        _boxEdge = null!, _stripe = null!;
    readonly Typeface _font = new(Family("UiFont", "Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    readonly Typeface _plain = new(Family("UiFont", "Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    /// <summary>Times: the ruler's and the playhead's.</summary>
    readonly Typeface _mono = new(Family("MonoFont", "Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    /// <summary>The pictures in the video row, read as they come into view (made on the first draw, freed when the editor closes).</summary>
    TimelineFrames? _frames;
    readonly List<(long Key, bool Exact)> _wantedFrames = [];
    int _framesQueued;
    double _scroll, _verticalScroll, _thumbFrom;
    Gesture _gesture;
    Point _pressAt;
    bool _moved;
    readonly List<EditItem> _originals = [];
    EditItem? _edgeItem;
    bool _edgeStart;
    double _pressOutput;
    /// <summary>A part's end being dragged: which part, the playhead and edit seconds per pixel when it was pressed.</summary>
    int _edgePart;
    double _pressPlayhead, _edgePerPixel;

    enum Gesture { None, Seek, Edge, Move, Box, Thumb, PartEdge, SideThumb, Reorder, Key, Fade, Flag }

    /// <summary>
    /// A bar or a track's name held: Advanced's rows as they were at the press (kept while it is dragged: no bar jumps row
    /// under the pointer), the row pressed and the row the pointer is over, the edit with tracks at the press (null: it
    /// has none and is not given any), and whether the pointer went sideways far enough to move the bars in time.
    /// </summary>
    IReadOnlyList<LayerRow>? _pressRows;
    int _pressRow, _dropRow;
    EditProject? _pressTracked;
    bool _slid;
    /// <summary>The track whose name is being dragged to another place.</summary>
    Guid _reorderTrack;

    /// <summary>The edit and the chosen items when a drag started (every move is worked out from them).</summary>
    EditProject? _pressProject;
    /// <summary>A box being dragged over the timeline (to choose the bars it touches), and what was chosen before it.</summary>
    Rect? _box;
    readonly List<EditItem> _boxBase = [];

    /// <summary>
    /// The playhead in a layer of its own over the drawing (clipped to the lane like it): while the clip plays it only
    /// moves, and the timeline is drawn again only when something on it changes.
    /// </summary>
    readonly ContainerVisual _headLayer = new();
    readonly DrawingVisual _head = new();
    double _headTimeWidth;
    /// <summary>The time, on the playhead: drawn again only when the words change.</summary>
    readonly DrawingVisual _headTime = new();
    readonly TranslateTransform _headTimeAt = new();
    long _headTimeShown = -1;
    readonly TranslateTransform _headAt = new();
    double _headHeight = -1;
    Rect _headLane;

    protected override int VisualChildrenCount => 1;

    protected override Visual GetVisualChild(int index) =>
        index == 0 ? _headLayer : throw new ArgumentOutOfRangeException(nameof(index));

    public EditTimeline(EditorViewModel vm)
    {
        _vm = vm;
        FlowDirection = FlowDirection.LeftToRight;
        ClipToBounds = true;
        // Clicked, it takes the keyboard from a slider used before, so the arrow keys move through the clip.
        Focusable = true;
        FocusVisualStyle = null;
        ReadTheme();
        // Read again when the theme changes while the editor is open (the handler is on while the timeline is in a window, and
        // from here on, for a timeline made but not shown yet).
        ThemeColors.Changed += OnThemeChanged;
        _head.Transform = _headAt;
        _headLayer.Children.Add(_rulerMask);
        _headLayer.Children.Add(_flags);
        _headLayer.Children.Add(_take);
        _headLayer.Children.Add(_head);
        _headTime.Transform = _headTimeAt;
        _headLayer.Children.Add(_headTime);
        _headLayer.Children.Add(_flagMark);
        AddVisualChild(_headLayer);
        vm.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(EditorViewModel.PlayheadOutput):
                    double scrolled = _scroll;
                    if (_gesture == Gesture.None)
                        Follow();
                    // Only the playhead moves, unless the view scrolled to keep it in sight (then all is drawn again).
                    if (Math.Abs(_scroll - scrolled) > 1e-9 || _headHeight < 0)
                        InvalidateVisual();
                    else
                        MoveHead(Layout());
                    break;
                case nameof(EditorViewModel.TimelineZoom):
                    _scroll = Math.Clamp(_scroll, 0, Math.Max(0, Layout().MaxScroll));
                    Follow();
                    InvalidateVisual();
                    break;
                case nameof(EditorViewModel.VideoOpen):
                    LoadPeaks();
                    goto case nameof(EditorViewModel.Project);
                case nameof(EditorViewModel.ChosenTrack) or nameof(EditorViewModel.ChosenPiece) or nameof(EditorViewModel.SelectedKey) or nameof(EditorViewModel.IsRecordingVoice)
                    or nameof(EditorViewModel.ChosenMarker):
                    InvalidateVisual();
                    break;
                case nameof(EditorViewModel.Project):
                    if (_frames != null && !string.Equals(_frames.Source, _vm.Project.Source, StringComparison.OrdinalIgnoreCase))
                    {
                        // Clips were joined (or that was undone): another file under the same parts.
                        _frames.Dispose();
                        _frames = null;
                        _peaks.Clear();
                        _peaksAsked = false;
                        if (_vm.VideoOpen)
                            LoadPeaks();
                        _mix = null; // read again with the pictures
                    }
                    InvalidateMeasure(); // a layer comes or goes
                    InvalidateVisual();
                    break;
                case nameof(EditorViewModel.SelectedItems) or nameof(EditorViewModel.SelectedParts) or nameof(EditorViewModel.WholeClipShown):
                    InvalidateVisual();
                    break;
            }
        };
        Loaded += (_, _) =>
        {
            ThemeColors.Changed -= OnThemeChanged; // once, however often it is shown
            ThemeColors.Changed += OnThemeChanged;
            OnThemeChanged(); // a theme chosen while it was away
            _window?.RemoveHook(SideWheel);
            _window = PresentationSource.FromVisual(this) as System.Windows.Interop.HwndSource;
            _window?.AddHook(SideWheel);
        };
        Unloaded += (_, _) =>
        {
            ThemeColors.Changed -= OnThemeChanged;
            _peaksStop.Cancel();
            _window?.RemoveHook(SideWheel);
            _window = null;
            _frames?.Dispose();
            _frames = null;
        };
    }

    /// <summary>The window, for the touchpad's side scroll (WPF has no event for it).</summary>
    System.Windows.Interop.HwndSource? _window;

    IntPtr SideWheel(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_MOUSEHWHEEL = 0x020E;
        if (message != WM_MOUSEHWHEEL || !IsMouseOver || Layout() is not { MaxScroll: > 0 } layout)
            return IntPtr.Zero;
        _scroll = Math.Clamp(_scroll + (short)((long)wParam >> 16) * 0.5, 0, layout.MaxScroll);
        InvalidateVisual();
        handled = true;
        return IntPtr.Zero;
    }

    /// <summary>A picture arrived (on the reading thread): one redraw queued at a time.</summary>
    void FramesArrived()
    {
        if (Interlocked.Exchange(ref _framesQueued, 1) == 0)
            Dispatcher.BeginInvoke(() =>
            {
                _framesQueued = 0;
                InvalidateVisual();
            });
    }

    internal Brush SurfaceBrush => _surface;
    internal Brush PanelBrush => _panel;
    internal Brush ChosenPieceBrush => _trackPieceChosen;

    static Color ColourOf(string key)
    {
        uint argb = ThemeColors.Current[key];
        return Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
    }

    static Brush BrushOf(string key) => Freeze(new SolidColorBrush(ColourOf(key)));

    void ReadTheme()
    {
        _surface = BrushOf("Surface");
        _panel = ThemeAccent.Brush(ThemeColors.Rgb("Panel")); // the timeline card behind it, as it shows (a custom theme's is a veil)
        _stroke = BrushOf("Stroke");
        _accent = BrushOf("AccentText"); // lines, marks and the chosen tint; the fills that carry OnAccent are _fill
        _fill = BrushOf("Accent");
        _accentSoft = BrushOf("AccentSoft");
        _text = BrushOf("TextPrimary");
        _text2 = BrushOf("TextSecondary");
        _onAccent = BrushOf("OnAccent");
        _playhead = Freeze(new Pen(_accent, 2));
        _chosen = Freeze(new Pen(_accent, 2));
        _chosenPart = Freeze(new Pen(_accent, 3)); // a chosen part reads at a glance: a wide edge and a rose tint over its pictures
        _chosenTint = Freeze(new SolidColorBrush(ColourOf("AccentText")) { Opacity = 0.24 });
        _pictureTint = Freeze(new SolidColorBrush(ColourOf("OnVideoAccent")) { Opacity = 0.24 }); // over the clip's dark pictures
        _caretFill = BrushOf("FieldFill");
        _partEdge = Freeze(new Pen(_stroke, 1));
        _rowLine = Freeze(new Pen(BrushOf("FieldFill"), 1));
        _tick = Freeze(new Pen(_text2, 1));
        _cut = Freeze(new Pen(_accent, 1.5) { DashStyle = DashStyles.Dash, DashCap = PenLineCap.Flat });
        _trackPieceChosen = BrushOf("TimelineChosen");
        var accent = ColourOf("AccentText");
        _boxFill = Freeze(new SolidColorBrush(Color.FromArgb(0x26, accent.R, accent.G, accent.B)));
        _boxEdge = Freeze(new Pen(_accent, 1.25) { DashStyle = DashStyles.Dash });
        var bg = ColourOf("Bg");
        _stripe = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(0x70, bg.R, bg.G, bg.B))), 2));
    }

    void OnThemeChanged()
    {
        if (!CheckAccess())
            return; // a timeline of a thread that has gone
        ReadTheme();
        _headHeight = -1; // the playhead and its time are drawn again too
        _headTimeShown = -1;
        InvalidateVisual();
    }

    static FontFamily Family(string key, string fallback) => Application.Current?.TryFindResource(key) as FontFamily ?? new FontFamily(fallback);

    public static readonly DependencyProperty ShapeProperty = DependencyProperty.Register(nameof(Shape), typeof(TimelineShape), typeof(EditTimeline),
        new FrameworkPropertyMetadata(TimelineShape.Layers, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty HeadWidthProperty = DependencyProperty.Register(nameof(HeadWidth), typeof(double), typeof(EditTimeline),
        new FrameworkPropertyMetadata(TimelineLayout.DefaultHeadWidth, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>How it is drawn; the view sets it from the look (Advanced: Layers, or NamesOnly for a picture; Simple: Simple).</summary>
    public TimelineShape Shape { get => (TimelineShape)GetValue(ShapeProperty); set => SetValue(ShapeProperty, value); }

    /// <summary>The names column's width in Layers: the size level's layers list.</summary>
    public double HeadWidth { get => (double)GetValue(HeadWidthProperty); set => SetValue(HeadWidthProperty, value); }

    internal TimelineLayout Layout() => new(_vm.Project, ShapeRows(), ActualWidth, _vm.TimelineZoom, _scroll, _verticalScroll, ActualHeight > 0 ? ActualHeight : double.PositiveInfinity, namesOnRight: Text.Language == "ar",
        videoRow: _videoRow, scaleDuration: _gesture == Gesture.PartEdge ? _pressProject?.OutputDuration : null, shape: Shape, headWidth: HeadWidth);

    /// <summary>The rows its shape shows: Simple's parts and packed chips, a picture's layers (it has no video row), or Advanced's layers.</summary>
    IReadOnlyList<LayerRow> ShapeRows() => Shape switch
    {
        // While chips are dragged (moved or trimmed) the rows stay as they were at the press: no chip jumps row under the pointer.
        TimelineShape.Simple when _gesture is Gesture.Move or Gesture.Edge && _pressProject is { } pressed => _pressPacked ??= Layers.Pack(pressed),
        TimelineShape.Simple => Known().Packed ??= Layers.Pack(_vm.Project),
        TimelineShape.NamesOnly => [.. _vm.Rows.Where(r => !r.IsVideo)],
        _ => _pressRows ?? _vm.Rows, // held while a bar or a track is dragged
    };

    /// <summary>What is worked out once per edit (an edit is a new record each change): its items by id, Simple's packed rows.</summary>
    sealed class EditFacts(EditProject project)
    {
        public readonly EditProject Project = project;
        public readonly Dictionary<Guid, EditItem> Items = project.Items.DistinctBy(i => i.Id).ToDictionary(i => i.Id);
        public IReadOnlyList<LayerRow>? Packed;
    }

    EditFacts? _facts;

    /// <summary>Simple's rows as packed at the press, kept while that press drags.</summary>
    IReadOnlyList<LayerRow>? _pressPacked;

    EditFacts Known() => _facts is { } facts && ReferenceEquals(facts.Project, _vm.Project) ? facts : _facts = new EditFacts(_vm.Project);

    /// <summary>Its rows' height, at most the room given: the editor's panel row sets the height (more layers than fit scroll).</summary>
    protected override Size MeasureOverride(Size available)
    {
        double content = _rowsHeight = new TimelineLayout(_vm.Project, ShapeRows(), 600, shape: Shape, headWidth: HeadWidth).FitHeight;
        return new(double.IsInfinity(available.Width) ? 600 : available.Width, Math.Min(available.Height, content));
    }

    /// <summary>The rows' height with the video row at its own (the last measure), and the video row's height in the room given.</summary>
    double _rowsHeight, _videoRow = TimelineLayout.VideoRowHeight;

    internal double VideoRow => _videoRow;

    protected override Size ArrangeOverride(Size final)
    {
        _videoRow = EditorLayout.VideoRow(final.Height, _rowsHeight);
        return final;
    }

    /// <summary>Zoomed in, the playhead stays on screen while it moves.</summary>
    void Follow()
    {
        var layout = Layout();
        double scroll = TimelineLayout.ScrollToShow(layout, _vm.PlayheadOutput);
        if (Math.Abs(scroll - _scroll) > 0.5)
            _scroll = scroll;
    }

    // ---------------------------------------------------------------- drawing

    /// <summary>How many times the timeline was drawn (tests: moving the playhead does not draw it again).</summary>
    internal int Renders { get; private set; }

    double _laneLeft, _laneRight;

    protected override void OnRender(DrawingContext dc)
    {
        Renders++;
        var p = _vm.Project;
        var layout = Layout();
        (_laneLeft, _laneRight) = (layout.LaneLeft, layout.LaneRight);
        double width = ActualWidth, height = ActualHeight;
        bool namesOnly = Shape == TimelineShape.NamesOnly;
        if (width <= 0 || (p.OutputDuration <= 0 && !namesOnly))
        {
            _headLayer.Opacity = 0;
            _headHeight = -1;
            return;
        }
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, width, height)); // the whole area takes clicks
        var rows = layout.Rows;

        // Layer lines and names, under the ruler (they scroll up and down); Simple has neither.
        dc.PushClip(new RectangleGeometry(new Rect(0, layout.RowsTop, width, Math.Max(0, height - layout.RowsTop))));
        for (int i = 0; i < rows.Count && layout.HeadWidth > 0; i++)
        {
            double top = layout.RowTop(i), h = layout.RowHeightOf(i);
            if (top + h < layout.RowsTop || top > height)
                continue;
            dc.DrawLine(_rowLine, new Point(0, top + h), new Point(width, top + h));
            DrawHead(dc, rows[i], new Rect(layout.NamesLeft, top, layout.HeadWidth, h), layout.NamesOnRight);
        }
        DrawDrop(dc, layout, names: true);
        dc.Pop();
        if (namesOnly)
        {
            // A picture: its layers' names alone, no time.
            if (layout.VerticalThumb() is { } list)
                dc.DrawRoundedRectangle(_tick.Brush, null, list, 3, 3);
            _headLayer.Opacity = 0;
            _headHeight = -1;
            return;
        }
        dc.DrawLine(_rowLine, new Point(0, TimelineLayout.RulerHeight), new Point(width, TimelineLayout.RulerHeight));
        if (layout.HeadWidth > 0)
        {
            double namesEdge = layout.NamesOnRight ? layout.NamesLeft : layout.HeadWidth;
            dc.DrawLine(_rowLine, new Point(namesEdge, 0), new Point(namesEdge, height));
        }

        // Everything beside the names is clipped to the lane (zoomed in, it runs past both sides).
        double laneWidth = Math.Max(0, _laneRight - _laneLeft);
        dc.PushClip(new RectangleGeometry(new Rect(_laneLeft, 0, laneWidth, height)));
        DrawRuler(dc, layout);
        dc.PushClip(new RectangleGeometry(new Rect(_laneLeft, TimelineLayout.RulerHeight, laneWidth, Math.Max(0, height - TimelineLayout.RulerHeight))));
        var parts = layout.PartBoxes();
        if (_frames == null && p.Duration > 0 && !_vm.IsPicture)
        {
            _frames = new TimelineFrames(p.Source, _vm.SourceFps, FramesArrived);
            LoadMix();
        }
        _wantedFrames.Clear();
        for (int i = 0; i < parts.Count; i++)
            DrawPart(dc, parts[i], p.Kept[i], _vm.IsPartChosen(i), i);
        if (_frames != null && _wantedFrames.Count > 0)
        {
            double middle = p.ToSource(layout.OutputAt((_laneLeft + _laneRight) / 2)) ?? 0;
            _frames.Want(_wantedFrames, (long)Math.Round(middle / EditorViewModel.FrameStep(_vm.SourceFps)));
        }
        // Where one part ends and the next begins: a cut mark through the gap, so the parts are told apart at a glance.
        double partsTop = layout.RowTop(layout.VideoIndex), partsBottom = partsTop + layout.RowHeightOf(layout.VideoIndex);
        for (int i = 1; i < parts.Count; i++)
        {
            double x = Math.Round(parts[i].Left - TimelineLayout.PartGap / 2) + 0.5;
            if (x < _laneLeft || x > _laneRight)
                continue;
            dc.DrawLine(_cut, new Point(x, partsTop + 2), new Point(x, partsBottom - 2));
            dc.PushTransform(new TranslateTransform(x, partsTop));
            dc.DrawGeometry(_accent, null, CutKnob);
            dc.Pop();
            if (p.Kept[i - 1].Transition != TransitionKind.None || _vm.IsTransitionsMode)
            {
                double middle = (partsTop + partsBottom) / 2;
                dc.PushTransform(new RotateTransform(45, x, middle));
                dc.DrawRectangle(p.Kept[i - 1].Transition != TransitionKind.None ? _accent : Brushes.Black, _chosen, new Rect(x - 7, middle - 7, 14, 14));
                dc.Pop();
            }
        }
        // The rows that scroll: under the ruler, in Simple under its parts (which stay put) and no lower than its view.
        dc.PushClip(new RectangleGeometry(new Rect(_laneLeft, layout.ScrollTop, laneWidth, Math.Max(0, Math.Min(height, layout.ViewHeight) - layout.ScrollTop))));
        bool simple = Shape == TimelineShape.Simple;
        for (int row = 0; row < rows.Count; row++) // the video's row has no track or bars: its parts were drawn first
        {
            if (rows[row].Track >= 0)
                DrawTrack(dc, layout, row, rows[row].Track);
            // A hidden, muted or locked track's bars are drawn dimmed.
            bool dim = _vm.TrackOf(rows[row]) is { Hidden: true } or { Muted: true } or { Locked: true };
            if (dim)
                dc.PushOpacity(0.4);
            foreach (var (bar, box) in layout.Bars(row))
                DrawBar(dc, layout, bar.Item, box, simple ? layout.UnitOf(bar.Item).All(_vm.IsChosen) : _vm.IsChosen(bar.Item));
            if (dim)
                dc.Pop();
        }
        DrawKeys(dc, layout);
        DrawFades(dc, layout);
        DrawDrop(dc, layout, names: false);
        dc.Pop();

        if (_box is { } choosing)
            dc.DrawRectangle(_boxFill, _boxEdge, choosing);

        dc.Pop();
        dc.Pop();
        if (layout.VerticalThumb() is { } thumb)
            dc.DrawRoundedRectangle(_tick.Brush, null, thumb, 3, 3);
        if (layout.HorizontalThumb() is { } side)
            dc.DrawRoundedRectangle(_tick.Brush, null, side, 2.5, 2.5);
        ShowFlags(layout);
        PlaceHead(layout, width, height);
    }

    /// <summary>The playhead layer: clipped to the lane, drawn again only when the height changes, moved to the playhead.</summary>
    void PlaceHead(TimelineLayout layout, double width, double height)
    {
        var lane = new Rect(layout.LaneLeft, 0, Math.Max(0, layout.LaneRight - layout.LaneLeft), height);
        if (lane != _headLane)
        {
            _headLane = lane;
            var clip = new RectangleGeometry(lane);
            clip.Freeze();
            _headLayer.Clip = clip;
        }
        if (height != _headHeight)
        {
            _headHeight = height;
            using var dc = _head.RenderOpen();
            dc.DrawLine(_playhead, new Point(0, 4), new Point(0, height));
        }
        _headLayer.Opacity = 1;
        MoveHead(layout);
    }

    void MoveHead(TimelineLayout layout)
    {
        double x = layout.XOf(_vm.PlayheadOutput);
        _headAt.X = x;
        ShowTake(layout);
        long tenths = (long)(_vm.PlayheadOutput * 10);
        if (tenths != _headTimeShown)
        {
            _headTimeShown = tenths;
            var words = Formatted(TimeText.Clock(_vm.PlayheadOutput, tenths: true), _mono, 11, _onAccent);
            _headTimeWidth = Math.Ceiling(words.Width) + 12;
            using var dc = _headTime.RenderOpen();
            dc.DrawRoundedRectangle(_fill, null, new Rect(0, 1, _headTimeWidth, 17), 8.5, 8.5);
            dc.DrawText(words, new Point(6, 1 + (17 - words.Height) / 2));
        }
        // On the line, and whole at the ends of the row.
        _headTimeAt.X = Math.Clamp(x - _headTimeWidth / 2, layout.LaneLeft, Math.Max(layout.LaneLeft, layout.LaneRight - _headTimeWidth));
        _headTime.Opacity = x >= layout.LaneLeft && x <= layout.LaneRight ? 1 : 0;
        PlaceFlagMark(layout);
        HideRulerTimeUnderHead();
    }

    /// <summary>The ruler's times as last drawn, and those hidden under the playhead's time (bits, in that order).</summary>
    readonly List<Rect> _rulerLabels = [];
    long _masked = -1;
    /// <summary>The backdrop's colour over a ruler time the playhead's time half covers (else a stray "0:" shows beside it).</summary>
    readonly DrawingVisual _rulerMask = new();

    internal IReadOnlyList<Rect> RulerLabels => _rulerLabels;
    internal long HiddenRulerLabels => _masked;
    internal Rect HeadTimeBox => new(_headTimeAt.X, 1, _headTimeWidth, 17);

    /// <summary>A ruler time the playhead's time touches hides whole; drawn again only when which ones changes (the times are ≥ 70 px apart).</summary>
    void HideRulerTimeUnderHead()
    {
        long hidden = 0;
        int count = Math.Min(_rulerLabels.Count, 64); // 64 times 70 px: wider than any screen
        var bubble = HeadTimeBox;
        if (_headTime.Opacity > 0)
            for (int i = 0; i < count; i++)
                if (_rulerLabels[i].IntersectsWith(bubble))
                    hidden |= 1L << i;
        if (hidden == _masked)
            return;
        _masked = hidden;
        using var dc = _rulerMask.RenderOpen();
        for (int i = 0; i < count; i++)
            if ((hidden & 1L << i) != 0)
            {
                var box = Grown(_rulerLabels[i], 1);
                dc.DrawRectangle(_panel, null, box);
                // Only the time goes: the ticks it covered are drawn again over the mask.
                foreach (var (x, top) in _rulerTicks)
                    if (x >= box.Left && x <= box.Right)
                        dc.DrawLine(_tick, new Point(x, top), new Point(x, TimelineLayout.RulerHeight));
            }
    }

    /// <summary>The ruler's ticks as last drawn (where, and from what height), for the mask to draw again.</summary>
    readonly List<(double X, double Top)> _rulerTicks = [];

    /// <summary>The tracks' peaks, read once in the background when the video is first opened.</summary>
    readonly Dictionary<int, float[]> _peaks = [];
    bool _peaksAsked;
    readonly CancellationTokenSource _peaksStop = new();

    void LoadPeaks()
    {
        if (_peaksAsked)
            return;
        _peaksAsked = true;
        string source = _vm.Project.Source;
        double duration = _vm.Project.Duration;
        var streams = _vm.Layout.PartitionTracks.ToList();
        var stop = _peaksStop.Token;
        Task.Run(() =>
        {
            for (int j = 0; j < streams.Count; j++)
            {
                try
                {
                    int track = j;
                    var peaks = WavePeaks.Read(source, ClipTranscoder.AudioStreamIndex(source, streams[j]), duration, stop);
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (!string.Equals(source, _vm.Project.Source, StringComparison.OrdinalIgnoreCase))
                            return; // joined or undone meanwhile: another file's sound (as LoadMix)
                        _peaks[track] = peaks;
                        InvalidateVisual();
                    });
                }
                catch (Exception e) when (e is ShareException or IOException or InvalidOperationException or OperationCanceledException)
                {
                    // No waveform for it: the row shows plain.
                }
                catch (Exception e)
                {
                    // The next tracks still get theirs.
                    Engine.ObsLog.Warn($"editor: track {j} wave not read: {e.GetType().Name}: {e.Message}");
                }
            }
        }, stop);
    }

    /// <summary>The clip's whole sound (its mix, or its only track), shown under the video row's pictures.</summary>
    float[]? _mix;

    internal float[]? MixPeaks
    {
        get => _mix;
        set
        {
            _mix = value;
            InvalidateVisual();
        }
    }

    /// <summary>The last few clips' sound, by path, size and time written: reopening one in this run shows it at once.</summary>
    static readonly List<(string Key, float[] Peaks)> MixCache = [];

    /// <summary>Reads the clip's whole sound once, in the background at below-normal priority.</summary>
    void LoadMix()
    {
        if (!_vm.HasSound || _vm.IsPicture || _mix != null)
            return;
        string source = _vm.Project.Source;
        double duration = _vm.Project.Duration;
        string key;
        try
        {
            var file = new FileInfo(source);
            key = $"{source}|{file.Length}|{file.LastWriteTimeUtc.Ticks}";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return; // gone: no wave
        }
        if (MixCache.FindIndex(c => c.Key == key) is var known and >= 0)
        {
            MixPeaks = MixCache[known].Peaks;
            return;
        }
        var stop = _peaksStop.Token;
        new Thread(() =>
        {
            try
            {
                var peaks = WavePeaks.Read(source, ClipTranscoder.AudioStreamIndex(source, 0), duration, stop);
                Dispatcher.BeginInvoke(() =>
                {
                    MixCache.RemoveAll(c => c.Key == key);
                    MixCache.Add((key, peaks));
                    if (MixCache.Count > 8)
                        MixCache.RemoveAt(0);
                    if (string.Equals(source, _vm.Project.Source, StringComparison.OrdinalIgnoreCase))
                        MixPeaks = peaks;
                });
            }
            catch (Exception e) when (e is ShareException or IOException or InvalidOperationException or OperationCanceledException)
            {
                // No wave: the pictures show alone.
            }
            catch (Exception e)
            {
                // Anything else thrown on this raw thread would end the app: a missing wave is not worth that.
                Engine.ObsLog.Warn($"editor: clip sound wave not read: {e.GetType().Name}: {e.Message}");
            }
        }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Timeline sound" }.Start();
    }

    /// <summary>The source moment at <paramref name="x"/> in a part's box (a backwards part runs from its end).</summary>
    internal static double SourceAt(ClipSpan part, Rect box, double x)
    {
        double share = Math.Clamp((x - box.Left) / Math.Max(1, box.Width), 0, 1);
        return part.Reversed ? part.End - share * part.Length : part.Start + share * part.Length;
    }

    /// <summary>The height of the sound's band along the video row's bottom.</summary>
    const double MixBand = 12;

    static readonly Pen Wave = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(0x90, 0xFF, 0xFF, 0xFF))), 1));

    /// <summary>A sound track under the video: each of its pieces in each kept part, with its waveform; a muted piece hatched.</summary>
    void DrawTrack(DrawingContext dc, TimelineLayout layout, int row, int track)
    {
        double top = layout.RowTop(row) + TimelineLayout.RowPad, height = layout.RowHeightOf(row) - 2 * TimelineLayout.RowPad;
        if (top + height < TimelineLayout.RulerHeight || top > ActualHeight)
            return;
        var p = _vm.Project;
        var boxes = layout.PartBoxes();
        _peaks.TryGetValue(track, out var peaks);
        for (int i = 0; i < boxes.Count; i++)
        {
            var part = p.Kept[i];
            double scale = part.Length / Math.Max(1, boxes[i].Width);
            double x = boxes[i].Left;
            while (x < boxes[i].Right)
            {
                double source = part.Start + (x - boxes[i].Left) * scale;
                var piece = p.TrackPiece(track, source);
                double right = Math.Min(boxes[i].Right, boxes[i].Left + (piece.End - part.Start) / scale);
                if (right <= x)
                    right = boxes[i].Right;
                var box = new Rect(x, top, Math.Max(1, right - x - (right < boxes[i].Right ? 2 : 0)), height);
                bool muted = p.TrackLevelAt(track, source) <= 0 || _vm.TrackMuted(track);
                bool chosen = _vm.ChosenTrack == track && _vm.ChosenPiece == piece;
                dc.DrawRoundedRectangle(chosen ? _trackPieceChosen : PaintOf(SoundColour).Fill, chosen ? _chosen : null, box, 3, 3);
                if (muted)
                {
                    dc.PushClip(new RectangleGeometry(box, 3, 3));
                    for (double h = box.Left - height; h < box.Right; h += 6)
                        dc.DrawLine(_stripe, new Point(h, box.Bottom), new Point(h + height, box.Top));
                    dc.Pop();
                }
                else if (peaks != null && box.Right > _laneLeft && box.Left < _laneRight)
                {
                    DrawWave(dc, peaks, box.Left, box.Right, top + height / 2, height / 2 - 1, w => part.Start + (w - boxes[i].Left) * scale);
                }
                x = right;
            }
        }
    }

    /// <summary>A row's label colour: its kind's (a set of captions by its first), the video's blue.</summary>
    Color RowColour(LayerRow row) =>
        row.Items.Count > 0 && Known().Items.TryGetValue(row.Items[0], out var item) ? KindColour(item) : VideoColour;

    /// <summary>A Phosphor icon <paramref name="size"/> square from <paramref name="at"/>; <paramref name="mirrored"/>: turned round.</summary>
    static void DrawIcon(DrawingContext dc, string name, Brush brush, Point at, double size, bool mirrored = false)
    {
        double scale = size / 256; // a Phosphor icon is drawn in a 256 square
        dc.PushTransform(new MatrixTransform(mirrored ? -scale : scale, 0, 0, scale, mirrored ? at.X + size : at.X, at.Y));
        dc.DrawGeometry(brush, null, Phosphor.Regular(name));
        dc.Pop();
    }

    /// <summary>
    /// Words on one line in <paramref name="room"/>, centred up and down and cut with an ellipsis when too long. Each reads in
    /// its own direction (Arabic right to left, its ellipsis at its left end), against the room's left side or, with
    /// <paramref name="hugRight"/>, its right one.
    /// </summary>
    void DrawWords(DrawingContext dc, string text, Typeface face, double size, Brush brush, Rect room, bool hugRight)
    {
        if (room.Width >= 1 && text.Length > 0)
            DrawLine(dc, Line(text, face, size, brush, room.Width, hugRight), room);
    }

    /// <summary>The words set as <see cref="DrawWords"/> draws them, <paramref name="width"/> wide at most (measured before they are drawn).</summary>
    FormattedText Line(string text, Typeface face, double size, Brush brush, double width, bool hugRight)
    {
        var words = Formatted(text, face, size, brush);
        bool rightToLeft = ReadsRightToLeft(text);
        words.FlowDirection = rightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        words.MaxTextWidth = Math.Max(1, width);
        words.MaxLineCount = 1;
        words.Trimming = TextTrimming.CharacterEllipsis;
        // Alignment is by reading direction: Left is the words' own start side.
        words.TextAlignment = hugRight == rightToLeft ? TextAlignment.Left : TextAlignment.Right;
        return words;
    }

    static void DrawLine(DrawingContext dc, FormattedText words, Rect room) => dc.DrawText(words, new Point(room.Left, room.Top + (room.Height - words.Height) / 2));

    /// <summary>Ticks with times, as far apart as the zoom allows (at least 100 px between labels).</summary>
    void DrawRuler(DrawingContext dc, TimelineLayout layout)
    {
        double duration = _vm.Project.OutputDuration;
        double perSecond = layout.ContentWidth / duration;
        double step = TimelineLayout.RulerStep(perSecond);
        double first = Math.Floor(layout.OutputAt(layout.LaneLeft) / step) * step;
        double frame = EditorViewModel.FrameStep(_vm.SourceFps);
        _rulerTicks.Clear();
        void Tick(double x, double high)
        {
            dc.DrawLine(_tick, new Point(x, TimelineLayout.RulerHeight - high), new Point(x, TimelineLayout.RulerHeight));
            _rulerTicks.Add((x, TimelineLayout.RulerHeight - high));
        }
        if (perSecond * frame >= 6)
        {
            // Close enough to tell frames apart: a short tick for each, across the lane only.
            for (double t = Math.Floor(layout.OutputAt(layout.LaneLeft) / frame) * frame; t <= duration + 1e-9; t += frame)
            {
                double x = layout.XOf(t);
                if (x > layout.LaneRight)
                    break;
                Tick(x, 3);
            }
        }
        _rulerLabels.Clear();
        _masked = -1; // the times moved: what lies under the playhead's time is worked out again
        for (double t = first; t <= duration + 1e-9; t += step)
        {
            double x = layout.XOf(t);
            if (x > layout.LaneRight)
                break;
            Tick(x, 5);
            var label = Formatted(RulerTime(t, step), _mono, 12, _text2);
            if (x + 3 + label.Width <= layout.LaneRight)
            {
                dc.DrawText(label, new Point(x + 3, 3));
                _rulerLabels.Add(new Rect(x + 3, 3, label.Width, label.Height));
            }
        }
    }

    /// <summary>A tick's time as the ruler writes it: the summed steps fall a hair short (8 × 0.2 = 1.5999…), which tenths would cut to 1.5.</summary>
    internal static string RulerTime(double t, double step) => TimeText.Clock(Math.Round(t, 3), step < 1);

    /// <summary>The small triangle over a cut, its tip on the Video row's top edge.</summary>
    static readonly Geometry CutKnob = Freeze(Geometry.Parse("M -4,-5 L 4,-5 L 0,0 Z"));

    void DrawPart(DrawingContext dc, Rect box, ClipSpan part, bool chosen, int index)
    {
        if (box.Right < _laneLeft || box.Left > _laneRight)
            return;
        double radius = Shape == TimelineShape.Simple ? ChipRadius : Radius; // Simple's parts are cards
        dc.PushClip(new RectangleGeometry(box, radius, radius));
        dc.DrawRectangle(_surface, null, box);
        if (_frames != null)
        {
            // Pictures side by side at the strip's height, each its own place's (the nearest one read while it loads).
            double frameWidth = box.Height * 16 / 9;
            double slotSeconds = frameWidth * part.Length / Math.Max(1, box.Width);
            double from = Math.Max(box.Left, _laneLeft - frameWidth);
            from = box.Left + Math.Floor((from - box.Left) / frameWidth) * frameWidth;
            for (double x = from; x < Math.Min(box.Right, _laneRight); x += frameWidth)
            {
                var key = TimelineFrames.KeyFor(SourceAt(part, box, x + frameWidth / 2), slotSeconds, _vm.SourceFps);
                _wantedFrames.Add(key);
                if (_frames.Get(key.Key) is { } picture)
                    dc.DrawImage(picture, new Rect(x, box.Top, frameWidth, box.Height));
            }
        }
        if (_mix is { } mix && part.Hold <= 0)
        {
            // Its sound under its pictures, in a dark band along the bottom (a still part has none).
            var band = new Rect(box.Left, box.Bottom - MixBand, box.Width, MixBand);
            dc.DrawRectangle(BadgeFill, null, band);
            DrawWave(dc, mix, box.Left, box.Right, band.Top + MixBand / 2, MixBand / 2 - 1, x => SourceAt(part, box, x));
        }
        // Chosen (or the whole clip under Simple's open sheet), a rose tint over its pictures: what an edit goes to shows at a glance.
        bool shown = chosen || _vm.WholeClipShown;
        if (shown)
            dc.DrawRectangle(_pictureTint, null, box);
        // Chosen, its ends are handles to drag (the share panel's trim look, rounded by the box's own corners).
        double handle = chosen ? Math.Min(TimelineLayout.PartEdgePx, box.Width / 2) : 0;
        if (chosen)
            foreach (double x in new[] { box.Left, box.Right - handle })
            {
                dc.DrawRectangle(_fill, null, new Rect(x, box.Top, handle, box.Height));
                dc.DrawRectangle(_onAccent, null, new Rect(x + handle / 2 - 1, box.Top + Math.Max(0, (box.Height - 16) / 2), 2, Math.Min(16, box.Height)));
            }
        // Its number when the clip is in parts, then what is special about it: its speed on the left, its sound on the right.
        double y = box.Top + Math.Max(0, (box.Height - BadgeHeight) / 2), left = box.Left + 4 + handle;
        if (_vm.Project.Kept.Count > 1)
            left += Badge(dc, (index + 1).ToString(CultureInfo.InvariantCulture), null, new Point(left, y), alignRight: false) + 4;
        if (Math.Abs(part.Speed - 1) > 1e-9)
            left += Badge(dc, part.Speed.ToString("0.##", CultureInfo.InvariantCulture) + "×", null, new Point(left, y), alignRight: false) + 4;
        if (part.Look is { } own) // a colour look of its own
            left += Badge(dc, Text.Get($"editor.look.{own.ToString().ToLowerInvariant()}"), "palette", new Point(left, y), alignRight: false) + 4;
        double right = box.Right - 4 - handle;
        if (_vm.HasSound)
        {
            // Each of its own tracks set apart from the clip's (a one-track clip: its whole sound), the first leftmost.
            var tracks = _vm.PartTracks;
            for (int j = tracks.Count - 1; j >= 0; j--)
                if (Math.Abs(part.Levels[j] - 1) > 1e-9)
                    right -= Badge(dc, EditorViewModel.Percent(part.Levels[j]), tracks[j].Icon, new Point(right, y), alignRight: true) + 4;
        }
        dc.Pop();
        dc.DrawRoundedRectangle(null, shown ? _chosenPart : _partEdge, box, radius, radius);
    }

    static readonly Brush BadgeFill = Freeze(new SolidColorBrush(Color.FromArgb(0xB0, 0, 0, 0)));

    /// <summary>Badge words shaped once (numbers, speeds, looks, levels: a handful), drawn again on every redraw.</summary>
    readonly Dictionary<string, FormattedText> _badgeWords = [];

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        _badgeWords.Clear();
        base.OnDpiChanged(oldDpi, newDpi);
    }
    const double BadgeHeight = 16;

    /// <summary>A small dark label on a part, with a Phosphor icon before its words; returns its width.</summary>
    double Badge(DrawingContext dc, string text, string? icon, Point at, bool alignRight)
    {
        const double iconSize = 11;
        if (!_badgeWords.TryGetValue(text, out var words)) // a number (a part's, a speed, a level) in the mono font, a look's name in words
            _badgeWords[text] = words = Formatted(text, text.Length > 0 && char.IsDigit(text[0]) ? _mono : _font, 11, Brushes.White);
        double w = words.Width + 10 + (icon == null ? 0 : iconSize + 3), h = BadgeHeight;
        double x = alignRight ? at.X - w : at.X;
        dc.DrawRoundedRectangle(BadgeFill, null, new Rect(x, at.Y, w, h), 4, 4);
        double tx = x + 5;
        if (icon != null)
        {
            DrawIcon(dc, icon, Brushes.White, new Point(tx, at.Y + (h - iconSize) / 2), iconSize);
            tx += iconSize + 3;
        }
        dc.DrawText(words, new Point(tx, at.Y + (h - words.Height) / 2));
        return w;
    }

    /// <summary>
    /// An item's bar (in Simple, its chip): its kind's colour mixed into the panel with a 55 % edge of it inside, its kind's
    /// icon and its name cut inside it; chosen, a white ring with white grips at its ends.
    /// </summary>
    internal void DrawBar(DrawingContext dc, TimelineLayout layout, EditItem item, Rect box, bool chosen)
    {
        if (box.Right < _laneLeft || box.Left > _laneRight)
            return;
        bool chip = Shape == TimelineShape.Simple, set = chip && item is TextItem { Group: not null };
        double radius = chip ? ChipRadius : BarRadius;
        var paint = PaintOf(KindColour(item));
        dc.DrawRoundedRectangle(paint.Fill, null, box, radius, radius);
        dc.DrawRoundedRectangle(null, paint.Edge, Grown(box, -0.5), radius - 0.5, radius - 0.5);
        if (chosen)
            dc.DrawRoundedRectangle(null, ChosenRing, Grown(box, 1.5), radius + 1.5, radius + 1.5);
        dc.PushClip(new RectangleGeometry(box, radius, radius));
        if (IsStriped(item))
            for (double x = box.Left - box.Height; x < box.Right; x += 6)
                dc.DrawLine(_stripe, new Point(x, box.Bottom), new Point(x + box.Height, box.Top)); // blur: hatched, "hidden here"
        double left = box.Left + Grip + (chip ? 5 : 2), size = Math.Min(IconSize, box.Height - 2);
        bool icon = box.Width >= 16 && box.Height >= 9;
        double named = icon ? left + size + 5 : left; // where the name starts
        // The same name as its layer's row and the properties' header (Layers.Build): one item, one name.
        string label = item switch
        {
            TextItem when set => Text.Get("editor.layer.captions"), // the chip is the whole set
            TextItem t => t.Text,
            StrokeItem => Text.Get("editor.layer.drawing"),
            SoundItem s => Layers.NameOf(s),
            ImageItem or VideoItem => Layers.NameOf(item),
            ShapeItem s => Text.Get(Layers.ShapeKey(s.Kind)),
            EffectItem fx => Text.Get(EditorViewModel.EffectKey(fx.Kind)),
            _ => Text.Get("editor.page.blur"),
        };
        var mark = AdvancedMark(item, box); // the name ends before it
        var words = new Rect(named, box.Top, Math.Max(0, (mark?.Left - 2 ?? box.Right - Grip) - named - 2), box.Height);
        // The name set once: measured for the wave, then drawn.
        var name = words.Width + Grip + 2 >= 14 && box.Height >= 13 && label.Length > 0 ? Line(label, _font, 12, _text, words.Width, hugRight: false) : null;
        if (item is SoundItem sound) // its wave after the icon and the name (the name always starts at the bar's left), never under them
        {
            DrawSoundWave(dc, layout, sound, box, name != null ? named + Math.Min(name.WidthIncludingTrailingWhitespace, words.Width) + 6 : named);
            DrawFadeSlopes(dc, layout, sound, box);
        }
        if (chosen && !set) // grips where it trims: a chip of many captions only moves
            foreach (double x in new[] { box.Left, box.Right - Grip })
                dc.DrawRectangle(Brushes.White, null, new Rect(x, box.Top, Grip, box.Height));
        if (icon)
            DrawIcon(dc, set ? "closed-captioning" : BarGlyph(item), paint.Ink, new Point(left, box.Top + (box.Height - size) / 2), size);
        if (name != null)
            DrawLine(dc, name, words);
        if (mark is { } edited)
        {
            dc.DrawRoundedRectangle(BadgeFill, null, edited, 4, 4);
            DrawIcon(dc, "stack", Brushes.White, new Point(edited.Left + (edited.Width - MarkIcon) / 2, edited.Top + (edited.Height - MarkIcon) / 2), MarkIcon); // Advanced's own icon
        }
        dc.Pop();
    }

    /// <summary>The width of a chosen bar's white grips at its ends.</summary>
    const double Grip = 3;
    const double MarkWidth = 18, MarkIcon = 11;

    /// <summary>
    /// What only Advanced sets or makes (spec 5.9): keys, a blend, a mask, a removed colour, an effect, a video over the
    /// picture. In Simple it is a chip like any other, moved, trimmed and deleted there, with its settings kept.
    /// </summary>
    internal static bool EditedInAdvanced(EditItem item) =>
        item.Keys.Count > 0 || item.Blend != Blend.Normal || item is EffectItem or VideoItem || LayerLook.Of(item) is not (null, MaskKind.None, _);

    /// <summary>Where a Simple chip wears its "edited in Advanced" mark, at its end (null: nothing to mark, not a chip, or a chip too short for it).</summary>
    internal Rect? AdvancedMark(EditItem item, Rect box) =>
        Shape == TimelineShape.Simple && box.Width >= 64 && box.Height >= BadgeHeight && EditedInAdvanced(item)
            ? new Rect(box.Right - Grip - 2 - MarkWidth, box.Top + (box.Height - BadgeHeight) / 2, MarkWidth, BadgeHeight) : null;

    /// <summary>The mouse on such a chip: what its mark means (null: any other place).</summary>
    string? MarkTip(TimelineLayout layout, Point at) =>
        Shape == TimelineShape.Simple && layout.BarAt(at) is { } hit && EditedInAdvanced(hit.Bar.Item) ? Text.Get("editor.editedInAdvanced") : null;

    readonly Dictionary<string, float[]?> _soundPeaks = [];

    /// <summary>Each added sound's peaks, once read (null: being read, or none); tests set them.</summary>
    internal Dictionary<string, float[]?> SoundPeaks => _soundPeaks;

    /// <summary>An added sound's shape on its bar from <paramref name="from"/> (after its name), read once per file.</summary>
    void DrawSoundWave(DrawingContext dc, TimelineLayout layout, SoundItem sound, Rect box, double from)
    {
        if (!_soundPeaks.TryGetValue(sound.File, out var peaks))
        {
            _soundPeaks[sound.File] = null;
            string file = sound.File, path = KairosSounds.Resolve(file);
            Task.Run(() =>
            {
                try
                {
                    var read = WavePeaks.Read(path, ClipTranscoder.AudioStreamIndex(path, 0), ClipTranscoder.SoundSeconds(path), _peaksStop.Token);
                    Dispatcher.BeginInvoke(() =>
                    {
                        _soundPeaks[file] = read;
                        InvalidateVisual();
                    });
                }
                catch (Exception e) when (e is ShareException or IOException or InvalidOperationException or OperationCanceledException)
                {
                    // The bar shows plain.
                }
            });
            return;
        }
        if (peaks == null)
            return;
        DrawWave(dc, peaks, Math.Max(box.Left, from), box.Right, box.Top + box.Height / 2, box.Height / 2 - 1,
            x => sound.From + layout.OutputAt(x) - sound.Start); // a sound is on the edit's time
    }

    /// <summary>
    /// A waveform from <paramref name="from"/> to <paramref name="to"/> (only what the lane shows), one line each 2 px around
    /// <paramref name="middle"/>: the peak at the time <paramref name="secondsAt"/> gives that column, <paramref name="half"/> high at full scale.
    /// </summary>
    void DrawWave(DrawingContext dc, float[] peaks, double from, double to, double middle, double half, Func<double, double> secondsAt)
    {
        var wave = new StreamGeometry();
        using (var g = wave.Open())
        {
            for (double x = Math.Max(from, _laneLeft); x < Math.Min(to, _laneRight); x += 2)
            {
                int bucket = (int)(secondsAt(x) * WavePeaks.PerSecond);
                double a = bucket >= 0 && bucket < peaks.Length ? Math.Max(0.5, peaks[bucket] * half) : 0.5;
                g.BeginFigure(new Point(x, middle - a), false, false);
                g.LineTo(new Point(x, middle + a), true, false);
            }
        }
        wave.Freeze();
        dc.DrawGeometry(null, Wave, wave);
    }

    static Rect Grown(Rect r, double by)
    {
        r.Inflate(by, by);
        return r;
    }

    static readonly Pen ChosenRing = Freeze(new Pen(Brushes.White, 1.5));

    /// <summary>Words read right to left when their first letter is Arabic (Unicode's rule for a paragraph's direction).</summary>
    static bool ReadsRightToLeft(string s)
    {
        foreach (char c in s)
        {
            if (c is >= '\u0600' and <= '\u06FF')
                return true;
            if (char.IsLetter(c))
                return false;
        }
        return false;
    }

    /// <summary>The kind palette (label bars, bar tints, chips): what kind of thing an item is, whatever its own colour.</summary>
    internal static Color KindColour(EditItem item) => item switch
    {
        TextItem { Group: not null } or ShapeItem => VioletColour, // captions and shapes
        TextItem => Color.FromRgb(0xF4, 0x8B, 0xA4),
        StrokeItem or EffectItem => LineColour, // drawings and effects share the amber (the approved mockup's effects row)
        ImageItem or VideoItem => Color.FromRgb(0x6F, 0xD3, 0xC1), // what is put over the picture
        SoundItem => SoundColour,
        _ => BlurColour,
    };

    internal static readonly Color VideoColour = Color.FromRgb(0x84, 0xB4, 0xF6), SoundColour = Color.FromRgb(0x93, 0xD7, 0x8E),
        VioletColour = Color.FromRgb(0xB7, 0x9C, 0xF2), LineColour = Color.FromRgb(0xF2, 0xB5, 0x6B), BlurColour = Color.FromRgb(0x8F, 0x7F, 0x7C);

    /// <summary>A kind's paint, made once each (seven kinds): its bar's fill, its 55 % edge inside the bar, its own colour for icons and label bars.</summary>
    sealed record KindPaint(Brush Fill, Pen Edge, Brush Ink);

    static readonly ConcurrentDictionary<Color, KindPaint> Paints = new();

    /// <summary>The palette the cached bar colours were mixed into (they depend on Hero).</summary>
    static ThemePalette? _paintsFor;

    static KindPaint PaintOf(Color kind)
    {
        if (!ReferenceEquals(_paintsFor, ThemeColors.Current))
        {
            Paints.Clear();
            _paintsFor = ThemeColors.Current;
        }
        return Paints.GetOrAdd(kind, k => new(Freeze(new SolidColorBrush(Mixed(k))),
            Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(0x8C, k.R, k.G, k.B))), 1)), Freeze(new SolidColorBrush(k))));
    }

    /// <summary>A bar: its kind's colour mixed 34 % into the panel (Theme's Hero), dark enough for its white words.</summary>
    internal static Color BarFill(EditItem item) => Mixed(KindColour(item));

    static Color Mixed(Color kind)
    {
        static byte Mix(byte panel, byte colour) => (byte)Math.Round(panel + (colour - panel) * 0.34);
        var hero = ColourOf("Hero");
        return Color.FromRgb(Mix(hero.R, kind.R), Mix(hero.G, kind.G), Mix(hero.B, kind.B));
    }

    /// <summary>The Phosphor icon on a bar: what kind of thing it is.</summary>
    internal static string BarGlyph(EditItem item) => item switch
    {
        SoundItem => "music-notes",
        TextItem { Group: not null } caption when Engine.Captions.CaptionSource.FromGame(caption.Source) => SoundNames.Glyph(Engine.Audio.TrackRole.Game), // quick to find and remove
        TextItem { Group: not null } => "closed-captioning",
        TextItem => "text-t",
        StrokeItem => "scribble",
        ShapeItem { Kind: ShapeKind.Arrow } => "arrow-up-right",
        ShapeItem { Kind: ShapeKind.Ellipse } => "circle",
        ShapeItem => "square",
        ImageItem => "image",
        VideoItem => "video",
        EffectItem => "sparkle",
        _ => "drop-half",
    };

    /// <summary>Blur boxes are hatched, so they never look like a shape of the same grey.</summary>
    internal static bool IsStriped(EditItem item) => item is BlurItem;

    FormattedText Formatted(string text, Typeface face, double size, Brush brush) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    static T Freeze<T>(T f) where T : Freezable
    {
        f.Freeze();
        return f;
    }

    // ---------------------------------------------------------------- the pointer

    /// <summary>
    /// What a click does here, as the pointer shows it: the arrow on a row's name or a part (choose it), a two-way arrow on
    /// an item's end (drag its time), four arrows on an item (drag it along), a line elsewhere (move the playhead).
    /// </summary>
    internal static Cursor CursorAt(TimelineLayout layout, Point at)
    {
        int row = layout.RowAt(at.Y);
        if (layout.InNames(at.X))
            return Cursors.Arrow; // a row's name (no hand anywhere in Kairos)
        if (row == layout.VideoIndex)
            return layout.PartEdgeAt(at) != null ? Cursors.SizeWE : layout.PartAt(at.X) >= 0 ? Cursors.Arrow : Cursors.IBeam;
        return layout.BarAt(at) switch
        {
            { Edge: true } => Cursors.SizeWE,
            { } => Cursors.SizeAll,
            null => Cursors.IBeam,
        };
    }

    // ---------------------------------------------------------------- gestures

    /// <summary>A double press on a track's name.</summary>
    public event Action? TrackNamePressed;

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        e.Handled = true;
        Press(e.GetPosition(this), e.ClickCount);
    }

    /// <summary>A press of the left button at a point (the second of a double press: <paramref name="clicks"/> 2), with the <paramref name="keys"/> held (null: the keyboard's).</summary>
    internal void Press(Point at, int clicks = 1, ModifierKeys? keys = null)
    {
        var layout = Layout();
        var held = keys ?? Keyboard.Modifiers;
        bool ctrl = (held & ModifierKeys.Control) != 0, shift = (held & ModifierKeys.Shift) != 0;
        int row = layout.RowAt(at.Y);
        bool video = row == layout.VideoIndex, layer = row >= 0 && row < layout.Rows.Count && !video;
        _pressAt = at;
        _moved = false;
        _pressProject = _vm.Project;
        _pressPacked = null;

        // On the thumb itself: beside it the press is the row's (a layer's name, a part's end).
        if (layout.VerticalThumb() is { } thumb && at.X >= thumb.Left - 3 && at.X <= thumb.Right + 3 && at.Y >= thumb.Top - 3 && at.Y <= thumb.Bottom + 3)
        {
            _gesture = Gesture.Thumb;
            _thumbFrom = _verticalScroll;
            CaptureMouse();
            return;
        }
        if (layout.HorizontalThumb() is { } side && at.Y >= side.Top - 3 && at.X >= side.Left && at.X <= side.Right)
        {
            _gesture = Gesture.SideThumb;
            _thumbFrom = _scroll;
            CaptureMouse();
            return;
        }
        // A flag on the ruler: its marker is chosen, the playhead goes to it, and a drag moves it in time.
        if (!ctrl && !shift && FlagAt(layout, at) is { } flag)
        {
            _vm.ChooseMarker(flag);
            (_pressFlag, _gesture) = (flag, Gesture.Flag);
            CaptureMouse();
            return;
        }
        _vm.ClearMarker();
        // A diamond on the chosen bar: its key is chosen, the playhead goes to it, and a drag moves it in time.
        if (!ctrl && !shift && KeyAt(layout, at) is { } mark && _vm.SelectedItem is { } keyed)
        {
            _vm.ChooseKey(mark.At);
            (_pressKey, _gesture) = ((keyed, mark.At), Gesture.Key);
            CaptureMouse();
            return;
        }
        // A dot on the chosen sound: a drag sets where its fade in ends or its fade out starts.
        if (!ctrl && !shift && FadeAt(layout, at) is { } fade)
        {
            (_pressFade, _gesture) = (fade, Gesture.Fade);
            CaptureMouse();
            InvalidateVisual();
            return;
        }
        _vm.ClearKey();
        if (layout.InNames(at.X))
        {
            if (row >= 0 && row < layout.Rows.Count)
            {
                var pressed = layout.Rows[row];
                if (_vm.TrackOf(pressed) is { } track)
                {
                    PressTrackHead(layout, row, track, at, clicks, ctrl || shift);
                    return;
                }
                if (clicks == 2 && pressed.Track >= 0)
                {
                    _vm.SelectLayer(pressed);
                    TrackNamePressed?.Invoke();
                    return;
                }
                if (pressed.IsVideo && _vm.HasSeparateTracks && (layout.NamesOnRight ? layout.NamesLeft + layout.HeadWidth - at.X : at.X - layout.NamesLeft) < IconAt)
                    _vm.VideoOpen = !_vm.VideoOpen;
                else
                    _vm.SelectLayer(pressed, add: ctrl || shift); // Ctrl: the layer joins what is chosen
            }
            return;
        }
        if (video && (_vm.IsTransitionsMode || _vm.Project.Kept.Any(k => k.Transition != TransitionKind.None)))
        {
            var boxes = layout.PartBoxes();
            for (int i = 1; i < boxes.Count; i++)
                if (Math.Abs(at.X - (boxes[i].Left - TimelineLayout.PartGap / 2)) <= 9 && (_vm.IsTransitionsMode || _vm.Project.Kept[i - 1].Transition != TransitionKind.None))
                {
                    _vm.ChooseCut(i - 1);
                    return;
                }
        }
        if (video && !ctrl && !shift && layout.PartEdgeAt(at) is { } partEdge)
        {
            // A part's end: dragged, it trims the part (one step to undo), the picture showing its new first or last moment.
            (_edgePart, _edgeStart, _pressPlayhead) = (partEdge.Part, partEdge.Start, _vm.PlayheadOutput);
            _edgePerPixel = _vm.Project.OutputDuration / Math.Max(1, layout.ContentWidth);
            _vm.SelectPart(partEdge.Part);
            _gesture = Gesture.PartEdge;
            _vm.BeginSeek();
            ShowPartEdge(_vm.Project);
            CaptureMouse();
            return;
        }
        if (layer && layout.Rows[row].Track is var pressedTrack and >= 0)
        {
            double output = layout.OutputAt(at.X);
            _vm.ChooseTrack(pressedTrack, _vm.Project.ToSource(output));
            Seek(output);
            return;
        }
        if (layer && layout.BarAt(at) is { } hit)
        {
            if (Tracks.Locked(_vm.Project, hit.Bar.Item))
                return; // a locked track's bars take no press
            var unit = layout.UnitOf(hit.Bar.Item); // in Simple a chip of captions is all of them
            if (ctrl)
            {
                if (unit.Count > 1) // a chip of captions: all of it in or out, in one step
                    _vm.SetChoice(unit.All(_vm.IsChosen) ? _vm.SelectedItems.Except(unit) : _vm.SelectedItems.Concat(unit));
                else
                    _vm.Select(hit.Bar.Item, add: true);
                return;
            }
            if (shift)
            {
                if (unit.Count > 1) // a chip of captions: all of it joins, as with Ctrl
                    _vm.SetChoice(_vm.SelectedItems.Concat(unit));
                else
                    _vm.SelectRange(hit.Bar.Item);
                return;
            }
            // A press on one of the chosen drags (or trims) them all; on another, that one alone.
            if (!unit.All(_vm.IsChosen))
            {
                if (unit.Count > 1)
                    _vm.SetChoice(unit);
                else
                    _vm.Select(hit.Bar.Item);
            }
            _originals.Clear();
            _originals.AddRange(_vm.SelectedItems);
            // Advanced's rows stay as they are while the bars are dragged; an edit with tracks settles its bars when they are let go.
            (_pressRow, _dropRow, _slid) = (row, row, false);
            _pressRows = Shape == TimelineShape.Layers ? layout.Rows : null;
            _pressTracked = Shape == TimelineShape.Layers ? _vm.TrackedProject : _vm.Project.Tracked ? _vm.Project : null;
            if (hit.Edge)
            {
                _edgeItem = hit.Bar.Item;
                _edgeStart = hit.StartEdge;
                _gesture = Gesture.Edge;
            }
            else
            {
                _pressOutput = layout.OutputAt(at.X);
                _gesture = Gesture.Move;
                Seek(layout.OutputAt(at.X)); // the playhead goes there, so it shows on the picture
            }
            CaptureMouse();
            return;
        }
        if (video && layout.PartAt(at.X) is var part and >= 0)
        {
            if (shift)
            {
                _vm.SelectPartRange(part);
                return;
            }
            _vm.SelectPart(part, ctrl);
            if (ctrl)
                return;
        }
        else if (layer)
        {
            // Empty room among the items: a drag chooses with a box, a click moves the playhead.
            _boxBase.Clear();
            if (ctrl || shift)
                _boxBase.AddRange(_vm.SelectedItems);
            _gesture = Gesture.Box;
            CaptureMouse();
            return;
        }
        else if (!(ctrl || shift))
            _vm.ClearChoice();
        _gesture = Gesture.Seek;
        _vm.BeginSeek(); // playing waits until the mouse is let go, then plays on from there
        _vm.PlayheadOutput = layout.OutputAt(at.X);
        CaptureMouse();
    }

    /// <summary>Snap is on (the tool row's magnet) and Alt is not held, or off and Alt is: Alt turns it the other way while held.</summary>
    bool Snaps => _vm.Snap != ((Keyboard.Modifiers & ModifierKeys.Alt) != 0);

    /// <summary>How near (6 px, in time) a bar's end must come to something to snap to it.</summary>
    double SnapTolerance(TimelineLayout layout) => 6 * _vm.Project.OutputDuration / Math.Max(1, layout.ContentWidth);

    /// <summary>The playhead on the dragged end's picture: the part's first moment, or its last (a frame before its end).</summary>
    void ShowPartEdge(EditProject p)
    {
        double edge = TimelineMath.PartEdgeOutput(p, _edgePart, _edgeStart);
        _vm.PlayheadOutput = _edgeStart ? edge : Math.Max(TimelineMath.PartEdgeOutput(p, _edgePart, true), edge - EditProject.MinPiece);
    }

    void Seek(double output)
    {
        _vm.BeginSeek();
        _vm.PlayheadOutput = output;
        _vm.EndSeek();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Drag(e.GetPosition(this));
    }

    /// <summary>The pointer moved to a point: what is held is dragged there (nothing held: the cursor and the tooltip are that place's).</summary>
    internal void Drag(Point at)
    {
        var layout = Layout();
        switch (_gesture)
        {
            case Gesture.None:
                Cursor = CursorAt(layout, at);
                string? tip = SwitchTip(layout, at) ?? MarkTip(layout, at);
                if (!Equals(ToolTip, tip))
                    ToolTip = tip;
                return;
            case Gesture.Key when _pressKey is { } held:
                if (!_moved && Math.Abs(at.X - _pressAt.X) < 4)
                    return; // a click, not a drag yet
                _moved = true;
                _vm.MoveKey(held.Item, held.At, (_vm.Project.ToSource(layout.OutputAt(at.X)) ?? held.Item.Start) - held.Item.Start);
                break;
            case Gesture.Flag when _pressFlag is { } flag && _pressProject is { } pressed:
                if (!_moved && Math.Abs(at.X - _pressAt.X) < 4)
                    return; // a click, not a drag yet
                _moved = true;
                DragFlag(layout, pressed, flag, at.X);
                break;
            case Gesture.Fade when _pressFade is { } fading:
                if (!_moved && Math.Abs(at.X - _pressAt.X) < 4)
                    return; // a click, not a drag yet
                _moved = true;
                DragFade(layout, fading, at.X);
                break;
            case Gesture.Reorder:
                if (!_moved && Math.Abs(at.Y - _pressAt.Y) < 4)
                    return; // a click, not a drag yet
                _moved = true;
                int onto = Math.Clamp(layout.RowAt(at.Y), 0, Math.Max(0, layout.VideoIndex - 1)); // among the tracks over the video
                if (onto != _dropRow)
                {
                    _dropRow = onto;
                    InvalidateVisual();
                }
                break;
            case Gesture.Thumb:
                _verticalScroll = layout.VerticalScrollFor(_thumbFrom, at.Y - _pressAt.Y);
                InvalidateVisual();
                break;
            case Gesture.SideThumb:
                _scroll = layout.ScrollFor(_thumbFrom, at.X - _pressAt.X);
                InvalidateVisual();
                break;
            case Gesture.Seek:
                _vm.PlayheadOutput = layout.OutputAt(at.X);
                break;
            case Gesture.Edge when _edgeItem is { } item && _pressProject is { } pressed:
                // Every chosen bar's same end moves by as much as this one's.
                var edged = pressed;
                double edgeAt = layout.OutputAt(at.X);
                if (Snaps)
                    edgeAt = TimelineMath.Snap(edgeAt, TimelineMath.SnapMarks(pressed, _originals, _vm.PlayheadOutput, FlagsShow), SnapTolerance(layout));
                foreach (var changed in TimelineMath.WithBarEdges(pressed, _originals, item, _edgeStart, edgeAt))
                    edged = edged.With(changed);
                _vm.Amend("time:" + string.Join(",", _originals.Select(o => o.Id)), _vm.Project with { Items = edged.Items });
                break;
            case Gesture.PartEdge when _pressProject is { } pressed:
                // From where it was pressed, as far as the pointer went (past the lane too), snapping to what is near.
                double from = TimelineMath.PartEdgeOutput(pressed, _edgePart, _edgeStart), to = from + (at.X - _pressAt.X) * _edgePerPixel;
                if (Snaps)
                    to = TimelineMath.Snap(to, TimelineMath.SnapMarks(pressed, [], _pressPlayhead, FlagsShow), SnapTolerance(layout));
                var trimmed = TimelineMath.WithPartEdge(pressed, _edgePart, _edgeStart, to - from, _vm.MaxReverseSeconds);
                _vm.Amend("part-edge:" + _edgePart, trimmed);
                ShowPartEdge(trimmed);
                break;
            case Gesture.Box:
                if (!_moved && (at - _pressAt).Length < 4)
                    return;
                _moved = true;
                _box = new Rect(_pressAt, at);
                _vm.SetChoice(_boxBase.Concat(layout.ItemsIn(_box.Value)));
                InvalidateVisual();
                break;
            case Gesture.Move:
                // Up or down, the one chosen bar is carried to another track (and lands when let go); sideways, the chosen bars move in time.
                int over = _pressRows != null && _originals.Count == 1 ? layout.RowAt(at.Y) : _pressRow;
                _slid |= Math.Abs(at.X - _pressAt.X) >= 4;
                if (!_moved && !_slid && over == _pressRow)
                    return; // a click, not a drag yet
                _moved = true;
                if (over != _dropRow)
                {
                    _dropRow = over;
                    InvalidateVisual();
                }
                if (!_slid)
                    break;
                double delta = layout.OutputAt(at.X) - _pressOutput;
                var start = _vm.Project;
                if (Snaps && _pressProject is { } before)
                {
                    var own = TimelineMath.ItemBars(before).Where(b => _originals.Any(o => o.Id == b.Item.Id)).ToList();
                    delta = TimelineMath.SnapDelta(own.SelectMany(b => new[] { b.Start, b.End }), delta, TimelineMath.SnapMarks(before, _originals, _vm.PlayheadOutput, FlagsShow), SnapTolerance(layout));
                }
                // Moved from where they were when pressed, all by the same time.
                var moved = start;
                foreach (var original in _originals)
                    moved = moved.With(TimelineMath.MoveBar(start, original, delta));
                _vm.Amend("move:" + string.Join(",", _originals.Select(o => o.Id)), moved);
                break;
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        Release();
    }

    /// <summary>The button let go: what was held is dropped.</summary>
    internal void Release()
    {
        if (IsMouseCaptured)
            ReleaseMouseCapture();
        EndGesture();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        EndGesture();
    }

    void EndGesture()
    {
        var was = _gesture;
        var (rows, tracked, from, to) = (_pressRows, _pressTracked, _pressRow, _dropRow);
        var ids = _originals.Select(o => o.Id).ToList();
        bool changed = _pressProject != null && !ReferenceEquals(_pressProject, _vm.Project);
        _gesture = Gesture.None;
        _edgeItem = null;
        _originals.Clear();
        _pressProject = null;
        (_pressRows, _pressTracked, _pressKey, _pressFade, _pressFlag) = (null, null, null, null, null);
        if (was == Gesture.Flag)
        {
            _vm.EndAmend(); // the next drag of a flag is a step of its own
            if (_moved && _vm.ChosenMarker is { } flag)
                _vm.ChooseMarker(flag); // the playhead on the flag where it was let go
        }
        if (was == Gesture.Fade)
        {
            _vm.EndAmend(); // the next drag of the same dot is a step of its own
            InvalidateVisual();
        }
        if (was == Gesture.Key && _moved && _vm.SelectedKey is { } dropped)
            _vm.ChooseKey(dropped.At); // the playhead on the key where it was let go: the properties show its values
        if (was is Gesture.Move or Gesture.Edge && tracked != null && ids.Count > 0 && (changed || (_moved && to != from)))
            DropBars(tracked, rows, ids, from, was == Gesture.Move && ids.Count == 1 ? to : from, was == Gesture.Move ? "move:" : "time:");
        if (was == Gesture.Reorder && _moved && to != from && rows != null)
            DropTrack(rows, to);
        if (rows != null)
            InvalidateVisual(); // the rows are the edit's own again
        if (_pressPacked != null)
        {
            // The rows held for the drag go: packed again, measured and drawn again (no change to the edit says so).
            InvalidateMeasure();
            InvalidateVisual();
        }
        _pressPacked = null;
        if (was is Gesture.Seek or Gesture.PartEdge)
            _vm.EndSeek();
        if (was == Gesture.PartEdge)
            InvalidateVisual(); // the lane fits the edit's new length again
        if (was == Gesture.Box)
        {
            if (!_moved)
            {
                // Just a click on empty room: the playhead goes there, nothing chosen (Ctrl or Shift keep the choice).
                if (_boxBase.Count == 0)
                    _vm.ClearChoice();
                Seek(Layout().OutputAt(_pressAt.X));
            }
            _box = null;
            _boxBase.Clear();
            InvalidateVisual();
        }
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        var layout = Layout();
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            // Zoom round the pointer: the time under it stays under it.
            double x = e.GetPosition(this).X, under = layout.OutputAt(x);
            _vm.TimelineZoom *= e.Delta > 0 ? 1.25 : 0.8;
            var zoomed = Layout();
            double content = _vm.Project.OutputDuration <= 0 ? 0 : under / _vm.Project.OutputDuration * zoomed.ContentWidth;
            _scroll = Math.Clamp(content - (x - zoomed.LaneLeft), 0, Math.Max(0, zoomed.MaxScroll));
            InvalidateVisual();
            e.Handled = true;
        }
        else if (layout.MaxVerticalScroll > 0 && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
        {
            _verticalScroll = Math.Clamp(_verticalScroll - e.Delta * 0.5, 0, layout.MaxVerticalScroll);
            InvalidateVisual();
            e.Handled = true;
        }
        else if (layout.MaxScroll > 0)
        {
            _scroll = Math.Clamp(_scroll - e.Delta * 0.5, 0, layout.MaxScroll);
            InvalidateVisual();
            e.Handled = true;
        }
    }
}
