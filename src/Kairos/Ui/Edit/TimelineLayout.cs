using System.Windows;
using Kairos.Engine.Edit;
using Kairos.App;

namespace Kairos.Ui.Edit;

/// <summary>One row of the timeline: the video, one of its sound tracks, a track of what was added, or (a picture's list) one added thing.</summary>
/// <param name="Glyph">Its Phosphor icon's name.</param>
/// <param name="Items">The items on this row: a track's bars in time, one item, or all of a set of captions.</param>
/// <param name="Track">The clip's own sound track this row is; -1 otherwise.</param>
/// <param name="TrackId">The edit's track this row is (<see cref="EditTrack.Id"/>); none for the video, its own tracks and a picture's layers.</param>
/// <param name="Family">What its track holds; null where <paramref name="TrackId"/> is none.</param>
public sealed record LayerRow(string Name, string Glyph, IReadOnlyList<Guid> Items, int Track = -1, bool IsVideo = false, Guid TrackId = default,
    TrackFamily? Family = null);

/// <summary>How the timeline is drawn: Advanced's named layers, Simple's parts and packed chips, or a picture's names alone (it has no time).</summary>
public enum TimelineShape { Layers, Simple, NamesOnly }

/// <summary>
/// Which rows an edit has: its tracks over the video, the top one first (each holds many bars of one family), then the
/// video with its own tracks when open, then the sound tracks. An edit without tracks, and a picture (it has no time), has a
/// layer for each thing added instead, the last drawn first. Each is named by what it holds.
/// </summary>
public static class Layers
{
    /// <summary>How much of a text names its layer.</summary>
    const int NameLength = 24;

    /// <param name="videoOpen">The video is open: its sound tracks show under it.</param>
    /// <param name="tracks">The clip's own sound tracks, by name and Phosphor icon.</param>
    public static IReadOnlyList<LayerRow> Build(EditProject p, bool videoOpen = false, IReadOnlyList<(string Name, string Glyph)>? tracks = null)
    {
        var rows = new List<LayerRow>();
        var sounds = new List<LayerRow>();
        if (p.Tracked && p.Duration > 0)
        {
            foreach (var track in p.Tracks)
                (track.Family == TrackFamily.Sound ? sounds : rows).Add(new(TrackName(p, track), FamilyGlyph(track.Family),
                    [.. p.Items.Where(i => i.Track == track.Id).OrderBy(i => i.Start).Select(i => i.Id)], TrackId: track.Id, Family: track.Family));
        }
        else
        {
            var seenCaptions = new HashSet<Guid>();
            foreach (var item in p.Items)
            {
                // Forty sentences are one layer: all of a set of captions together, where the first of them is.
                if (item is TextItem { Group: { } group })
                {
                    if (seenCaptions.Add(group))
                        rows.Add(new(NameOf(item), GlyphOf(item), [.. p.Items.OfType<TextItem>().Where(t => t.Group == group).Select(t => t.Id)]));
                }
                else
                    (item is SoundItem ? sounds : rows).Add(new(NameOf(item), GlyphOf(item), [item.Id]));
            }
            rows.Reverse();
        }
        rows.Add(new(Text.Get("editor.row.video"), "film-strip", [], IsVideo: true));
        if (videoOpen && tracks != null)
            rows.AddRange(tracks.Select((t, i) => new LayerRow(t.Name, t.Glyph, [], Track: i)));
        rows.AddRange(sounds);
        return rows;
    }

    /// <summary>An added thing's own name: a text's words, a file's name, else what it is (its layer and the properties' header say the same).</summary>
    public static string NameOf(EditItem item) => item switch
    {
        TextItem { Group: not null } => Text.Get("editor.layer.captions"),
        TextItem text => Words(text.Text),
        StrokeItem => Text.Get("editor.layer.drawing"),
        SoundItem { Kind: SoundKind.Voice } take => TakeName(take.File),
        SoundItem sound => KairosSounds.KeyOf(sound.File) is { } key ? Text.Get(key) : Path.GetFileNameWithoutExtension(sound.File),
        ImageItem image => Stickers.Of(image.File)?.NameIn(Text.Language) ?? Path.GetFileNameWithoutExtension(image.File),
        VideoItem video => Path.GetFileNameWithoutExtension(video.File),
        ShapeItem shape => Text.Get(ShapeKey(shape.Kind)),
        EffectItem effect => Text.Get(EditorViewModel.EffectKey(effect.Kind)),
        _ => Text.Get("editor.page.blur"),
    };

