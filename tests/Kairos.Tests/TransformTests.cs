using System.Windows;
using System.Windows.Input;
using Kairos.Engine.Edit;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

/// <summary>Advanced's position and size fields: the chosen box in the output's pixels, and back.</summary>
public static class TransformTests
{
    static EditorViewModel Clip(params EditItem[] items)
    {
        var p = EditProject.For(@"C:\Clips\a.mp4", 30);
        foreach (var item in items)
            p = p.With(item);
        return new EditorViewModel(p, isPicture: false, EditorMode.Library, aspect: 16 / 9.0, audioStreams: 1, sourceWidth: 1920);
    }

    static BlurItem Blur() => new(Guid.NewGuid(), 0, 5, new Rect(0.1, 0.2, 0.2, 0.1));

    [Test]
    public static void Position_and_size_round_trip_within_a_pixel()
    {
        foreach (bool vertical in new[] { false, true })
        {
            var blur = Blur();
            // Pointing up and left: its From and To keep their order (it still points that way).
            var shape = new ShapeItem(Guid.NewGuid(), 0, 5, ShapeKind.Arrow, new Point(0.3, 0.6), new Point(0.2, 0.4), "#FFFFFF", 0.01);
            var text = new TextItem(Guid.NewGuid(), 0, 5, "GG", new Rect(0.4, 0.4, 0.2, 0.1), "#FFFFFF", 0.06, TextEffect.Box);
            var vm = Clip(blur, shape, text);
            if (vertical)
                vm.ShapeKey = "fill";
            double w = vertical ? 1080 : 1920, h = vertical ? 1920 : 1080;
            string on = vertical ? "on 9:16" : "on 1920x1080";
            foreach (var id in new[] { blur.Id, shape.Id, text.Id })
            {
                var item = vm.Project.Items.Single(i => i.Id == id);
                string what = $"{item.GetType().Name} {on}";
                var box = EditGeometry.Bounds(item);
                vm.Select(item);
                Assert.True(vm.HasTransform, what + ": it has a box");
                Assert.Near((box.X + box.Width / 2) * w, vm.TransformX!.Value, 1, what + ": X is its centre in the output's pixels");
                Assert.Near((box.Y + box.Height / 2) * h, vm.TransformY!.Value, 1, what + ": Y too");
                Assert.Near(box.Width * w, vm.TransformW!.Value, 1, what + ": W its width");
                Assert.Near(box.Height * h, vm.TransformH!.Value, 1, what + ": H its height");

                vm.TransformX = 0.5 * w;
                vm.TransformY = 0.45 * h;
                vm.TransformW = 0.3 * w;
                Assert.Near(0.5 * w, vm.TransformX!.Value, 1, what + ": X read back");
                Assert.Near(0.45 * h, vm.TransformY!.Value, 1, what + ": Y read back");
                Assert.Near(0.3 * w, vm.TransformW!.Value, 1, what + ": W read back");

                var now = vm.Project.Items.Single(i => i.Id == id);
                var moved = EditGeometry.Bounds(now);
                Assert.Near(0.5, moved.X + moved.Width / 2, 1e-9, what + ": its box moved");
                Assert.Near(0.3, moved.Width, 1e-9, what + ": and is that wide");
                switch (now)
                {
                    case ShapeItem s:
                        Assert.True(s.From.X > s.To.X && s.From.Y > s.To.Y, what + ": From and To moved, the arrow points the same way");
                        Assert.Near(box.Height, moved.Height, 1e-9, what + ": W leaves its height");
                        break;
                    case TextItem t:
                        double scale = 0.3 / box.Width;
                        Assert.Near(((TextItem)item).SizeRel * scale, t.SizeRel, 1e-9, what + ": its size grew with W");
                        Assert.Near(box.Height * scale, moved.Height, 1e-9, what + ": H follows");
                        break;
                    case BlurItem b:
                        Assert.Near(box.Height, b.Box.Height, 1e-9, what + ": W leaves its height");
                        break;
                }

                vm.UndoCommand.Execute(null);
                Assert.Equal(item, vm.Project.Items.Single(i => i.Id == id), what + ": one undo puts it back");
            }
        }

        // A level arrow has no height: made wider, it stays a level line (it was squashed to a point).
        var level = new ShapeItem(Guid.NewGuid(), 0, 5, ShapeKind.Arrow, new Point(0.2, 0.5), new Point(0.4, 0.5), "#FFFFFF", 0.01);
        var flat = Clip(level);
        flat.Select(level);
        flat.TransformW = 0.4 * 1920;
        var wide = (ShapeItem)flat.Project.Items.Single();
        Assert.True(wide.From.Y == 0.5 && wide.To.Y == 0.5, "still level");
        Assert.Near(0.1, wide.From.X, 1e-9, "from 0.1");
        Assert.Near(0.5, wide.To.X, 1e-9, "to 0.5: twice as long round its middle");
    }

