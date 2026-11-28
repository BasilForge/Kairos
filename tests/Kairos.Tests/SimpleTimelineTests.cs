using System.Windows;
using System.Windows.Media;
using Kairos.Engine.Edit;
using Kairos.Ui.Edit;
using TextEffect = Kairos.Engine.Edit.TextEffect;

namespace Kairos.Tests;

/// <summary>Simple's timeline (the parts, then the items packed into as few rows as they need) and the list a picture has.</summary>
public static class SimpleTimelineTests
{
    static TextItem Text1(double start, double end, Guid? group = null, string words = "GG") =>
        new(Guid.NewGuid(), start, end, words, new Rect(0.1, 0.1, 0.2, 0.1), "#FFFFFF", 0.06, TextEffect.Box, "segoe", group);

    static EditProject With(params EditItem[] items) => items.Aggregate(EditProject.For(@"C:\Clips\a.mp4", 30), (p, i) => p.With(i));

    [Test]
    public static void Packing_is_greedy_and_stable()
    {
        var items = new[] { Text1(0, 5), Text1(1, 3), Text1(5, 8), Text1(2, 9), Text1(20, 22), Text1(20, 21) };
        var p = With(items);
        string Shape(IReadOnlyList<LayerRow> rows) =>
            string.Join(" | ", rows.Skip(1).Select(r => string.Join(",", r.Items.Select(id => Array.FindIndex(items, i => i.Id == id)))));
        var rows = Layers.Pack(p);
        Assert.True(rows[0].IsVideo && rows[0].Items.Count == 0, "the parts first");
        Assert.Equal("0,2,4 | 1,5 | 3", Shape(rows), "each in the first row free by its start; the same start: in the order added");
        Assert.True(rows.All(r => r.Name == ""), "no names: Simple has no names column");
        Assert.Equal(Shape(rows), Shape(Layers.Pack(p)), "the same again");
    }

    [Test]
    public static void A_caption_group_is_one_chip()
    {
        var group = Guid.NewGuid();
        var captions = Enumerable.Range(0, 40).Select(i => (EditItem)Text1(i * 0.5, i * 0.5 + 0.5, group)).ToArray();
        var text = Text1(10, 12);
        var rows = Layers.Pack(With([.. captions, text]));
        Assert.Equal(3, rows.Count, "the parts, the captions, the text");
        Assert.Equal(40, rows[1].Items.Count, "all forty in one row");
        Assert.Equal(text.Id, rows[2].Items.Single(), "a text inside their time takes the next row: the set is one unit from its first start to its last end");

        var layout = new TimelineLayout(With([.. captions]), Layers.Pack(With([.. captions])), 1000, shape: TimelineShape.Simple);
        var chip = layout.Bars(1).Single();
        Assert.Near(layout.XOf(0), chip.Box.Left, 1e-9, "one chip from the first caption's start");
        Assert.Near(layout.XOf(20), chip.Box.Right, 1e-9, "to the last one's end");
        Assert.Equal(40, layout.ItemsIn(chip.Box).Count, "a box over it takes the whole set");
    }

    [Test]
    public static void Clip_tracks_are_never_simple_rows() => TestKit.OnSta(() =>
    {
        var vm = new EditorViewModel(With(Text1(0, 5), new SoundItem(Guid.NewGuid(), 5, 10, @"C:\Music\a.mp3")), isPicture: false, EditorMode.Library, aspect: 16 / 9.0, audioStreams: 3);
        vm.VideoOpen = true;
        Assert.True(vm.Rows.Any(r => r.Track >= 0), "Advanced shows the clip's own tracks under the open video");
        var timeline = new EditTimeline(vm) { Shape = TimelineShape.Simple };
        var rows = timeline.Layout().Rows;
        Assert.True(rows.All(r => r.Track < 0), "Simple never does: their levels are in the Music sheet");
        Assert.Equal(2, rows.Count, "the parts and one row: the text and the added sound share it");
    });

