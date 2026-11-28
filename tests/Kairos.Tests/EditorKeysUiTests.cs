using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Kairos.App;
using Kairos.Engine.Edit;
using Kairos.Ui.Edit;
using TextEffect = Kairos.Engine.Edit.TextEffect;

namespace Kairos.Tests;

/// <summary>Keys in the properties (a diamond per value, the ease between keys) and on the chosen bar of the timeline (no window is shown).</summary>
public static class EditorKeysUiTests
{
    static TextItem Boxed(double start = 2, double end = 12) =>
        new(Guid.NewGuid(), start, end, "GG", new Rect(0.4, 0.4, 0.2, 0.1), "#FFFFFF", 0.06, TextEffect.Box);

    static EditItem Now(EditorViewModel vm, EditItem item) => vm.Project.Items.Single(i => i.Id == item.Id);

    /// <summary>A clip with one chosen text that grows from a key one second in to a key four seconds in.</summary>
    static (EditorViewModel Vm, EditItem Text) Keyed()
    {
        var vm = Video();
        var text = Boxed().WithKey(new PoseKey(1, KeyProp.Scale, 1)).WithKey(new PoseKey(4, KeyProp.Scale, 2));
        vm.Apply(vm.Project.With(text));
        vm.SetChoice([text]);
        return (vm, text);
    }

    static EditTimeline Timeline(EditorViewModel vm)
    {
        var timeline = new EditTimeline(vm);
        EditorUiTests.Shot(timeline, 1100, 320);
        return timeline;
    }

