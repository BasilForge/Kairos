using System.Xml.Linq;
using Kairos.Engine.Edit;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

/// <summary>
/// How the editor's timeline and inspector use their room: the video row grows into spare height, the ruler stays readable
/// under the playhead, and the inspector leaves out only headings and hints.
/// </summary>
public static class EditorLayoutTests
{
    [Test]
    public static void The_video_row_grows_into_spare_height_and_no_further() => TestKit.OnSta(() =>
    {
        Assert.Equal(80.0, EditorLayout.VideoRow(180, 72), "room to spare: up to 80");
        Assert.Equal(48.0, EditorLayout.VideoRow(72, 72), "none to spare: its own 48");
        Assert.Equal(48.0, EditorLayout.VideoRow(60, 140), "rows that scroll: never smaller");

        var text = new TextItem(Guid.NewGuid(), 2, 20, "GG", new System.Windows.Rect(0.1, 0.1, 0.2, 0.1), "#FFFFFF", 0.06, TextEffect.Box);
        var p = EditProject.For(@"C:\Clips\a.mp4", 30).SplitAt(10).With(text);
        var withSound = p.With(new SoundItem(Guid.NewGuid(), 0, 5, @"C:\Music\a.mp3")); // a row under the video
        var layout = new TimelineLayout(withSound, Layers.Build(withSound), TimelineLayout.DefaultHeadWidth + 900 + TimelineLayout.EndPad, videoRow: 80);
        Assert.Near(TimelineLayout.RulerHeight + TimelineLayout.LayerRowHeight + 80, layout.RowTop(layout.VideoIndex + 1), 1e-9, "the next row starts under the taller video row");
        Assert.True(layout.PartBoxes().All(b => Math.Abs(b.Height - (80 - 2 * TimelineLayout.RowPad)) < 1e-9), "its parts are as tall");
        Assert.Near(TimelineLayout.RulerHeight + 80 + 2 * TimelineLayout.LayerRowHeight + TimelineLayout.BottomPad, layout.ContentHeight, 1e-9, "and the rows' height counts it");

        var vm = new EditorViewModel(p, isPicture: false, EditorMode.Library, aspect: 16 / 9.0, audioStreams: 3);
        var timeline = new EditTimeline(vm);
        EditorUiTests.Shot(timeline, 900, 220);
        Assert.Equal(80.0, timeline.VideoRow, "the editor's timeline with room under its rows: the video row takes it");
        EditorUiTests.Shot(timeline, 900, 110);
        Assert.Equal(56.0, timeline.VideoRow, "with 8 px to spare: 8 px taller");
    });

    /// <summary>The playhead's time half over a ruler time: that time hides whole (no stray "0:" beside the bubble), its neighbours stay.</summary>
    [Test]
    public static void The_ruler_time_under_the_playhead_time_hides_whole() => TestKit.OnSta(() =>
    {
        // 24 s over the lane: a time every 5 s, at least 100 px apart
        var vm = new EditorViewModel(EditProject.For(@"C:\Clips\a.mp4", 24), isPicture: false, EditorMode.Library, aspect: 16 / 9.0, audioStreams: 3);
        var timeline = new EditTimeline(vm);
        EditorUiTests.Shot(timeline, 900, 220);
        Assert.True(timeline.RulerLabels.Count >= 5 && timeline.HiddenRulerLabels == 1, "the ruler's times; at 0:00 the playhead's time lies on the first");
        var label = timeline.RulerLabels[1];
        int renders = timeline.Renders;
        for (double t = 3; t < 6 && (timeline.HiddenRulerLabels & 2) == 0; t += 0.05)
            vm.PlayheadOutput = t; // walking up until its time touches the second ruler time
        var bubble = timeline.HeadTimeBox;
        Assert.True((timeline.HiddenRulerLabels & 2) != 0 && bubble.Right < label.Right - 4, "the second time is half under the playhead's time, and hidden");
        Assert.True((timeline.HiddenRulerLabels & 1) == 0, "the first stays");
        Assert.Equal(renders, timeline.Renders, "the timeline is not drawn again for it");

        var pixels = EditorUiTests.Pixels(EditorUiTests.Shot(timeline, 900, 220));
        int Colours(System.Windows.Rect r)
        {
            var seen = new HashSet<int>();
            for (int y = (int)Math.Ceiling(r.Top + 1); y < (int)(r.Bottom - 1); y++)
                for (int x = (int)Math.Ceiling(r.Left + 1); x < (int)(r.Right - 1); x++)
                    seen.Add(BitConverter.ToInt32(pixels, (y * 900 + x) * 4));
            return seen.Count;
        }
        Assert.True(Colours(timeline.RulerLabels[0]) > 1, "a time on the ruler shows its digits (the check can see them)");
        Assert.Equal(1, Colours(new System.Windows.Rect(bubble.Right + 1, label.Top, label.Right - bubble.Right - 1, label.Height)), "beside the bubble: only the backdrop, no stray digits");
    });

