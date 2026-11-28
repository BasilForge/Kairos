using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Kairos.Engine.Edit;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

/// <summary>The inspector's sections one under another: short of room each gets its share and leaves out its own optional lines.</summary>
public static class SectionStackTests
{
    static (FitPanel Panel, Border Optional) Section(double optional, double fixedHeight)
    {
        var panel = new FitPanel();
        var hint = new Border { Height = optional };
        FitPanel.SetOptional(hint, true);
        if (optional > 0)
            panel.Children.Add(hint);
        panel.Children.Add(new Border { Height = fixedHeight });
        return (panel, hint);
    }

    [Test]
    public static void Sections_share_the_room_and_each_leaves_out_its_own_optional_lines() => TestKit.OnSta(() =>
    {
        var (first, firstHint) = Section(20, 40);
        var (second, secondHint) = Section(30, 60);
        var stack = new SectionStack();
        stack.Children.Add(first);
        stack.Children.Add(second);
        stack.Measure(new Size(200, 1000));
        Assert.Equal(150.0, stack.DesiredSize.Height, "room for both, whole");
        Assert.True(first.LeftOut.Count == 0 && second.LeftOut.Count == 0, "nothing left out");
        stack.Measure(new Size(200, 110));
        Assert.True(first.LeftOut.Contains(firstHint) && second.LeftOut.Contains(secondHint), "each leaves out its own optional line");
        Assert.True(stack.DesiredSize.Height <= 110, $"and they fit: {stack.DesiredSize.Height}");
        stack.Arrange(new Rect(0, 0, 200, 110));
        Assert.Near(40, second.TranslatePoint(new Point(), stack).Y, 1e-9, "the second under the first");
    });

    /// <summary>A section with nothing to leave out (zoom, transform) is never cut while another can still leave lines out.</summary>
    [Test]
    public static void A_section_that_cannot_shrink_gets_its_room_first() => TestKit.OnSta(() =>
    {
        var (fixedOnly, _) = Section(0, 100);
        var (cuttable, hint) = Section(100, 20);
        var stack = new SectionStack();
        stack.Children.Add(fixedOnly);
        stack.Children.Add(cuttable);
        stack.Measure(new Size(200, 130));
        Assert.Equal(100.0, fixedOnly.DesiredSize.Height, "the section with nothing to leave out stays whole");
        Assert.True(cuttable.LeftOut.Contains(hint) && cuttable.DesiredSize.Height == 20, $"the other leaves out its optional line ({cuttable.DesiredSize.Height})");
        Assert.True(stack.DesiredSize.Height <= 130, $"and they fit: {stack.DesiredSize.Height}");

        // The other fills its share exactly by leaving out one line: it leaves out a second, so the first is whole.
        var (zoom, _) = Section(0, 100);
        var (look, lastHint) = Section(30, 90);
        var firstHint = new Border { Height = 30 };
        FitPanel.SetOptional(firstHint, true);
        look.Children.Insert(0, firstHint);
        stack.Children.Clear();
        stack.Children.Add(zoom);
        stack.Children.Add(look);
        stack.Measure(new Size(200, 200));
        Assert.Equal(100.0, zoom.DesiredSize.Height, $"whole beside a section that fills its share ({zoom.DesiredSize.Height})");
        Assert.True(look.LeftOut.Contains(firstHint) && look.LeftOut.Contains(lastHint) && look.DesiredSize.Height == 90, "the other leaves out both its lines");

        // Too little room even with every line left out: the top ones stay whole, the last is cut (as one page was).
        stack.Measure(new Size(200, 150));
        Assert.True(zoom.DesiredSize.Height == 100 && stack.DesiredSize.Height <= 150, $"the top one whole ({zoom.DesiredSize.Height}), the rest cut");
    });

    /// <summary>Room too small to share for a line in each goes whole to the top one still short, not left unused.</summary>
    [Test]
    public static void Room_left_over_goes_to_the_top_section_that_can_use_it() => TestKit.OnSta(() =>
    {
        var (speed, speedHint) = Section(30, 50);
        var (look, lookHint) = Section(30, 50);
        var (sound, _) = Section(0, 50);
        var stack = new SectionStack();
        foreach (var section in new[] { speed, look, sound })
            stack.Children.Add(section);
        stack.Measure(new Size(200, 190));
        Assert.True(!speed.LeftOut.Contains(speedHint) && look.LeftOut.Contains(lookHint), "the top one shows its line, the next leaves its own out");
        Assert.Equal(180.0, stack.DesiredSize.Height, "and the 40 left over is not lost to two shares of 20");
    });

