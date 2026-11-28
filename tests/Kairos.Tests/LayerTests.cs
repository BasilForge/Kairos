using Kairos.App;
using Kairos.Engine.Edit;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

/// <summary>The timeline shows only what is there: the video, and a layer for each thing added.</summary>
public static class LayerTests
{
    static TextItem Text1(double start, double end, Guid? group = null) =>
        new(Guid.NewGuid(), start, end, "GG", new System.Windows.Rect(0.1, 0.1, 0.2, 0.1), "#FFFFFF", 0.06, TextEffect.Box, "segoe", group);

    [Test]
    public static void A_fresh_clip_has_one_layer()
    {
        Assert.Equal(1, Layers.Build(EditProject.For("a.mp4", 30)).Count, "only the video");
    }

    [Test]
    public static void Each_text_is_its_own_layer()
    {
        var first = Text1(0, 5);
        var second = Text1(6, 9);
        var rows = Layers.Build(EditProject.For("a.mp4", 30).With(first).With(second));
        Assert.Equal(3, rows.Count, "two texts and the video");
        Assert.Equal(second.Id, rows[0].Items.Single(), "the newest on top");
        Assert.Equal(first.Id, rows[1].Items.Single(), "then the first");
    }

    [Test]
    public static void Forty_captions_are_one_layer()
    {
        var group = Guid.NewGuid();
        var p = EditProject.For("a.mp4", 60);
        for (int i = 0; i < 40; i++)
            p = p.With(Text1(i, i + 1, group));
        var rows = Layers.Build(p);
        Assert.Equal(2, rows.Count, "captions and the video");
        Assert.Equal(40, rows[0].Items.Count, "all forty on it");
        Assert.Equal(Text.Get("editor.layer.captions"), rows[0].Name, "named Captions");
    }

    [Test]
    public static void Opening_the_video_shows_its_tracks_under_it()
    {
        var p = EditProject.For("a.mp4", 30).With(Text1(0, 5));
        (string, string)[] tracks = [("Game", "speaker-high"), ("Discord", "speaker-high")];
        Assert.Equal(2, Layers.Build(p, false, tracks).Count, "closed");
        var open = Layers.Build(p, true, tracks);
        Assert.Equal(4, open.Count, "open");
        Assert.Equal(1, Layers.VideoIndex(open), "the video under the text");
        Assert.Equal(("Game", 0), (open[2].Name, open[2].Track), "the first track under the video");
        Assert.Equal(("Discord", 1), (open[3].Name, open[3].Track), "then the second");
    }

    /// <summary>After Effects' order: what is drawn last (on top) first, then the video, then the added sounds.</summary>
    [Test]
    public static void Layers_run_newest_first_then_video_then_sounds()
    {
        Text.Language = "en";
        var a = Text1(0, 5) with { Text = "A" };
        var b = new BlurItem(Guid.NewGuid(), 0, 5, new System.Windows.Rect(0.1, 0.1, 0.2, 0.2));
        var s = new SoundItem(Guid.NewGuid(), 0, 5, @"C:\Music\Theme song.mp3");
        var c = Text1(0, 5) with { Text = "C" };
        var rows = Layers.Build(EditProject.For("a.mp4", 30).With(a).With(b).With(s).With(c));
        Assert.Equal("C,Blur,A,Video,Theme song", string.Join(",", rows.Select(r => r.Name)), "C, B, A, the video, then S");
        Assert.Equal(3, Layers.VideoIndex(rows), "the video's row");
        Assert.True(rows[3].IsVideo && rows[4].Items.Single() == s.Id, "the video, then the sound");
        Assert.Equal("text-t,drop-half,text-t,film-strip,music-notes", string.Join(",", rows.Select(r => r.Glyph)), "Phosphor icons by kind");

        var stroke = new StrokeItem(Guid.NewGuid(), 0, 5, [[new System.Windows.Point(0, 0), new System.Windows.Point(0.1, 0.1)]], "#FFFFFF", 0.01);
        ShapeItem Shape(ShapeKind kind) => new(Guid.NewGuid(), 0, 5, kind, new System.Windows.Point(0.1, 0.1), new System.Windows.Point(0.3, 0.3), "#FFFFFF", 0.01);
        var image = new ImageItem(Guid.NewGuid(), 0, 5, @"C:\Pictures\logo.final.png", new System.Windows.Rect(0.1, 0.1, 0.2, 0.2));
        var caption = Text1(0, 5, Guid.NewGuid());
        var more = Layers.Build(EditProject.For("a.mp4", 30).With(stroke).With(Shape(ShapeKind.Arrow)).With(Shape(ShapeKind.Ellipse))
            .With(Shape(ShapeKind.Rectangle)).With(image).With(caption));
        Assert.Equal("Captions,logo.final,Box,Circle,Arrow,Drawing,Video", string.Join(",", more.Select(r => r.Name)), "named by what they are");
        Assert.Equal("closed-captioning,image,shapes,shapes,shapes,scribble,film-strip", string.Join(",", more.Select(r => r.Glyph)), "and their icons");
        Assert.True(rows.Concat(more).All(r => Kairos.Ui.Phosphor.Names.Contains(r.Glyph)), "every icon is one the editor has");
    }

