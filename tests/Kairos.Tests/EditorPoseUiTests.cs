using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Kairos.Engine.Edit;
using Kairos.Ui.Edit;
using TextEffect = Kairos.Engine.Edit.TextEffect;

namespace Kairos.Tests;

/// <summary>Sizing, turning and fading items on the picture, their keys, and what a press lands on (no window is shown).</summary>
public static class EditorPoseUiTests
{
    const int W = 640, H = 360;

    /// <summary>A boxed text in the middle of the picture: 128×36 pixels of a 640×360 one, its middle at (320, 162).</summary>
    static TextItem Boxed(double start = 0, double end = 30) =>
        new(Guid.NewGuid(), start, end, "GG", new Rect(0.4, 0.4, 0.2, 0.1), "#FFFFFF", 0.06, TextEffect.Box);

    static EditCanvas Canvas(EditorViewModel vm)
    {
        var canvas = new EditCanvas(vm);
        EditorUiTests.Shot(canvas, W, H);
        return canvas;
    }

    static EditItem Now(EditorViewModel vm, EditItem item) => vm.Project.Items.Single(i => i.Id == item.Id);

    static void DragBy(EditCanvas canvas, Point from, params Point[] to)
    {
        Assert.True(canvas.Press(from), "something is held");
        foreach (var point in to)
            canvas.Drag(point);
        canvas.Release(to[^1]);
    }

    static byte[] Drawn(EditItem item, double source)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
            ItemRenderer.DrawAt(dc, item, new Size(W, H), source);
        var bitmap = new RenderTargetBitmap(W, H, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var pixels = new byte[W * H * 4];
        bitmap.CopyPixels(pixels, W * 4, 0);
        return pixels;
    }

    static byte Alpha(byte[] pixels, int x, int y) => pixels[(y * W + x) * 4 + 3];

    [Test]
    public static void A_turned_scaled_faded_item_is_drawn_so() => TestKit.OnSta(() =>
    {
        // A quarter turn, twice the size, half see-through, a tenth of the width to the right: 72×256 about (384, 162).
        var item = (Boxed() with { Rotation = 90, Scale = 2, Opacity = 0.5 }).WithKey(new PoseKey(0, KeyProp.Position, 0.1, 0));
        var pixels = Drawn(item, 1);
        Assert.True(Alpha(pixels, 384, 60) > 0 && Alpha(pixels, 384, 270) > 0, "standing, twice as tall as it was wide");
        Assert.Equal((byte)0, Alpha(pixels, 270, 162), "not where it lay");
        Assert.Equal((byte)0, Alpha(pixels, 384, 20), "nor past its ends");
        Assert.True(Math.Abs(Alpha(pixels, 384, 50) - 0xB8 / 2) <= 3, $"its dark box half see-through: {Alpha(pixels, 384, 50)}");
        var rest = Drawn(Boxed(), 1);
        Assert.True(Alpha(rest, 270, 162) > 0 && Alpha(rest, 384, 60) == 0, "(at rest it lies in its box)");
    });

