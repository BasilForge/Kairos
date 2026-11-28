using System.Windows;
using System.Windows.Media;
using Kairos.App;
using Kairos.Engine.Edit;

namespace Kairos.Ui.Edit;

/// <summary>
/// A voice-over being recorded (Advanced): a bar that grows from where recording began to the playhead, on the Voice-over
/// track's row when there is one, else under the last row, where that track will be. On the playhead's own layer, so a
/// playing edit draws nothing else again.
/// </summary>
public sealed partial class EditTimeline
{
    readonly DrawingVisual _take = new();
    Rect? _takeShown;

    /// <summary>The growing bar's box (null: nothing is being recorded, or this is not Advanced's timeline).</summary>
    internal Rect? TakeBox(TimelineLayout layout)
    {
        if (!_vm.IsRecordingVoice || Shape != TimelineShape.Layers || layout.Rows.Count == 0)
            return null;
        string name = Text.Get("editor.voice.track");
        int last = layout.Rows.Count - 1, voice = layout.Rows.ToList().FindIndex(r => r.Family == TrackFamily.Sound && r.Name == name);
        double height = TimelineLayout.LayerRowHeight - 2 * TimelineLayout.RowPad, left = layout.XOf(_vm.RecordFrom);
        double top = (voice >= 0 ? layout.RowTop(voice) : layout.RowTop(last) + layout.RowHeightOf(last)) + TimelineLayout.RowPad;
        // Always whole and in sight: a timeline full of rows has no room under its last one, and the track's row may be scrolled away.
        double lowest = Math.Min(ActualHeight, layout.ViewHeight) - TimelineLayout.BottomPad - height;
        top = Math.Max(layout.RowsTop + TimelineLayout.RowPad, Math.Min(top, lowest));
        return new Rect(left, top, Math.Max(2, layout.XOf(_vm.PlayheadOutput) - left), height);
    }

    /// <summary>Drawn again only when its box changes (the playhead moved, recording began or ended).</summary>
    void ShowTake(TimelineLayout layout)
    {
        var box = TakeBox(layout);
        if (box == _takeShown)
            return;
        _takeShown = box;
        using var dc = _take.RenderOpen();
        if (box is { } bar)
            dc.DrawRoundedRectangle(_accent, null, bar, 4, 4);
    }
}