    /// <summary>A voice-over take's name, by the number its file has: "Voice-over 2" (its bar, its page and its tile say the same).</summary>
    public static string TakeName(string file) => $"{Text.Get("editor.voice.track")} {Path.GetFileNameWithoutExtension(file)}";

    static string GlyphOf(EditItem item) => item switch
    {
        TextItem { Group: not null } => "closed-captioning",
        TextItem => "text-t",
        StrokeItem => "scribble",
        SoundItem => "music-notes",
        ImageItem => "image",
        VideoItem => "video",
        ShapeItem => "shapes",
        EffectItem => "sparkle",
        _ => "drop-half",
    };

    static string FamilyGlyph(TrackFamily family) => family switch
    {
        TrackFamily.Effects => "sparkle",
        TrackFamily.Text => "text-t",
        TrackFamily.Captions => "closed-captioning",
        TrackFamily.Blur => "drop-half",
        TrackFamily.Sound => "music-notes",
        _ => "image",
    };

    /// <summary>The string key of a family's name (a track not named by hand is called after what it holds).</summary>
    internal static string FamilyKey(TrackFamily family) => family switch
    {
        TrackFamily.Effects => "editor.lib.effects",
        TrackFamily.Text => "editor.tile.text",
        TrackFamily.Captions => "editor.layer.captions",
        TrackFamily.Blur => "editor.page.blur",
        TrackFamily.Sound => "editor.tile.sound",
        _ => "editor.track.over",
    };

    /// <summary>
    /// A track's name: the one given by hand, else its family's, numbered from the second of that family on (in the order
    /// tracks are made: what is drawn upwards, sounds downwards).
    /// </summary>
    internal static string TrackName(EditProject p, EditTrack track)
    {
        if (track.Name is { Length: > 0 } given)
            return given;
        var same = p.Tracks.Where(t => t.Family == track.Family).Select(t => t.Id).ToList();
        int nth = track.Family == TrackFamily.Sound ? same.IndexOf(track.Id) + 1 : same.Count - same.IndexOf(track.Id);
        string name = Text.Get(FamilyKey(track.Family));
        return nth > 1 ? $"{name} {nth}" : name;
    }

    /// <summary>
    /// A bar let go over row <paramref name="to"/> of <paramref name="rows"/> (-1: above them all): onto that track when it
    /// is one of its family (and free at its time); past every track of its family, onto a new one on that side; anything
    /// else leaves the edit as it is.
    /// </summary>
    public static EditProject Dropped(EditProject p, Guid bar, IReadOnlyList<LayerRow> rows, int to)
    {
        if (p.Items.FirstOrDefault(i => i.Id == bar) is not { } item)
            return p;
        var family = Tracks.FamilyOf(item);
        var own = Enumerable.Range(0, rows.Count).Where(r => rows[r].Family == family).ToList();
        if (own.Count == 0)
            return p;
        if (to >= 0 && to < rows.Count && rows[to].Family == family)
            return Tracks.Moved(p, bar, rows[to].TrackId);
        return to < own[0] ? Tracks.MovedToNew(p, bar, above: true) : to > own[^1] ? Tracks.MovedToNew(p, bar, above: false) : p;
    }

    /// <summary>The string key of a shape's name (its layer's row, its bar and its chip say the same).</summary>
    internal static string ShapeKey(ShapeKind kind) => kind switch { ShapeKind.Arrow => "editor.layer.arrow", ShapeKind.Ellipse => "editor.layer.circle", _ => "editor.layer.box" };