    [Test]
    public static void A_typed_text_shows_its_first_letters_where_they_will_stay() => TestKit.OnSta(() =>
    {
        var text = new TextItem(Guid.NewGuid(), 1, 9, "WWWWWWWW", new Rect(0.1, 0.4, 0.8, 0.2), "#FFFFFF", 0.15, TextEffect.Outline) { In = TextMotion.Type };
        (int Left, int Right) Lit(byte[] pixels)
        {
            int left = W, right = -1;
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                    if (Alpha(pixels, x, y) > 40)
                    {
                        left = Math.Min(left, x);
                        right = Math.Max(right, x);
                    }
            return (left, right);
        }
        var whole = Lit(Drawn(text, 5));
        var half = Lit(Drawn(text, 1 + TextItem.TypeSeconds(text) / 2));
        Assert.Equal(-1, Lit(Drawn(text, 1)).Right, "nothing typed at its start");
        Assert.True(Math.Abs(half.Left - whole.Left) <= 1, $"the first letter is where it stays: {half.Left}, whole {whole.Left}");
        double typed = (half.Right - half.Left) / (double)(whole.Right - whole.Left);
        Assert.True(typed is > 0.35 and < 0.65, $"half of its letters, half of its width: {typed:0.00}");
        // The saved clip gets one picture for each count of letters.
        string folder = Path.Combine(Path.GetTempPath(), "kairos-type-" + Guid.NewGuid().ToString("N"));
        try
        {
            Assert.True(ItemRenderer.HasStates(text) && !ItemRenderer.HasStates(text with { In = TextMotion.Fade }), "a typed text is saved as pictures one after another");
            var states = ItemRenderer.RenderStates(text, W, H, folder).States!;
            Assert.Equal(9, states.Count, "none yet, then one for each of its eight letters");
            Assert.True(states[0].Start == 1 && states[^1].End == 9 && states.Zip(states.Skip(1)).All(p => Math.Abs(p.First.End - p.Second.Start) < 1e-9), "one after another, all of its time");
            Assert.Near(1 + TextItem.TypeSeconds(text), states[^1].Start, 1e-9, "the whole line from when it is typed");
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
        }
    });

    [Test]
    public static void Dragging_the_turn_handle_turns_the_item() => TestKit.OnSta(() =>
    {
        var vm = Video();
        var text = Boxed();
        vm.Apply(vm.Project.With(text));
        vm.Select(text);
        var canvas = Canvas(vm);
        var (corners, handle) = EditCanvas.FrameOf(text, 0, new Rect(0, 0, W, H));
        Assert.True(Math.Abs(handle.X - 320) < 1e-6 && Math.Abs(handle.Y - (144 - 26)) < 1e-6, $"above the middle of its top edge: {handle}");
        Assert.Equal(System.Windows.Input.Cursors.Hand, EditCanvas.HoverAt(vm, new Rect(0, 0, W, H), handle), "the pointer says it turns");
        // To the right of its middle: a quarter turn (near enough snaps to it).
        DragBy(canvas, handle, new Point(400, 150), new Point(420, 160));
        Assert.Near(90, Now(vm, text).Rotation, 1e-9, "a quarter turn clockwise, snapped");
        // The handle went with it: now to the right of the item.
        var turned = EditCanvas.FrameOf(Now(vm, text), 0, new Rect(0, 0, W, H));
        Assert.True(turned.Turn.X > 320 + 18 + 20 && Math.Abs(turned.Turn.Y - 162) < 1e-6, $"the handle turned with it: {turned.Turn}");
        DragBy(canvas, turned.Turn, new Point(420, 262));
        Assert.Near(135, Now(vm, text).Rotation, 1e-6, "half-way between two quarters stays as dragged");
        Assert.True(Now(vm, text) is TextItem { Box: var box } && box == text.Box, "turning does not move or size it");
    });

    [Test]
    public static void A_press_on_a_turned_item_lands_on_it() => TestKit.OnSta(() =>
    {
        var vm = Video();
        var text = Boxed() with { Rotation = 90 };
        vm.Apply(vm.Project.With(text));
        var canvas = Canvas(vm);
        // Standing: 36 wide and 128 tall about (320, 162).
        Assert.True(!canvas.Press(new Point(270, 162)) && vm.SelectedItem == null, "where it lay before the turn: nothing");
        Assert.True(canvas.Press(new Point(320, 110)), "above its middle, where it stands now");
        canvas.Release(new Point(320, 110));
        Assert.Equal(text.Id, vm.SelectedItem?.Id, "chosen");
        Assert.Equal(System.Windows.Input.Cursors.SizeAll, EditCanvas.HoverAt(vm, new Rect(0, 0, W, H), new Point(320, 215)), "the pointer knows it too");
        // A corner of a turned item sizes it as a whole about its middle.
        var corner = EditCanvas.FrameOf(text, 0, new Rect(0, 0, W, H)).Corners[0];
        DragBy(canvas, corner, new Point(320 + (corner.X - 320) * 2, 162 + (corner.Y - 162) * 2));
        Assert.Near(2, Now(vm, text).Scale, 1e-6, "twice as far from its middle: twice the size");
        Assert.True(Now(vm, text) is TextItem { Box: var box } && box == text.Box, "its box is as it was");
    });

