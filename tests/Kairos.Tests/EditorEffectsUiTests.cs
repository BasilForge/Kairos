using System.Windows.Automation;
using System.Windows.Controls;
using Kairos.App;
using Kairos.Engine.Edit;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

/// <summary>Effects in Advanced: the library's pane, an effect's bar and its properties (no window is shown).</summary>
public static class EditorEffectsUiTests
{
    static LibraryPane Pane(EditorViewModel vm)
    {
        var pane = LibraryPanes.For(vm, LibraryTab.Effects);
        EditorUiTests.Shot(pane, 400, 700);
        return pane;
    }

    static void Press(LibraryPane pane, string key)
    {
        var tile = pane.Tiles.Single(t => AutomationProperties.GetName(t) == Text.Get(key));
        tile.Command.Execute(tile.CommandParameter);
    }

    static string Names(LibraryPane pane) => string.Join(",", pane.Tiles.Select(AutomationProperties.GetName));

    [Test]
    public static void An_effect_tile_puts_its_bar_at_the_playhead_on_an_effects_track() => TestKit.OnSta(() =>
    {
        SectionStackTests.Theme();
        var vm = Video();
        var pane = Pane(vm);
        vm.PlayheadOutput = 4;
        Press(pane, "editor.fx.shake");
        var shake = vm.Project.Items.OfType<EffectItem>().Single();
        Assert.True(shake is { Kind: EffectKind.Shake, Start: 4, End: 5, Strength: 1 }, $"from the playhead, a second long: {shake}");
        Assert.True(vm.SelectedItem?.Id == shake.Id && vm.Page == InspectorPage.Effect, "chosen, on its own page");
        Assert.Equal(Text.Get("editor.fx.shake"), vm.PageTitle, "named after what it is");
        Assert.Equal("EffectSection", string.Join(",", vm.PageSections), "its strength and speed, no place or size");
        var row = vm.Rows.Single(r => r.Items.Contains(shake.Id));
        Assert.True(row.Family == TrackFamily.Effects && vm.Rows[0].Items.Contains(shake.Id), "on an effects track, the top row");
        Assert.Equal(Text.Get("editor.lib.effects"), row.Name, "the track is called Effects");
        Assert.Equal(Text.Get("editor.fx.shake"), Layers.NameOf(shake), "the bar by its name");
        Assert.Equal("sparkle", EditTimeline.BarGlyph(shake), "and the effects' icon");

        vm.PlayheadOutput = 4.5;
        Press(pane, "editor.fx.flash");
        var rows = vm.Rows.Where(r => r.Family == TrackFamily.Effects).ToList();
        Assert.True(rows.Count == 2 && rows[1].Items.Contains(shake.Id), "one over another at the same time: a track above");
        Assert.Near(0.5, vm.Project.Items.OfType<EffectItem>().Last().End - 4.5, 1e-9, "a flash is half a second");
        vm.UndoCommand.Execute(null);
        Assert.Equal(1, vm.Project.Items.OfType<EffectItem>().Count(), "one press, one step to undo");

        vm.PlayheadOutput = 30;
        Press(pane, "editor.fx.vhs");
        Assert.True(vm.Project.Items.OfType<EffectItem>().Last() is { Start: 25, End: 30 }, "at the clip's very end: over its last seconds");

        Assert.True(vm.KeyCommand("Delete") && vm.Project.Items.OfType<EffectItem>().Count() == 1, "an effect's bar is deleted like any bar");
    });

    [Test]
    public static void A_tile_plays_what_it_put_on_once_so_a_moving_effect_or_a_transition_is_seen() => TestKit.OnSta(() =>
    {
        // The owner (2026-11-22): "I press the effects and the animation doesn't happen". A shake, a zoom punch, a glitch and a
        // motion blur change nothing on the still picture at their first moment, nor a transition away from its cut.
        SectionStackTests.Theme();
        var vm = Video();
        var asked = new List<string>();
        vm.ShowAsked += (from, to) => asked.Add(FormattableString.Invariant($"{from:0.##}-{to:0.##}"));
        vm.PlayheadOutput = 4;
        Press(Pane(vm), "editor.fx.shake");
        Assert.Equal("4-5", string.Join(" ", asked), "a shake's second plays once from where it was put");

        asked.Clear();
        vm.PlayheadOutput = 15;
        vm.SplitCommand.Execute(null);
        vm.PlayheadOutput = 17;
        var transitions = LibraryPanes.For(vm, LibraryTab.Transitions);
        var fade = transitions.Tiles.Single(t => AutomationProperties.GetName(t) == Text.Get("editor.transition.fade"));
        fade.Command.Execute(fade.CommandParameter);
        Assert.Equal("14.2-15.8", string.Join(" ", asked), "a transition: from a moment before its cut to a moment after it");

        asked.Clear();
        var none = transitions.Tiles.Single(t => AutomationProperties.GetName(t) == Text.Get("editor.transition.none"));
        none.Command.Execute(none.CommandParameter);
        Assert.Equal("", string.Join(" ", asked), "none takes the transition away: nothing to play");
    });