    /// <summary>The ruler time hidden under the playhead's time takes only the digits away: the frame ticks under it still show.</summary>
    [Test]
    public static void The_ticks_under_a_hidden_ruler_time_still_show() => TestKit.OnSta(() =>
    {
        // One second over the lane: about 10 px a frame at 60 fps, so each frame has its tick.
        var vm = new EditorViewModel(EditProject.For(@"C:\Clips\a.mp4", 1), isPicture: false, EditorMode.Library, aspect: 16 / 9.0, audioStreams: 3, sourceFps: 60);
        var timeline = new EditTimeline(vm);
        EditorUiTests.Shot(timeline, 900, 220);
        Assert.True(timeline.RulerLabels.Count >= 3, "the ruler's times");
        var label = timeline.RulerLabels[1];
        for (double t = 0; t < 1 && (timeline.HiddenRulerLabels & 2) == 0; t += 0.005)
            vm.PlayheadOutput = t; // walking up until its time touches the second ruler time
        var bubble = timeline.HeadTimeBox;
        Assert.True((timeline.HiddenRulerLabels & 2) != 0 && bubble.Right < label.Right - 8, "the second time is half under the playhead's time, and hidden");
        var pixels = EditorUiTests.Pixels(EditorUiTests.Shot(timeline, 900, 220));
        int At(int x, int y) => BitConverter.ToInt32(pixels, (y * 900 + x) * 4);
        // The frame ticks' top row, which the time's box reaches down to.
        int y = (int)TimelineLayout.RulerHeight - 3;
        Assert.True(label.Bottom + 1 > y, $"the time's box {label} reaches the ticks' tops");
        int mask = At((int)bubble.Right + 2, (int)label.Top + 1), ticks = 0;
        for (int x = (int)bubble.Right + 2; x < (int)label.Right; x++)
            if (At(x, y) != mask)
                ticks++;
        Assert.True(ticks > 0, "beside the bubble, the frame ticks show whole where the time was hidden");
    });

    /// <summary>
    /// A chosen bar wears the approved mockup's 1.5 px white ring with white grips at its ends (seen on a rose text bar too);
    /// a chosen part keeps its rose ring and handles.
    /// </summary>
    [Test]
    public static void A_chosen_bar_wears_a_white_ring_and_a_chosen_part_a_rose_one() => TestKit.OnSta(() =>
    {
        var text = new TextItem(Guid.NewGuid(), 2, 20, "GG", new System.Windows.Rect(0.1, 0.1, 0.2, 0.1), "#FFFFFF", 0.06, TextEffect.Box);
        var vm = new EditorViewModel(EditProject.For(@"C:\Clips\a.mp4", 30).With(text), isPicture: false, EditorMode.Library, aspect: 16 / 9.0, audioStreams: 3);
        var timeline = new EditTimeline(vm);
        int Pixel(System.Windows.Point at) => BitConverter.ToInt32(EditorUiTests.Pixels(EditorUiTests.Shot(timeline, 900, 220)), ((int)at.Y * 900 + (int)at.X) * 4);
        const int White = unchecked((int)0xFFFFFFFF);
        var layout = new TimelineLayout(vm.Project, vm.Rows, 900, namesOnRight: Kairos.App.Text.Language == "ar", videoRow: timeline.VideoRow);
        var bar = layout.Bars(0).Single().Box; // the text, over the video
        var ringAt = new System.Windows.Point(bar.Left + bar.Width / 2, bar.Top - 2);
        var gripAt = new System.Windows.Point(bar.Left + 2, bar.Top + bar.Height / 2);
        Assert.True(Pixel(ringAt) != White && Pixel(gripAt) != White, "not chosen: no ring, no grips");
        vm.Select(text);
        Assert.Equal(White, Pixel(ringAt), "chosen: a white ring");
        Assert.Equal(White, Pixel(gripAt), "and white grips at its ends");
        vm.SelectPart(0);
        var part = layout.PartBoxes()[0];
        int partRing = Pixel(new System.Windows.Point(part.Left + part.Width / 2, part.Top - 1));
        uint rose = Kairos.Settings.ThemeColors.Current["AccentText"]; // a mark: the accent as text, from the theme the timeline draws with
        Assert.Equal(unchecked((int)(0xFF000000 | rose)), partRing, "a chosen part: its rose ring");
    });

