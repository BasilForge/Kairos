using System.Windows;
using Kairos.Engine.Edit;

namespace Kairos.Tests;

/// <summary>Zoom in the editor: a part of the video zooms into an area, easing in and out at its edges.</summary>
public static class VideoZoomTests
{
    static readonly Rect Full = new(0, 0, 1, 1);
    static readonly Rect Quarter = new(0, 0, 0.5, 0.5);

    /// <summary>A 30 s clip cut at 10 s and 20 s, its middle part zoomed.</summary>
    static EditProject Middle(Rect? zoom = null, double speed = 1)
    {
        var p = EditProject.For("clip.mp4", 30).SplitAt(10).SplitAt(20);
        return p.WithParts([1], k => k with { Zoom = zoom ?? Quarter, Speed = speed });
    }

    static void Near(Rect want, Rect got, string what)
    {
        bool close = Math.Abs(want.X - got.X) < 1e-6 && Math.Abs(want.Y - got.Y) < 1e-6
                     && Math.Abs(want.Width - got.Width) < 1e-6 && Math.Abs(want.Height - got.Height) < 1e-6;
        Assert.True(close, $"{what}: expected {want} but was {got}");
    }

    [Test]
    public static void A_zoomed_part_eases_in_and_out_at_its_edges()
    {
        var p = Middle();
        Near(Full, p.ZoomAt(5), "before the part");
        Near(Full, p.ZoomAt(10), "the part's first frame: still the whole picture");
        Near(new Rect(0, 0, 0.75, 0.75), p.ZoomAt(10.15), "half way in (smoothstep at 0.5)");
        Near(Quarter, p.ZoomAt(10.3), "in");
        Near(Quarter, p.ZoomAt(15), "the middle");
        Near(new Rect(0, 0, 0.75, 0.75), p.ZoomAt(19.85), "half way out");
        Near(Full, p.ZoomAt(25), "after the part");
        Assert.True(p.HasZoom && !p.IsUnchanged, "a zoom is an edit");
    }

    [Test]
    public static void Neighbours_with_the_same_zoom_do_not_ease_between_them()
    {
        var p = Middle().SplitAt(15);
        Near(Quarter, p.ZoomAt(15), "at the split: still zoomed");
        Near(Quarter, p.ZoomAt(14.9), "just before it");
        Assert.Equal(p.Kept[1].Zoom, p.Kept[2].Zoom, "both halves keep the zoom");
    }

    [Test]
    public static void A_short_part_eases_in_and_out_without_a_jump()
    {
        var p = EditProject.For("clip.mp4", 30).SplitAt(10).SplitAt(10.4).WithParts([1], k => k with { Zoom = Quarter });
        var mid = p.ZoomAt(10.2);
        Assert.True(mid.Width > 0.5 && mid.Width < 1, $"part way: {mid.Width}");
        Near(Full, p.ZoomAt(10.4), "out at its end");
    }

    [Test]
    public static void A_faster_part_eases_over_what_is_seen()
    {
        var p = Middle(speed: 2);
        Near(new Rect(0, 0, 0.75, 0.75), p.ZoomAt(10.3), "0.3 s of source is 0.15 s seen at 2×: half way");
        Near(Quarter, p.ZoomAt(10.6), "in after 0.3 s seen");
    }

    [Test]
    public static void Zooms_change_a_part_and_go_with_undo()
    {
        var plain = EditProject.For("clip.mp4", 30).SplitAt(10);
        var zoomed = plain.WithParts([0], k => k with { Zoom = Quarter });
        Assert.True(zoomed.Kept[0] != plain.Kept[0] && !zoomed.Kept[0].IsPlain, "a zoomed part differs");
        Assert.Equal(plain.Kept[0], zoomed.WithParts([0], k => k with { Zoom = null }).Kept[0], "no zoom: the same part");
        Assert.True(!plain.HasZoom, "nothing zoomed");
    }