    [Test]
    public static void The_transitions_pane_says_a_cut_comes_first_while_there_is_none() => TestKit.OnSta(() =>
    {
        SectionStackTests.Theme();
        var vm = Video();
        var pane = LibraryPanes.For(vm, LibraryTab.Transitions);
        EditorUiTests.Shot(pane, 400, 700);
        var note = SectionStackTests.Under<TextBlock>(pane).Single(t => t.Text == Text.Get("editor.transition.noCuts"));
        Assert.True(note.Visibility == System.Windows.Visibility.Visible && pane.Tiles.All(t => !t.IsEnabled), "one part: the tiles can do nothing, the note says why");
        vm.PlayheadOutput = 15;
        vm.SplitCommand.Execute(null);
        Assert.True(note.Visibility == System.Windows.Visibility.Collapsed, "a cut: the note goes");
    });

    [Test]
    public static void The_search_finds_an_effect_by_its_name_in_the_users_language() => TestKit.OnSta(() =>
    {
        SectionStackTests.Theme();
        foreach (string code in new[] { "en", "ar" })
            LanguageTests.WithLanguage(code, () =>
            {
                var pane = Pane(Video());
                Assert.Equal(12, pane.Tiles.Count, $"{code}: ten effects and the two shortcuts");
                var box = SectionStackTests.Under<TextBox>(pane).Single();
                string film = Text.Get("editor.fx.oldfilm");
                box.Text = film[..3].ToLower(System.Globalization.CultureInfo.CurrentCulture);
                Assert.Equal(film, Names(pane), $"{code}: found by the start of its name, whatever the case");
                box.Text = "zzzz";
                Assert.Equal(0, pane.Tiles.Count, $"{code}: nothing by that name");
                box.Text = "";
                Assert.Equal(12, pane.Tiles.Count, $"{code}: all of them again");

                var chips = SectionStackTests.Under<RadioButton>(pane).ToList();
                Assert.Equal(string.Join(",", new[] { "editor.lib.all", "editor.tab.motion", "editor.fx.group.light", "editor.fx.glitch", "editor.fx.group.retro" }.Select(Text.Get)),
                    string.Join(",", chips.Select(c => c.Content)), $"{code}: All, Motion, Light, Glitch, Retro");
                chips[4].IsChecked = true;
                Assert.Equal(string.Join(",", new[] { "editor.fx.oldfilm", "editor.fx.vhs" }.Select(Text.Get)), Names(pane), $"{code}: the old looks");
                chips[1].IsChecked = true;
                Assert.Equal(string.Join(",", new[] { "editor.fx.shake", "editor.fx.zoompunch", "editor.fx.motionblur", "editor.part.freeze", "editor.fx.slowmo" }.Select(Text.Get)), Names(pane),
                    $"{code}: what moves, the two shortcuts with them");
            });
        foreach (var language in Text.Languages)
            LanguageTests.WithLanguage(language.Code, () =>
            {
                var words = Enum.GetValues<EffectKind>().Select(EditorViewModel.EffectKey)
                    .Concat(["editor.fx.slowmo", "editor.fx.group.light", "editor.fx.group.retro", "editor.page.effect", "editor.hint.effect"]).Select(Text.Get).ToList();
                Assert.True(words.All(w => w.Length > 0 && !w.StartsWith("editor.", StringComparison.Ordinal)) && words.Distinct().Count() == words.Count, language.Code + ": " + string.Join(" | ", words));
            });
    });