    /// <summary>A block whose smaller form is no smaller (a one-track sound in two columns) stays whole: another gives way instead.</summary>
    [Test]
    public static void A_stand_in_that_saves_nothing_is_not_taken() => TestKit.OnSta(() =>
    {
        System.Windows.Controls.Border Line(double height, bool optional = false, bool standIn = false)
        {
            var line = new System.Windows.Controls.Border { Height = height };
            FitPanel.SetOptional(line, optional);
            FitPanel.SetPriority(line, 1);
            FitPanel.SetStandIn(line, standIn);
            return line;
        }
        var panel = new FitPanel();
        var looks = Line(100, optional: true);
        var smallLooks = Line(40, standIn: true);
        var sound = Line(32, optional: true);
        var soundCells = Line(32, standIn: true);
        foreach (var child in new[] { looks, smallLooks, sound, soundCells })
            panel.Children.Add(child);
        panel.Measure(new System.Windows.Size(200, 120));
        Assert.True(panel.LeftOut.Contains(soundCells) && !panel.LeftOut.Contains(sound), "the sound row stays whole (its percent too)");
        Assert.True(panel.LeftOut.Contains(looks) && !panel.LeftOut.Contains(smallLooks) && panel.DesiredSize.Height == 72, "the looks give way instead");

        // What a left-out line holds is left out too (the walk never presses it); what shows is not.
        var tile = new System.Windows.Controls.Button();
        looks.Child = tile;
        var shown = new System.Windows.Controls.Button();
        smallLooks.Child = shown;
        panel.Measure(new System.Windows.Size(200, 120));
        Assert.True(FitPanel.IsLeftOut(tile) && FitPanel.IsLeftOut(looks), "a tile in the looks left out");
        Assert.True(!FitPanel.IsLeftOut(shown) && !FitPanel.IsLeftOut(panel), "the stand-in's and the panel itself are not");
    });

    static readonly XNamespace E = "clr-namespace:Kairos.Ui.Edit";

    /// <summary>A file of the app's source, from the repository the tests are built in.</summary>
    internal static string SourceFile(params string[] parts)
    {
        var repo = new DirectoryInfo(AppContext.BaseDirectory);
        while (repo != null && !Directory.Exists(Path.Combine(repo.FullName, "src", "Kairos")))
            repo = repo.Parent;
        Assert.True(repo != null, "the repository");
        return Path.Combine([repo!.FullName, "src", "Kairos", .. parts]);
    }

    /// <summary>Every editor XAML file under one root: the page and its section templates.</summary>
    static XElement Xaml() => new("editor", EditorXaml.Files().Select(f => XElement.Load(f)));

    static bool Is(XElement element, string attribute, string value) => (string?)element.Attribute(attribute) == value;

    static bool Optional(XElement element) => (string?)element.Attribute(E + "FitPanel.Optional") == "True";

    static bool Heading(XElement element) =>
        element.Name.LocalName == "TextBlock" && (Is(element, "Style", "{StaticResource Sec}") || Is(element, "Style", "{StaticResource SecHead}"));