    static string Times(EditorViewModel vm, EditItem item) => string.Join(",", Now(vm, item).Keys.Select(k => k.At.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)));

    [Test]
    public static void Each_transform_row_has_a_diamond_that_fills_on_a_key() => TestKit.OnSta(() =>
    {
        SectionStackTests.Theme();
        var vm = Video();
        var text = Boxed();
        vm.Apply(vm.Project.With(text));
        vm.SetChoice([text]);
        vm.PlayheadOutput = 3;
        var made = SectionStackTests.Made(vm, "TransformSection");
        var diamonds = SectionStackTests.Under<ButtonBase>(made).Where(b => ReferenceEquals(b.Command, vm.ToggleKeyCommand)).ToList();
        Assert.Equal("Position,Scale,Rotation,Opacity", string.Join(",", diamonds.Select(d => d.CommandParameter)), "a diamond for each value that can change over time");
        Assert.True(diamonds.All(d => AutomationProperties.GetName(d).Length > 0 && d.ActualWidth >= 24 && d.ActualHeight >= 24), "each named, and 24 by 24 to press");
        Assert.True(diamonds.All(d => !Equals(d.Tag, true)), "no keys: every diamond is empty");
        diamonds[1].Command.Execute(diamonds[1].CommandParameter);
        made.UpdateLayout();
        Assert.True(Equals(diamonds[1].Tag, true), "pressed: a key at the playhead, its diamond filled");
        Assert.True(!Equals(diamonds[0].Tag, true) && !Equals(diamonds[2].Tag, true) && !Equals(diamonds[3].Tag, true), "the other values have none");
        vm.PlayheadOutput = 6;
        made.UpdateLayout();
        Assert.True(!Equals(diamonds[1].Tag, true), "away from the key: empty again");
        vm.PlayheadOutput = 3;
        made.UpdateLayout();
        Assert.True(Equals(diamonds[1].Tag, true), "back on it: filled");

        // The values beside the diamonds: scale, turn and how much shows.
        Slider Field(string key) => SectionStackTests.Under<Slider>(made).Single(s => AutomationProperties.GetName(s) == Text.Get(key));
        Field("editor.rotation").Value = 30;
        Field("editor.opacity").Value = 40;
        Assert.Near(30, Now(vm, text).Rotation, 1e-9, "the turn's field turns it");
        Assert.Near(0.4, Now(vm, text).Opacity, 1e-9, "the opacity's field fades it");
        Field("editor.scale").Value = 150;
        Assert.Near(1.5, Now(vm, text).KeyNear(KeyProp.Scale, 1)!.A, 1e-9, "a keyed value's field writes the key at the playhead");
    });

    [Test]
    public static void A_press_on_a_bars_diamond_moves_the_playhead_there() => TestKit.OnSta(() =>
    {
        var (vm, text) = Keyed();
        var timeline = Timeline(vm);
        var marks = timeline.KeyMarks(timeline.Layout());
        Assert.Equal("1,4", string.Join(",", marks.Select(m => m.At)), "the chosen bar shows its keys");
        timeline.Press(marks[1].Centre);
        timeline.Release();
        Assert.Near(6, vm.PlayheadOutput, 1e-6, "the playhead goes to the key: four seconds into a text that starts at two");
        Assert.True(vm.SelectedKey is { Prop: KeyProp.Scale } chosen && Math.Abs(chosen.At - 4) < 1e-9 && chosen.Item == text.Id, "and the key is the chosen one");
        Assert.Equal(text.Id, vm.SelectedItem?.Id, "its text stays chosen");
        Assert.Equal("1,4", Times(vm, text), "a press moves nothing");

        vm.ClearChoice();
        Assert.Equal(0, timeline.KeyMarks(timeline.Layout()).Count, "a bar that is not chosen shows no keys");
        Assert.True(vm.SelectedKey == null, "and no key is chosen");
    });

    [Test]
    public static void Dragging_a_diamond_moves_the_key_in_time() => TestKit.OnSta(() =>
    {
        var (vm, text) = Keyed();
        var timeline = Timeline(vm);
        var layout = timeline.Layout();
        var first = timeline.KeyMarks(layout)[0];
        timeline.Press(first.Centre);
        timeline.Drag(new Point(layout.XOf(4.5), first.Centre.Y));
        timeline.Drag(new Point(layout.XOf(5), first.Centre.Y));
        timeline.Release();
        Assert.Equal("3,4", Times(vm, text), "let go at five seconds: three into the text");
        Assert.Near(2, Now(vm, text).Keys.Last().A, 1e-9, "the other key is as it was");
        Assert.True(vm.SelectedKey is { } moved && Math.Abs(moved.At - 3) < 1e-9, "the moved key is still the chosen one");
        vm.UndoCommand.Execute(null);
        Assert.Equal("1,4", Times(vm, text), "one drag is one step to undo");

        layout = timeline.Layout();
        var last = timeline.KeyMarks(layout)[1];
        timeline.Press(last.Centre);
        timeline.Drag(new Point(layout.XOf(29), last.Centre.Y));
        timeline.Release();
        Assert.Equal("1,10", Times(vm, text), "never past the text's end");
    });

    [Test]
    public static void Delete_with_a_key_chosen_removes_only_the_key() => TestKit.OnSta(() =>
    {
        var (vm, text) = Keyed();
        var timeline = Timeline(vm);
        timeline.Press(timeline.KeyMarks(timeline.Layout())[1].Centre);
        timeline.Release();
        Assert.True(vm.KeyCommand("Delete"), "Delete is taken");
        Assert.Equal("1", Times(vm, text), "the chosen key is gone, the text is not");
        Assert.True(vm.SelectedKey == null && vm.SelectedItem?.Id == text.Id, "no key chosen now, the text still is");
        vm.KeyCommand("Delete");
        Assert.True(vm.Project.Items.All(i => i.Id != text.Id), "Delete again: the text");

        // The last key of a value taken away: the text keeps that value as its own.
        var (other, grown) = Keyed();
        var marks = Timeline(other);
        foreach (int _ in new[] { 0, 1 })
        {
            marks.Press(marks.KeyMarks(marks.Layout())[0].Centre);
            marks.Release();
            other.KeyCommand("Delete");
        }
        Assert.True(Now(other, grown).Keys.Count == 0 && Math.Abs(Now(other, grown).Scale - 2) < 1e-9, "nothing jumps: the size the last key gave");
    });

    [Test]
    public static void The_ease_tiles_set_the_key_before_the_playhead() => TestKit.OnSta(() =>
    {
        SectionStackTests.Theme();
        var plain = Video();
        var still = Boxed();
        plain.Apply(plain.Project.With(still));
        plain.SetChoice([still]);
        plain.Tab = plain.PageTabs[^1];
        Assert.True(plain.PageSections.Contains("TransformSection") && !plain.PageSections.Contains("KeyEaseSection"), "no keys: nothing between keys to set");

        var (vm, text) = Keyed();
        vm.Tab = vm.PageTabs[^1];
        Assert.Equal("TransformSection,KeyEaseSection,TextPlaceSection,BlendSection", string.Join(",", vm.PageSections), "with keys the section shows, under the values");
        vm.PlayheadOutput = 4; // two seconds into the text: after its first key
        var made = SectionStackTests.Made(vm, "KeyEaseSection");
        var tiles = SectionStackTests.Under<RadioButton>(made).ToList();
        Assert.Equal(4, tiles.Count, "four ways from a key to the next");
        Assert.Equal(Text.Get("editor.ease.smooth"), tiles.Single(t => t.IsChecked == true).Content as string, "the key's own way is the ticked one");
        tiles.Single(t => (string)t.Content == Text.Get("editor.ease.in")).IsChecked = true;
        Assert.Equal(Ease.EaseIn, Now(vm, text).Keys[0].Ease, "the key at or before the playhead leaves that way");
        Assert.Equal(Ease.Smooth, Now(vm, text).Keys[1].Ease, "the key after it is not touched");
        foreach (var language in Text.Languages)
            LanguageTests.WithLanguage(language.Code, () =>
            {
                var words = new[] { "editor.ease", "editor.ease.linear", "editor.ease.smooth", "editor.ease.in", "editor.ease.out", "editor.scale", "editor.rotation", "editor.opacity", "editor.key" }
                    .Select(Text.Get).ToList();
                Assert.True(words.All(w => w.Length > 0 && !w.StartsWith("editor.", StringComparison.Ordinal)) && words.Distinct().Count() == words.Count, language.Code);
            });
    });

    [Test]
    public static void A_text_can_pop_type_or_bounce_in() => TestKit.OnSta(() =>
    {
        var vm = Video();
        var text = Boxed();
        vm.Apply(vm.Project.With(text));
        vm.SetChoice([text]);
        Assert.Equal("None,Fade,Rise,Side,Pop,Type,Bounce", string.Join(",", vm.Motions.Select(m => m.Value)), "the three new ways after the three there were");
        Assert.Equal(vm.Motions.Count, vm.Motions.Select(m => m.Label).Distinct().Count(), "each with its own word");
        vm.TextIn = TextMotion.Pop;
        vm.TextOut = TextMotion.Bounce;
        Assert.True(Now(vm, text) is TextItem { In: TextMotion.Pop, Out: TextMotion.Bounce }, "set on the text");
        vm.TextIn = TextMotion.Type;
        Assert.True(Now(vm, text) is TextItem { In: TextMotion.Type }, "typed in");
        foreach (var language in Text.Languages)
            LanguageTests.WithLanguage(language.Code, () =>
            {
                var words = new[] { "editor.motion.pop", "editor.motion.type", "editor.motion.bounce" }.Select(Text.Get).ToList();
                Assert.True(words.All(w => w.Length > 0 && !w.StartsWith("editor.", StringComparison.Ordinal)) && words.Distinct().Count() == 3, language.Code);
            });
    });
}