    [Test]
    public static void Freeze_and_slow_mo_do_what_the_parts_tools_do() => TestKit.OnSta(() =>
    {
        EditorViewModel Cut()
        {
            var vm = Video();
            vm.Apply(vm.Project.SplitAt(10));
            vm.ClearChoice();
            vm.PlayheadOutput = 15;
            return vm;
        }
        LibraryTile Tile(EditorViewModel vm, string key) => LibraryPanes.Tiles(vm, LibraryTab.Effects).Single(t => t.Name == Text.Get(key));

        // Slow-mo with nothing chosen: the part under the playhead, as its Speed set to a half.
        var slow = Cut();
        Tile(slow, "editor.fx.slowmo").Command!.Execute(null);
        Assert.True(slow.Project.Kept[0].Speed == 1 && slow.Project.Kept[1].Speed == 0.5, "the part under the playhead at half speed, the other as it was");
        Assert.Equal("1", string.Join(",", slow.SelectedParts), "and it is the chosen one");
        var byHand = Cut();
        byHand.SelectPart(1);
        byHand.PartSpeed = 0.5;
        Assert.True(slow.Project.Kept.SequenceEqual(byHand.Project.Kept), "what the part's own Speed does");

        // With a part chosen: that part, wherever the playhead is.
        var chosen = Cut();
        chosen.SelectPart(0);
        Tile(chosen, "editor.fx.slowmo").Command!.Execute(null);
        Assert.True(chosen.Project.Kept[0].Speed == 0.5 && chosen.Project.Kept[1].Speed == 1, "the chosen part");

        // Freeze: the still at the playhead, as the tool row's button.
        var frozen = Cut();
        var tile = Tile(frozen, "editor.part.freeze");
        Assert.True(ReferenceEquals(tile.Command, frozen.FreezeCommand), "the same command");
        tile.Command!.Execute(null);
        var tool = Cut();
        tool.FreezeCommand.Execute(null);
        Assert.True(frozen.Project.Kept.Count == 4 && frozen.Project.Kept.SequenceEqual(tool.Project.Kept), "a still between the two halves of the part it was in");
        Assert.Equal(0, frozen.Project.Items.Count, "neither is a bar on an effects track");
    });

    [Test]
    public static void An_effects_strength_changes_the_picture_at_once_while_playing() => TestKit.OnSta(() =>
    {
        SectionStackTests.Theme();
        var vm = Video();
        vm.PlayheadOutput = 4;
        vm.AddEffectCommand.Execute(EffectKind.Flash);
        var flash = vm.Project.Items.OfType<EffectItem>().Single();
        // What the card draws is read from the edit for every picture it draws: the next one after a change is the new one.
        Engine.Gpu.PictureRecipe Drawn() => EditorPlayback.RecipeOf(vm.Project, 4.2, vm.Aspect, zoomTool: false);
        var before = Drawn().Effects!.Single();
        Assert.True(before.Kind == EffectKind.Flash && before.Strength == 1 && before.A > 0.1, $"the flash as made: {before}");

        var made = SectionStackTests.Made(vm, "EffectSection");
        var sliders = SectionStackTests.Under<Slider>(made).Where(s => s.ActualWidth > 0).ToList(); // a row that does not show takes no room
        Assert.Equal(Text.Get("editor.strength"), string.Join(",", sliders.Select(AutomationProperties.GetName)), "a flash has a strength and no speed");
        sliders[0].Value = 0.4;
        sliders[0].Value = 0.5;
        var after = Drawn().Effects!.Single();
        Assert.True(after.Strength == 0.5 && Math.Abs(after.A - before.A / 2) < 1e-9, $"half as strong on the very next picture: {after}");
        Assert.Equal(Effects.Filter(vm.Project.Items.OfType<EffectItem>().Single(), 320, 180, at: 4.2), Effects.StillFilter(vm.Project, 4.2, 320, 180), "the preview without a card reads the same edit");
        Assert.Equal("50%", vm.EffectStrengthLabel, "the number beside the slider");
        vm.UndoCommand.Execute(null);
        Assert.Equal(1.0, vm.Project.Items.OfType<EffectItem>().Single().Strength, "a slider's drag is one step to undo");
        Assert.True(vm.Project.Items.OfType<EffectItem>().Single().Id == flash.Id, "the same effect");

        // A shake has a speed too; it moves the area the picture shows.
        vm.PlayheadOutput = 10;
        vm.AddEffectCommand.Execute(EffectKind.Shake);
        made = SectionStackTests.Made(vm, "EffectSection");
        sliders = SectionStackTests.Under<Slider>(made).Where(s => s.ActualWidth > 0).ToList(); // a row that does not show takes no room
        Assert.Equal(Text.Get("editor.strength") + "," + Text.Get("editor.speed"), string.Join(",", sliders.Select(AutomationProperties.GetName)), "a shake has both");
        var area = EditorPlayback.RecipeOf(vm.Project, 10.4, vm.Aspect, zoomTool: false).Area;
        sliders[1].Value = 0.75;
        Assert.Equal(2.0, vm.Project.Items.OfType<EffectItem>().Last().Speed, "three quarters along is twice as fast");
        Assert.Equal("2.0×", vm.EffectSpeedLabel, "said beside it");
        Assert.True(EditorPlayback.RecipeOf(vm.Project, 10.4, vm.Aspect, zoomTool: false).Area != area, "the picture shakes another way at once");
        Assert.Equal(null, EditorPlayback.RecipeOf(vm.Project, 10.4, vm.Aspect, zoomTool: true).Area, "the zoom tool shows the whole picture to draw on");
    });
}
