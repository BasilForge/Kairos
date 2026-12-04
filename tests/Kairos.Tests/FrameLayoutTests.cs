using System.Windows;
using Kairos.Engine.Edit;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

/// <summary>9:16 in the editor: the frame's maths, the export graph, the editor's shape choice and how items follow.</summary>
public static class FrameLayoutTests
{
    const double Wide = 16 / 9.0;

    [Test]
    public static void Fill_shows_a_window_of_the_source()
    {
        foreach (var (position, x) in new[] { (0.0, 0.0), (0.5, 0.3418), (1.0, 0.6836) })
        {
            var f = new FrameLayout(FrameKind.Fill, position);
            var w = f.SourceWindow(Wide);
            Assert.Near(0.3164, w.Width, 1e-3, "a 9:16 window of a 16:9 clip");
            Assert.Near(x, w.X, 1e-3, $"slid to {position}");
            var p = new Point(0.3, 0.7);
            var back = f.ToFrame(f.ToSource(p, Wide), Wide);
            Assert.Near(p.X, back.X, 1e-9, "there and back");
            Assert.Near(p.Y, back.Y, 1e-9, "there and back");
        }
    }

    [Test]
    public static void Blur_puts_the_whole_picture_in_the_middle()
    {
        var f = new FrameLayout(FrameKind.Blur);
        var box = f.GameBox(Wide);
        Assert.Near(0.3164, box.Height, 1e-3, "the whole width");
        Assert.Near((1 - box.Height) / 2, box.Y, 1e-9, "centred");
        Assert.Equal(new Rect(0, 0, 1, 1), f.SourceWindow(Wide), "all of the clip");
        Assert.True(f.SourceBox(new Rect(0.1, 0.02, 0.2, 0.1), Wide) == null, "a box on the blurred band is not over the clip");
        var over = f.SourceBox(new Rect(0, 0.5, 0.5, 0.05), Wide)!.Value;
        Assert.True(over.X == 0 && over.Width > 0.49 && over.Width < 0.51, $"a box over the picture: {over}");
    }

    [Test]
    public static void Camera_keeps_the_recorders_band()
    {
        var f = new FrameLayout(FrameKind.Camera, 0.5, "c.camera.mp4");
        var box = f.GameBox(Wide);
        Assert.Near(0.35, box.Y, 1e-9, "under the camera's band");
        var w = f.SourceWindow(Wide);
        Assert.Near(9 / 16.0 / 0.65 / Wide, w.Width, 1e-9, "the band's shape out of the clip");
        Assert.Equal((1080, 1920), FrameLayout.Size(), "the share sites' size");
        Assert.Equal((1440, 2560), FrameLayout.Size(1440), "more when asked");
    }

    [Test]
    public static void The_preview_lays_the_picture_so_its_window_lands_on_its_box()
    {
        var f = new FrameLayout(FrameKind.Fill, 0);
        var place = EditorView.FramePlace(f, Wide, new Size(90, 160));
        Assert.Near(160 * Wide, place.Width, 1e-6, "the clip at the frame's height");
        Assert.Near(0, place.X, 1e-6, "its left edge at the frame's");
        var right = EditorView.FramePlace(f with { Position = 1 }, Wide, new Size(90, 160));
        Assert.Near(90 - 160 * Wide, right.X, 1e-6, "its right edge at the frame's");
        var camera = EditorView.FramePlace(new FrameLayout(FrameKind.Camera), Wide, new Size(90, 160));
        Assert.Near(160 * 0.35, camera.Y, 1e-6, "under the band");
        Assert.Near(160 * 0.65, camera.Height, 1e-6, "as tall as the game's part");
    }

    static EditGraph Build(EditProject p) =>
        EditGraph.Build(p, 1080, 1920, 60, 1, new Dictionary<Guid, Overlay>());