    /// <summary>
    /// Simple's rows: the parts, then the items packed into as few rows as they need, by where their bars start (the same
    /// start: in the order they were added), each in the first row free by then. A set of captions is one unit from its first
    /// start to its last end. The clip's own tracks are never rows (the Sound sheet sets them), and no row has a name.
    /// </summary>
    public static IReadOnlyList<LayerRow> Pack(EditProject p)
    {
        var units = new List<(double Start, double End, List<Guid> Items)>();
        var groups = new Dictionary<Guid, int>();
        foreach (var bar in TimelineMath.ItemBars(p))
        {
            if (bar.Item is TextItem { Group: { } group })
            {
                if (groups.TryGetValue(group, out int at))
                {
                    var (start, end, items) = units[at];
                    items.Add(bar.Item.Id);
                    units[at] = (Math.Min(start, bar.Start), Math.Max(end, bar.End), items);
                    continue;
                }
                groups[group] = units.Count;
            }
            units.Add((bar.Start, bar.End, [bar.Item.Id]));
        }
        var rows = new List<(double End, List<Guid> Items)>();
        foreach (var unit in units.OrderBy(u => u.Start)) // a stable sort: the same start keeps the order added
        {
            int row = rows.FindIndex(r => r.End <= unit.Start + 1e-9);
            if (row < 0)
                rows.Add((unit.End, unit.Items));
            else
            {
                rows[row].Items.AddRange(unit.Items);
                rows[row] = (unit.End, rows[row].Items);
            }
        }
        return [new("", "film-strip", [], IsVideo: true), .. rows.Select(r => new LayerRow("", "", r.Items))];
    }

    /// <summary>
    /// A text's words on one line, one space between them, cut at <see cref="NameLength"/> characters (never inside an
    /// emoji, no space before the "…"); none yet: "Text".
    /// </summary>
    static string Words(string text)
    {
        string line = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (line.Length == 0)
            return Text.Get("editor.page.text");
        if (line.Length <= NameLength)
            return line;
        return line[..(char.IsHighSurrogate(line[NameLength - 1]) ? NameLength - 1 : NameLength)].TrimEnd() + "…";
    }

    /// <summary>The Video row's index (-1: none).</summary>
    public static int VideoIndex(IReadOnlyList<LayerRow> rows)
    {
        for (int i = 0; i < rows.Count; i++)
            if (rows[i].IsVideo)
                return i;
        return -1;
    }
}

/// <summary>
/// Where the timeline puts things: the layer names on the left, a ruler on top, then a row per layer at a fixed height.
/// More layers than fit scroll up and down under the ruler; zoomed in, the clip is wider than the lane and scrolls sideways.
/// Simple has no names (the lane is the whole width), a taller parts row and rows of chips; a picture's list has names alone.
/// </summary>
public sealed class TimelineLayout
{
    /// <summary>The names column at the Full size (the view gives each size's: 300, 240 or 200).</summary>
    public const double DefaultHeadWidth = 300, RulerHeight = 20, BottomPad = 4, EndPad = 14, EdgePx = 6;
    /// <summary>The space between two parts of the clip: wide enough to see where one ends and the next begins.</summary>
    public const double PartGap = 10;
    public const double RowPad = 3, VideoRowHeight = 48, TrackRowHeight = 26, LayerRowHeight = 30;
    /// <summary>
    /// Simple's parts row and its rows of chips: at most <see cref="ChipRowsShown"/> of those show, the rest scroll. Thin enough for
    /// the Full size's card to show all three under its parts, the picture keeping its height (owner, 2026-11-20).
    /// </summary>
    public const double PartsRowHeight = 58, ChipRowHeight = 26;
    public const int ChipRowsShown = 3;

    ILookup<Guid, ItemBar>? _bars; // built on first use: a layout made for the playhead's move (each picture in playback) never needs them

    readonly double _videoRow, _itemRow;