    [Test]
    public static void A_drawn_box_takes_the_videos_shape()
    {
        var box = VideoZoom.Fit(new Rect(0.2, 0.2, 0.4, 0.1));
        Assert.Near(box.Width, box.Height, 1e-9, "same share of each side keeps the video's shape");
        Assert.True(box.Width >= 0.4 - 1e-9, "never smaller than drawn across");
        var corner = VideoZoom.Fit(new Rect(0.9, 0.9, 0.3, 0.3));
        Assert.True(corner.Right <= 1 + 1e-9 && corner.Bottom <= 1 + 1e-9, "inside the picture");
        Assert.True(VideoZoom.Fit(new Rect(0.5, 0.5, 0.01, 0.01)).Width >= VideoZoom.MinSize - 1e-9, "not smaller than 10 %");
    }

    static Kairos.Ui.Edit.EditorViewModel Editor()
    {
        Kairos.App.Text.Language = "en";
        var vm = new Kairos.Ui.Edit.EditorViewModel(EditProject.For(@"C:\Clips\a.mp4", 30), isPicture: false, Kairos.Ui.Edit.EditorMode.Library, 16 / 9.0, 3);
        vm.Apply(vm.Project.SplitAt(10).SplitAt(20));
        return vm;
    }

    [Test]
    public static void The_zoom_tool_zooms_the_chosen_parts()
    {
        var vm = Editor();
        vm.SelectPart(1);
        vm.ZoomCommand.Execute(null);
        Assert.True(vm.IsZoomMode && vm.SelectedParts.SequenceEqual([1]), "the chosen part stays chosen");
        Assert.Equal("Draw the area to zoom to, or drag its box to move it", vm.ZoomHint, "what to do");
        vm.ClearChoice();
        Assert.Equal("Draw the area to zoom to, or drag its box to move it", vm.ZoomHint, "none chosen in the tool: still how to draw (the part playing zooms)");
        vm.SelectPart(1);
        vm.ZoomTo(new Rect(0.5, 0.5, 0.4, 0.2));
        Assert.Equal(VideoZoom.Fit(new Rect(0.5, 0.5, 0.4, 0.2)), vm.Project.Kept[1].Zoom, "the part zooms, the video's shape");
        Assert.True(vm.Project.Kept[0].Zoom == null && vm.Project.Kept[2].Zoom == null, "only that part");
        Assert.Equal(vm.Project.Kept[1].Zoom, vm.ZoomShown, "the box shows over the picture");
        Assert.True(vm.PartZoomed, "Remove zoom shows");
        vm.RemoveZoomCommand.Execute(null);
        Assert.True(!vm.Project.HasZoom, "removed");
        vm.UndoCommand.Execute(null);
        Assert.True(vm.Project.Kept[1].Zoom != null, "undo brings it back");
    }

    [Test]
    public static void The_zoom_tool_takes_the_playing_part_when_none_is_chosen()
    {
        var vm = Editor();
        vm.PlayheadOutput = 25;
        vm.ZoomCommand.Execute(null);
        Assert.True(vm.SelectedParts.SequenceEqual([2]), "the part under the playhead");
        vm.SelectPart(0);
        Assert.True(vm.IsZoomMode, "choosing another part keeps the tool");
        vm.ModeDoneCommand.Execute(null);
        Assert.True(!vm.IsZoomMode && vm.ZoomShown == null, "Done ends it");
    }

    [Test]
    public static void An_area_drawn_with_no_part_chosen_zooms_the_one_playing()
    {
        var vm = Editor();
        vm.PlayheadOutput = 15;
        vm.ZoomCommand.Execute(null);
        vm.ClearChoice(); // a press elsewhere let the part go: the tool stays on
        Assert.True(vm.IsZoomMode && vm.SelectedParts.Count == 0, "on, nothing chosen");
        vm.ZoomTo(new Rect(0.1, 0.1, 0.4, 0.4));
        Assert.Equal(VideoZoom.Fit(new Rect(0.1, 0.1, 0.4, 0.4)), vm.Project.Kept[1].Zoom, "the part under the playhead zooms");
        Assert.True(vm.SelectedParts.SequenceEqual([1]), "and is chosen");
    }