    /// <summary>A long or two-line text names its layer by its first 24 characters, on one line.</summary>
    [Test]
    public static void A_text_layer_is_named_by_its_words_cut_at_24()
    {
        string Name(string words) => Layers.Build(EditProject.For("a.mp4", 30).With(Text1(0, 5) with { Text = words }))[0].Name;
        Assert.Equal("ACE! clutch on Ascent wi…", Name("ACE! clutch on Ascent with the Vandal"), "24 characters and an ellipsis");
        Assert.Equal("GG", Name("GG"), "a short one whole");
        Assert.Equal("ACE! clutch", Name("ACE!\r\nclutch"), "a line break shows as a space");
        Assert.Equal("ACE! clutch", Name("ACE!\nclutch"), "either kind of break");
        Assert.Equal("ACE! clutch", Name("ACE!\r\n\r\nclutch"), "two breaks: still one space");
        Assert.Equal("ACE! clutch", Name("  ACE!  \t clutch "), "any run of spaces: one");
        Assert.Equal("12345678901234567890123…", Name("12345678901234567890123 and more"), "cut at a space: no space before the ellipsis");
        Assert.Equal("123456789012345678901234", Name("123456789012345678901234"), "exactly 24: whole");
        Assert.Equal("بالضبط في اللحظة الأخيرة…", Name("بالضبط في اللحظة الأخيرة من الجولة"), "Arabic is cut the same way");
        Assert.Equal(new string('a', 23) + "…", Name(new string('a', 23) + "🔥🔥"), "an emoji is never cut in half");
        Assert.Equal(Text.Get("editor.page.text"), Name(""), "no words yet: Text");
    }

    /// <summary>
    /// A layer's name reads and trims in its own direction, in either language: an Arabic one right to left with its "…" at
    /// its visual end (the left), a Latin one left to right (its first letter decides: "GG جولة …" is Latin). Each stays inside
    /// the names column, beside its icon.
    /// </summary>
    [Test]
    public static void A_layer_name_reads_and_trims_in_its_own_direction() => TestKit.OnSta(() =>
    {
        string[] words = ["GG", "جولة", "ACE! clutch on Ascent with the Vandal", "بالضبط في اللحظة الأخيرة من الجولة", "GG جولة in the last round of the night"];
        var p = words.Aggregate(EditProject.For(@"C:\Clips\a.mp4", 30), (at, w) => at.With(Text1(0, 5) with { Text = w }));
        var vm = new EditorViewModel(p, isPicture: false, EditorMode.Library, aspect: 16 / 9.0, audioStreams: 3);
        // A row is a track (Task 6), named after its family in the app's language ("Text 2") until it is named by hand: the
        // five tracks are given the five names, as a double-click on each would, so the names read are these in any language.
        foreach (var (row, word) in vm.Rows.Where(r => !r.IsVideo).ToList().Zip(words))
            vm.RenameTrack(row.TrackId, word);
        Assert.Equal(string.Join(" | ", words), string.Join(" | ", vm.Rows.Where(r => !r.IsVideo).Select(r => r.Name)), "the rows read the names given");
        var timeline = new EditTimeline(vm);
        EditorUiTests.Shot(timeline, 900, 220);
        foreach (bool rtl in new[] { false, true })
            foreach (var row in vm.Rows.Where(r => !r.IsVideo))
            {
                var column = new System.Windows.Rect(rtl ? 600 : 0, 0, 160, 30);
                var visual = new System.Windows.Media.DrawingVisual();
                using (var dc = visual.RenderOpen())
                    timeline.DrawHead(dc, row, column, rtl);
                var runs = SimpleTimelineTests.GlyphRuns(visual.Drawing, System.Windows.Media.Transform.Identity).ToList();
                bool arabic = row.Name.First(char.IsLetter) is >= '\u0600' and <= '\u06FF'; // its first letter sets its direction
                string what = $"{row.Name} ({(rtl ? "Arabic" : "English")})";
                Assert.True(runs.Count > 0 && runs.All(r => r.Box.Left >= column.Left - 0.5 && r.Box.Right <= column.Right + 0.5), what + ": inside its column");
                double fromIcon = rtl ? column.Right - runs.Max(r => r.Box.Right) : runs.Min(r => r.Box.Left) - column.Left;
                Assert.True(fromIcon < 70, $"{what}: beside its icon ({fromIcon:0} px from the reading side)");
                var cut = runs.Where(r => r.Run.Characters.Contains('…')).ToList();
                Assert.True(cut.Count > 0 == row.Name.Length > 4, what + ": a long name is cut with an ellipsis, a short one is whole");
                Assert.True(cut.All(r => r.Run.BidiLevel % 2 == (arabic ? 1 : 0)), what + ": its ellipsis runs with its words (Arabic: at the left)");
            }
    });