    /// <param name="viewHeight">The height shown: what is taller scrolls.</param>
    /// <param name="namesOnRight">Arabic: the rows' names on the reading side, next to the lanes; time still runs left to right.</param>
    /// <param name="videoRow">The video row's height in Layers (taller where the timeline has room its rows leave unused).</param>
    /// <param name="scaleDuration">The edit length the lane is scaled to (a part's end being dragged: as it was, so the scale holds still); null: the edit's.</param>
    /// <param name="headWidth">The names column's width in Layers.</param>
    public TimelineLayout(EditProject project, IReadOnlyList<LayerRow> rows, double width, double zoom = 1, double scroll = 0, double verticalScroll = 0,
        double viewHeight = double.PositiveInfinity, bool namesOnRight = false, double videoRow = VideoRowHeight, double? scaleDuration = null,
        TimelineShape shape = TimelineShape.Layers, double headWidth = DefaultHeadWidth)
    {
        Shape = shape;
        HeadWidth = shape switch { TimelineShape.Simple => 0, TimelineShape.NamesOnly => width, _ => headWidth };
        RowsTop = shape == TimelineShape.NamesOnly ? 0 : RulerHeight;
        _videoRow = shape == TimelineShape.Simple ? PartsRowHeight : videoRow;
        _itemRow = shape == TimelineShape.Simple ? ChipRowHeight : LayerRowHeight;
        NamesOnRight = namesOnRight;
        Project = project;
        Rows = rows;
        VideoIndex = Layers.VideoIndex(rows);
        Width = width;
        Zoom = Math.Max(1, zoom);
        Scroll = scroll;
        Duration = scaleDuration ?? project.OutputDuration;
        ContentHeight = RowsTop + rows.Sum(HeightOf) + BottomPad;
        // Simple's rows are the parts, then the chips (Layers.Pack).
        FitHeight = shape == TimelineShape.Simple ? RowsTop + rows.Take(1 + ChipRowsShown).Sum(HeightOf) + BottomPad : ContentHeight;
        // Simple shows its parts and three rows of chips however tall it is given: more rows scroll.
        ViewHeight = shape == TimelineShape.Simple ? Math.Min(viewHeight, FitHeight) : viewHeight;
        VerticalScroll = Math.Clamp(verticalScroll, 0, MaxVerticalScroll);
    }

    double HeightOf(LayerRow row) => row.IsVideo ? _videoRow : row.Track >= 0 ? TrackRowHeight : _itemRow;

    public TimelineShape Shape { get; }
    /// <summary>The names column's width: none in Simple, the whole width in a picture's list.</summary>
    public double HeadWidth { get; }
    /// <summary>Where the rows start: under the ruler, or at the top of a picture's list (no ruler).</summary>
    public double RowsTop { get; }
    /// <summary>The height that shows every row; in Simple the parts and at most <see cref="ChipRowsShown"/> rows of chips.</summary>
    public double FitHeight { get; }
    /// <summary>Where the rows that scroll start: under the ruler; in Simple under the parts row, which stays put.</summary>
    public double ScrollTop => Shape == TimelineShape.Simple && VideoIndex >= 0 ? RowsTop + _videoRow : RowsTop;
    public EditProject Project { get; }
    public IReadOnlyList<LayerRow> Rows { get; }
    /// <summary>The Video row's index: the items drawn over it come before it, the added sounds after.</summary>
    public int VideoIndex { get; }
    public double Width { get; }
    public double Zoom { get; }
    public double Scroll { get; }
    public double VerticalScroll { get; }
    public double ViewHeight { get; }
    public double ContentHeight { get; }

    public double MaxVerticalScroll => double.IsInfinity(ViewHeight) ? 0 : Math.Max(0, ContentHeight - ViewHeight);
    public double LaneWidth => Math.Max(1, Width - HeadWidth - EndPad);
    public double ContentWidth => LaneWidth * Zoom;
    public double MaxScroll => ContentWidth - LaneWidth;
    double Duration { get; }

    public bool NamesOnRight { get; }
    /// <summary>Where the column of names starts.</summary>
    public double NamesLeft => NamesOnRight ? Width - HeadWidth : 0;
    /// <summary>Where the lanes start and end.</summary>
    public double LaneLeft => NamesOnRight ? 0 : HeadWidth;
    public double LaneRight => NamesOnRight ? Width - HeadWidth : Width;
    public bool InNames(double x) => x >= NamesLeft && x < NamesLeft + HeadWidth;

    public double XOf(double output) => LaneLeft + (Duration <= 0 ? 0 : output / Duration * ContentWidth) - Scroll;

    public double OutputAt(double x) => Duration <= 0 ? 0 : Math.Clamp((x - LaneLeft + Scroll) / ContentWidth, 0, 1) * Duration;

    public double RowTop(int row)
    {
        if (Shape == TimelineShape.Simple && row == VideoIndex)
            return RowsTop; // the parts stay under the ruler: only the chips scroll
        double top = RowsTop - VerticalScroll;
        for (int i = 0; i < row; i++)
            top += HeightOf(Rows[i]);
        return top;
    }

    public double RowHeightOf(int row) => HeightOf(Rows[row]);

