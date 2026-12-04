using System.Windows;
using System.Windows.Input;
using Kairos.App;
using Kairos.Engine.Edit;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

/// <summary>Advanced's timeline is tracks: a row holds many bars of one family, with an eye or a mute and a lock.</summary>
public static class LayerTrackTests
{
    static TextItem Words(double start, double end, Guid? group = null) =>
        new(Guid.NewGuid(), start, end, "GG", new Rect(0.1, 0.1, 0.2, 0.1), "#FFFFFF", 0.06, TextEffect.Box, "segoe", group);

    static ImageItem Logo(double start, double end) => new(Guid.NewGuid(), start, end, @"D:\Pictures\logo.png", new Rect(0.3, 0.3, 0.3, 0.3));

    static SoundItem Tune(double start, double end) => new(Guid.NewGuid(), start, end, @"D:\Music\tune.wav");

    static EditProject Edit(params EditItem[] items) => items.Aggregate(EditProject.For(@"C:\Clips\a.mp4", 30), (p, i) => p.With(i));

    static EditorViewModel Clip(params EditItem[] items) => new(Edit(items), isPicture: false, EditorMode.Library, aspect: 16 / 9.0, audioStreams: 3);

    static EditTimeline Timeline(EditorViewModel vm)
    {
        var timeline = new EditTimeline(vm);
        EditorUiTests.Shot(timeline, 1100, 320);
        return timeline;
    }

    /// <summary>The row an item's bar is on.</summary>
    static int RowOf(TimelineLayout layout, Guid item) => Enumerable.Range(0, layout.Rows.Count).First(r => layout.Rows[r].Items.Contains(item));

    static Point Middle(TimelineLayout layout, Guid item)
    {
        var box = layout.Bars(RowOf(layout, item)).First(b => b.Bar.Item.Id == item).Box;
        return new Point(box.Left + box.Width / 2, box.Top + box.Height / 2);
    }

    static double MiddleOf(TimelineLayout layout, int row) => layout.RowTop(row) + layout.RowHeightOf(row) / 2;

    static Guid TrackOf(EditorViewModel vm, EditItem item) => vm.Project.Items.Single(i => i.Id == item.Id).Track;

    [Test]
    public static void Tracks_are_rows_with_many_bars()
    {
        var a = Words(0, 4);
        var b = Words(2, 6);
        var c = Words(8, 12);
        var logo = Logo(0, 12);
        var tune = Tune(0, 20);
        var set = Guid.NewGuid();
        var p = Tracks.Packed(Edit(a, b, c, logo, tune, Words(1, 2, set), Words(3, 4, set)));
        var rows = Layers.Build(p);
        Assert.Equal("Captions,Over,Text,Text,,Sound", string.Join(",", rows.Select(r => r.Family?.ToString() ?? "")), "the tracks top first, the video, then the sounds");
        Assert.True(rows[4].IsVideo, "the video between what is over it and what is heard");
        Assert.Equal($"{b.Id},{c.Id}", string.Join(",", rows[2].Items), "two texts one after another share a track, in time");
        Assert.Equal(a.Id, rows[3].Items.Single(), "the text under them on its own");
        Assert.Equal(2, rows[0].Items.Count, "a set of captions is one track");
        Assert.True(rows.Where(r => !r.IsVideo).All(r => r.TrackId != default && r.Items.All(id => p.Items.Single(i => i.Id == id).Track == r.TrackId)), "a row is its track");
        Assert.Equal(Text.Get("editor.tile.text"), rows[3].Name, "named by its family");
        Assert.Equal(Text.Get("editor.tile.text") + " 2", rows[2].Name, "the second of a family is numbered");
        Assert.Equal(Text.Get("editor.layer.captions"), rows[0].Name);
        Assert.Equal(Text.Get("editor.track.over"), rows[1].Name);
        Assert.Equal(Text.Get("editor.tile.sound"), rows[5].Name);
        var named = Tracks.WithTrack(p, p.Tracks.Single(t => t.Family == TrackFamily.Over) with { Name = "Logos" });
        Assert.Equal("Logos", Layers.Build(named)[1].Name, "a name given by hand");

        var picture = EditProject.For(@"C:\Clips\b.png", 0).With(Words(0, 0)).With(Words(0, 0));
        Assert.Equal(2, Layers.Build(Tracks.Packed(picture)).Count(r => r.Items.Count == 1), "a picture has no time: a layer each, as before");
        foreach (var language in Text.Languages)
            LanguageTests.WithLanguage(language.Code, () => Assert.True(Text.Get("editor.track.over") is { Length: > 0 } and not "editor.track.over", language.Code));
    }