    /// <summary>
    /// Short of room the inspector leaves out only headings and hints: a feature that may go has a smaller form after it
    /// (the speed tiles alone may go, their slider stays). The text's In and Out stay at every size.
    /// </summary>
    [Test]
    public static void Optional_lines_are_headings_hints_or_have_a_stand_in()
    {
        var xaml = Xaml();
        var panels = xaml.Descendants(E + "FitPanel").ToList();
        Assert.True(panels.Count >= 8, "the inspector's pages");
        foreach (var panel in panels)
        {
            var children = panel.Elements().ToList();
            for (int i = 0; i < children.Count; i++)
            {
                var child = children[i];
                if (!Optional(child))
                    continue;
                bool hint = child.Name.LocalName == "TextBlock" && (Heading(child) || Is(child, "Style", "{StaticResource Hint}"));
                bool standIn = i + 1 < children.Count && (string?)children[i + 1].Attribute(E + "FitPanel.StandIn") == "True";
                bool speedTiles = Is(child, "ItemsSource", "{Binding Speeds}") || Is(child, "ItemsSource", "{Binding ClipSpeeds}");
                Assert.True(hint || standIn || speedTiles, "a feature that would vanish: " + child.ToString()[..Math.Min(140, child.ToString().Length)]);
            }
        }
        var motion = xaml.Descendants().Single(el => el.Descendants().Any(d => Is(d, "SelectedValue", "{Binding TextIn, Mode=TwoWay}")) && el.Parent?.Name == E + "FitPanel");
        Assert.True(!Optional(motion), "the text's In and Out never go");
    }

    /// <summary>Every slider in the inspector keeps a name that never goes: its own word, icon or tooltip, or a heading that stays.</summary>
    [Test]
    public static void Every_slider_keeps_its_name_when_headings_go()
    {
        var xaml = Xaml();
        XNamespace wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var sliders = xaml.Descendants(E + "FitPanel").SelectMany(p => p.Descendants(wpf + "Slider")).ToList();
        Assert.True(sliders.Count >= 12, "the inspector's sliders");
        foreach (var slider in sliders)
        {
            string what = slider.ToString()[..Math.Min(120, slider.ToString().Length)];
            Assert.True(slider.Attribute("AutomationProperties.Name") != null, "read out by name: " + what);
            bool own = slider.Attribute("ToolTip") != null
                || slider.Parent!.Elements().Any(s => s != slider && s.Name.LocalName is "TextBlock" or "Border" or "PhIcon" && !Is(s, "Style", "{StaticResource ValueText}"));
            bool headingStays = false;
            for (var at = slider.Parent; at != null && at.Name != E + "FitPanel" && !headingStays; at = at.Parent)
                headingStays = at.ElementsBeforeSelf().LastOrDefault() is { } before && Heading(before) && !Optional(before);
            Assert.True(own || headingStays, "a slider left with no name when its heading goes: " + what);
        }
    }