    [Test]
    public static void Many_layers_scroll_and_stay_pressable()
    {
        var p = EditProject.For("a.mp4", 30);
        for (int i = 0; i < 20; i++)
            p = p.With(Text1(1, 2));
        var rows = Layers.Build(p);
        double width = TimelineLayout.DefaultHeadWidth + 900 + TimelineLayout.EndPad;
        var top = new TimelineLayout(p, rows, width, viewHeight: 200);
        Assert.True(top.MaxVerticalScroll > 0, "taller than the view");
        Assert.True(top.VerticalThumb() is not null, "a scrollbar shows");
        var down = new TimelineLayout(p, rows, width, verticalScroll: top.MaxVerticalScroll, viewHeight: 200);
        var last = down.Bars(down.VideoIndex - 1).Single(); // the lowest text, over the video
        Assert.Equal(last.Bar.Item.Id, down.BarAt(new System.Windows.Point(last.Box.Left + last.Box.Width / 2, last.Box.Top + 5))?.Bar.Item.Id, "the last layer can be pressed");
        Assert.True(last.Box.Bottom <= 200 + 1e-9, "and shows");
        Assert.True(new TimelineLayout(EditProject.For("a.mp4", 30), Layers.Build(EditProject.For("a.mp4", 30)), width, viewHeight: 200).VerticalThumb() is null, "one layer: no scrollbar");
    }

    [Test]
    public static void A_dragged_bar_snaps_only_when_near()
    {
        Assert.Near(10, TimelineMath.Snap(10.05, [10, 20], 0.1), 1e-9, "near a mark");
        Assert.Near(10.5, TimelineMath.Snap(10.5, [10, 20], 0.1), 1e-9, "not near");
        Assert.Near(10, TimelineMath.Snap(10.04, [10.09, 10], 0.1), 1e-9, "the nearest wins");
        Assert.Near(2, TimelineMath.SnapDelta([8], 2.04, [10], 0.1), 1e-9, "an end comes onto the mark");
        Assert.Near(3, TimelineMath.SnapDelta([8], 3, [10], 0.1), 1e-9, "too far: as dragged");
    }

    [Test]
    public static void A_bar_snaps_to_cuts_and_other_bars_not_itself()
    {
        var mine = Text1(5, 8);
        var p = EditProject.For("a.mp4", 30).With(mine).With(Text1(12, 15)).SplitAt(20);
        var marks = TimelineMath.SnapMarks(p, [mine], 3);
        Assert.True(marks.Contains(12) && marks.Contains(15), "the other bar");
        Assert.True(marks.Contains(20), "the cut");
        Assert.True(marks.Contains(3), "the playhead");
        Assert.True(!marks.Contains(5) && !marks.Contains(8), "not its own ends");
    }