    /// <summary>As on one page: a lower section's block (priority 1) comes back before a higher section's heading (0).</summary>
    [Test]
    public static void Lines_come_back_by_how_much_they_matter_across_sections() => TestKit.OnSta(() =>
    {
        var (frame, heading) = Section(30, 50);
        var (look, tiles) = Section(40, 50);
        FitPanel.SetPriority(tiles, 1);
        var stack = new SectionStack();
        stack.Children.Add(frame);
        stack.Children.Add(look);
        stack.Measure(new Size(200, 140));
        Assert.True(frame.LeftOut.Contains(heading) && !look.LeftOut.Contains(tiles), "the heading goes, the tiles stay");
        Assert.Equal(140.0, stack.DesiredSize.Height, "all the room used");
    });

    /// <summary>A squeezed section whose own height changes (a part becomes zoomed) gets the room shared again, not its old share.</summary>
    [Test]
    public static void A_section_that_grows_while_squeezed_gets_its_room() => TestKit.OnSta(() =>
    {
        var (look, hint) = Section(50, 100);
        var zoomRow = new Border { Height = 30, Visibility = Visibility.Collapsed };
        var zoom = new FitPanel();
        zoom.Children.Add(zoomRow);
        var stack = new SectionStack();
        stack.Children.Add(zoom);
        stack.Children.Add(look);
        stack.Measure(new Size(200, 140));
        stack.Arrange(new Rect(0, 0, 200, 140));
        Assert.True(zoom.DesiredSize.Height == 0 && look.LeftOut.Contains(hint), "nothing to show yet; the other leaves its line out");
        zoomRow.Visibility = Visibility.Visible;
        stack.UpdateLayout();
        Assert.Equal(30.0, zoom.DesiredSize.Height, "once it has something to show, it gets room for it");
    });

