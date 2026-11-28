using System.Windows;
using System.Windows.Media;
using Kairos.App;
using Kairos.Engine.Edit;

namespace Kairos.Ui.Edit;

/// <summary>A track's switches in the names column: its eye (what is drawn), its mute (what is heard), its lock.</summary>
public enum TrackSwitch { Eye, Mute, Lock }

/// <summary>The names column: each row's label, icon and name, and a track's switches, its rename and its place among the tracks.</summary>
public sealed partial class EditTimeline
{
    /// <summary>
    /// Where a row's parts sit in the names column, from its reading side: its kind's label bar, the video's open mark, its
    /// icon, its name. The video's tracks are indented under it.
    /// </summary>
    const double LabelAt = 12, CaretAt = 24, IconAt = 42, NameAt = 62, TrackIndent = 14, IconSize = 13, CaretRadius = 9;

    /// <summary>A switch takes a press 24 by 24 (its icon is 15), the last one 6 from the column's far side; a column under 120 has none.</summary>
    const double SwitchSize = 24, SwitchPad = 6, SwitchIcon = 15, MinSwitchHead = 120;

    /// <summary>A double press on a track's name: its id, its name as shown, and where the name is (to type a new one there).</summary>
    public event Action<Guid, string, Rect>? TrackRenameAsked;

    Pen? _dropLine;

    Pen DropLine => _dropLine ??= Freeze(new Pen(_accent, 2));

    /// <param name="rightToLeft">The label bar, the mark, the icon and the name run from the column's right edge.</param>
    internal void DrawHead(DrawingContext dc, LayerRow row, Rect box, bool rightToLeft)
    {
        if (_vm.IsLayerChosen(row))
            dc.DrawRectangle(_accentSoft, null, box);
        // How far along from the reading side, and where that is for something this wide.
        double At(double along, double width) => rightToLeft ? box.Right - along - width : box.Left + along;
        double middle = box.Top + box.Height / 2, indent = row.Track >= 0 ? TrackIndent : 0;
        var iconAt = new Point(At(IconAt + indent, IconSize), middle - IconSize / 2);
        if (row.Track < 0)
            dc.DrawRoundedRectangle(PaintOf(RowColour(row)).Ink, null, new Rect(At(LabelAt, 4), middle - 8, 4, 16), 2, 2);
        if (row.IsVideo && _vm.HasSeparateTracks)
        {
            // A round button with a bright mark (the video's tracks open under it); closed, it points along the reading direction.
            var caretAt = new Point(At(CaretAt, IconSize), iconAt.Y);
            dc.DrawEllipse(_caretFill, null, new Point(caretAt.X + IconSize / 2, middle), CaretRadius, CaretRadius);
            DrawIcon(dc, _vm.VideoOpen ? "caret-down" : "caret-right", _text, caretAt, IconSize, mirrored: rightToLeft && !_vm.VideoOpen);
        }
        if (row.Track >= 0 && row.Track < _vm.ClipTracks.Count && _vm.ClipTracks[row.Track].Mark is { } logo) // its app's real logo
        {
            var drawn = new DrawingGroup(); // a program's 32 pixel icon made smaller, smoothly
            RenderOptions.SetBitmapScalingMode(drawn, BitmapScalingMode.HighQuality);
            drawn.Children.Add(new ImageDrawing(logo, new Rect(iconAt, new Size(IconSize, IconSize))));
            dc.DrawDrawing(drawn);
        }
        else
            DrawIcon(dc, row.Glyph, _text2, iconAt, IconSize);
        var track = box.Width >= MinSwitchHead ? _vm.TrackOf(row) : null;
        var name = NameRoom(box, indent, track != null, rightToLeft);
        DrawWords(dc, row.Name, _plain, 13, track is { Hidden: true } or { Muted: true } or { Locked: true } ? _text2 : _text, name, hugRight: rightToLeft);
        if (track == null)
            return;
        DrawSwitch(dc, SwitchIn(box, rightToLeft, 0), track.Locked ? "lock" : "lock-open", track.Locked);
        if (track.Family == TrackFamily.Sound)
            DrawSwitch(dc, SwitchIn(box, rightToLeft, 1), track.Muted ? "speaker-slash" : "speaker-high", track.Muted);
        else
            DrawSwitch(dc, SwitchIn(box, rightToLeft, 1), track.Hidden ? "eye-slash" : "eye", track.Hidden);
    }