    /// <summary>The row at a height: -1 the ruler, the row's index, or Rows.Count below them (or below what shows: Simple's slot can be taller than its rows).</summary>
    public int RowAt(double y)
    {
        if (y < RowsTop)
            return -1;
        if (y >= ViewHeight)
            return Rows.Count;
        if (y < ScrollTop)
            return VideoIndex; // Simple's parts, over any chip scrolled under them
        for (int i = 0; i < Rows.Count; i++)
            if (y < RowTop(i) + RowHeightOf(i))
                return i;
        return Rows.Count;
    }

    /// <summary>The kept parts' boxes in the Video row, <see cref="PartGap"/> between one and the next (a cut sits in its middle).</summary>
    public IReadOnlyList<Rect> PartBoxes()
    {
        var pieces = Project.Pieces();
        var boxes = new Rect[pieces.Count];
        double top = RowTop(VideoIndex) + RowPad, at = 0, height = _videoRow - 2 * RowPad;
        for (int i = 0; i < pieces.Count; i++)
        {
            double end = at + pieces[i].Span.Length / pieces[i].Factor;
            double left = XOf(at) + (i > 0 ? PartGap / 2 : 0), right = XOf(end) - (i < pieces.Count - 1 ? PartGap / 2 : 0);
            boxes[i] = new Rect(left, top, Math.Max(1, right - left), height);
            at = end;
        }
        return boxes;
    }

    public Rect PartBox(int part) => PartBoxes()[part];

    /// <summary>How wide a part's ends are, inside its box: dragged, they trim it (the gap between parts stays the cut's).</summary>
    public const double PartEdgePx = 10;

    /// <summary>The part whose start or end is under a point in the Video row (a narrow part: its nearer end).</summary>
    public (int Part, bool Start)? PartEdgeAt(Point at)
    {
        if (RowAt(at.Y) != VideoIndex)
            return null;
        foreach (var (box, i) in PartBoxes().Select((b, i) => (b, i)))
            if (at.X >= box.Left && at.X <= box.Right)
            {
                double fromStart = at.X - box.Left, fromEnd = box.Right - at.X;
                return Math.Min(fromStart, fromEnd) <= PartEdgePx ? (i, fromStart < fromEnd) : null;
            }
        return null;
    }

    public int PartAt(double x)
    {
        var boxes = PartBoxes();
        for (int i = 0; i < boxes.Count; i++)
            if (x >= boxes[i].Left - PartGap && x <= boxes[i].Right + PartGap)
                return i;
        return -1;
    }

    /// <summary>The bars of a layer, each with its box; in Simple a set of captions is one chip, standing for them all as its first.</summary>
    public IEnumerable<(ItemBar Bar, Rect Box)> Bars(int row)
    {
        if (row < 0 || row >= Rows.Count)
            return [];
        double top = RowTop(row) + RowPad, height = RowHeightOf(row) - 2 * RowPad;
        var all = _bars ??= TimelineMath.ItemBars(Project).ToLookup(b => b.Item.Id);
        var bars = Rows[row].Items.SelectMany(id => all[id]);
        if (Shape == TimelineShape.Simple)
            bars = bars.GroupBy(b => b.Item is TextItem { Group: { } group } ? group : b.Item.Id)
                .Select(g => new ItemBar(g.First().Item, g.Min(b => b.Start), g.Max(b => b.End)));
        return bars.Select(bar =>
        {
            double x0 = XOf(bar.Start), x1 = XOf(bar.End);
            return (bar, new Rect(x0, top, Math.Max(4, x1 - x0), height));
        }).ToList();
    }

    /// <summary>What one bar stands for: its item, or in Simple its whole set of captions (one chip).</summary>
    public IReadOnlyList<EditItem> UnitOf(EditItem item) => Shape == TimelineShape.Simple && item is TextItem { Group: { } group }
        ? [.. Project.Items.Where(i => i is TextItem { Group: var g } && g == group)]
        : [item];

    /// <summary>The items whose bars a box (dragged over the timeline) touches where they show (not scrolled under the ruler or Simple's parts, nor past the view).</summary>
    public IReadOnlyList<EditItem> ItemsIn(Rect box)
    {
        box.Intersect(new Rect(0, ScrollTop, Math.Max(0, Width), double.IsInfinity(ViewHeight) ? double.PositiveInfinity : Math.Max(0, ViewHeight - ScrollTop)));
        return [.. Enumerable.Range(0, Rows.Count).SelectMany(Bars).Where(b => b.Box.IntersectsWith(box)).SelectMany(b => UnitOf(b.Bar.Item))];
    }