    /// <summary>
    /// The mask and the blend are named on their list's own row: a heading goes when the page is full, and the mask's choices
    /// then read as the section above's (Remove a colour) and the blend's list had no name at all. Named in every language,
    /// at the narrowest panel, in the section's least form.
    /// </summary>
    [Test]
    public static void The_mask_and_the_blend_keep_their_names_when_the_page_is_full() => TestKit.OnSta(() =>
    {
        SectionStackTests.Theme();
        var video = new VideoItem(Guid.NewGuid(), 0, 30, @"C:\Clips\over.mp4", 0, new System.Windows.Rect(0.05, 0.05, 0.4, 0.4)) { Mask = MaskKind.Rounded };
        var vm = new EditorViewModel(EditProject.For(@"C:\Clips\a.mp4", 30).With(video), isPicture: false, EditorMode.Library, aspect: 16 / 9.0, audioStreams: 3);
        vm.Select(video);
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        foreach (var (key, word) in new[] { ("MaskSection", "editor.mask"), ("BlendSection", "editor.blend") })
        {
            var template = Xaml().Descendants().Single(el => el.Name.LocalName == "DataTemplate" && (string?)el.Attribute(x + "Key") == key);
            Assert.True(!template.Descendants().Any(Heading), key + ": no heading (it would go when the page is full)");
            foreach (var language in Kairos.App.Text.Languages)
                LanguageTests.WithLanguage(language.Code, () =>
                {
                    var sections = new EditorSections();
                    var host = new System.Windows.Controls.ContentControl
                    {
                        DataContext = vm, Style = (System.Windows.Style)sections["InspectorPage"], ContentTemplate = (System.Windows.DataTemplate)sections[key],
                    };
                    host.Resources.MergedDictionaries.Add(sections);
                    System.Windows.Documents.TextElement.SetFontFamily(host, Kairos.Ui.UiFonts.Build(language.Code == "ar")!); // the window's own font
                    // The narrowest panel (less its edge and the body's margins, as EditorView.xaml has them), with no height to spare.
                    int width = (int)Dividers.MinPanel - 33;
                    EditorUiTests.Shot(host, width, 600);
                    int least = (int)Math.Ceiling(SectionStackTests.Under<FitPanel>(host).First().Least);
                    EditorUiTests.Shot(host, width, least);
                    string name = Kairos.App.Text.Get(word), where = $"{key} ({language.Code})";
                    double Top(System.Windows.FrameworkElement el) => el.TranslatePoint(new System.Windows.Point(0, 0), host).Y;
                    var label = SectionStackTests.Under<System.Windows.Controls.TextBlock>(host).FirstOrDefault(t => t.Text == name);
                    Assert.True(label is { ActualWidth: > 0 } && !FitPanel.IsLeftOut(label), where + ": its name shows when the page is full");
                    var box = SectionStackTests.Under<System.Windows.Controls.ComboBox>(host).First();
                    // The mask's list shows Rounded here, the longest of its three words in most languages: whole beside the name.
                    var chosen = SectionStackTests.Under<System.Windows.Controls.TextBlock>(box).First(t => t.Text.Length > 0);
                    var whole = new System.Windows.Controls.TextBlock { Text = chosen.Text, FontFamily = chosen.FontFamily, FontSize = chosen.FontSize, FontWeight = chosen.FontWeight };
                    whole.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
                    Assert.True(System.Windows.Automation.AutomationProperties.GetName(box) == name && chosen.ActualWidth + 0.5 >= whole.DesiredSize.Width,
                        $"{where}: its list beside the name, the chosen word whole ('{chosen.Text}' {chosen.ActualWidth:0} of {whole.DesiredSize.Width:0}, the list {box.ActualWidth:0})");
                    Assert.True(Top(label!) >= Top(box) && Top(label!) + label!.ActualHeight <= Top(box) + box.ActualHeight, where + ": the name on the list's own row (it costs no height)");
                    Assert.True(Top(box) >= 8 && Top(box) + box.ActualHeight <= least + 0.5, $"{where}: 8 px above it, whole in its least form ({Top(box):0}..{Top(box) + box.ActualHeight:0} of {least})");
                });
        }
    });

    /// <summary>
    /// Advanced's panel (spec A.4, A.6–A.8): the header's All parts link stands beside Done, the tabs in one row, the body scrolls
    /// only past its sections' least forms; the frame's shape has one place, the bar over the picture, with FrameSection's position slider.
    /// </summary>
    [Test]
    public static void The_panel_has_its_tabs_and_room_to_scroll_and_the_frame_bar_its_position()
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml", wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation", ui = "clr-namespace:Kairos.Ui";
        var view = XElement.Load(SourceFile("Ui", "Edit", "EditorView.xaml"));
        XElement Named(string name) => view.Descendants().Single(e => (string?)e.Attribute(x + "Name") == name);
        bool InPanel(XElement e) => e.Ancestors().Contains(Named("PropertiesPanel"));

        var all = view.Descendants().Single(e => Is(e, "Command", "{Binding AllPartsCommand}") && InPanel(e));
        Assert.True(Is(all, "Visibility", "{Binding ShowsAllParts, Converter={StaticResource Vis}}"), "the All parts link, shown by ShowsAllParts");
        var simpleAll = Named("SimpleAllParts");
        Assert.True(simpleAll.Ancestors().Contains(Named("SimpleHeader")) && Is(simpleAll, "Command", "{Binding AllPartsCommand}")
            && Is(simpleAll, "Visibility", "{Binding ShowsAllParts, Converter={StaticResource Vis}}"), "Simple's card header has its own All parts (no names column to press)");
        Assert.True(all.Parent!.Name == wpf + "StackPanel" && all.Parent.Elements().Any(e => Is(e, "Command", "{Binding ModeDoneCommand}")),
            "in one row with Done: neither covers the other");

        var tabs = Named("PanelTabs");
        Assert.True(InPanel(tabs) && tabs.Name == E + "TabRow", "the tabs: one row in the panel, each its need and a share of the rest");

        var scroll = Named("Sections").Parent!;
        Assert.True(scroll.Name == E + "SheetScroll" && InPanel(scroll), "the sections in a SheetScroll: they give way first, then scroll");
        Assert.True(Is(scroll, "VerticalScrollBarVisibility", "Auto") && Is(scroll, "HorizontalScrollBarVisibility", "Disabled") && Is(scroll, "Focusable", "False"),
            "down only, and never a Tab stop of its own");

