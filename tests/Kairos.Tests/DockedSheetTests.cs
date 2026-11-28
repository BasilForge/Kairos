using Kairos.App;
using Kairos.Engine.Edit;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

/// <summary>Simple's docked sheet: what an empty sheet says, what a switch to Simple opens, and a press on the empty picture.</summary>
public static class DockedSheetTests
{
    static EditorViewModel Picture() =>
        new(EditProject.For(@"C:\Clips\b.png", 0), isPicture: true, EditorMode.Library, aspect: 2, audioStreams: 0);

    static BlurItem BlurAt(double x, double y) => new(Guid.NewGuid(), 0, 5, new System.Windows.Rect(x, y, 0.2, 0.2));

    static TextItem Words(Guid? group = null) =>
        new(Guid.NewGuid(), 1, 3, "GG", new System.Windows.Rect(0.4, 0.4, 0.2, 0.1), "#FFFFFF", 0.06, TextEffect.Box, "segoe", group);

    /// <summary>A press on the picture where nothing is closes the sheet and lets go of the choice (spec §11.1); a press on an item never does.</summary>
    [Test]
    public static void Pressing_the_empty_picture_closes_the_sheet_and_the_choice() => TestKit.OnSta(() =>
    {
        // With no window on screen WPF gives every press the canvas's corner (0, 0): an item there is pressed, else nothing is.
        void Press(EditorViewModel vm)
        {
            var canvas = new EditCanvas(vm);
            EditorUiTests.Shot(canvas, 640, 360);
            canvas.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
            {
                RoutedEvent = System.Windows.UIElement.MouseLeftButtonDownEvent,
            });
        }

        var onIt = Video();
        var corner = BlurAt(0, 0);
        onIt.Apply(onIt.Project.With(corner));
        onIt.EditorLayout = EditorLook.Simple;
        onIt.Select(corner);
        Press(onIt);
        Assert.True(onIt.SimpleTool == SimpleTool.Blur && onIt.SelectedItem?.Id == corner.Id, "a press on the chosen blur keeps its sheet open");

        var vm = Video();
        var blur = BlurAt(0.5, 0.5);
        vm.Apply(vm.Project.With(blur));
        vm.EditorLayout = EditorLook.Simple;
        vm.Select(blur);
        Assert.Equal(SimpleTool.Blur, vm.SimpleTool, "the blur's sheet is open");
        Press(vm);
        Assert.True(vm.SimpleTool == null && vm.SelectedItems.Count == 0, "a press where nothing is closes the sheet and lets go of the blur");

        vm.OpenToolCommand.Execute(SimpleTool.Transitions);
        Press(vm);
        Assert.True(vm.SimpleTool == null && vm.EditMode == EditMode.None, "nothing chosen: the sheet closes, and the mode its tile started ends");
    });

    /// <summary>
    /// The sheet's own line of help says only what is true now: a part's Zoom how to draw its area, Blur's drag only while
    /// its mode runs, Captions what they are while none are made. Every other sheet shows its sections (whose own hints say
    /// the rest); one left with neither closes (<see cref="An_emptied_sheet_closes_instead_of_standing_empty"/>).
    /// </summary>
    [Test]
    public static void The_sheet_hint_says_only_what_is_true_now()
    {
        foreach (var tool in Enum.GetValues<SimpleTool>())
            foreach (var page in Enum.GetValues<InspectorPage>())
                foreach (var mode in new[] { EditMode.None, SimpleSheet.ModeOf(tool) }.Distinct())
                {
                    string? expected = (tool, page, mode) switch
                    {
                        (SimpleTool.Zoom, InspectorPage.Part, _) => "editor.hint.zoom",
                        (SimpleTool.Blur, _, EditMode.Blur) => "editor.note.dragBlur",
                        (SimpleTool.Captions, not InspectorPage.Text, _) => "editor.captionsTip",
                        _ => null,
                    };
                    Assert.Equal(expected, SimpleSheet.Hint(tool, page, mode), $"{tool} on {page}, {mode} running");
                }

        Text.Language = "en";
        var vm = Video();
        vm.EditorLayout = EditorLook.Simple;
        vm.OpenToolCommand.Execute(SimpleTool.Blur);
        Assert.True(vm.EditMode == EditMode.Blur && vm.PageHint == "", "Blur running: its section says nothing of moving a box not drawn yet");
        var blur = BlurAt(0.5, 0.5);
        vm.Apply(vm.Project.With(blur));
        vm.Select(blur);
        Assert.True(vm.EditMode == EditMode.None && vm.PageHint == "Move the box on the picture, or resize it from a corner.", "a blur chosen: how to change it");
    }

    /// <summary>
    /// A sheet whose choice goes (Delete, an undo, a press on the timeline's empty room) and that would then show nothing
    /// closes, never standing open as an empty card; a sheet that still has something to show stays.
    /// </summary>
    [Test]
    public static void An_emptied_sheet_closes_instead_of_standing_empty()
    {
        var arrow = new ShapeItem(Guid.NewGuid(), 0, 5, ShapeKind.Arrow, new System.Windows.Point(0.5, 0.5), new System.Windows.Point(0.6, 0.6), "#FFFFFF", 0.01);
        var vm = Video();
        vm.Apply(vm.Project.With(arrow));
        vm.EditorLayout = EditorLook.Simple;
        vm.Select(arrow);
        Assert.Equal(SimpleTool.Item, vm.SimpleTool, "an arrow chosen: its small sheet");
        vm.KeyCommand("Delete");
        Assert.True(vm.Project.Items.Count == 0 && vm.SimpleTool == null, "deleted: the sheet closes");

        vm.UndoCommand.Execute(null);
        vm.Select(arrow);
        vm.ClearChoice(); // what a press on the timeline's empty room does
        Assert.Equal(null, vm.SimpleTool, "let go: closed");

        vm.Select(arrow);
        vm.UndoCommand.Execute(null); // takes the arrow away again
        Assert.True(vm.Project.Items.Count == 0 && vm.SimpleTool == null, "undone: closed");

        var blurs = Video();
        var blur = BlurAt(0.5, 0.5);
        blurs.Apply(blurs.Project.With(blur));
        blurs.EditorLayout = EditorLook.Simple;
        blurs.Select(blur);
        blurs.KeyCommand("Delete");
        Assert.Equal(null, blurs.SimpleTool, "a chosen blur deleted (no Blur mode running): closed, nothing says to drag");
        blurs.OpenToolCommand.Execute(SimpleTool.Blur);
        Assert.True(blurs.SimpleTool == SimpleTool.Blur && blurs.EditMode == EditMode.Blur, "the Blur tile with nothing chosen: open, its mode running");

        var parts = Video();
        parts.Apply(parts.Project.SplitAt(10));
        parts.EditorLayout = EditorLook.Simple;
        parts.OpenToolCommand.Execute(SimpleTool.Speed);
        parts.SelectPart(1);
        parts.ClearChoice();
        Assert.True(parts.SimpleTool == SimpleTool.Speed && string.Join(",", parts.SheetSections) == "ClipSpeedSection",
            "Speed on a part let go: still something to show, the whole clip's speed");
    }

    /// <summary>
    /// The sheet's sections fit its room as the inspector's do, leaving out optional lines first; only when even their least
    /// forms do not fit does the sheet scroll, so every control stays within reach.
    /// </summary>
    [Test]
    public static void The_sheet_scrolls_only_when_its_least_does_not_fit() => TestKit.OnSta(() =>
    {
        static FitPanel Section(out System.Windows.Controls.Border hint)
        {
            var panel = new FitPanel();
            panel.Children.Add(new System.Windows.Controls.Border { Height = 100 });
            hint = new System.Windows.Controls.Border { Height = 40 };
            FitPanel.SetOptional(hint, true);
            panel.Children.Add(hint);
            return panel;
        }
        var (first, second) = (Section(out var firstHint), Section(out var secondHint));
        var stack = new SectionStack();
        stack.Children.Add(first);
        stack.Children.Add(second);
        var scroll = new SheetScroll
        {
            Content = stack,
            VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Disabled,
        };
        EditorUiTests.Shot(scroll, 300, 400);
        Assert.True(scroll.ScrollableHeight == 0 && stack.DesiredSize.Height == 280, "room for all: whole, no scrolling");
        EditorUiTests.Shot(scroll, 300, 220);
        Assert.True(scroll.ScrollableHeight == 0 && second.LeftOut.Contains(secondHint) && stack.DesiredSize.Height <= 220,
            "short: the optional lines go first, still no scrolling");
        EditorUiTests.Shot(scroll, 300, 150);
        Assert.True(first.DesiredSize.Height == 100 && second.DesiredSize.Height == 100 && first.LeftOut.Contains(firstHint),
            "shorter than the least: each section whole at its least, none cut");
        Assert.True(scroll.ScrollableHeight >= 49, $"and the sheet scrolls the rest into reach ({scroll.ScrollableHeight})");
    });

    /// <summary>
    /// The docked sheet's hint (EditorView's arrangement: a DockPanel at the top of the card, the hint docked under the scroller
    /// that fills the rest) sits right under short sections, and under the scroller's edge when they scroll, never past the card.
    /// </summary>
    [Test]
    public static void The_sheet_hint_sits_right_under_its_sections() => TestKit.OnSta(() =>
    {
        (System.Windows.Controls.TextBlock Hint, SheetScroll Scroll, System.Windows.Controls.Grid Card) Sheet(double sections)
        {
            var stack = new SectionStack();
            stack.Children.Add(new System.Windows.Controls.Border { Height = sections });
            var scroll = new SheetScroll { Content = stack, VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto };
            var hint = new System.Windows.Controls.TextBlock { Text = "hint", Height = 20, Margin = new System.Windows.Thickness(0, 4, 0, 0) };
            System.Windows.Controls.DockPanel.SetDock(hint, System.Windows.Controls.Dock.Bottom);
            var dock = new System.Windows.Controls.DockPanel { VerticalAlignment = System.Windows.VerticalAlignment.Top };
            dock.Children.Add(hint);
            dock.Children.Add(scroll);
            var card = new System.Windows.Controls.Grid();
            card.Children.Add(dock);
            EditorUiTests.Shot(card, 300, 400);
            return (hint, scroll, card);
        }
        double Top(System.Windows.FrameworkElement e, System.Windows.UIElement card) => e.TranslatePoint(new System.Windows.Point(0, 0), card).Y;

        var (hint, scroll, card) = Sheet(100);
        Assert.Near(104, Top(hint, card), 0.5, "short sections: the hint 4 under them, not at the card's bottom");
        (hint, scroll, card) = Sheet(600);
        Assert.True(scroll.ScrollableHeight > 0 && Top(hint, card) + hint.ActualHeight <= 400.5, $"long ones scroll, the hint under the scroller inside the card ({Top(hint, card)})");
    });

    /// <summary>Switching to Simple shows what was going on: a running mode's tile, else the sheet of what is chosen (spec §11.1; a part has none).</summary>
    [Test]
    public static void Switching_to_simple_opens_the_running_tile_or_the_sheet_of_the_choice()
    {
        var blur = Video();
        blur.EditMode = EditMode.Blur;
        blur.EditorLayout = EditorLook.Simple;
        Assert.True(blur.SimpleTool == SimpleTool.Blur && blur.EditMode == EditMode.Blur, "Blur running: its sheet opens and it keeps running");

        var part = Video();
        part.Apply(part.Project.SplitAt(10));
        part.SelectPart(1);
        part.EditorLayout = EditorLook.Simple;
        Assert.True(part.SimpleTool == null && part.SelectedParts.Count == 1, "a part chosen: still chosen, and no sheet (a part pressed opens none)");

        var zoom = Video();
        zoom.SelectPart(0);
        zoom.EditMode = EditMode.Zoom;
        zoom.EditorLayout = EditorLook.Simple;
        Assert.Equal(SimpleTool.Zoom, zoom.SimpleTool, "Zoom on a chosen part: the running mode's tile wins");

        var caption = Video();
        var said = Words(Guid.NewGuid());
        caption.Apply(caption.Project.With(said));
        caption.Select(said);
        caption.EditorLayout = EditorLook.Simple;
        Assert.Equal(SimpleTool.Captions, caption.SimpleTool, "a caption chosen: Captions");

        var nothing = Video();
        nothing.EditorLayout = EditorLook.Simple;
        Assert.Equal(null, nothing.SimpleTool, "nothing going on: no sheet");

        var drawing = Video();
        drawing.EditMode = EditMode.Draw;
        drawing.EditorLayout = EditorLook.Simple;
        Assert.True(drawing.SimpleTool == null && drawing.EditMode == EditMode.None, "Draw on a clip has no tile: it ends, no sheet");

        var picture = Picture();
        var text = Words();
        picture.Apply(picture.Project.With(text));
        picture.EditMode = EditMode.Crop;
        picture.Select(text);
        picture.EditorLayout = EditorLook.Simple;
        Assert.Equal(SimpleTool.Crop, picture.SimpleTool, "a picture's crop running with a text chosen: the Crop tile");

        picture.EditorLayout = EditorLook.Advanced;
        Assert.Equal(null, picture.SimpleTool, "Advanced has no sheet");
    }

    /// <summary>The timeline card's line counts the parts in each language's own forms.</summary>
    [Test]
    public static void The_parts_line_counts_in_each_language()
    {
        LanguageTests.WithLanguage("en", () =>
            Assert.Equal("1 part | 2 parts", Text.Count("editor.simple.parts", 1) + " | " + Text.Count("editor.simple.parts", 2), "English"));
        LanguageTests.WithLanguage("ar", () =>
            Assert.Equal("جزء واحد | جزآن | 3 أجزاء | 11 جزءًا | 100 جزء",
                string.Join(" | ", new[] { 1, 2, 3, 11, 100 }.Select(n => Text.Count("editor.simple.parts", n))), "Arabic: one, two, 3–10, 11–99, 100"));
    }
}