    /// <summary>H sets a box's height round its centre (the width stays); a text grows as a whole, W following.</summary>
    [Test]
    public static void Height_sets_the_box_and_a_text_grows_whole()
    {
        var blur = Blur();
        var shape = new ShapeItem(Guid.NewGuid(), 0, 5, ShapeKind.Arrow, new Point(0.3, 0.6), new Point(0.2, 0.4), "#FFFFFF", 0.01);
        var text = new TextItem(Guid.NewGuid(), 0, 5, "GG", new Rect(0.4, 0.4, 0.2, 0.1), "#FFFFFF", 0.06, TextEffect.Box);
        var vm = Clip(blur, shape, text);
        foreach (var id in new[] { blur.Id, shape.Id, text.Id })
        {
            var item = vm.Project.Items.Single(i => i.Id == id);
            string what = item.GetType().Name;
            var box = EditGeometry.Bounds(item);
            vm.Select(item);
            vm.TransformH = 0.3 * 1080;
            Assert.Near(0.3 * 1080, vm.TransformH!.Value, 1, what + ": H read back");
            var now = vm.Project.Items.Single(i => i.Id == id);
            var sized = EditGeometry.Bounds(now);
            Assert.Near(box.Y + box.Height / 2, sized.Y + sized.Height / 2, 1e-9, what + ": round its centre");
            if (now is TextItem t)
            {
                double scale = 0.3 / box.Height;
                Assert.Near(box.Width * scale, sized.Width, 1e-9, what + ": W follows");
                Assert.Near(0.06 * scale, t.SizeRel, 1e-9, what + ": its letters grow with it");
            }
            else
                Assert.Near(box.Width, sized.Width, 1e-9, what + ": H leaves its width");
            if (now is ShapeItem s)
                Assert.True(s.From.Y > s.To.Y, what + ": still pointing up");
            vm.UndoCommand.Execute(null);
            Assert.Equal(item, vm.Project.Items.Single(i => i.Id == id), what + ": one undo puts it back");
        }
    }

    /// <summary>A screenshot's numbers are in its own pixels (items sit on the whole picture), whatever its size.</summary>
    [Test]
    public static void A_picture_reads_in_its_own_pixels()
    {
        var blur = new BlurItem(Guid.NewGuid(), 0, 0, new Rect(0.4, 0.4, 0.2, 0.2));
        var vm = new EditorViewModel(EditProject.For(@"C:\Pictures\shot.png", 0).With(blur), isPicture: true, EditorMode.Library,
            aspect: 2560 / 1440.0, audioStreams: 0, pictureWidth: 2560);
        vm.Select(blur);
        Assert.Equal("1280,720,512,288", string.Join(",", new[] { vm.TransformX, vm.TransformY, vm.TransformW, vm.TransformH }.Select(v => Math.Round(v!.Value))),
            "the centre and size in a 2560x1440 picture's pixels");
        vm.TransformX = 1000;
        vm.TransformY = 500;
        vm.TransformW = 600;
        Assert.Near(1000, vm.TransformX!.Value, 1, "X read back");
        Assert.Near(500, vm.TransformY!.Value, 1, "Y read back");
        Assert.Near(600, vm.TransformW!.Value, 1, "W read back");
        var box = ((BlurItem)vm.Project.Items.Single()).Box;
        Assert.Near(600 / 2560.0, box.Width, 1e-9, "the box is 600 of the picture's 2560 pixels wide");
        Assert.Near(1000 / 2560.0, box.X + box.Width / 2, 1e-9, "centred 1000 pixels in");
        Assert.Equal(0, vm.SourceWidth, "a picture is still no clip: no clip width");
    }