    [Test]
    public static void Simple_still_packs_chips_as_before()
    {
        var p = Edit(Words(0, 4), Words(2, 6), Words(8, 12), Logo(0, 12), Tune(0, 20));
        string Chips(EditProject edit) => string.Join("|", Layers.Pack(edit).Select(r => string.Join(",", r.Items)));
        Assert.Equal(Chips(p), Chips(Tracks.Packed(p)), "Simple's chips do not know the tracks");
        Assert.True(Layers.Pack(Tracks.Packed(p)).All(r => r.TrackId == default && r.Name.Length == 0), "and have no names or switches");
    }

    [Test]
    public static void Dragging_a_bar_to_another_track_of_its_family_moves_it() => TestKit.OnSta(() =>
    {
        var a = Words(2, 6);
        var b = Words(3, 7);
        var c = Words(10, 14);
        var vm = Clip(a, b, c);
        var timeline = Timeline(vm);
        var layout = timeline.Layout();
        Assert.Equal(RowOf(layout, b.Id), RowOf(layout, c.Id), "packed: the third text shares the second's track");
        var from = Middle(layout, c.Id);
        timeline.Press(from);
        timeline.Drag(new Point(from.X, MiddleOf(layout, RowOf(layout, a.Id))));
        timeline.Release();
        Assert.True(vm.Project.Tracked, "the edit has tracks from the first bar moved");
        Assert.Equal(TrackOf(vm, a), TrackOf(vm, c), "dropped on the first text's track");
        Assert.Near(10, vm.Project.Items.Single(i => i.Id == c.Id).Start, 1e-9, "at the same time");
        Assert.Equal(2, vm.Project.Tracks.Count, "no track made or lost");

        layout = timeline.Layout();
        from = Middle(layout, b.Id);
        timeline.Press(from);
        timeline.Drag(new Point(from.X, MiddleOf(layout, RowOf(layout, a.Id))));
        timeline.Release();
        Assert.True(TrackOf(vm, b) != TrackOf(vm, a), "onto a bar at its time: it stays where it was");

        vm.UndoCommand.Execute(null);
        Assert.True(!vm.Project.Tracked, "one step back: the drop is undone whole");
    });