    internal static IEnumerable<T> Under<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T found)
                yield return found;
            foreach (var deeper in Under<T>(child))
                yield return deeper;
        }
    }

    internal static void Theme()
    {
        if (Application.Current == null)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add((ResourceDictionary)Application.LoadComponent(new Uri("/Kairos;component/Ui/Theme.xaml", UriKind.Relative)));
        }
        Kairos.App.Text.Language = "en";
    }

    static EditorViewModel Clip(int audioStreams) =>
        new(EditProject.For(@"C:\Clips\a.mp4", 30).SplitAt(10), isPicture: false, EditorMode.Library, aspect: 16 / 9.0, audioStreams: audioStreams);

    /// <summary>One section made on its own from the model, laid out 300 wide.</summary>
    internal static ContentControl Made(EditorViewModel vm, string key)
    {
        var sections = new EditorSections();
        var host = new ContentControl { DataContext = vm, Style = (Style)sections["InspectorPage"], ContentTemplate = (DataTemplate)sections[key] };
        host.Resources.MergedDictionaries.Add(sections);
        EditorUiTests.Shot(host, 300, 600);
        return host;
    }

    /// <summary>The note that sound keeps its pitch shows only where sound plays faster or slower: not on a silent clip, nor a frozen part.</summary>
    [Test]
    public static void The_pitch_note_shows_only_where_sound_plays_at_its_speed() => TestKit.OnSta(() =>
    {
        Theme();
        string note = Kairos.App.Text.Get("editor.speed.pitchKept");
        bool Shows(EditorViewModel vm, string key) => Under<TextBlock>(Made(vm, key)).Single(t => t.Text == note).Visibility == Visibility.Visible;
        Assert.True(Shows(Clip(3), "ClipSpeedSection") && !Shows(Clip(0), "ClipSpeedSection"), "the whole clip: only with sound");
        var loud = Clip(3);
        loud.SelectPart(0);
        Assert.True(Shows(loud, "PartSpeedSection"), "a part that plays, with sound");
        var silent = Clip(0);
        silent.SelectPart(0);
        Assert.True(!Shows(silent, "PartSpeedSection"), "a silent clip's part: no note");
        loud.Apply(loud.Project.FreezeAt(5, 2, 0.05));
        loud.SelectPart(1);
        Assert.True(loud.IsHoldPart && !Shows(loud, "PartSpeedSection"), "a frozen part: no note");
    });

    /// <summary>A long added sound's name ends in an ellipsis inside its row (the whole name is its tooltip).</summary>
    [Test]
    public static void A_long_sound_name_trims_inside_its_row() => TestKit.OnSta(() =>
    {
        Theme();
        var host = Made(Clip(3), "AddedSoundsSection");
        string name = string.Concat(Enumerable.Repeat("Valorant ace music ", 12));
        Under<ItemsControl>(host).Single().ItemsSource = new[] { new LayerRow(name, "", [Guid.NewGuid()]) };
        EditorUiTests.Shot(host, 300, 600);
        var row = Under<Button>(host).First();
        var label = Under<TextBlock>(row).Single(t => t.Text == name);
        Assert.True(label.TextTrimming == TextTrimming.CharacterEllipsis && Equals(row.ToolTip, name), "it trims, and the tooltip has it all");
        double right = label.TranslatePoint(new Point(label.ActualWidth, 0), host).X;
        Assert.True(right <= 300.5, $"the name ends inside the row: {right:F0} of 300");
    });

    /// <summary>Every section is made from the editor's model with the app's look (none asks for a style that is not there).</summary>
    [Test]
    public static void Every_section_is_made_from_the_editor_model() => TestKit.OnSta(() =>
    {
        Theme();
        var sound = new SoundItem(Guid.NewGuid(), 1, 4, @"C:\Music\Song.mp3");
        var vm = new EditorViewModel(EditProject.For(@"C:\Clips\a.mp4", 30).SplitAt(10).With(sound), isPicture: false, EditorMode.Library,
            aspect: 16 / 9.0, audioStreams: 3);
        var sections = new EditorSections();
        var stack = new SectionStack { DataContext = vm };
        stack.Resources.MergedDictionaries.Add(sections);
        var made = new Dictionary<string, ContentControl>();
        foreach (string key in sections.Keys.OfType<string>().Where(k => k.EndsWith("Section", StringComparison.Ordinal)))
            stack.Children.Add(made[key] = new ContentControl { Style = (Style)sections["InspectorPage"], ContentTemplate = (DataTemplate)sections[key] });
        Assert.True(made.Count >= 22, $"the sections ({made.Count})");
        EditorUiTests.Shot(stack, 300, 4000);
        foreach (var (key, host) in made)
            Assert.True(Under<FitPanel>(host).Any(), key + ": made");

        var added = Under<Button>(made["AddedSoundsSection"]).ToList();
        Assert.True(added.Count == 1 && ReferenceEquals(added[0].Command, vm.ChooseLayerCommand) && added[0].CommandParameter is LayerRow { Items: [var id] } && id == sound.Id,
            "the added sound alone, chosen on a press (no Add music: sounds come from Add media)");
    });

    /// <summary>
    /// The facts page has its section; the text's controls are split into one section per tab; the colours' heading says when
    /// they are the whole video's.
    /// </summary>
    [Test]
    public static void The_text_has_a_section_per_tab() => TestKit.OnSta(() =>
    {
        Theme();
        var sections = new EditorSections();
        foreach (string key in new[] { "FactsSection", "TextWordsSection", "TextMotionSection", "TextPlaceSection", "SoundHintSection" })
            Assert.True(sections.Contains(key), key + ": made");
        Assert.True(!sections.Contains("TextSection"), "the text's one section is gone");

        var vm = Clip(3);
        // What each text section's controls are bound to: every text setting in exactly one of them.
        DependencyProperty[] settings = [TextBox.TextProperty, TextBlock.TextProperty, System.Windows.Controls.Primitives.Selector.SelectedValueProperty,
            System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, System.Windows.Controls.Primitives.RangeBase.ValueProperty, ColourRow.ColourProperty];
        string[] Bound(string key) => [.. Under<DependencyObject>(Made(vm, key))
            .SelectMany(d => settings.Select(p => System.Windows.Data.BindingOperations.GetBinding(d, p)?.Path.Path))
            .Where(p => p is "Words" or "TextFont" or "TextEffect" or "TextColor" or "TextSize" or "TextIn" or "TextOut" or "TextPlace" or "PageHint").Distinct().Order()!];
        Assert.Equal("TextColor,TextEffect,TextFont,TextSize,Words", string.Join(",", Bound("TextWordsSection")), "Words: the words, font, style, colour and size");
        Assert.Equal("TextIn,TextOut", string.Join(",", Bound("TextMotionSection")), "Motion: In and Out");
        Assert.Equal("PageHint,TextPlace", string.Join(",", Bound("TextPlaceSection")), "Place: top, middle or bottom, and the hint");

        Assert.True(Under<TextBlock>(Made(vm, "ClipColourSection")).Any(t => t.Text == "COLOURS · ALL PARTS"), "a split clip's colours are all its parts'");
        var hint = Under<TextBlock>(Made(vm, "SoundHintSection")).Single();
        Assert.True(hint.Text == Kairos.App.Text.Get("editor.tab.soundHint") && hint.Visibility == Visibility.Visible, "the Sound tab's hint");
        Assert.True(Under<TextBlock>(Made(Clip(0), "SoundHintSection")).Single().Visibility != Visibility.Visible, "not on a silent clip");
        Assert.True(Under<TextBlock>(Made(Clip(1), "SoundHintSection")).Single().Visibility != Visibility.Visible,
            "nor on a one-track clip: its video row has no tracks to open");

        // The part's hint is on the Speed tab; in the zoom tool the Zoom tab says how to draw the zoom.
        var part = Clip(3);
        part.SelectPart(0);
        string partHint = Kairos.App.Text.Get("editor.hint.part");
        Assert.True(Under<TextBlock>(Made(part, "PartSpeedSection")).Any(t => t.Text == partHint && t.Visibility == Visibility.Visible), "the part's hint under its speed");
        Assert.True(!Under<TextBlock>(Made(part, "PartSoundSection")).Any(t => t.Text == partHint), "no longer under its sound");

        // The Zoom tab with no zoom: a part chosen, a button starts the zoom tool (no line telling to choose a part); in the tool,
        // how to draw it and no button, and nothing of it under Speed; no part chosen (Simple's Zoom sheet), how to start.
        string zoomTool = Kairos.App.Text.Get("keys.zoomTool"), drawIt = Kairos.App.Text.Get("editor.hint.zoom"), chooseOne = Kairos.App.Text.Get("editor.zoomHint");
        bool Shows(ContentControl made, string text) => Under<TextBlock>(made).Any(t => t.Text == text && t.Visibility == Visibility.Visible);
        var start = Made(part, "ZoomHintSection");
        var button = Under<Button>(start).Single();
        Assert.True(button.Visibility == Visibility.Visible && ReferenceEquals(button.Command, part.ZoomCommand) && Equals(button.Tag, "magnifying-glass-plus")
            && Equals(button.Content, zoomTool) && System.Windows.Automation.AutomationProperties.GetName(button) == zoomTool, "a part chosen: its button starts the zoom tool");
        Assert.True(!Shows(start, chooseOne) && !Shows(start, drawIt), "and no hint beside it");
        part.EditMode = EditMode.Zoom;
        var drawing = Made(part, "ZoomHintSection");
        Assert.True(Under<Button>(drawing).Single().Visibility == Visibility.Collapsed && Shows(drawing, drawIt), "the zoom tool: how to draw it, no button");
        Assert.True(!Shows(Made(part, "PartSpeedSection"), drawIt), "the zoom hint is the Zoom tab's alone: not under Speed");
        var none = Made(Clip(3), "ZoomHintSection");
        Assert.True(Under<Button>(none).Single().Visibility == Visibility.Collapsed && Shows(none, chooseOne), "no part chosen: how to start, no button");
    });

    /// <summary>The filters take as many columns as their width holds, each tile at least as wide as the grid's narrowest (3 to 5 a row).</summary>
    [Test]
    public static void The_filter_grid_takes_the_columns_its_width_holds() => TestKit.OnSta(() =>
    {
        int Columns(LookGrid grid, double width)
        {
            for (int i = 0; i < 13; i++)
                grid.Children.Add(new Border { Height = 40 });
            grid.Measure(new Size(width, double.PositiveInfinity));
            return grid.Columns;
        }
        foreach (var (width, columns) in new[] { (328.0, 3), (400.0, 4), (820.0, 5), (200.0, 3) })
            Assert.Equal(columns, Columns(new LookGrid(), width), $"{width} wide");
        Assert.Equal(4, Columns(new LookGrid { Narrowest = 72, Fewest = 4, Most = 6 }, 200), "the small tiles: at least 4");
        Assert.Equal(6, Columns(new LookGrid { Narrowest = 72, Fewest = 4, Most = 6 }, 500), "at most 6");
        // The full tiles at 84: Simple's docked sheet at Full takes 4 a row and fits whole, the Compact sheet 3; Advanced's panel 5,
        // 4 and 3 at its Full, Compact and Small widths (480, 400, 300 since 2026-11-20).
        foreach (var (width, columns, what) in new[]
                 {
                     (354.0, 4, "the docked sheet at Full"), (314.0, 3, "the Compact sheet"),
                     (451.0, 5, "Advanced's Full panel"), (371.0, 4, "Advanced's Compact panel"), (271.0, 3, "Advanced's Small panel"),
                 })
            Assert.Equal(columns, Columns(new LookGrid { Narrowest = 84 }, width), what);

        Theme();
        var looks = Made(Clip(3), "ClipLookSection");
        var grids = Under<LookGrid>(looks).ToList();
        Assert.True(grids.Count == 2 && grids[0].Narrowest == 84 && grids[1] is { Narrowest: 72, Fewest: 4, Most: 6 }, "the tiles and their smaller stand-in");
        var part = Clip(3);
        part.SelectPart(0);
        var partGrids = Under<LookGrid>(Made(part, "PartLookSection")).ToList();
        Assert.True(partGrids.Count == 2 && partGrids[0].Narrowest == 84 && partGrids[1] is { Narrowest: 72, Fewest: 4, Most: 6 }, "a part's tiles the same");
        var thumb = Under<Kairos.Ui.AspectBox>(Under<RadioButton>(grids[0]).First()).Single();
        Assert.Near((double)LookThumbs.Width / LookThumbs.Height, thumb.ActualWidth / thumb.ActualHeight, 0.05, "a wider tile keeps the picture's shape");
    });

    /// <summary>
    /// The panel's tabs fill their row: each gets the width its icon and word need and an equal share of what is left, so a long
    /// word (Velocidade, Скорость) is never cut while a short one (Cor, Som) leaves room; short of room, each gives up the same share.
    /// </summary>
    [Test]
    public static void The_tab_row_gives_each_tab_its_need_and_an_equal_share() => TestKit.OnSta(() =>
    {
        double[] Widths(double width, params double[] needs)
        {
            var row = new TabRow();
            foreach (double need in needs)
                row.Children.Add(new Border { Width = need, Height = 26, HorizontalAlignment = HorizontalAlignment.Stretch });
            row.Measure(new Size(width, 40));
            row.Arrange(new Rect(0, 0, width, 40));
            Assert.Equal(width, row.DesiredSize.Width, "the row takes its whole width");
            var cells = row.Children.Cast<Border>().Select(b => System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(b)).ToList();
            for (int i = 1; i < cells.Count; i++)
                Assert.Near(cells[i - 1].Right, cells[i].Left, 0.01, "one after another, no gap");
            return [.. cells.Select(c => c.Width)];
        }
        var room = Widths(319, 96, 56, 58, 70);
        Assert.Near(96 + 39 / 4.0, room[0], 0.01, "the long word: its need and a quarter of what is left");
        Assert.Near(56 + 39 / 4.0, room[1], 0.01, "a short one: the same share");
        var short_ = Widths(140, 96, 56, 58, 70);
        Assert.Near(140 * 96 / 280.0, short_[0], 0.01, "short of room: each its share of the need");
        Assert.Near(140.0, short_.Sum(), 0.01, "and the row is filled exactly");
    });
}