    [Test]
    public static void A_level_zooms_the_part_playing_around_its_area()
    {
        var vm = Editor();
        vm.PlayheadOutput = 25;
        vm.ZoomLevelCommand.Execute("2");
        Assert.True(vm.IsZoomMode, "the tool comes on: its box can be moved or drawn again");
        Assert.Equal(new Rect(0.25, 0.25, 0.5, 0.5), vm.Project.Kept[2].Zoom, "twice as close, in the middle");
        vm.ZoomTo(new Rect(0.6, 0.1, 0.3, 0.3));
        vm.ZoomLevelCommand.Execute("1.5");
        var z = vm.Project.Kept[2].Zoom!.Value;
        Assert.Near(1 / 1.5, z.Width, 1e-9, "1.5 times as close");
        Assert.True(z.Right <= 1 + 1e-9 && z.X > 0.25, "around the area it had, inside the picture: " + z);
    }

    [Test]
    public static void The_zoom_box_moves_when_dragged_and_a_press_outside_draws_a_new_one() => TestKit.OnSta(() =>
    {
        var vm = Editor();
        vm.PlayheadOutput = 5;
        vm.ZoomLevelCommand.Execute("2"); // (0.25, 0.25, 0.5, 0.5)
        var canvas = new Kairos.Ui.Edit.EditCanvas(vm);
        EditorUiTests.Shot(canvas, 160, 90);
        Assert.True(canvas.Press(new Point(80, 45)), "a press in the box holds it");
        canvas.Drag(new Point(96, 54));
        canvas.Release(new Point(96, 54));
        var moved = vm.Project.Kept[0].Zoom!.Value;
        Assert.True(Math.Abs(moved.X - 0.35) < 1e-6 && Math.Abs(moved.Y - 0.35) < 1e-6 && Math.Abs(moved.Width - 0.5) < 1e-6, "moved by the drag, the same size: " + moved);
        canvas.Press(new Point(4, 4));
        canvas.Drag(new Point(36, 36));
        canvas.Release(new Point(36, 36));
        Assert.Near(32 / 90.0, vm.Project.Kept[0].Zoom!.Value.Width, 1e-6, "outside: a new area drawn (its taller side)");
    });

    [Test]
    public static void A_screenshot_has_no_zoom_tool()
    {
        var vm = new Kairos.Ui.Edit.EditorViewModel(EditProject.For(@"C:\Clips\a.png", 0), isPicture: true, Kairos.Ui.Edit.EditorMode.Library, 16 / 9.0, 0);
        Assert.True(!vm.CanZoom && !vm.ZoomCommand.CanExecute(null), "pictures crop instead");
    }

    [Test]
    public static void A_frozen_moment_zooms_in_on_the_edits_time()
    {
        // Two 60 fps frames at 10 s held for 2 s, zoomed; the parts beside it are not.
        var p = EditProject.For("clip.mp4", 30).FreezeAt(10, 2, 2 / 60.0);
        int still = p.Kept.ToList().FindIndex(k => k.Hold > 0);
        p = p.WithParts([still], k => k with { Zoom = Quarter });
        var s = p.Kept[still];
        double Held(double seconds) => s.Start + seconds / s.Hold * s.Length; // the source moment shown that far into the still
        Assert.True(p.ZoomAt(Held(0.01)).Width > 0.95, $"just after it starts: almost the whole picture ({p.ZoomAt(Held(0.01)).Width})");
        Near(new Rect(0, 0, 0.75, 0.75), p.ZoomAt(Held(0.15)), "half way in, 0.15 s into the still");
        Near(Quarter, p.ZoomAt(Held(1)), "the middle of the still: in");
        Assert.True(p.ZoomAt(Held(1.999)).Width > 0.95, "out again at its end (the part after is not zoomed)");
        Near(Full, p.ZoomAt(p.Kept[still + 1].Start + 1), "the part after");
    }

    [Test]
    public static void A_backwards_part_eases_in_where_it_starts_to_play()
    {
        // The middle part plays from 20 back to 10; the part after keeps its zoom, so only its start (source 20) eases.
        var p = Middle().WithParts([1, 2], k => k with { Zoom = Quarter }).WithParts([1], k => k with { Reversed = true });
        Near(new Rect(0, 0, 0.75, 0.75), p.ZoomAt(19.85), "0.15 s after it starts to play: half way in");
        Near(Quarter, p.ZoomAt(10.15), "near where it ends (source 10): still in, the next part keeps the zoom");
    }
}