    [Test]
    public static void A_parts_edge_is_found_inside_its_box_not_in_the_gap()
    {
        var p = EditProject.For("a.mp4", 30).SplitAt(15).SplitAt(15.8);
        var layout = new TimelineLayout(p, Layers.Build(p), TimelineLayout.DefaultHeadWidth + 900 + TimelineLayout.EndPad);
        var boxes = layout.PartBoxes();
        double y = boxes[0].Top + boxes[0].Height / 2;
        Assert.Equal((0, true), layout.PartEdgeAt(new System.Windows.Point(boxes[0].Left + 2, y)), "the first part's start");
        Assert.Equal((0, false), layout.PartEdgeAt(new System.Windows.Point(boxes[0].Right - 2, y)), "its end, inside its box");
        Assert.True(layout.PartEdgeAt(new System.Windows.Point(boxes[0].Right + TimelineLayout.PartGap / 2, y)) is null, "the gap is the cut's");
        Assert.True(layout.PartEdgeAt(new System.Windows.Point((boxes[0].Left + boxes[0].Right) / 2, y)) is null, "its middle chooses it");
        Assert.True(layout.PartEdgeAt(new System.Windows.Point(boxes[0].Left + 2, layout.RowTop(0) - 5)) is null, "only in the Video row");
        Assert.True(boxes[1].Width < 2 * TimelineLayout.PartEdgePx, "a narrow part");
        Assert.Equal((1, false), layout.PartEdgeAt(new System.Windows.Point(boxes[1].Right - 1, y)), "takes its nearer end");
    }

    [Test]
    public static void The_ruler_reaches_tenths_and_frames()
    {
        Assert.Near(0.1, TimelineLayout.RulerStep(1000), 1e-9, "zoomed far in: tenths");
        Assert.Near(0.5, TimelineLayout.RulerStep(400), 1e-9, "a short clip: every half second, its times at least 100 px apart (owner, 2026-11-20)");
        Assert.Near(10, TimelineLayout.RulerStep(10), 1e-9, "10 px a second: every 10 s");
        Assert.Near(3600, TimelineLayout.RulerStep(0.001), 1e-9, "the longest step");
        double t = 0;
        for (int i = 0; i < 8; i++)
            t += 0.2; // as the ruler steps along: 1.5999…
        Assert.Equal("0:01.6", Kairos.Ui.Edit.EditTimeline.RulerTime(t, 0.2), "a tick's time is its own, not the one before");
        Assert.Equal("0:02", Kairos.Ui.Edit.EditTimeline.RulerTime(2, 1), "whole seconds without tenths");
    }

    [Test]
    public static void A_zoomed_timeline_has_a_side_scrollbar_that_scrolls_it()
    {
        var p = EditProject.For("a.mp4", 30);
        double width = TimelineLayout.DefaultHeadWidth + 900 + TimelineLayout.EndPad;
        Assert.True(new TimelineLayout(p, Layers.Build(p), width, viewHeight: 200).HorizontalThumb() is null, "the whole clip: no scrollbar");
        var zoomed = new TimelineLayout(p, Layers.Build(p), width, zoom: 2, viewHeight: 200);
        var thumb = zoomed.HorizontalThumb()!.Value;
        Assert.Near(450, thumb.Width, 1e-9, "half the lane: half the clip shows");
        Assert.Near(zoomed.LaneLeft, thumb.Left, 1e-9, "at the start");
        Assert.True(thumb.Bottom <= 200, "inside the view");
        Assert.Near(zoomed.MaxScroll, zoomed.ScrollFor(0, 450), 1e-9, "dragged to the end: scrolled to the end");
        Assert.Near(zoomed.MaxScroll / 2, zoomed.ScrollFor(0, 225), 1e-9, "halfway");
        Assert.Near(0, zoomed.ScrollFor(0, -50), 1e-9, "never before the start");
        var scrolled = new TimelineLayout(p, Layers.Build(p), width, zoom: 2, scroll: zoomed.MaxScroll, viewHeight: 200);
        Assert.Near(zoomed.LaneLeft + 450, scrolled.HorizontalThumb()!.Value.Left, 1e-9, "scrolled to the end: the thumb at the end");
    }
}