    [Test]
    public static void A_vertical_edit_composes_before_its_items()
    {
        var blur = new BlurItem(Guid.NewGuid(), 1, 5, new Rect(0.1, 0.1, 0.2, 0.2));
        var p = EditProject.For("c.mp4", 30).With(blur).WithParts([0], k => k with { Zoom = new Rect(0, 0, 0.5, 0.5) }) with { Frame = new FrameLayout(FrameKind.Fill, 0.25) };
        var g = Build(p);
        int compose = g.Video.IndexOf("crop=w='trunc(min(iw,ih*0.5625)", StringComparison.Ordinal);
        Assert.True(compose >= 0, g.Video);
        Assert.True(compose < g.Video.IndexOf("boxblur", StringComparison.Ordinal) && compose < g.Video.IndexOf("crop@zoom", StringComparison.Ordinal), "the frame first");
        Assert.True(g.Video.Contains("x='(iw-ow)*0.25'", StringComparison.Ordinal), "the window's position");
        Assert.Equal((1080, 1920), g.Frame, "the frame's size");
        Assert.True(g.WithOutput(720, 0).Video.Contains("scale=720:-2", StringComparison.Ordinal), "the asked size is the short side");
        Assert.True(!p.IsUnchanged && p.PlainTrim == null, "a 9:16 frame is an edit");
        Assert.True(Build(EditProject.For("c.mp4", 30)).Frame == null, "the clip's own shape");
    }

    [Test]
    public static void The_blurred_background_is_the_share_panels_own()
    {
        var g = Build(EditProject.For("c.mp4", 30) with { Frame = new FrameLayout(FrameKind.Blur) });
        Assert.True(g.Video.Contains(Engine.Share.SharePlanner.BackgroundGraph(1080, 1920), StringComparison.Ordinal), g.Video);
    }

    [Test]
    public static void The_camera_layout_reads_the_camera_file_in_step()
    {
        var p = EditProject.For("c.mp4", 30) with { Frame = new FrameLayout(FrameKind.Camera, 0.5, @"C:\Clips\c.camera.mp4", 0.5) };
        var g = Build(p);
        Assert.True(g.Video.Contains("movie='C\\:/Clips/c.camera.mp4':seek_point=0,setpts=PTS-0.5/TB", StringComparison.Ordinal), g.Video);
        Assert.True(g.Video.Contains("pad=1080:1920:0:672:black", StringComparison.Ordinal), "the game under the band");
        Assert.True(g.Video.Contains("scale=1080:672:force_original_aspect_ratio=increase", StringComparison.Ordinal), "the camera covers its band, any shape");
        Assert.True(g.Video.Contains("overlay=0:0:eof_action=pass", StringComparison.Ordinal), g.Video);
    }

    static EditorViewModel Editor(string? camera = null)
    {
        Kairos.App.Text.Language = "en";
        return new EditorViewModel(EditProject.For(@"C:\Clips\c.mp4", 30), isPicture: false, EditorMode.Library, Wide, 1, cameraFile: camera);
    }

    [Test]
    public static void The_camera_choice_shows_only_with_a_camera_file()
    {
        var plain = Editor();
        Assert.True(plain.CanShape, "a wide clip can be made 9:16");
        Assert.Equal("original,fill,blur", string.Join(",", plain.Shapes.Select(s => s.Value)), "no camera");
        var withCamera = Editor(@"C:\Clips\c.camera.mp4");
        Assert.Equal("original,fill,blur,camera", string.Join(",", withCamera.Shapes.Select(s => s.Value)), "with its camera");
        Assert.True(!new EditorViewModel(EditProject.For(@"C:\Clips\c.png", 0), true, EditorMode.Library, Wide, 0).CanShape, "a screenshot crops instead");
    }