    [Test]
    public static void The_simple_layout_has_no_names_column_and_scrolls_after_three_rows() => TestKit.OnSta(() =>
    {
        var p = With([.. Enumerable.Range(0, 5).Select(_ => (EditItem)Text1(0, 10))]);
        var rows = Layers.Pack(p);
        Assert.Equal(6, rows.Count, "five texts at the same time: five rows");
        var layout = new TimelineLayout(p, rows, 1000, shape: TimelineShape.Simple);
        Assert.Near(0, layout.LaneLeft, 1e-9, "the lane starts at the left edge");
        Assert.Near(1000, layout.LaneRight, 1e-9, "and runs to the right one");
        Assert.Near(0, new TimelineLayout(p, rows, 1000, namesOnRight: true, shape: TimelineShape.Simple).LaneLeft, 1e-9, "in Arabic too: time runs left to right");
        double rest = TimelineLayout.RulerHeight + 58 + TimelineLayout.BottomPad;
        Assert.Near(rest + 5 * 26, layout.ContentHeight, 1e-9, "a parts row of 58, rows of 26");
        Assert.Near(rest + 3 * 26, layout.FitHeight, 1e-9, "three rows show");
        // The Full size's card: its height less its gap under it (16), its edges (1 + 1) and its header (34).
        double card = EditorLayout.Sizes(EditorLook.Simple, SizeLevel.Full).Timeline - 16 - 2 - 34;
        Assert.True(layout.FitHeight <= card, $"the Full card shows the parts and all three rows, none cut ({layout.FitHeight} in {card}; owner, 2026-11-20)");
        var shown = new TimelineLayout(p, rows, 1000, viewHeight: layout.FitHeight, shape: TimelineShape.Simple);
        Assert.Near(2 * 26, shown.MaxVerticalScroll, 1e-9, "the other two scroll");
        Assert.Near(58 - 2 * TimelineLayout.RowPad, shown.PartBoxes()[0].Height, 1e-9, "the parts are cards in their row");
        var tall = new TimelineLayout(p, rows, 1000, viewHeight: 400, shape: TimelineShape.Simple);
        Assert.True(tall.ViewHeight == layout.FitHeight && tall.MaxVerticalScroll == 2 * 26, "given more height, still three rows: the others scroll");

        var vm = new EditorViewModel(p, isPicture: false, EditorMode.Library, aspect: 16 / 9.0, audioStreams: 3);
        var timeline = new EditTimeline(vm) { Shape = TimelineShape.Simple };
        timeline.Measure(new Size(1000, 1000));
        Assert.Near(layout.FitHeight, timeline.DesiredSize.Height, 1e-9, "the timeline asks for three rows, however much room it has");
        timeline.Measure(new Size(1000, 500));
        Assert.Near(layout.FitHeight, timeline.DesiredSize.Height, 1e-9, "and in a short editor (its floor was 188, under the three rows)");
    });

    /// <summary>
    /// Given a taller slot than its parts and three rows of chips, Simple draws only those: a press or a box below them finds
    /// no hidden chip row (the fourth row is not drawn there, so it must not be taken there).
    /// </summary>
    [Test]
    public static void Presses_below_the_rows_shown_find_no_hidden_chip()
    {
        var p = With([.. Enumerable.Range(0, 5).Select(_ => (EditItem)Text1(0, 10))]);
        var rows = Layers.Pack(p);
        var tall = new TimelineLayout(p, rows, 1000, viewHeight: 400, shape: TimelineShape.Simple);
        double below = tall.ViewHeight + 10, x = tall.XOf(5);
        Assert.True(tall.ViewHeight < 400 && tall.RowTop(4) + tall.RowHeightOf(4) > below, "the fourth row of chips would lie there, scrolled out of view");
        Assert.Equal(rows.Count, tall.RowAt(below), "a press there is below the rows");
        Assert.True(tall.BarAt(new Point(x, below)) is null, "it takes no chip");
        Assert.True(tall.ItemsIn(new Rect(0, tall.ViewHeight + 1, 1000, 200)).Count == 0, "a box there takes none");
        Assert.True(tall.ItemsIn(new Rect(0, 0, 1000, tall.ViewHeight - TimelineLayout.BottomPad)).Count == 3, "a box over the rows shown takes their three chips");
    }