    /// <summary>A switch's icon in its room: bright while it is set (hidden, muted, locked), quiet otherwise.</summary>
    void DrawSwitch(DrawingContext dc, Rect room, string icon, bool set) =>
        DrawIcon(dc, icon, set ? _accent : _text2, new Point(room.Left + (room.Width - SwitchIcon) / 2, room.Top + (room.Height - SwitchIcon) / 2), SwitchIcon);

    /// <summary>Where a row's name is written in its head: after its icon, up to its switches (a track has two).</summary>
    static Rect NameRoom(Rect head, double indent, bool switches, bool rightToLeft)
    {
        double room = Math.Max(0, head.Width - NameAt - indent - 8 - (switches ? 2 * SwitchSize + SwitchPad : 0));
        return new Rect(rightToLeft ? head.Right - NameAt - indent - room : head.Left + NameAt + indent, head.Top, room, head.Height);
    }

    /// <summary>The <paramref name="nth"/> switch's room from the head's far side (0: the lock).</summary>
    static Rect SwitchIn(Rect head, bool rightToLeft, int nth)
    {
        double along = SwitchPad + nth * SwitchSize;
        return new Rect(rightToLeft ? head.Left + along : head.Right - along - SwitchSize, head.Top + (head.Height - SwitchSize) / 2, SwitchSize, SwitchSize);
    }

    static Rect HeadOf(TimelineLayout layout, int row) => new(layout.NamesLeft, layout.RowTop(row), layout.HeadWidth, layout.RowHeightOf(row));

    /// <summary>
    /// The room a track's switch takes a press in. Empty: the row is no track, the column is too narrow for switches, or
    /// the track has no such switch (what is drawn has an eye, what is heard a mute; every track has a lock).
    /// </summary>
    internal static Rect SwitchBox(TimelineLayout layout, int row, TrackSwitch which)
    {
        if (row < 0 || row >= layout.Rows.Count || layout.Rows[row].Family is not { } family || layout.HeadWidth < MinSwitchHead
            || (which != TrackSwitch.Lock && which == TrackSwitch.Mute != (family == TrackFamily.Sound)))
            return Rect.Empty;
        return SwitchIn(HeadOf(layout, row), layout.NamesOnRight, which == TrackSwitch.Lock ? 0 : 1);
    }

    /// <summary>What the switch under the pointer does, for its tooltip (null: no switch there).</summary>
    static string? SwitchTip(TimelineLayout layout, Point at)
    {
        int row = layout.InNames(at.X) ? layout.RowAt(at.Y) : -1;
        foreach (var which in Enum.GetValues<TrackSwitch>())
            if (SwitchBox(layout, row, which).Contains(at))
                return Text.Get(which switch { TrackSwitch.Eye => "editor.track.eye", TrackSwitch.Mute => "editor.track.mute", _ => "editor.track.lock" });
        return null;
    }

    /// <summary>
    /// A press in a track's head: on a switch, it flips; twice on its name, a new name is asked for; once, all its bars are
    /// chosen (a locked track's are not) and, held and dragged up or down, a track over the video moves among the others.
    /// </summary>
    void PressTrackHead(TimelineLayout layout, int row, EditTrack track, Point at, int clicks, bool add)
    {
        foreach (var which in Enum.GetValues<TrackSwitch>())
            if (SwitchBox(layout, row, which).Contains(at))
            {
                (which switch { TrackSwitch.Eye => _vm.ToggleTrackHiddenCommand, TrackSwitch.Mute => _vm.ToggleTrackMutedCommand, _ => _vm.ToggleTrackLockedCommand })
                    .Execute(track.Id);
                return;
            }
        var pressed = layout.Rows[row];
        if (clicks == 2)
        {
            TrackRenameAsked?.Invoke(track.Id, pressed.Name, NameRoom(HeadOf(layout, row), 0, layout.HeadWidth >= MinSwitchHead, layout.NamesOnRight));
            return;
        }
        if (track.Locked)
            return;
        _vm.SelectLayer(pressed, add);
        if (track.Family == TrackFamily.Sound)
            return; // the order of what is heard means nothing
        (_gesture, _reorderTrack, _pressRows, _pressRow, _dropRow) = (Gesture.Reorder, track.Id, layout.Rows, row, row);
        CaptureMouse();
    }