        var bar = Named("FrameBar");
        Assert.True(bar.Descendants().Contains(Named("FrameShapeBox")), "the shape box in the bar over the picture");
        var slider = bar.Descendants(wpf + "Slider").Single();
        var own = XElement.Load(SourceFile("Ui", "Edit", "EditorSections.xaml")).Elements().Single(t => (string?)t.Attribute(x + "Key") == "FrameSection")
            .Descendants(wpf + "Slider").Single();
        foreach (string attribute in new[] { "Value", "Minimum", "Maximum", "SmallChange", "LargeChange", "FlowDirection", "AutomationProperties.Name", "Style" })
            Assert.Equal((string?)own.Attribute(attribute), (string?)slider.Attribute(attribute), "the position slider as FrameSection's: " + attribute);
        Assert.Equal("160", (string?)slider.Attribute("Width"), "160 wide");
        Assert.True(Is(slider.Parent!, "Visibility", "{Binding ShowsShapePosition, Converter={StaticResource Vis}}")
            && slider.Parent!.Elements(ui + "PhIcon").Any(i => Is(i, "Kind", "arrows-horizontal")), "with its icon, while the shape has a position");
    }

    /// <summary>
    /// Simple's open sheet docks beside the picture (spec D.1): host column 3 beside the picture, clipped there while its column
    /// opens, 16 off the window's edge, no arrow; the play bar floats over the picture (owner, 2026-11-20), the tiles and the
    /// timeline card keep the full width.
    /// </summary>
    [Test]
    public static void Simples_sheet_docks_beside_the_picture()
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var view = XElement.Load(SourceFile("Ui", "Edit", "EditorView.xaml"));
        XElement? Named(string name) => view.Descendants().SingleOrDefault(e => (string?)e.Attribute(x + "Name") == name);

        var sheet = Named("Sheet")!;
        Assert.True(Is(sheet, "Grid.Row", "1") && Is(sheet, "Grid.RowSpan", "2") && Is(sheet, "Grid.Column", "3") && sheet.Attribute("Grid.ColumnSpan") == null,
            "the sheet in column 3, the picture's row and the old transport's");
        Assert.True(sheet.Attribute("HorizontalAlignment") == null && sheet.Attribute("VerticalAlignment") == null, "it fills its cell both ways");
        Assert.True(Is(sheet, "ClipToBounds", "True"), "clipped in its cell while the column opens");
        Assert.True(Is(Named("SheetCard")!, "Margin", "0,12,16,12"), "its card 16 off the window's edge, 12 off the top and the tiles");
        Assert.True(Named("SheetArrow") == null, "no arrow at a tile");
        // Its hint right under its sections, never pinned to the card's bottom edge (the layout itself: DockedSheetTests).
        var hint = Named("SheetHint")!;
        var under = hint.Parent!;
        Assert.True(under.Name.LocalName == "DockPanel" && Is(under, "VerticalAlignment", "Top") && Is(hint, "DockPanel.Dock", "Bottom")
            && under.Elements().Last() == Named("SheetScroller"), "the hint docked under the scroller, both at the top of the card");
        // The play bar over the picture, as the clip viewer's: on top of the edit canvas code adds to the same grid, at its bottom,
        // centred, in the floating bar's colours.
        var overlay = Named("PlayOverlay")!;
        Assert.True(overlay.Parent == Named("PreviewArea") && Is(overlay, "Panel.ZIndex", "5"), "over the picture, above the edit canvas (the area's last child, ZIndex 0)");
        Assert.True(Is(overlay, "HorizontalAlignment", "Center") && Is(overlay, "VerticalAlignment", "Bottom") && Is(overlay, "Background", "{DynamicResource FloatingBar}")
            && Is(overlay, "CornerRadius", "24") && overlay.Elements().Single() == Named("OverlayHost"), "at the bottom, centred, the viewer's floating bar");
        Assert.True(overlay.Attribute("Opacity") == null && overlay.Attribute("IsHitTestVisible") == null, "shown and hidden from code only (its Reveal)");
        foreach (string full in new[] { "TileRow", "TimelinePanel" })
            Assert.True(Is(Named(full)!, "Grid.Column", "1") && Is(Named(full)!, "Grid.ColumnSpan", "3"), full + ": the full width (the library's column has none in Simple)");
    }

    /// <summary>
    /// Advanced is four cards on the one host grid (owner, 2026-11-21): the library at the start, the picture, the properties at
    /// the end, and the timeline under all three, a gap apart. The picture never goes under its least width: where the library's
    /// pane does not fit beside its rail it flies out over the picture instead.
    /// </summary>
    [Test]
    public static void Advanced_is_four_cards_on_one_grid()
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml", wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var view = XElement.Load(SourceFile("Ui", "Edit", "EditorView.xaml"));
        XElement Named(string name) => view.Descendants().Single(e => (string?)e.Attribute(x + "Name") == name);

        var host = Named("Host");
        Assert.Equal(4, host.Element(wpf + "Grid.ColumnDefinitions")!.Elements().Count(), "four columns: the library, a picture's layers list, the picture, the properties");
        var library = Named("LibraryCard");
        Assert.True(library.Parent == host && library.Attribute("Grid.Column") == null && Is(library, "Grid.Row", "1") && library.Attribute("Grid.RowSpan") == null,
            "the library's card in column 0, beside the picture only");
        foreach (var (name, column) in new[] { ("PictureCard", "2"), ("PictureRoom", "2"), ("PropertiesPanel", "3"), ("PanelDivider", "3") })
            Assert.True(Named(name).Parent == host && Is(Named(name), "Grid.Row", "1") && Is(Named(name), "Grid.Column", column), name + " in row 1, column " + column);
        // The picture's card keeps the video's dark; the others follow the theme (the flyout floats, so it is solid)
        foreach (var (card, fill) in new[] { ("LibraryCard", "Panel"), ("PictureCard", "Hero"), ("PropertiesPanel", "Panel"), ("LibraryFlyout", "PanelSolid") })
            Assert.True(Is(Named(card), "CornerRadius", "12") && Is(Named(card), "BorderThickness", "1") && Is(Named(card), "Background", "{DynamicResource " + fill + "}"),
                card + ": a card (" + fill + ", a 1 px edge, 12 round)");
        Assert.True(Named("PreviewTransport").Parent == Named("PictureRoom") && Is(Named("PreviewTransport"), "VerticalAlignment", "Bottom"), "the play row at the bottom of the picture's card");
        Assert.True(Is(Named("TopBar"), "Grid.ColumnSpan", "4") && Is(Named("TopBar"), "Background", "Transparent"), "the top bar over all four columns, on the page itself");
        Assert.True(Is(Named("TimelineDivider"), "Grid.Row", "4") && Is(Named("TimelineDivider"), "Grid.ColumnSpan", "4"), "the timeline's divider across the whole card");
        Assert.True(Named("LibraryDivider").Parent == host && Is(Named("LibraryDivider"), "HorizontalAlignment", "Right"), "the library's divider at its end");

        foreach (var (level, w, library_, picture) in new[]
        {
            (SizeLevel.Full, 1600.0, 404.0, 816.0), (SizeLevel.Compact, 1280.0, 340.0, 608.0), (SizeLevel.Small, 1024.0, 56.0, 656.0),
        })
        {
            var s = EditorLayout.Sizes(EditorLook.Advanced, level);
            var cells = EditorLayout.Host(EditorLook.Advanced, s, picture: false, sheetOpen: false);
            Assert.Equal((4, 0, 4, 1), (cells.TimelineRow, cells.TimelineColumn, cells.TimelineColumns, cells.PropertiesRows), level + ": the timeline card under all three, the properties beside the picture only");
            double wide = EditorLayout.LibraryWidth(s, w, 0);
            Assert.Equal(library_, wide, level + " at " + w + ": the library");
            double panel = Dividers.PanelWidth(s.Properties, w - wide - 4 * EditorLayout.Gap);
            Assert.Equal(picture, w - wide - panel - 4 * EditorLayout.Gap, level + ": the picture's card");
            Assert.True(w - wide - panel - 4 * EditorLayout.Gap >= Dividers.MinPicture, level + ": never under the picture's least");
        }
        var small = EditorLayout.Sizes(EditorLook.Advanced, SizeLevel.Small);
        Assert.True(small.Library == 0 && EditorLayout.LibraryWidth(small, 1920, 0) == small.LibraryRail, "Small: the rail alone however wide, its pane flies out");
        var compact = EditorLayout.Sizes(EditorLook.Advanced, SizeLevel.Compact);
        Assert.Equal(compact.LibraryRail, EditorLayout.LibraryWidth(compact, 1280, compact.LayersList + EditorLayout.Gap),
            "a picture at Compact: beside its layers list the pane would leave the picture too little, so the rail alone");
        var full = EditorLayout.Sizes(EditorLook.Advanced, SizeLevel.Full);
        Assert.Equal(404.0, EditorLayout.LibraryWidth(full, 1600, full.LayersList + EditorLayout.Gap), "a picture at Full: room for both");
        Assert.Equal(Dividers.MaxLibrary, EditorLayout.LibraryWidth(full, 1920, 0, wished: 9999), "dragged wide: its most");
        Assert.Equal(Dividers.MinLibrary, EditorLayout.LibraryWidth(full, 1920, 0, wished: 10), "dragged narrow: its least");
        Assert.Equal(1300.0 - Dividers.MinPanel - 4 * EditorLayout.Gap - Dividers.MinPicture, EditorLayout.LibraryWidth(full, 1300, 0, wished: 9999), "never into the picture's least");
    }

    /// <summary>
    /// In Arabic the cards swap sides with the host (nothing in it pins a direction but what never mirrors): the library at the
    /// right, the properties at the left; the picture and the play controls stay left to right.
    /// </summary>
    [Test]
    public static void The_library_and_the_properties_swap_sides_in_arabic()
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var view = XElement.Load(SourceFile("Ui", "Edit", "EditorView.xaml"));
        XElement Named(string name) => view.Descendants().Single(e => (string?)e.Attribute(x + "Name") == name);
        foreach (string mirrors in new[] { "Host", "LibraryCard", "LibraryFlyout", "PictureCard", "PictureRoom", "PropertiesPanel", "TimelinePanel", "LibraryDivider", "PanelDivider" })
            Assert.True(Named(mirrors).AncestorsAndSelf().All(e => e.Attribute("FlowDirection") == null), mirrors + " follows the reading direction");
        foreach (string never in new[] { "FrameHost", "PlayBar" })
            Assert.True(Is(Named(never), "FlowDirection", "LeftToRight"), never + " never mirrors");
        // Moved the same way in both directions: a divider's own coordinates mirror with the host.
        Assert.Equal(-Dividers.Step, Dividers.KeyMove(System.Windows.Input.Key.Left, sideways: true, rightToLeft: false)!.Value, "Left, left to right");
        Assert.Equal(Dividers.Step, Dividers.KeyMove(System.Windows.Input.Key.Left, sideways: true, rightToLeft: true)!.Value, "Left in Arabic: still to the left");
    }

    /// <summary>Each section fits its room by itself (a FitPanel), and every section the sheet or the panel asks for is there.</summary>
    [Test]
    public static void Every_section_is_a_fit_panel_and_named_in_the_sheet_rules()
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var templates = XElement.Load(SourceFile("Ui", "Edit", "EditorSections.xaml")).Elements()
            .Where(t => t.Name.LocalName == "DataTemplate" && ((string?)t.Attribute(x + "Key"))?.EndsWith("Section", StringComparison.Ordinal) == true)
            .ToDictionary(t => (string)t.Attribute(x + "Key")!);
        foreach (var (key, template) in templates)
            Assert.True(template.Elements().SingleOrDefault()?.Name == E + "FitPanel", key + ": a FitPanel at its root");
        var asked = Enum.GetValues<InspectorPage>().SelectMany(page =>
            Enum.GetValues<SimpleTool>().SelectMany(tool => SimpleSheet.Sections(tool, page))
                .Concat(Enum.GetValues<InspectorTab>().SelectMany(tab => new[] { false, true }.SelectMany(on =>
                    InspectorSections.For(page, hasTransform: on, tab, partZoomed: on).Concat(InspectorSections.For(page, hasTransform: on, tab, partZoomed: !on))))));
        Assert.True(!templates.ContainsKey("TextSection"), "the text's one section is split into its three tabs'");
        var missing = asked.Distinct().Where(key => !templates.ContainsKey(key)).ToList();
        Assert.True(missing.Count == 0, "sections asked for and not made: " + string.Join(", ", missing));
    }
}