    [Test]
    public static void A_locked_items_press_goes_through() => TestKit.OnSta(() =>
    {
        var vm = Video();
        var under = Boxed();
        var over = new ImageItem(Guid.NewGuid(), 0, 30, @"C:\Pictures\none.png", new Rect(0.3, 0.3, 0.4, 0.3));
        vm.Apply(Tracks.Packed(vm.Project).With(under).With(over));
        var canvas = Canvas(vm);
        canvas.Press(new Point(320, 162));
        canvas.Release(new Point(320, 162));
        Assert.Equal(over.Id, vm.SelectedItem?.Id, "the picture lies over the text: it takes the press");
        vm.ClearChoice();
        var track = vm.Project.Tracks.Single(t => t.Family == TrackFamily.Over);
        vm.Apply(Tracks.WithTrack(vm.Project, track with { Locked = true }));
        canvas.Press(new Point(320, 162));
        canvas.Release(new Point(320, 162));
        Assert.Equal(under.Id, vm.SelectedItem?.Id, "locked: the press goes through to the text under it");
        Assert.True(!canvas.Press(new Point(210, 120)) && vm.SelectedItem == null, "on the locked picture alone: nothing");
        vm.Select(Now(vm, over));
        Assert.True(!vm.HasPose, "a locked item is not sized or turned");
        vm.Apply(Tracks.WithTrack(vm.Project, track with { Locked = false, Hidden = true }));
        Assert.True(!canvas.Press(new Point(210, 120)), "hidden: it is not on the picture at all");
    });

    [Test]
    public static void Changing_a_keyed_value_writes_a_key_at_the_playhead() => TestKit.OnSta(() =>
    {
        var vm = Video();
        var text = Boxed(1, 21);
        vm.Apply(vm.Project.With(text));
        vm.Select(text);
        vm.PlayheadOutput = 3;
        vm.TransformScale = 150;
        Assert.True(Now(vm, text) is { Scale: 1.5, Keys.Count: 0 }, "no key: its own size");
        vm.ToggleKeyCommand.Execute(KeyProp.Scale);
        Assert.True(Now(vm, text).Keys.Single() is { At: 2, Prop: KeyProp.Scale, A: 1.5 }, "the diamond: a key at the playhead (seconds into the item) with the size it has");
        vm.PlayheadOutput = 7;
        Assert.True(!vm.HasKey(KeyProp.Scale) && vm.HasKeys(KeyProp.Scale), "no key here, but the size has keys");
        vm.TransformScale = 250;
        Assert.True(Now(vm, text).Keys.Count == 2 && Now(vm, text).Keys[1] is { At: 6, A: 2.5 } && vm.HasKey(KeyProp.Scale), "changing it here writes a key here");
        Assert.Near(1.5, Now(vm, text).Scale, 1e-9, "the item's own size is left alone");
        vm.PlayheadOutput = 5;
        Assert.Near(200, vm.TransformScale, 1e-6, "half-way between the keys the field shows the size there");
        vm.TransformRotation = 30;
        vm.TransformOpacity = 40;
        Assert.True(Now(vm, text) is { Rotation: 30, Opacity: 0.4, Keys.Count: 2 }, "what has no keys stays the item's own");
        vm.KeyEase = Ease.Linear;
        Assert.True(Now(vm, text).Keys[0].Ease == Ease.Linear && Now(vm, text).Keys[1].Ease == Ease.Smooth && vm.KeyEase == Ease.Linear, "the ease of the key the value is leaving");
        // Dragging the item itself when its place has keys sets its place at the playhead.
        vm.ToggleKeyCommand.Execute(KeyProp.Position);
        vm.PlayheadOutput = 9;
        var canvas = Canvas(vm);
        var middle = EditCanvas.FrameOf(Now(vm, text), 9, new Rect(0, 0, W, H)).Corners;
        var held = new Point((middle[0].X + middle[3].X) / 2, (middle[0].Y + middle[3].Y) / 2);
        DragBy(canvas, held, new Point(held.X + 32, held.Y), new Point(held.X + 64, held.Y + 36));
        var place = Now(vm, text).Keys.Where(k => k.Prop == KeyProp.Position).ToList();
        Assert.True(place.Count == 2 && place[1].At == 8 && Math.Abs(place[1].A - 0.1) < 1e-9 && Math.Abs(place[1].B - 0.1) < 1e-9, "a key of its place where it was dropped");
        Assert.True(Now(vm, text) is TextItem { Box: var box } && box == text.Box, "its own place is left alone");
    });

