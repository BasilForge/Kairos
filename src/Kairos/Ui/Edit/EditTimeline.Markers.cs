using System.Windows;
using System.Windows.Media;
using Kairos.Engine.Edit;

namespace Kairos.Ui.Edit;

/// <summary>
/// The markers' flags (Advanced): a small tag hanging from the ruler's top edge at each marker whose moment plays, its
/// point down on that moment, in the band over the ruler's digits. A press moves the playhead to it and chooses it; a drag
/// moves it in time. On the playhead's layer: under the playhead and its time, over the mask that hides a ruler time. The
/// chosen one, while the playhead's time lies over it (as right after a press), shows again as a mark under that time.
/// </summary>
public sealed partial class EditTimeline
{
    /// <summary>A flag is 12 wide and 6 high (the ruler's digits start half a pixel lower); it takes a press 6 to either side, down to 9 under the ruler's top.</summary>
    const double FlagWide = 12, FlagHigh = 6, FlagReach = 6, FlagDeep = 9;

    static readonly Geometry FlagShape = Freeze(Geometry.Parse("M -6,0 L 6,0 L 6,3 L 0,6 L -6,3 Z"));

    readonly DrawingVisual _flags = new();
    bool _flagsDrawn;

    /// <summary>The chosen flag again, in the accent colour with a white edge, hung under the playhead's time while that time covers the flag.</summary>
    readonly DrawingVisual _flagMark = new() { Opacity = 0 };
    readonly TranslateTransform _flagMarkAt = new();
    bool _flagMarkDrawn;

    /// <summary>Where the chosen flag's mark shows (null: the flag itself is in sight, or none is chosen).</summary>
    internal Rect? FlagMarkBox => _flagMark.Opacity > 0 ? new Rect(_flagMarkAt.X - FlagWide / 2, _flagMarkAt.Y, FlagWide, FlagHigh) : null;

    /// <summary>The playhead moved, or the timeline was drawn: the mark goes under the playhead's time, or out of sight (moved, never drawn again).</summary>
    void PlaceFlagMark(TimelineLayout layout)
    {
        var bubble = HeadTimeBox;
        bool covered = false;
        if (FlagsShow && _headTime.Opacity > 0 && _vm.ChosenMarker is { } chosen && _vm.Project.Shows(chosen))
        {
            double x = layout.XOf(_vm.Project.ToOutput(chosen));
            covered = bubble.Left < x + FlagWide / 2 && bubble.Right > x - FlagWide / 2;
            if (covered)
                (_flagMarkAt.X, _flagMarkAt.Y) = (x, bubble.Bottom);
        }
        if (covered && !_flagMarkDrawn)
        {
            _flagMarkDrawn = true;
            _flagMark.Transform = _flagMarkAt;
            using var dc = _flagMark.RenderOpen();
            dc.DrawGeometry(_accent, KeyEdge, FlagShape);
        }
        _flagMark.Opacity = covered ? 1 : 0;
    }

    /// <summary>The flag held: its marker as it was when pressed.</summary>
    double? _pressFlag;

    /// <summary>Flags show, and bars snap to their markers, in Advanced's timeline only.</summary>
    bool FlagsShow => Shape == TimelineShape.Layers;

    /// <summary>Each marker whose moment plays in the edit, with its flag's box on the ruler.</summary>
    internal IReadOnlyList<(double Marker, Rect Box)> Flags(TimelineLayout layout)
    {
        var p = _vm.Project;
        return FlagsShow ? [.. p.Markers.Where(p.Shows).Select(m => (m, new Rect(layout.XOf(p.ToOutput(m)) - FlagWide / 2, 0, FlagWide, FlagHigh)))] : [];
    }

    /// <summary>The marker whose flag is under the pointer (the nearest of those in reach).</summary>
    double? FlagAt(TimelineLayout layout, Point at)
    {
        if (at.Y > FlagDeep || layout.InNames(at.X))
            return null;
        var near = Flags(layout).Where(f => Math.Abs(f.Box.Left + FlagWide / 2 - at.X) <= FlagReach).ToList();
        return near.Count == 0 ? null : near.MinBy(f => Math.Abs(f.Box.Left + FlagWide / 2 - at.X)).Marker;
    }

    /// <summary>The held flag follows the pointer, snapping as a bar's end does (the playhead waits where the flag was: it is no mark).</summary>
    void DragFlag(TimelineLayout layout, EditProject pressed, double held, double x)
    {
        double output = layout.OutputAt(x);
        if (Snaps)
            output = TimelineMath.Snap(output, TimelineMath.SnapMarks(pressed, [], playhead: 0, markers: false), SnapTolerance(layout));
        _vm.MoveMarker(pressed, held, output);
    }

    /// <summary>The flags in the words' colour, the chosen one in the accent colour: drawn with the timeline, not while the playhead moves.</summary>
    void ShowFlags(TimelineLayout layout)
    {
        var flags = Flags(layout);
        if (flags.Count == 0 && !_flagsDrawn)
            return;
        _flagsDrawn = flags.Count > 0;
        using var dc = _flags.RenderOpen();
        foreach (var (marker, box) in flags)
        {
            dc.PushTransform(new TranslateTransform(box.Left + FlagWide / 2, 0));
            dc.DrawGeometry(marker == _vm.ChosenMarker ? _accent : _text, null, FlagShape);
            dc.Pop();
        }
    }
}