    /// <summary>
    /// Where a carried bar would land (its family's track lit, or a line where a new track would be made), drawn in the lane;
    /// <paramref name="names"/>: where a dragged track would go among the names.
    /// </summary>
    void DrawDrop(DrawingContext dc, TimelineLayout layout, bool names)
    {
        if (!_moved || _dropRow == _pressRow || _pressRows is not { } rows)
            return;
        if (names)
        {
            if (_gesture != Gesture.Reorder || _dropRow < 0 || _dropRow >= rows.Count)
                return;
            double y = layout.RowTop(_dropRow) + (_dropRow > _pressRow ? layout.RowHeightOf(_dropRow) : 0);
            dc.DrawLine(DropLine, new Point(layout.NamesLeft, y), new Point(layout.NamesLeft + layout.HeadWidth, y));
            return;
        }
        if (_gesture != Gesture.Move || _originals is not [var bar])
            return;
        var family = Tracks.FamilyOf(bar);
        var own = Enumerable.Range(0, rows.Count).Where(r => rows[r].Family == family).ToList();
        if (own.Count == 0)
            return;
        if (_dropRow >= 0 && _dropRow < rows.Count && rows[_dropRow].Family == family)
            dc.DrawRectangle(_chosenTint, null, new Rect(_laneLeft, layout.RowTop(_dropRow), Math.Max(0, _laneRight - _laneLeft), layout.RowHeightOf(_dropRow)));
        else if (_dropRow < own[0] || _dropRow > own[^1])
        {
            double y = _dropRow < own[0] ? layout.RowTop(own[0]) + 1 : layout.RowTop(own[^1]) + layout.RowHeightOf(own[^1]) - 1;
            dc.DrawLine(DropLine, new Point(_laneLeft, y), new Point(_laneRight, y));
        }
    }

    /// <summary>
    /// The dragged bars let go. The edit has tracks from here on (each bar on the track its row showed); the one carried to
    /// another row goes onto that track or a new one, and a bar now lying over another on its track goes where a new one
    /// would. The same step to undo as the drag.
    /// </summary>
    void DropBars(EditProject tracked, IReadOnlyList<LayerRow>? rows, List<Guid> ids, int from, int to, string kind)
    {
        var p = tracked;
        foreach (var id in ids)
            if (_vm.Project.Items.FirstOrDefault(i => i.Id == id) is { } now)
                p = p.With(now with { Track = default }); // where it was dragged to in time, on the track it had
        if (to != from && rows != null)
            p = Layers.Dropped(p, ids[0], rows, to);
        p = Tracks.Settled(p, ids);
        if (!_vm.Project.Tracked || !p.Tracks.SequenceEqual(_vm.Project.Tracks) || !p.Items.SequenceEqual(_vm.Project.Items))
            _vm.Amend(kind + string.Join(",", ids), p);
    }

    /// <summary>A dragged track let go over another: it takes that one's place among the tracks.</summary>
    void DropTrack(IReadOnlyList<LayerRow> rows, int to)
    {
        if (to < 0 || to >= rows.Count)
            return;
        int place = _vm.TrackedProject.Tracks.ToList().FindIndex(t => t.Id == rows[to].TrackId);
        if (place >= 0)
            _vm.ReorderTrack(_reorderTrack, place);
    }
}