    [Test]
    public static void The_diamond_adds_and_takes_the_key_at_the_playhead() => TestKit.OnSta(() =>
    {
        var vm = Video();
        var text = Boxed(1, 21);
        vm.Apply(vm.Project.With(text));
        vm.Select(text);
        vm.PlayheadOutput = 3;
        foreach (var prop in Enum.GetValues<KeyProp>())
        {
            Assert.True(!vm.HasKey(prop), $"{prop}: none at first");
            vm.ToggleKeyCommand.Execute(prop);
            Assert.True(vm.HasKey(prop) && Now(vm, text).Keys.Count(k => k.Prop == prop) == 1, $"{prop}: added");
        }
        vm.PlayheadOutput = 6;
        vm.TransformOpacity = 20;
        vm.TransformRotation = 90;
        vm.PlayheadOutput = 3;
        vm.ToggleKeyCommand.Execute(KeyProp.Opacity);
        Assert.True(!vm.HasKey(KeyProp.Opacity) && Now(vm, text).Keys.Count(k => k.Prop == KeyProp.Opacity) == 1, "taken: the other key stays");
        vm.PlayheadOutput = 6;
        vm.ToggleKeyCommand.Execute(KeyProp.Opacity);
        Assert.True(Now(vm, text).Keys.All(k => k.Prop != KeyProp.Opacity), "the last one taken");
        Assert.Near(0.2, Now(vm, text).Opacity, 1e-9, "the item keeps the value its last key had: nothing jumps");
        vm.UndoCommand.Execute(null);
        Assert.True(vm.HasKey(KeyProp.Opacity), "one step to undo");
    });

    [Test]
    public static void One_drag_is_one_undo_step() => TestKit.OnSta(() =>
    {
        var vm = Video();
        var text = Boxed();
        vm.Apply(vm.Project.With(text));
        vm.Select(text);
        var canvas = Canvas(vm);
        var handle = EditCanvas.FrameOf(text, 0, new Rect(0, 0, W, H)).Turn;
        DragBy(canvas, handle, new Point(350, 100), new Point(390, 120), new Point(410, 150), new Point(400, 240));
        Assert.True(Now(vm, text).Rotation is > 90 and < 180, "turned past a quarter");
        vm.UndoCommand.Execute(null);
        Assert.True(Now(vm, text).Rotation == 0 && vm.Project.Items.Count == 1, "one undo: as it was before the drag");
        // A slider dragged through many values is one step too.
        foreach (double value in new[] { 90.0, 70, 50, 30 })
            vm.TransformOpacity = value;
        vm.EndAmend();
        Assert.Near(0.3, Now(vm, text).Opacity, 1e-9, "where the slider was let go");
        vm.UndoCommand.Execute(null);
        Assert.Equal(1.0, Now(vm, text).Opacity, "one undo for the whole drag");
        // A press let go without a drag changes nothing.
        Assert.True(canvas.Press(handle), "held");
        canvas.Release(handle);
        Assert.True(Now(vm, text).Rotation == 0 && !vm.UndoCommand.CanExecute(null) == false, "a click on the handle turns nothing");
    });
}
