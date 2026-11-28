using System.Windows;
using System.Windows.Input;
using Kairos.Engine.Edit;

namespace Kairos.Ui.Edit;

public sealed partial class EditorViewModel
{
    // ---------------------------------------------------------------- flip and turn

    /// <summary>Mirrors the clip's picture as it is seen now: "h" left to right, "v" top to bottom (one step to undo).</summary>
    public ICommand FlipCommand => _flip ??= new RelayCommand(way => TurnTo(Project.Turned.Mirrored(across: way as string != "v")), _ => HasTimeline);

    /// <summary>Turns the clip's picture a quarter, "left" or "right" (one step to undo): its width and height change places.</summary>
    public ICommand TurnCommand => _turn ??= new RelayCommand(way => TurnTo(Project.Turned.By(way as string == "left" ? -90 : 90)), _ => HasTimeline);

    RelayCommand? _flip, _turn;

    /// <summary>
    /// The clip's picture flipped or turned another way, and what was placed on it with it: each point stays on the same spot
    /// of the clip's picture (a blurred box goes on hiding what it hid, an arrow pointing at what it pointed at, a part's zoom
    /// showing its area), texts and pictures upright round their moved middles. On a 9:16 frame only the blurred boxes move,
    /// as when its window slides: the rest is placed on the frame.
    /// </summary>
    void TurnTo(ClipTurn next)
    {
        var (was, frame, before) = (Project.Turned, Project.Frame, Aspect);
        double after = next.Quarter == was.Quarter ? before : 1 / before;
        Point Map(Point point)
        {
            var onClip = next.ToShown(was.ToStored(frame?.ToSource(point, before) ?? point));
            return frame?.ToFrame(onClip, after) ?? onClip;
        }
        var turned = Moved(Project, Map, frame != null ? FrameLayout.Aspect : after, onlyBlurs: frame != null) with { FlipH = next.FlipH, FlipV = next.FlipV, Turn = next.Turn };
        if (frame == null) // a part's zoom is an area of the picture (of the frame, when there is one: that stays)
            turned = turned with { Kept = [.. turned.Kept.Select(k => k.Zoom is { } zoom ? k with { Zoom = new Rect(Map(zoom.TopLeft), Map(zoom.BottomRight)) } : k)] };
        Apply(turned);
    }
}