    /// <summary>
    /// The first press on a field that does not have the keyboard drags it. The slider's own press handler takes the
    /// keyboard and marks that press handled; the press here comes so marked (off screen the slider cannot take the
    /// keyboard or the pointer itself, and window messages never reach a window the pointer is not over), then the drag's
    /// own step moves it 60 px.
    /// </summary>
    [Test]
    public static void A_press_on_an_unfocused_field_drags_it() => TestKit.OnSta(() =>
    {
        SectionStackTests.Theme();
        var blur = Blur();
        var vm = Clip(blur);
        vm.Select(blur);
        var host = SectionStackTests.Made(vm, "TransformSection");
        var window = Kairos.Ui.WindowPlacement.OffScreen(new Window { Width = 320, Height = 200, Content = host });
        window.Show();
        var taking = DragValue.TakePointer;
        DragValue.TakePointer = _ => true; // a window in the background here cannot take the pointer; the user's, pressed, can
        try
        {
            window.UpdateLayout();
            var field = SectionStackTests.Under<System.Windows.Controls.Slider>(host).First();
            Assert.True(!field.IsKeyboardFocusWithin, "the X field does not have the keyboard");
            MouseButtonEventArgs Button(RoutedEvent routed, bool handled) =>
                new(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = routed, Handled = handled };
            field.RaiseEvent(Button(UIElement.MouseLeftButtonDownEvent, handled: true));
            var from = Mouse.GetPosition(null); // where that press was taken from
            DragValue.DragTo(field, new Point(from.X + 60, from.Y), held: true);
            Assert.Near(384 + 60, vm.TransformX!.Value, 1, "that same press dragged 60 px: the box 60 px on");
            field.RaiseEvent(Button(UIElement.MouseLeftButtonUpEvent, handled: false));
            DragValue.DragTo(field, new Point(from.X + 200, from.Y), held: true);
            Assert.Near(384 + 60, vm.TransformX!.Value, 1, "let go: the drag is over");
        }
        finally
        {
            DragValue.TakePointer = taking;
            window.Close();
        }
    });

    /// <summary>
    /// A field's drag never sticks: a move with the button up (let go where the field never heard it) ends it, and a press
    /// the field cannot hold the pointer for starts none (review D2-3).
    /// </summary>
    [Test]
    public static void A_field_drag_never_sticks() => TestKit.OnSta(() =>
    {
        SectionStackTests.Theme();
        var blur = Blur();
        var vm = Clip(blur);
        vm.Select(blur);
        var host = SectionStackTests.Made(vm, "TransformSection");
        var window = Kairos.Ui.WindowPlacement.OffScreen(new Window { Width = 320, Height = 200, Content = host });
        window.Show();
        MouseButtonEventArgs Press(bool handled) =>
            new(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonDownEvent, Handled = handled };
        var taking = DragValue.TakePointer;
        DragValue.TakePointer = _ => true; // as the user's window, pressed, can
        try
        {
            window.UpdateLayout();
            var field = SectionStackTests.Under<System.Windows.Controls.Slider>(host).First();
            field.RaiseEvent(Press(handled: true));
            var from = Mouse.GetPosition(null);
            DragValue.DragTo(field, new Point(from.X + 60, from.Y), held: false); // the button went up off the field
            DragValue.DragTo(field, new Point(from.X + 120, from.Y), held: true);
            Assert.Near(384, vm.TransformX!.Value, 1, "the button was up: the drag ended, nothing moved");
        }
        finally
        {
            DragValue.TakePointer = taking;
            window.Close();
        }

        // Never on screen, a field cannot hold the pointer: its press starts no drag that hovering would carry on.
        var loose = new System.Windows.Controls.Slider { Maximum = 1000, Value = 100 };
        DragValue.SetIsOn(loose, true);
        var press = Press(handled: false);
        loose.RaiseEvent(press);
        DragValue.DragTo(loose, new Point(500, 0), held: true);
        Assert.True(!press.Handled && loose.Value == 100, "no drag: the press is left to the field");
    });