    [Test]
    public static void Changing_the_shape_keeps_items_on_the_picture()
    {
        var vm = Editor();
        var text = new TextItem(Guid.NewGuid(), 0, 5, "Sam", new Rect(0.7, 0.4, 0.1, 0.06), "#FFFFFF", 0.06, TextEffect.Plain);
        var arrow = new ShapeItem(Guid.NewGuid(), 0, 5, ShapeKind.Arrow, new Point(0.45, 0.5), new Point(0.55, 0.5), "#FFFFFF", 0.01);
        vm.Apply(vm.Project.With(text).With(arrow));
        vm.ShapeKey = "fill";
        Assert.Equal(FrameLayout.Aspect, vm.FrameAspect, "the editor works on the 9:16 frame");
        var moved = (TextItem)vm.Project.Items[0];
        Assert.True(moved.Box.Left >= 0 && moved.Box.Right <= 1 + 1e-9, $"kept inside: {moved.Box}");
        Assert.Equal(text.SizeRel, moved.SizeRel, "its size");
        var mapped = (ShapeItem)vm.Project.Items[1];
        var f = vm.Project.Frame!;
        Assert.Near(f.ToFrame(arrow.From, Wide).X, mapped.From.X, 1e-9, "the arrow stays on the same spot of the clip");
        vm.UndoCommand.Execute(null);
        Assert.True(vm.Project.Frame == null && vm.Project.Items[0] == text && vm.Project.Items[1] == arrow, "one undo puts both back");
    }

    [Test]
    public static void Moving_the_window_moves_only_blur_boxes()
    {
        var vm = Editor();
        vm.ShapeKey = "fill";
        vm.ShapePosition = 0.2;
        var text = new TextItem(Guid.NewGuid(), 0, 5, "Alex", new Rect(0.3, 0.4, 0.4, 0.05), "#FFFFFF", 0.04, TextEffect.Plain);
        var blur = new BlurItem(Guid.NewGuid(), 0, 5, new Rect(0.4, 0.4, 0.2, 0.1));
        vm.Apply(vm.Project.With(text).With(blur));
        vm.ShapePosition = 0.8;
        Assert.Equal(text, vm.Project.Items[0], "the text stays where it is");
        Assert.True(((BlurItem)vm.Project.Items[1]).Box.X < blur.Box.X, "the box follows the picture (it moved the other way)");
    }

    [Test]
    public static void Captions_on_a_tall_frame_sit_higher_and_fit_its_width()
    {
        // About 0.045 of a 9:16 frame's width a letter.
        static Size Tall(string line) => new(line.Length * 0.045, 0.04);
        var lines = new[] { new Engine.Captions.Caption(0, 4, "we pushed into the final circle and Sam took the last shot from the roof") };
        var items = Engine.Captions.Captions.ToItems(lines, Tall, "#FFFFFF", 0.04, TextEffect.Outline, "segoe", Engine.Captions.Captions.TallBottomMargin);
        Assert.True(items.Count > 1, "split to fit");
        Assert.True(items.All(i => i.Box.Width <= Engine.Captions.Captions.MaxWidth + 1e-9), "no line wider than 0.92");
        Assert.True(items.All(i => Math.Abs(i.Box.Bottom - 0.78) < 1e-9), "22 % above the bottom");
    }

    [Test]
    public static void The_vertical_preview_maps_blur_boxes_to_the_source()
    {
        var blur = new BlurItem(Guid.NewGuid(), 0, 5, new Rect(0.5, 0.5, 0.1, 0.1));
        var p = EditProject.For("c.mp4", 30).With(blur) with { Frame = new FrameLayout(FrameKind.Fill, 0.5) };
        var box = EditorPlayback.BlursOnSource(p, 1, Wide).Single();
        var window = p.Frame!.SourceWindow(Wide);
        Assert.True(box.X >= window.X && box.Right <= window.Right + 1e-9, $"inside the window: {box} in {window}");
        Assert.Near(0.1 * window.Width, box.Width, 1e-9, "a frame's share of the window");
    }

    [Test]
    public static void A_hidden_blur_track_is_not_blurred_in_the_preview()
    {
        var blur = new BlurItem(Guid.NewGuid(), 0, 5, new Rect(0.5, 0.5, 0.1, 0.1));
        var p = Tracks.Packed(EditProject.For("c.mp4", 30)).With(blur);
        Assert.Equal(1, EditorPlayback.BlursOnSource(p, 1, Wide).Count(), "shown at first");
        var hidden = Tracks.WithTrack(p, p.Tracks.Single(t => t.Family == TrackFamily.Blur) with { Hidden = true });
        Assert.Equal(0, EditorPlayback.BlursOnSource(hidden, 1, Wide).Count(), "the saved video leaves a hidden track's blur out: so does the preview");
    }
}