    [Test]
    public static void A_bar_dragged_in_time_onto_another_track_is_one_undo_step() => TestKit.OnSta(() =>
    {
        var a = Words(2, 6);
        var b = Words(3, 7);
        var c = Words(10, 14);
        var vm = Clip(a, b, c);
        var timeline = new EditTimeline(vm);
        var root = new System.Windows.Controls.Grid { Children = { timeline } };
        EditorView.EndStepsOnRelease(root, vm.EndAmend); // as the editor has it: a button let go ends a step
        EditorUiTests.Shot(root, 1100, 320);
        var layout = timeline.Layout();
        var from = Middle(layout, c.Id);
        timeline.Press(from);
        timeline.Drag(new Point(from.X + layout.XOf(12) - layout.XOf(10), MiddleOf(layout, RowOf(layout, a.Id))));
        timeline.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
            { RoutedEvent = UIElement.PreviewMouseUpEvent });
        timeline.Release();
        Assert.Equal(TrackOf(vm, a), TrackOf(vm, c), "dropped on the first text's track");
        Assert.Near(12, vm.Project.Items.Single(i => i.Id == c.Id).Start, 0.1, "two seconds later");
        vm.UndoCommand.Execute(null);
        Assert.True(!vm.Project.Tracked, "one undo: off the track");
        Assert.Near(10, vm.Project.Items.Single(i => i.Id == c.Id).Start, 1e-9, "and back at its time, in the same step");
    });

    [Test]
    public static void Dragging_a_bar_past_its_tracks_makes_a_track() => TestKit.OnSta(() =>
    {
        var a = Words(2, 6);
        var c = Words(10, 14);
        var vm = Clip(a, c);
        var timeline = Timeline(vm);
        var layout = timeline.Layout();
        Assert.Equal(2, layout.Rows.Count, "one track of texts and the video");
        var from = Middle(layout, c.Id);
        timeline.Press(from);
        timeline.Drag(new Point(from.X, layout.RowsTop - 6)); // over the ruler: above every track
        timeline.Release();
        Assert.Equal(2, vm.Project.Tracks.Count, "a new track");
        Assert.Equal(vm.Project.Tracks[0].Id, TrackOf(vm, c), "on top, holding the bar");
        Assert.Equal(vm.Project.Tracks[1].Id, TrackOf(vm, a));

        var before = vm.Project;
        layout = timeline.Layout();
        from = Middle(layout, c.Id);
        timeline.Press(from);
        timeline.Drag(new Point(from.X, layout.RowsTop - 6));
        timeline.Release();
        Assert.True(vm.Project.Tracks.SequenceEqual(before.Tracks), "alone on the top track already: nothing to make");

        layout = timeline.Layout();
        from = Middle(layout, c.Id);
        timeline.Press(from);
        timeline.Drag(new Point(from.X, MiddleOf(layout, layout.VideoIndex))); // past the last track of texts
        timeline.Release();
        Assert.Equal(2, vm.Project.Tracks.Count, "its old track went with it");
        Assert.Equal(vm.Project.Tracks[1].Id, TrackOf(vm, c), "a new track under the texts");
        Assert.Equal(vm.Project.Tracks[0].Id, TrackOf(vm, a));
    });

    [Test]
    public static void A_press_on_a_tracks_name_chooses_its_bars() => TestKit.OnSta(() =>
    {
        var a = Words(2, 6);
        var b = Words(3, 7);
        var c = Words(10, 14);
        var vm = Clip(a, b, c);
        var timeline = Timeline(vm);
        var layout = timeline.Layout();
        double name = layout.NamesLeft + 80;
        timeline.Press(new Point(name, MiddleOf(layout, RowOf(layout, b.Id))));
        timeline.Release();
        Assert.Equal(string.Join(",", new[] { b.Id, c.Id }.Order()), string.Join(",", vm.SelectedItems.Select(i => i.Id).Order()), "every bar of the track");
        Assert.True(!vm.Project.Tracked, "choosing changes nothing in the edit");
        timeline.Press(new Point(name, MiddleOf(layout, RowOf(layout, a.Id))));
        timeline.Release();
        Assert.Equal(a.Id, vm.SelectedItems.Single().Id, "another name: that track's alone");
        timeline.Press(new Point(name, MiddleOf(layout, RowOf(layout, b.Id))), keys: ModifierKeys.Control);
        timeline.Release();
        Assert.Equal(3, vm.SelectedItems.Count, "with Ctrl the track joins what is chosen");
    });

    [Test]
    public static void A_cut_never_changes_what_is_chosen() => TestKit.OnSta(() =>
    {
        var b = Words(3, 7);
        var c = Words(10, 14);
        var vm = Clip(b, c, Logo(0, 20));
        var timeline = Timeline(vm);
        var layout = timeline.Layout();
        timeline.Press(new Point(layout.NamesLeft + 80, MiddleOf(layout, RowOf(layout, b.Id))));
        timeline.Release();
        vm.PlayheadOutput = 12;
        vm.SplitCommand.Execute(null);
        Assert.Equal(2, vm.Project.Kept.Count, "cut");
        Assert.Equal(string.Join(",", new[] { b.Id, c.Id }.Order()), string.Join(",", vm.SelectedItems.Select(i => i.Id).Order()), "the track's bars are still the chosen ones");
        Assert.Equal(0, vm.SelectedParts.Count, "and no part was chosen by the cut");
    });

    [Test]
    public static void The_eye_hides_a_track_in_the_picture() => TestKit.OnSta(() =>
    {
        var words = Words(2, 6);
        var logo = Logo(0, 12);
        var vm = Clip(words, logo);
        var timeline = Timeline(vm);
        var layout = timeline.Layout();
        int row = RowOf(layout, logo.Id);
        var eye = EditTimeline.SwitchBox(layout, row, TrackSwitch.Eye);
        Assert.True(eye.Width >= 24 && eye.Height >= 24, "a switch takes a press 24 by 24");
        timeline.Press(new Point(eye.Left + eye.Width / 2, eye.Top + eye.Height / 2));
        timeline.Release();
        Assert.True(!Tracks.Shown(vm.Project, vm.Project.Items.Single(i => i.Id == logo.Id)), "the eye pressed: its track is hidden");
        Assert.True(Tracks.Shown(vm.Project, vm.Project.Items.Single(i => i.Id == words.Id)), "the other track still shows");
        Assert.Equal(0, vm.SelectedItems.Count, "a switch chooses nothing");
        Assert.True(!EditCanvas.Showing(vm.Project, 3).Any(i => i.Id == logo.Id) && EditCanvas.Showing(vm.Project, 3).Any(i => i.Id == words.Id), "not drawn on the picture");
        vm.UndoCommand.Execute(null);
        Assert.True(Tracks.Shown(vm.Project, vm.Project.Items.Single(i => i.Id == logo.Id)), "one step to undo");
        var id = Layers.Build(vm.TrackedProject).First(r => r.Items.Contains(logo.Id)).TrackId;
        vm.ToggleTrackHiddenCommand.Execute(id);
        vm.ToggleTrackHiddenCommand.Execute(id);
        Assert.True(Tracks.Shown(vm.Project, vm.Project.Items.Single(i => i.Id == logo.Id)), "pressed twice: shown again");
        vm.RenameTrack(id, "  Logos ");
        Assert.Equal("Logos", vm.Rows.First(r => r.TrackId == id).Name, "renamed");
        vm.RenameTrack(id, " ");
        Assert.Equal(Text.Get("editor.track.over"), vm.Rows.First(r => r.TrackId == id).Name, "an empty name: the family's again");
    });

    [Test]
    public static void A_locked_track_takes_no_gesture_or_key() => TestKit.OnSta(() =>
    {
        var words = Words(2, 6);
        var logo = Logo(8, 12);
        var vm = Clip(words, logo);
        var timeline = Timeline(vm);
        var layout = timeline.Layout();
        timeline.Press(Middle(layout, logo.Id));
        timeline.Release();
        Assert.Equal(logo.Id, vm.SelectedItem?.Id, "free: a press chooses it");
        var lockBox = EditTimeline.SwitchBox(layout, RowOf(layout, logo.Id), TrackSwitch.Lock);
        timeline.Press(new Point(lockBox.Left + lockBox.Width / 2, lockBox.Top + lockBox.Height / 2));
        timeline.Release();
        var locked = vm.Project.Items.Single(i => i.Id == logo.Id);
        Assert.True(Tracks.Locked(vm.Project, locked), "locked");
        Assert.Equal(0, vm.SelectedItems.Count, "its chosen bar is let go");

        layout = timeline.Layout();
        var at = Middle(layout, logo.Id);
        timeline.Press(at);
        timeline.Drag(new Point(at.X + 120, at.Y));
        timeline.Release();
        Assert.True(vm.SelectedItems.Count == 0 && vm.Project.Items.Single(i => i.Id == logo.Id) == locked, "a press and a drag on its bar do nothing");
        timeline.Press(new Point(layout.NamesLeft + 80, MiddleOf(layout, RowOf(layout, logo.Id))));
        timeline.Release();
        Assert.Equal(0, vm.SelectedItems.Count, "nor a press on its name");

        vm.KeyCommand("Ctrl+A");
        Assert.Equal(words.Id, vm.SelectedItems.Single().Id, "Ctrl+A passes it by");
        vm.KeyCommand("Delete");
        Assert.True(vm.Project.Items.Any(i => i.Id == logo.Id) && vm.Project.Items.All(i => i.Id != words.Id), "Delete leaves it");

        // A copy made while it was free, pasted once it is locked: on another track.
        var free = Clip(Logo(8, 12));
        free.SetChoice(free.Project.Items);
        free.KeyCommand("Ctrl+C");
        free.ToggleTrackLockedCommand.Execute(free.Rows.First(r => r.Family == TrackFamily.Over).TrackId);
        free.PlayheadOutput = 20;
        free.KeyCommand("Ctrl+V");
        var copy = free.SelectedItems.Single();
        Assert.True(!Tracks.Locked(free.Project, copy) && free.Project.Tracks.Count == 2, "a pasted copy never lands on a locked track");
        free.ToggleTrackLockedCommand.Execute(free.Project.Tracks.Single(t => t.Locked).Id);
        Assert.True(free.Project.Tracks.All(t => !t.Locked), "the lock pressed again frees it");
    });

    [Test]
    public static void A_muted_sound_track_is_silent_in_preview_and_export() => TestKit.OnSta(() =>
    {
        var tune = Tune(0, 20);
        var vm = Clip(tune);
        var timeline = Timeline(vm);
        var layout = timeline.Layout();
        int row = RowOf(layout, tune.Id);
        Assert.Equal(1, EditorPlayback.AddedSounds(vm.Project, 1).Count, "heard at first");
        var mute = EditTimeline.SwitchBox(layout, row, TrackSwitch.Mute);
        Assert.True(EditTimeline.SwitchBox(layout, row, TrackSwitch.Eye).IsEmpty, "a sound track has no eye");
        timeline.Press(new Point(mute.Left + mute.Width / 2, mute.Top + mute.Height / 2));
        timeline.Release();
        var muted = vm.Project;
        Assert.True(!Tracks.Heard(muted, muted.Items.Single()), "muted");
        Assert.Equal(0, EditorPlayback.AddedSounds(muted, 1).Count, "the preview does not play it");
        string Audio(EditProject p) => EditGraph.Build(p, 1920, 1080, 60, 1, new Dictionary<Guid, Overlay>()).Audio;
        Assert.True(Audio(Tracks.WithTrack(muted, muted.Tracks.Single() with { Muted = false })).Contains("tune.wav") && !Audio(muted).Contains("tune.wav"),
            "the export does not read it: " + Audio(muted));
    });

    [Test]
    public static void Snap_can_be_turned_off() => TestKit.OnSta(() =>
    {
        var words = Words(2, 6);
        var logo = Logo(10, 14);
        double End(EditorViewModel vm) => vm.Project.Items.Single(i => i.Id == words.Id).End;
        void DragNearTheLogo(EditorViewModel vm)
        {
            var timeline = Timeline(vm);
            var layout = timeline.Layout();
            var from = Middle(layout, words.Id);
            timeline.Press(from);
            timeline.Drag(new Point(from.X + (layout.XOf(3.9) - layout.XOf(0)), from.Y));
            timeline.Release();
        }
        var snapping = Clip(words, logo);
        Assert.True(snapping.Snap, "on at first");
        DragNearTheLogo(snapping);
        Assert.Near(10, End(snapping), 1e-6, "its end meets the logo's start");
        var free = Clip(words, logo);
        free.Snap = false;
        DragNearTheLogo(free);
        Assert.Near(9.9, End(free), 0.02, "off: it stays where it was let go");
    });
}