    /// <summary>A level arrow has no height and an upright one no width: that field is off, never a number that snaps back (review D2-6).</summary>
    [Test]
    public static void A_line_has_no_field_for_the_side_it_has_not() => TestKit.OnSta(() =>
    {
        SectionStackTests.Theme();
        var level = new ShapeItem(Guid.NewGuid(), 0, 5, ShapeKind.Arrow, new Point(0.2, 0.5), new Point(0.4, 0.5), "#FFFFFF", 0.01);
        var upright = new ShapeItem(Guid.NewGuid(), 0, 5, ShapeKind.Arrow, new Point(0.5, 0.2), new Point(0.5, 0.4), "#FFFFFF", 0.01);
        var blur = Blur();
        var vm = Clip(level, upright, blur);
        var host = SectionStackTests.Made(vm, "TransformSection");
        // X, Y, W and H, then Scale, Rotation and Opacity (spec 5.2; Size kept beside Scale by Task 7): "-" is a field not shown.
        string Fields()
        {
            EditorUiTests.Shot(host, 300, 600);
            return string.Join(",", SectionStackTests.Under<System.Windows.Controls.Slider>(host).Select(f => !EditorUiTests.Shown(f) ? "-" : f.IsEnabled ? "on" : "off"));
        }
        vm.Select(level);
        Assert.Equal("on,on,on,off,on,on,on", Fields(), "a level arrow: X, Y and W, no H; sized, turned and faded as a whole");
        vm.Select(upright);
        Assert.Equal("on,on,off,on,on,on,on", Fields(), "an upright one: no W");
        vm.Select(blur);
        Assert.Equal("on,on,on,on,-,-,-", Fields(), "a box has all four; a blur box is part of the picture: no scale, turn or opacity");
    });

    [Test]
    public static void A_box_is_kept_inside_the_frame()
    {
        var blur = Blur();
        var vm = Clip(blur);
        vm.Select(blur);
        vm.TransformX = 5000;
        Assert.Near(1920 - 0.2 * 1920 / 2, vm.TransformX!.Value, 1, "pushed past the right edge: it stops at it");
        vm.TransformW = 9000;
        Assert.Near(1920, vm.TransformW!.Value, 1, "no wider than the frame");
        vm.TransformW = 0;
        Assert.Near(EditGeometry.MinSize * 1920, vm.TransformW!.Value, 1, "no smaller than a box can be");
    }

    [Test]
    public static void Two_drags_of_one_field_are_two_undo_steps()
    {
        var blur = Blur();
        var vm = Clip(blur);
        vm.Select(blur);
        double first = vm.TransformX!.Value;
        vm.TransformX = 700;
        vm.TransformX = 710; // the same drag: one step
        vm.EndAmend();
        vm.TransformX = 900;
        vm.TransformX = 910;
        Assert.Near(910, vm.TransformX!.Value, 1, "where the second drag left it");
        vm.UndoCommand.Execute(null);
        Assert.Near(710, vm.TransformX!.Value, 1, "one undo: where the first drag left it");
        vm.UndoCommand.Execute(null);
        Assert.Near(first, vm.TransformX!.Value, 1, "two: where it was");
        Assert.True(!vm.UndoCommand.CanExecute(null), "and no more");
    }