    /// <summary>The bar under a point (the last drawn wins), and whether the point is on its start or end.</summary>
    public (ItemBar Bar, bool Edge, bool StartEdge)? BarAt(Point at)
    {
        int row = RowAt(at.Y);
        var bars = Bars(row).ToList();
        for (int i = bars.Count - 1; i >= 0; i--)
        {
            var box = bars[i].Box;
            var grab = box;
            grab.Inflate(EdgePx / 2, RowPad / 2);
            if (!grab.Contains(at))
                continue;
            // A chip of many captions only moves: its ends are each caption's own.
            bool trims = !(Shape == TimelineShape.Simple && bars[i].Bar.Item is TextItem { Group: not null });
            bool startEdge = trims && Math.Abs(at.X - box.Left) <= EdgePx, endEdge = trims && Math.Abs(at.X - box.Right) <= EdgePx;
            return (bars[i].Bar, startEdge || endEdge, startEdge && (!endEdge || Math.Abs(at.X - box.Left) < Math.Abs(at.X - box.Right)));
        }
        return null;
    }

    /// <summary>How far to scroll so <paramref name="output"/> is on screen: as it is when it shows, else near the far side.</summary>
    public static double ScrollToShow(TimelineLayout l, double output)
    {
        double x = l.Duration <= 0 ? 0 : output / l.Duration * l.ContentWidth; // in the content
        double scroll = l.Scroll;
        if (x > scroll + l.LaneWidth)
            scroll = x - l.LaneWidth * 0.9;
        else if (x < scroll)
            scroll = x - l.LaneWidth * 0.1;
        return Math.Clamp(scroll, 0, Math.Max(0, l.MaxScroll));
    }

    /// <summary>The scrollbar's thumb, when the layers are taller than the view: beside the rows that scroll.</summary>
    public Rect? VerticalThumb()
    {
        if (MaxVerticalScroll <= 0)
            return null;
        double track = ViewHeight - ScrollTop, height = Math.Max(24, track * track / (ContentHeight - ScrollTop));
        double right = Shape == TimelineShape.NamesOnly ? Width : LaneRight; // a picture's list has no lane
        return new Rect(right - 9, ScrollTop + (track - height) * VerticalScroll / MaxVerticalScroll, 6, height);
    }

    /// <summary>The vertical scroll for a thumb moved by <paramref name="pixels"/> from <paramref name="start"/>.</summary>
    public double VerticalScrollFor(double start, double pixels)
    {
        if (VerticalThumb() is not { } thumb)
            return 0;
        double room = ViewHeight - ScrollTop - thumb.Height;
        return room <= 0 ? 0 : Math.Clamp(start + pixels * MaxVerticalScroll / room, 0, MaxVerticalScroll);
    }

    /// <summary>The ruler's step: the shortest that keeps its times at least 100 px apart (a calmer ruler, owner 2026-11-20), from a tenth of a second.</summary>
    public static double RulerStep(double perSecond) => RulerSteps.FirstOrDefault(s => s * perSecond >= 100, 3600);

    static readonly double[] RulerSteps = [0.1, 0.2, 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 1800];

    /// <summary>The thin side scrollbar's thumb along the lane's bottom, when zoomed in.</summary>
    public Rect? HorizontalThumb()
    {
        if (MaxScroll <= 0)
            return null;
        double width = Math.Max(24, LaneWidth * LaneWidth / ContentWidth);
        return new Rect(LaneLeft + (LaneWidth - width) * Math.Clamp(Scroll, 0, MaxScroll) / MaxScroll, (double.IsInfinity(ViewHeight) ? ContentHeight : ViewHeight) - 7, width, 5);
    }

    /// <summary>The side scroll for a thumb moved by <paramref name="pixels"/> from <paramref name="start"/>.</summary>
    public double ScrollFor(double start, double pixels)
    {
        if (HorizontalThumb() is not { } thumb)
            return 0;
        double room = LaneWidth - thumb.Width;
        return room <= 0 ? 0 : Math.Clamp(start + pixels * MaxScroll / room, 0, MaxScroll);
    }
}