    /// <summary>Scrolled down, the chips go under the parts row, which stays under the ruler: its cards still show and take presses.</summary>
    [Test]
    public static void The_parts_stay_put_while_the_chips_scroll() => TestKit.OnSta(() =>
    {
        var texts = Enumerable.Range(0, 5).Select(_ => Text1(0, 10)).ToArray();
        var p = With([.. texts]).SplitAt(15);
        var rows = Layers.Pack(p);
        var layout = new TimelineLayout(p, rows, 1000, verticalScroll: 1000, viewHeight: 400, shape: TimelineShape.Simple);
        double row = TimelineLayout.ChipRowHeight, cards = TimelineLayout.RulerHeight + TimelineLayout.PartsRowHeight / 2, partsBottom = TimelineLayout.RulerHeight + TimelineLayout.PartsRowHeight;
        Assert.Near(2 * row, layout.VerticalScroll, 1e-9, "scrolled to the end");
        Assert.Near(TimelineLayout.RulerHeight + TimelineLayout.RowPad, layout.PartBoxes()[0].Top, 1e-9, "the parts stay under the ruler");
        Assert.Equal(layout.VideoIndex, layout.RowAt(cards), "a press on the cards is the parts row's");
        Assert.True(layout.BarAt(new Point(layout.XOf(5), cards)) is null, "no chip under them takes it");
        Assert.True(layout.ItemsIn(new Rect(0, TimelineLayout.RulerHeight, 1000, TimelineLayout.PartsRowHeight)).Count == 0, "a box over the cards takes no chip hidden under them");
        Assert.Near(partsBottom - 2 * row, layout.RowTop(1), 1e-9, "the chips moved up by the scroll");
        var last = layout.Bars(5).Single();
        Assert.True(last.Box.Bottom <= layout.ViewHeight && last.Box.Top >= partsBottom, "the last row shows whole, under the parts");
        Assert.Equal(last.Bar.Item.Id, layout.BarAt(new Point(layout.XOf(5), last.Box.Top + last.Box.Height / 2))?.Bar.Item.Id, "and can be pressed");
        var thumb = layout.VerticalThumb()!.Value;
        Assert.True(thumb.Top >= partsBottom - 1e-9 && thumb.Bottom <= layout.ViewHeight + 1e-9, "the scrollbar runs beside the chips, under the parts");

        var vm = new EditorViewModel(p, isPicture: false, EditorMode.Library, aspect: 16 / 9.0, audioStreams: 3);
        var timeline = new EditTimeline(vm) { Shape = TimelineShape.Simple };
        EditorUiTests.Shot(timeline, 1000, 400);
        for (int i = 0; i < 3; i++)
            timeline.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, -120) { RoutedEvent = UIElement.MouseWheelEvent });
        var scrolled = timeline.Layout();
        Assert.Near(2 * row, scrolled.VerticalScroll, 1e-9, "the wheel scrolls the chips");
        var part = scrolled.PartBoxes()[1];
        timeline.Press(new Point(part.Left + part.Width / 2, cards));
        Assert.True(vm.IsPartChosen(1) && vm.SelectedItems.Count == 0, "a press on a card chooses its part");
        var chip = scrolled.Bars(5).Single();
        timeline.Press(new Point(chip.Box.Left + chip.Box.Width / 2, chip.Box.Top + chip.Box.Height / 2));
        Assert.Equal(chip.Bar.Item.Id, vm.SelectedItem?.Id, "a press on the last row's chip chooses it");
    });

    /// <summary>A press on a chip chooses it (a chip of captions: all of them, so their sheet opens); on a part, the part.</summary>
    [Test]
    public static void A_simple_press_chooses_a_chip_or_a_part() => TestKit.OnSta(() =>
    {
        var group = Guid.NewGuid();
        var captions = Enumerable.Range(0, 40).Select(i => (EditItem)Text1(i * 0.25, i * 0.25 + 0.25, group)).ToArray();
        var text = Text1(20, 25);
        var vm = new EditorViewModel(With([.. captions, text]).SplitAt(15), isPicture: false, EditorMode.Library, aspect: 16 / 9.0, audioStreams: 3);
        var timeline = new EditTimeline(vm) { Shape = TimelineShape.Simple };
        EditorUiTests.Shot(timeline, 1000, 300);
        var layout = timeline.Layout();
        var chip = layout.Bars(1).Single(b => b.Bar.Item is TextItem { Group: not null }).Box;
        timeline.Press(new Point(chip.Left + chip.Width / 2, chip.Top + chip.Height / 2));
        Assert.Equal(40, vm.SelectedItems.Count, "the captions chip chooses all forty");
        Assert.True(layout.BarAt(new Point(chip.Left + 1, chip.Top + chip.Height / 2)) is { Edge: false }, "its ends do not trim: it only moves");
        var own = layout.Bars(1).Single(b => b.Bar.Item.Id == text.Id).Box;
        timeline.Press(new Point(own.Left + own.Width / 2, own.Top + own.Height / 2));
        Assert.True(vm.SelectedItem?.Id == text.Id && vm.SelectedItems.Count == 1, "a text's chip chooses the text alone");
        var part = layout.PartBoxes()[0];
        timeline.Press(new Point(part.Left + part.Width / 2, part.Top + part.Height / 2));
        Assert.True(vm.IsPartChosen(0) && vm.SelectedItems.Count == 0, "a part card chooses the part");
    });

    /// <summary>Shift on a chip of captions takes the whole chip, as Ctrl does (it chose one caption the chip never showed chosen).</summary>
    [Test]
    public static void Shift_on_a_captions_chip_takes_all_of_it() => TestKit.OnSta(() =>
    {
        var group = Guid.NewGuid();
        var captions = Enumerable.Range(0, 40).Select(i => (EditItem)Text1(2 + i * 0.25, 2 + i * 0.25 + 0.25, group)).ToArray();
        var text = Text1(0, 1); // before them in the same row
        var vm = new EditorViewModel(With([.. captions, text]), isPicture: false, EditorMode.Library, aspect: 16 / 9.0, audioStreams: 3);
        var timeline = new EditTimeline(vm) { Shape = TimelineShape.Simple };
        EditorUiTests.Shot(timeline, 1000, 300);
        var layout = timeline.Layout();
        var chip = layout.Bars(1).Single(b => b.Bar.Item is TextItem { Group: not null }).Box;
        var own = layout.Bars(1).Single(b => b.Bar.Item.Id == text.Id).Box;
        var shift = System.Windows.Input.ModifierKeys.Shift;
        timeline.Press(new Point(chip.Left + chip.Width / 2, chip.Top + chip.Height / 2), keys: shift);
        Assert.Equal(40, vm.SelectedItems.Count, "nothing chosen before: all forty captions");
        timeline.Press(new Point(own.Left + own.Width / 2, own.Top + own.Height / 2));
        timeline.Press(new Point(chip.Left + chip.Width / 2, chip.Top + chip.Height / 2), keys: shift);
        Assert.Equal(41, vm.SelectedItems.Count, "the text chosen before: it and all forty captions");
    });

    /// <summary>While a chip is dragged the rows stay as they were at the press: it lies over its neighbour until let go (review D2-5).</summary>
    [Test]
    public static void Chips_keep_their_rows_while_one_is_dragged() => TestKit.OnSta(() =>
    {
        var a = Text1(0, 5);
        var b = Text1(6, 10);
        var vm = new EditorViewModel(With(a, b), isPicture: false, EditorMode.Library, aspect: 16 / 9.0, audioStreams: 3);
        var timeline = new EditTimeline(vm) { Shape = TimelineShape.Simple };
        EditorUiTests.Shot(timeline, 1000, 300);
        Assert.Equal(2, timeline.Layout().Rows.Count, "the parts and one row: the two side by side");
        var chip = timeline.Layout().Bars(1).Single(x => x.Bar.Item.Id == a.Id).Box;
        timeline.Press(new Point(chip.Left + chip.Width / 2, chip.Top + chip.Height / 2));
        vm.Amend("move:" + a.Id, vm.Project.With(a with { Start = 5, End = 10 })); // as the drag does: over b
        Assert.Equal(2, timeline.Layout().Rows.Count, "dragged over b: the rows stay as they were");
        EditorUiTests.Shot(timeline, 1000, 300); // laid out and drawn mid-drag
        timeline.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
            { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
        Assert.Equal(3, timeline.Layout().Rows.Count, "let go: they pack again, one row each");
        Assert.True(!timeline.IsMeasureValid && !timeline.IsArrangeValid, "and are measured and drawn again (not left in the press's rows)");
    });

    /// <summary>
    /// A sound chip's wave starts after its icon and its name, whichever way the name reads, and stays inside the chip; a chip
    /// too narrow for any draws none (review D4-6).
    /// </summary>
    [Test]
    public static void A_sound_chips_wave_starts_after_its_name() => TestKit.OnSta(() =>
    {
        foreach (string name in new[] { "Phonk", "موسيقى" })
        {
            var sound = new SoundItem(Guid.NewGuid(), 0, 10, $@"C:\Music\{name}.mp3");
            var vm = new EditorViewModel(With(sound), isPicture: false, EditorMode.Library, aspect: 16 / 9.0, audioStreams: 3);
            var timeline = new EditTimeline(vm) { Shape = TimelineShape.Simple };
            EditorUiTests.Shot(timeline, 900, 200);
            timeline.SoundPeaks[sound.File] = Enumerable.Repeat(1f, 10_000).ToArray(); // as if read from the file
            foreach (var chip in new[] { new Rect(100, 100, 400, TimelineLayout.ChipRowHeight - 2 * TimelineLayout.RowPad), new Rect(100, 100, 40, TimelineLayout.ChipRowHeight - 2 * TimelineLayout.RowPad) })
            {
                var visual = new DrawingVisual();
                using (var dc = visual.RenderOpen())
                    timeline.DrawBar(dc, timeline.Layout(), sound, chip, chosen: false);
                var names = GlyphRuns(visual.Drawing, Transform.Identity).ToList();
                var wave = Geometries(visual.Drawing, Transform.Identity).Where(g => g.Drawing is { Brush: null, Geometry: StreamGeometry }).Select(g => g.Box)
                    .Where(b => !b.IsEmpty).ToList();
                string what = $"{name} in {chip.Width}";
                if (chip.Width > 100)
                    Assert.True(names.Count > 0 && wave.Count > 0, what + ": its name and its wave show");
                double nameEnd = names.Count > 0 ? names.Max(r => r.Box.Right) : chip.Left;
                Assert.True(wave.All(w => w.Left >= nameEnd && w.Right <= chip.Right + 0.5), $"{what}: the wave from {wave.Select(w => w.Left).DefaultIfEmpty().Min():0.#} after the name's end {nameEnd:0.#}, inside the chip");
            }
        }
    });

    /// <summary>One item, one name: its bar or chip says what its layer's row and the properties' header say (review D2-4).</summary>
    [Test]
    public static void A_bar_is_named_as_its_layer() => TestKit.OnSta(() =>
    {
        var line = new StrokeItem(Guid.NewGuid(), 0, 5, [[new Point(0.1, 0.1), new Point(0.3, 0.3)]], "#FFFFFF", 0.01);
        var shapes = Enum.GetValues<ShapeKind>().Select(k => (EditItem)new ShapeItem(Guid.NewGuid(), 0, 5, k, new Point(0.2, 0.2), new Point(0.4, 0.4), "#FFFFFF", 0.01));
        var p = With([line, .. shapes]);
        var vm = new EditorViewModel(p, isPicture: false, EditorMode.Library, aspect: 16 / 9.0, audioStreams: 3);
        foreach (var shape in new[] { TimelineShape.Layers, TimelineShape.Simple })
        {
            var timeline = new EditTimeline(vm) { Shape = shape };
            EditorUiTests.Shot(timeline, 900, 300);
            foreach (var item in p.Items)
            {
                var visual = new DrawingVisual();
                using (var dc = visual.RenderOpen())
                    timeline.DrawBar(dc, timeline.Layout(), item, new Rect(100, 100, 300, TimelineLayout.ChipRowHeight - 2 * TimelineLayout.RowPad), chosen: false);
                string drawn = string.Concat(GlyphRuns(visual.Drawing, Transform.Identity).Select(r => new string([.. r.Run.Characters])));
                Assert.Equal(Layers.Build(p).Single(r => r.Items.Contains(item.Id)).Name, drawn, $"{shape}: {item.GetType().Name} {(item as ShapeItem)?.Kind}");
            }
        }
    });

    /// <summary>The shapes a drawing holds, each with its box where it is drawn.</summary>
    static IEnumerable<(GeometryDrawing Drawing, Rect Box)> Geometries(Drawing? drawing, Transform at)
    {
        switch (drawing)
        {
            case GeometryDrawing shape:
                yield return (shape, at.TransformBounds(shape.Bounds));
                break;
            case DrawingGroup group:
                var inner = group.Transform is { } t ? new TransformGroup { Children = { t, at } } : at;
                foreach (var child in group.Children)
                    foreach (var found in Geometries(child, inner))
                        yield return found;
                break;
        }
    }

    /// <summary>A long name, Latin or Arabic, is cut with an ellipsis inside its chip: no letter is drawn past the chip's edge.</summary>
    [Test]
    public static void A_chip_trims_its_name_inside_its_bar() => TestKit.OnSta(() =>
    {
        foreach (string name in new[] { "Phonk drift extended remix", "موسيقى الجولة الأخيرة الطويلة" })
        {
            var sound = new SoundItem(Guid.NewGuid(), 0, 10, $@"C:\Music\{name}.mp3");
            var vm = new EditorViewModel(With(sound), isPicture: false, EditorMode.Library, aspect: 16 / 9.0, audioStreams: 3);
            var timeline = new EditTimeline(vm) { Shape = TimelineShape.Simple };
            EditorUiTests.Shot(timeline, 900, 200);
            var chip = new Rect(100, 100, 60, TimelineLayout.ChipRowHeight - 2 * TimelineLayout.RowPad);
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
                timeline.DrawBar(dc, timeline.Layout(), sound, chip, chosen: false);
            var runs = GlyphRuns(visual.Drawing, Transform.Identity).ToList();
            Assert.True(runs.Count > 0, name + ": its name shows");
            Assert.True(runs.Any(r => r.Run.Characters.Contains('…')), name + ": cut with an ellipsis");
            foreach (var (run, box) in runs)
                Assert.True(box.Left >= chip.Left - 0.5 && box.Right <= chip.Right + 0.5, $"{name}: a letter past the chip ({box.Left:0.#}..{box.Right:0.#} in {chip.Left}..{chip.Right})");
        }
    });

    /// <summary>A picture has no time: Advanced lists its layers by name, as wide as the list, and a press on one chooses it.</summary>
    [Test]
    public static void A_picture_lists_its_layers_without_times() => TestKit.OnSta(() =>
    {
        var first = Text1(0, 0, words: "First");
        var second = Text1(0, 0, words: "Second");
        var vm = new EditorViewModel(EditProject.For(@"C:\Clips\b.png", 0).With(first).With(second), isPicture: true, EditorMode.Library, aspect: 2, audioStreams: 0);
        var timeline = new EditTimeline(vm) { Shape = TimelineShape.NamesOnly };
        EditorUiTests.Shot(timeline, 300, 200);
        var layout = timeline.Layout();
        Assert.Equal(2, layout.Rows.Count, "two texts: two rows, no video row");
        Assert.True(timeline.RulerLabels.Count == 0 && layout.RowAt(2) == 0, "no ruler: the first row starts at the top");
        Assert.True(layout.InNames(0) && layout.InNames(299), "the names fill the list's width");
        string firstRow = string.Concat(GlyphRuns(VisualTreeHelper.GetDrawing(timeline), Transform.Identity)
            .Where(r => r.Box.Top >= layout.RowTop(0) - 1 && r.Box.Bottom <= layout.RowTop(0) + layout.RowHeightOf(0) + 1).Select(r => new string([.. r.Run.Characters])));
        Assert.Equal("Second", firstRow, "the first row's name is drawn: the newest text's words");
        timeline.Press(new Point(150, layout.RowTop(1) + layout.RowHeightOf(1) / 2));
        Assert.Equal(first.Id, vm.SelectedItem?.Id, "a press on row 1 chooses its text (the newest is on top)");
    });

    /// <summary>A picture's list that scrolls: its scrollbar takes presses on its thumb only, a row's end beside it still chooses the row.</summary>
    [Test]
    public static void A_picture_list_row_beside_the_scrollbar_is_still_chosen() => TestKit.OnSta(() =>
    {
        var p = EditProject.For(@"C:\Clips\b.png", 0);
        for (int i = 0; i < 10; i++)
            p = p.With(Text1(0, 0, words: "Text " + i));
        var vm = new EditorViewModel(p, isPicture: true, EditorMode.Library, aspect: 2, audioStreams: 0);
        var timeline = new EditTimeline(vm) { Shape = TimelineShape.NamesOnly };
        EditorUiTests.Shot(timeline, 300, 120);
        var layout = timeline.Layout();
        var thumb = layout.VerticalThumb()!.Value;
        double band = thumb.Left + thumb.Width / 2, row = layout.RowTop(3) + layout.RowHeightOf(3) / 2;
        Assert.True(row > thumb.Bottom + 3, "row 3 is below the thumb");
        timeline.Press(new Point(band, row));
        Assert.Equal(layout.Rows[3].Items.Single(), vm.SelectedItem?.Id, "the row's end beside the scrollbar chooses it");
        timeline.Press(new Point(band, thumb.Top + thumb.Height / 2));
        Assert.Equal(layout.Rows[3].Items.Single(), vm.SelectedItem?.Id, "the thumb itself scrolls and chooses nothing");
    });

    /// <summary>The glyph runs a drawing holds, each with its box where it is drawn.</summary>
    internal static IEnumerable<(GlyphRun Run, Rect Box)> GlyphRuns(Drawing? drawing, Transform at)
    {
        switch (drawing)
        {
            case GlyphRunDrawing glyphs:
                yield return (glyphs.GlyphRun, at.TransformBounds(glyphs.Bounds));
                break;
            case DrawingGroup group:
                var inner = group.Transform is { } t ? new TransformGroup { Children = { t, at } } : at;
                foreach (var child in group.Children)
                    foreach (var run in GlyphRuns(child, inner))
                        yield return run;
                break;
        }
    }
}