    /// <summary>The section's four numbers: each named, left to right in Arabic too, showing the box and setting it; a drag moves a pixel a pixel.</summary>
    [Test]
    public static void The_fields_show_the_box_and_set_it() => TestKit.OnSta(() =>
    {
        SectionStackTests.Theme();
        var blur = Blur();
        var vm = Clip(blur);
        vm.Select(blur);
        var host = SectionStackTests.Made(vm, "TransformSection");
        host.FlowDirection = FlowDirection.RightToLeft;
        var page = new System.Windows.Controls.Border { Child = host }; // left to right: where things show
        EditorUiTests.Shot(page, 300, 600);
        // The section's fields (spec 5.2; Size kept beside Scale by Task 7); a blur box shows the first four.
        var all = SectionStackTests.Under<System.Windows.Controls.Slider>(host).ToList();
        var names = all.Select(f => System.Windows.Automation.AutomationProperties.GetName(f)).ToList();
        Assert.Equal(string.Join(", ", new[] { "editor.position.x", "editor.position.y", "editor.width", "editor.height", "editor.scale", "editor.rotation", "editor.opacity" }.Select(Kairos.App.Text.Get)),
            string.Join(", ", names), "X, Y, W and H, then Scale, Rotation and Opacity, each named");
        Assert.True(names.All(n => n.Length > 0) && names.Distinct().Count() == 7, "each its own: " + string.Join(", ", names));
        var fields = all.Where(EditorUiTests.Shown).ToList();
        Assert.True(fields.Count == 4 && fields.SequenceEqual(all.Take(4)), $"a blur box: X, Y, W and H ({fields.Count} shown)");
        Assert.True(fields.All(f => f.FlowDirection == FlowDirection.LeftToRight), "never mirrored");
        Assert.True(fields[0].TranslatePoint(new Point(), page).X < fields[1].TranslatePoint(new Point(), page).X, "X left of Y, in Arabic too");
        Assert.Equal("384,270,384,108",string.Join(",", fields.Select(f => Math.Round(f.Value))), "the blur's centre and size in pixels");
        Assert.True(fields.All(f => f.SmallChange == 1 && Kairos.Ui.Edit.DragValue.GetIsOn(f) && Kairos.Ui.Edit.DragValue.GetStep(f) == 1), "the arrows and a drag: a pixel a step");
        Assert.Near(444, Kairos.Ui.Edit.DragValue.Moved(384, 60, fields[0].Minimum, fields[0].Maximum, Kairos.Ui.Edit.DragValue.GetStep(fields[0])), 1e-9, "dragged 60 px: 60 px on");

        fields[0].Value = 800;
        Assert.Near(800, vm.TransformX!.Value, 1, "a field sets the box");
        fields[0].Value = 5000;
        Assert.Near(1920 - 192, vm.TransformX!.Value, 1, "pushed past the edge, the box stops there");
        Assert.Near(1920 - 192, fields[0].Value, 1, "and the field says where");
    });

    [Test]
    public static void A_stroke_or_many_items_have_no_transform()
    {
        var stroke = new StrokeItem(Guid.NewGuid(), 0, 5, [[new Point(0.1, 0.1), new Point(0.3, 0.3)]], "#FFFFFF", 0.01);
        var blur = Blur();
        var image = new ImageItem(Guid.NewGuid(), 0, 5, @"C:\Pictures\logo.png", new Rect(0.5, 0.5, 0.2, 0.2));
        var sound = new SoundItem(Guid.NewGuid(), 0, 5, @"C:\Music\a.mp3");
        var vm = Clip(stroke, blur, image, sound);
        bool None() => !vm.HasTransform && vm.TransformX == null && vm.TransformY == null && vm.TransformW == null && vm.TransformH == null;
        Assert.True(None(), "nothing chosen");
        vm.Select(stroke);
        Assert.True(None(), "a stroke");
        var before = vm.Project;
        vm.TransformX = 100;
        Assert.True(ReferenceEquals(before, vm.Project), "a field set anyway changes nothing");
        vm.Select(sound);
        Assert.True(None(), "a sound has no box");
        vm.Select(blur);
        vm.Select(image, add: true);
        Assert.True(None(), "several items");
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        vm.Select(image);
        Assert.True(vm.HasTransform && vm.TransformX != null, "an image has one");
        Assert.True(raised.Contains(nameof(EditorViewModel.HasTransform)), "the panel hears it come");
    }
}
