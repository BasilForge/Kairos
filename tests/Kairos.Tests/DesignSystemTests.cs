using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Kairos.Settings;
using Kairos.Ui;

namespace Kairos.Tests;

/// <summary>
/// The window's design rules, kept by tests: one type scale, every page from one edge, buttons that answer a press, one
/// solid rose per screen, readable chosen and held colours, Arabic as large as English, the side bar's narrow form.
/// </summary>
public static class DesignSystemTests
{
    static readonly int[] Scale = [11, 12, 13, 15, 18, 22, 28];

    static string Ui(params string[] parts) => EditorLayoutTests.SourceFile(["Ui", .. parts]);

    static IEnumerable<(string Name, string Text)> Files(string pattern)
    {
        string ui = Ui();
        return Directory.EnumerateFiles(ui, pattern, SearchOption.AllDirectories).Select(f => (Path.GetRelativePath(ui, f), File.ReadAllText(f)));
    }

    [Test]
    public static void Full_screen_places_the_window_in_one_step()
    {
        // Windows reads WINDOWPLACEMENT as 44 bytes: any other layout moves the window to a wrong place.
        Assert.Equal(44, System.Runtime.InteropServices.Marshal.SizeOf<MainWindow.Placement>(), "WINDOWPLACEMENT's size");
        string code = File.ReadAllText(Ui("MainWindow.xaml.cs"));
        int start = code.IndexOf("void SetFullScreen", StringComparison.Ordinal), end = code.IndexOf("record struct PlaceRect", start, StringComparison.Ordinal);
        Assert.True(!Regex.IsMatch(code[start..end], @"\b(Left|Top|Width|Height|WindowState)\s*="), "no place, size or state set one by one");
    }

    [Test]
    public static void The_full_screen_motion_moves_the_picture_between_its_two_places()
    {
        Rect from = new(100, 50, 640, 360), to = new(0, 0, 2560, 1440);
        Assert.Equal(from, FullScreenMotion.Lerp(from, to, 0), "starts where the picture was");
        Assert.Equal(to, FullScreenMotion.Lerp(from, to, 1), "ends where it is");
        Assert.Equal(new Rect(50, 25, 1600, 900), FullScreenMotion.Lerp(from, to, 0.5), "halfway");
        var still = BitmapSource.Create(100, 50, 96, 96, PixelFormats.Bgr32, null, new byte[100 * 50 * 4], 100 * 4);
        Assert.Equal(new Int32Rect(90, 40, 10, 10), FullScreenMotion.Whole(new Rect(90, 40, 30, 30), still), "a crop past the still's edge stops at it");
        Assert.Equal(new Int32Rect(0, 0, 100, 50), FullScreenMotion.Whole(new Rect(-5, -5, 200, 200), still), "past every edge: the whole still");
        string viewer = File.ReadAllText(Ui("Edit", "VideoViewer.xaml.cs"));
        Assert.True(!Regex.IsMatch(viewer, @"(OnFull|case ""Full"":)[^\n]*\n?[^\n]*SetFull\(!_full\)"), "the button and its key move with the motion");
    }

    [Test]
    public static void The_refresh_driver_runs_while_the_window_moves_or_is_touched()
    {
        // No window here: holding, letting go and touching do nothing and never throw.
        RefreshDriver.Hold();
        RefreshDriver.Touch();
        Assert.True(RefreshDriver.Held, "held while a motion runs");
        RefreshDriver.Release();
        RefreshDriver.Release(); // one too many is harmless
        Assert.True(!RefreshDriver.Held, "let go");
        string spring = File.ReadAllText(Ui("Spring.cs")), window = File.ReadAllText(Ui("MainWindow.xaml.cs"));
        Assert.True(spring.Contains("RefreshDriver.Hold()") && spring.Contains("RefreshDriver.Release()"), "every spring holds it while it moves");
        foreach (string touch in new[] { "OnPreviewMouseMove", "OnPreviewMouseDown", "OnPreviewMouseWheel", "OnPreviewKeyDown" })
            Assert.True(window.Contains(touch), $"the window's {touch} touches it");
        string cards = File.ReadAllText(Ui("Pages", "ClipsPage.xaml"));
        Assert.True(!cards.Contains("Opacity=\"0\" IsHitTestVisible=\"False\""), "a card's hover-only pieces are not made until they show");
    }

    [Test]
    public static void Every_text_size_is_on_the_scale()
    {
        var off = new List<string>();
        foreach (var (name, s) in Files("*.xaml"))
            foreach (Match m in Regex.Matches(s, "(?:FontSize=|Property=\"FontSize\" Value=)\"([0-9.]+)\""))
            {
                int tagStart = s.LastIndexOf('<', m.Index);
                string tag = s[tagStart..s.IndexOf('>', m.Index)];
                string context = tag.StartsWith("<Setter", StringComparison.Ordinal) && s.LastIndexOf("<Style", m.Index, StringComparison.Ordinal) is var style and >= 0
                    ? s[style..s.IndexOf('>', style)] : tag;
                double size = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                // The "HD" badge stands in for an icon; the editor's font sample previews a font.
                if (context.Contains("x:Key=\"Sample\"", StringComparison.Ordinal) || (size == 8 && tag.Contains("Text=\"HD\"", StringComparison.Ordinal)))
                    continue;
                if (!Scale.Contains((int)size) || size != (int)size)
                    off.Add($"{name}:{s[..m.Index].Count(c => c == '\n') + 1} {size}");
            }
        foreach (var (name, s) in Files("*.cs"))
            foreach (Match m in Regex.Matches(s, @"\bFontSize\s*=\s*([0-9]+(?:\.[0-9]+)?)\b"))
            {
                double size = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                if (!Scale.Contains((int)size) || size != (int)size)
                    off.Add($"{name}:{s[..m.Index].Count(c => c == '\n') + 1} {size}");
            }
        Assert.True(off.Count == 0, "text sizes off the scale (11, 12, 13, 15, 18, 22, 28): " + string.Join(", ", off));
    }

    [Test]
    public static void Every_page_starts_at_one_edge()
    {
        string main = File.ReadAllText(Ui("MainWindow.xaml"));
        Assert.True(Regex.IsMatch(main, "<l:StartColumn>\\s*<Grid x:Name=\"PageColumn\""), "the page column starts after the side bar");
        Assert.Equal(3, Regex.Matches(main, "<l:StartColumn[ >]").Count, "the update and share lines and the Save bar line up with it");
        Assert.True(!Regex.IsMatch(main, "MaxWidth=\"[^\"]+\" HorizontalAlignment=\"Left\""), "none shrinks to what it holds");
    }

    [Test]
    public static void A_start_column_fills_up_to_its_width_from_the_reading_start() => OnSta(() =>
    {
        var page = new System.Windows.Controls.Border { MaxWidth = 860, Margin = new Thickness(24, 0, 22, 0) };
        var column = new StartColumn { Child = page };
        column.Measure(new Size(700, 500));
        column.Arrange(new Rect(0, 0, 700, 500));
        Assert.Near(700 - 46, page.ActualWidth, 0.5, "narrower than its width: all the room");
        column.Measure(new Size(1400, 500));
        column.Arrange(new Rect(0, 0, 1400, 500));
        Assert.Near(860, page.ActualWidth, 0.5, "wider: its width");
        Assert.Near(24, page.TranslatePoint(new Point(), column).X, 0.5, "from the start, not centred");
    });

    [Test]
    public static void The_editor_pages_made_on_first_show_keep_their_boxes_hooked()
    {
        string editor = string.Concat(EditorXaml.Files().Select(File.ReadAllText));
        Assert.True(editor.Contains("LostKeyboardFocus=\"OnWordsLostFocus\"", StringComparison.Ordinal), "an empty new text goes when its box is left");
        Assert.True(editor.Contains("Initialized=\"OnTrackNameReady\"", StringComparison.Ordinal), "a double press on a track's name finds its box");
    }

    [Test]
    public static void Every_button_style_answers_a_press()
    {
        string[] kinds = ["Button", "RadioButton", "ToggleButton", "ButtonBase", "l:SaveMorph"];
        var silent = new List<string>();
        foreach (var (name, s) in Files("*.xaml"))
            foreach (Match m in Regex.Matches(s, "<Style\\b([^>]*)>"))
            {
                var type = Regex.Match(m.Groups[1].Value, "TargetType=\"(?:\\{x:Type )?([^\"}]+)\\}?\"");
                if (!type.Success || !kinds.Contains(type.Groups[1].Value))
                    continue;
                string body = s[m.Index..s.IndexOf("</Style>", m.Index, StringComparison.Ordinal)];
                if (body.Contains("<ControlTemplate", StringComparison.Ordinal) && !body.Contains("Property=\"IsPressed\"", StringComparison.Ordinal))
                    silent.Add($"{name} {Regex.Match(m.Groups[1].Value, "x:Key=\"([^\"]+)\"").Groups[1].Value}");
            }
        Assert.True(silent.Count == 0, "button styles that look the same held as hovered: " + string.Join(", ", silent));
    }

    [Test]
    public static void Only_a_screens_main_action_is_solid_rose()
    {
        // Each screen's one call to action (Save, Apply, Share, Export, a dialog's own button): a new solid rose button
        // has to be added here on purpose; anything else is a secondary action (AccentGhost).
        string[] main =
        [
            "LineActionCommand", "ConfirmPermanentCommand", "ApplyCommand", "SaveAndCloseCommand", "PrepareCommand", "OpenAgainCommand",
            "PrimaryCommand", "KeepEditingCommand", "CancelResetCommand", "KeepCaptionsCommand", "IntroStartCommand", "CaptionsDoneCommand", "BackToEditingCommand",
            "NextCommand", "StartEngineCommand", "RecordCommand", "OnShare", "OnNewCopy", "OnAdd",
            "UpdateCommand", // the update card's own button (the slim bar's is AccentGhost)
            "OnDonate", // the Donate page's one button
            "OnAddFilterGame", "OnAddColourGame", // the ReShade and Vibrance pages' one action (owner, 2026-11-28: a rose button)
        ];
        var others = new List<string>();
        foreach (var (name, s) in Files("*.xaml"))
            foreach (Match tag in Regex.Matches(s, "<Button [^>]*>"))
                if (Regex.IsMatch(tag.Value, "StaticResource (Top)?Primary\\}")
                    && Regex.Match(tag.Value, "(?:Command=\"\\{Binding |Click=\")(\\w+)") is var action && !main.Contains(action.Groups[1].Value))
                    others.Add($"{name}: {(action.Success ? action.Groups[1].Value : tag.Value[..Math.Min(80, tag.Value.Length)])}");
        Assert.True(others.Count == 0, "solid rose buttons that are not their screen's main action: " + string.Join(", ", others));
    }

    [Test]
    public static void A_held_rose_is_darker_and_the_chosen_tint_shows_on_the_cards()
    {
        Assert.True(ThemeColors.Luminance(ThemeColors.Pressed) < ThemeColors.Luminance(ThemeColors.Accent), "held is darker");
        Assert.True(ThemeColors.Contrast(ThemeColors.Pressed, ThemeColors.OnAccent) >= 4.5, "its words stay readable");
        Assert.True(ThemeColors.Contrast(ThemeColors.Chosen, ThemeColors.Surface) >= 1.3, "the chosen tint shows on a card");
        Assert.True(ThemeColors.Contrast(0xF5ECEA, ThemeColors.Chosen) >= 7, "cream words on it");
        Assert.True(ThemeColors.Contrast(ThemeColors.Accent, ThemeColors.Chosen) >= 3, "a rose icon on it");
        var resources = new ResourceDictionary();
        ThemeAccent.Apply(resources);
        Assert.Equal(ThemeAccent.Brush(ThemeColors.Pressed).Color, ((SolidColorBrush)resources["AccentPressed"]).Color, "AccentPressed");
        Assert.Equal(ThemeAccent.Brush(ThemeColors.Chosen).Color, ((SolidColorBrush)resources["AccentChosen"]).Color, "AccentChosen");
        string theme = File.ReadAllText(Ui("Theme.xaml"));
        Assert.True(theme.Contains($"x:Key=\"AccentPressed\" Color=\"#{ThemeColors.Pressed:X6}\"", StringComparison.Ordinal)
            && theme.Contains($"x:Key=\"AccentChosen\" Color=\"#{ThemeColors.Chosen:X6}\"", StringComparison.Ordinal), "Theme.xaml's defaults are the same colours");
    }

    [Test]
    public static void Controls_stand_out_from_the_cards()
    {
        const uint strokeStrong = 0x625453;
        Assert.True(ThemeColors.Contrast(strokeStrong, ThemeColors.Surface) >= 1.7, "an off switch, a slider's rail and a field's edge");
        string theme = File.ReadAllText(Ui("Theme.xaml"));
        Assert.True(Regex.IsMatch(theme, "x:Name=\"Track\" Width=\"46\" Height=\"27\" CornerRadius=\"13.5\" Background=\"\\{DynamicResource StrokeStrong\\}\""), "the switch's track");
        foreach (string field in new[] { "ComboBox", "TextBox", "l:HotkeyBox" })
            Assert.True(Regex.IsMatch(theme, $"<Style TargetType=\"{field}\"[^>]*>\\s*<Setter Property=\"Background\"[^>]*/>\\s*<Setter Property=\"BorderBrush\" Value=\"\\{{DynamicResource StrokeStrong\\}}\"/>"),
                field + "'s edge");
    }


    /// <summary>
    /// A tabbable reveal (Simple's play bar over the picture) stays in the Tab order while hidden, taking no clicks, so the
    /// keyboard can still reach it and show it; an ordinary one hides for good.
    /// </summary>
    [Test]
    public static void A_tabbable_reveal_hides_from_the_mouse_but_not_from_tab() => OnSta(() =>
    {
        bool before = Spring.Immediate;
        Spring.Immediate = true;
        try
        {
            var bar = new System.Windows.Controls.Border();
            var reveal = new Reveal(bar, rise: 6, tabbable: true);
            Assert.True(bar.Visibility == Visibility.Visible && !bar.IsHitTestVisible && bar.Opacity == 0, "hidden at first: still there for Tab, no clicks, unseen");
            reveal.Show(true);
            Assert.True(bar.IsHitTestVisible && bar.Opacity == 1, "shown: clicks and seen");
            reveal.Show(false);
            Assert.True(bar.Visibility == Visibility.Visible && !bar.IsHitTestVisible && bar.Opacity == 0, "hidden again: still there for Tab");

            var plain = new System.Windows.Controls.Border();
            var ordinary = new Reveal(plain);
            ordinary.Show(true);
            ordinary.Show(false);
            Assert.Equal(Visibility.Hidden, plain.Visibility, "an ordinary reveal hides for good");
        }
        finally
        {
            Spring.Immediate = before;
        }
    });

    [Test]
    public static void A_pressed_button_sinks_a_little_and_comes_back() => OnSta(() =>
    {
        bool before = Spring.Immediate;
        Spring.Immediate = true;
        try
        {
            var press = new PressScale { Pressed = true };
            Assert.Near(PressScale.Held, press.Scale, 1e-9, "held");
            press.Pressed = false;
            Assert.Near(1, press.Scale, 1e-9, "let go");
        }
        finally
        {
            Spring.Immediate = before;
        }
    });

    [Test]
    public static void The_side_bar_and_choice_pieces_slide_in_solid_rose()
    {
        // The owner's choice (2026-11-10): the light rose of beta.6 hid the piece's slide between pages.
        string theme = File.ReadAllText(Ui("Theme.xaml"));
        Assert.Equal(2, Regex.Matches(theme, "<l:SlidingPiece x:Name=\"PART_Piece\" Fill=\"\\{DynamicResource Accent\\}\"").Count, "the side bar's and the segments' piece");
    }

    [Test]
    public static void Motions_never_follow_windows_animation_setting()
    {
        // Off on many gaming PCs: following it took the card's open and the gliding scroll away (beta.6).
        var readers = Files("*.cs").Where(f => f.Text.Contains("ClientAreaAnimation", StringComparison.Ordinal)).Select(f => f.Name).ToList();
        Assert.True(readers.Count == 0, "Windows' animation setting read in: " + string.Join(", ", readers));
    }

    [Test]
    public static void The_side_bar_is_icons_only_below_1000_wide()
    {
        Assert.True(MainWindow.IsCompact(860), "the smallest window");
        Assert.True(MainWindow.IsCompact(999), "just under");
        Assert.True(!MainWindow.IsCompact(1000), "from 1000");
        Assert.True(!MainWindow.IsCompact(1100), "the default window keeps the names");
    }

    [Test]
    public static void The_side_bar_reaches_every_page_at_the_smallest_window() => OnSta(() =>
        LanguageTests.WithLanguage("en", () =>
        {
            ThemeCardTests.WithApp();
            var window = WindowPlacement.OffScreen(new MainWindow(ThemeCardTests.Seeded(ThemeCardTests.TempSettings())));
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            window.Show();
            window.UpdateLayout();
            var bar = (FrameworkElement)window.FindName("SideBar");
            var nav = (System.Windows.Controls.Panel)window.FindName("Nav");
            var scroll = (DependencyObject?)nav;
            while (scroll != null && scroll is not System.Windows.Controls.ScrollViewer)
                scroll = VisualTreeHelper.GetParent(scroll);
            bool scrolls = scroll is System.Windows.Controls.ScrollViewer { ScrollableHeight: > 0 };
            double lowest = nav.Children.OfType<System.Windows.Controls.RadioButton>().Max(b => b.TransformToAncestor(bar).TransformBounds(new Rect(b.RenderSize)).Bottom);
            Assert.True(scrolls || lowest <= bar.ActualHeight + 0.5, $"the last entry ends at {lowest:F0} of {bar.ActualHeight:F0} and the side bar does not scroll");
            window.Close();
        }));

    /// <summary>Every view and piece of code in Ui: not the track logos, which are brand marks, nor generated code.</summary>
    static IEnumerable<(string Name, string Text)> IconFiles() =>
        Files("*.*").Where(f => f.Name.EndsWith(".xaml", StringComparison.Ordinal)
            || f.Name.EndsWith(".cs", StringComparison.Ordinal) && !f.Name.EndsWith(".g.cs", StringComparison.Ordinal) && Path.GetFileName(f.Name) != "TrackLogos.cs");

    [Test]
    public static void Icons_are_all_phosphor()
    {
        var left = new List<string>();
        foreach (var (name, s) in IconFiles())
            foreach (Match m in Regex.Matches(s, @"Style=""\{StaticResource Icon\}""|&#x[EFef][0-9A-Fa-f]{3};|&#(?:5[7-9]|6[0-3])\d{3};|\\u[EFef][0-9A-Fa-f]{3}|\\x[EFef][0-9A-Fa-f]{3}"
                         + @"|\\U0000[EFef][0-9A-Fa-f]{3}|\(char\)0x[EFef][0-9A-Fa-f]{3}\b|[\uE000-\uF8FF]|IconFont|Segoe (?:Fluent Icons|MDL2 Assets)"))
                left.Add($"{name}:{s[..m.Index].Count(c => c == '\n') + 1} {(m.Value.Length == 1 ? $"U+{(int)m.Value[0]:X4}" : m.Value)}");
        Assert.True(left.Count == 0, "Segoe icons left: " + string.Join(", ", left));
    }

    [Test]
    public static void Every_icon_in_xaml_is_one_phosphor_has()
    {
        // An unknown Kind throws when it is drawn. Literal kinds only: a binding's are checked where they are made.
        var unknown = new List<string>();
        foreach (var (name, s) in IconFiles().Where(f => f.Name.EndsWith(".xaml", StringComparison.Ordinal)))
            foreach (Match tag in Regex.Matches(s, @"<[\w:]+\s[^>]*>"))
            {
                string? style = Regex.Match(tag.Value, @"Style=""\{StaticResource (\w+)\}""") is { Success: true } st ? st.Groups[1].Value : null;
                string? attribute = tag.Value.StartsWith("<l:PhIcon", StringComparison.Ordinal) ? "Kind"
                    : tag.Value.StartsWith("<Setter", StringComparison.Ordinal) && tag.Value.Contains("Property=\"Kind\"", StringComparison.Ordinal) ? "Value"
                    : style is "ToolIcon" or "Caption" or "CaptionClose" ? "Content" : style is "AddButton" or "AddTile" or "LookSide" or "SimpleTile" or "Nav" ? "Tag" : null;
                // The side bar's Quality item: the "HD" badge in its icon's place
                if (attribute != null && Regex.Match(tag.Value, $@"\s{attribute}=""([^""{{]+)""") is { Success: true } kind && !Phosphor.Names.Contains(kind.Groups[1].Value)
                    && !(style == "Nav" && kind.Groups[1].Value == "HD"))
                    unknown.Add($"{name}:{s[..tag.Index].Count(c => c == '\n') + 1} {kind.Groups[1].Value}");
            }
        Assert.True(unknown.Count == 0, "icons Phosphor.Names does not have (add them to phosphor-icons.txt): " + string.Join(", ", unknown));
    }

    /// <summary>
    /// The icons named in code: the editor's header, Simple's tiles', the transitions' and the sound tracks' (a binding draws
    /// them), the Audio page's sources, and every name code sets on an icon (play and pause, mute, full screen, the window's
    /// maximize and restore).
    /// </summary>
    [Test]
    public static void Every_icon_named_in_code_is_one_phosphor_has()
    {
        var named = new List<(string Where, string Kind)>();
        foreach (var page in Enum.GetValues<Kairos.Ui.Edit.InspectorPage>())
            foreach (bool picture in new[] { false, true })
                foreach (bool captions in new[] { false, true })
                    named.Add(($"PageGlyph {page}{(picture ? " picture" : "")}{(captions ? " captions" : "")}", Kairos.Ui.Edit.EditorViewModel.GlyphOf(page, picture, captions)));
        named.AddRange(Enum.GetValues<Kairos.Ui.Edit.SimpleTool>().Select(t => ($"tile {t}", Kairos.Ui.Edit.EditorView.TileIcon(t))));
        named.AddRange(Enum.GetValues<Kairos.Ui.Edit.InspectorTab>().Select(t => ($"tab {t}", Kairos.Ui.Edit.EditorView.TabIcon(t))));
        var vm = new Kairos.Ui.Edit.EditorViewModel(Kairos.Engine.Edit.EditProject.For(@"C:\Clips\a.mp4", 30), isPicture: false, Kairos.Ui.Edit.EditorMode.Library,
            aspect: 16 / 9.0, audioStreams: 3);
        named.AddRange(vm.Transitions.Select(t => ($"transition {t.Value}", t.Glyph)));
        named.AddRange(Enum.GetValues<Kairos.Engine.Audio.TrackRole>().Select(r => ($"audio source {r}", SoundNames.Glyph(r))));
        foreach (var (name, s) in IconFiles().Where(f => f.Name.EndsWith(".cs", StringComparison.Ordinal)))
            foreach (Match set in Regex.Matches(s, @"\b(?:\w*Icon|icon)\.Kind\s*=\s*([^;]+);|\bMaxButton\.Content\s*=\s*([^;]+);"))
                foreach (Match literal in Regex.Matches(set.Value[(set.Value.IndexOf('=') + 1)..], "\"([^\"]*)\""))
                    named.Add(($"{name}:{s[..set.Index].Count(c => c == '\n') + 1}", literal.Groups[1].Value));
        var unknown = named.Where(n => !Phosphor.Names.Contains(n.Kind)).Select(n => $"{n.Where}: {n.Kind}").ToList();
        Assert.True(unknown.Count == 0, "icons Phosphor.Names does not have (add them to phosphor-icons.txt): " + string.Join(", ", unknown));
    }

    /// <summary>
    /// Each transition's name fits its tile whole in every language: three tiles a row only while each cell has the grid's
    /// narrowest (else two, wider), so the narrowest name room is that cell less the tile's 5 gap and 2 edge. Two lines at most,
    /// no word broken; measured as the chosen tile draws it (SemiBold, the widest).
    /// </summary>
    [Test]
    public static void Every_transition_name_fits_its_tile_whole() => OnSta(() =>
    {
        SectionStackTests.Theme();
        var vm = new Kairos.Ui.Edit.EditorViewModel(Kairos.Engine.Edit.EditProject.For(@"C:\Clips\a.mp4", 30).SplitAt(10), isPicture: false,
            Kairos.Ui.Edit.EditorMode.Library, aspect: 16 / 9.0, audioStreams: 3);
        var host = SectionStackTests.Made(vm, "TransitionSection");
        var grid = SectionStackTests.Under<Kairos.Ui.Edit.FitGrid>(host).Single();
        double room = grid.Narrowest - 7;
        var tile = SectionStackTests.Under<System.Windows.Controls.RadioButton>(host).First();
        var off = new List<string>();
        foreach (string file in Directory.GetFiles(EditorLayoutTests.SourceFile("App", "Lang"), "*.json"))
        {
            string lang = Path.GetFileNameWithoutExtension(file);
            var face = new Typeface(UiFonts.Build(lang == "ar")!, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            FormattedText Shaped(string s, double width) => new(s, CultureInfo.InvariantCulture, lang == "ar" ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
                face, 12, Brushes.White, 1) { MaxTextWidth = width, TextAlignment = TextAlignment.Center };
            double line = Shaped("Ag", 1000).Height;
            using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
            // The tiles' names (EditorViewModel.Transitions)
            foreach (var entry in json.RootElement.EnumerateObject().Where(e => e.Name is "editor.transition.none" or "editor.transition.fade" or "editor.transition.black"
                         or "editor.transition.wipe" or "editor.transition.slide"))
            {
                string name = entry.Value.GetString()!;
                double widest = name.Split(' ').Max(w => Shaped(w, 1000).WidthIncludingTrailingWhitespace);
                double lines = Shaped(name, room).Height / line;
                if (widest > room || lines > 2.05)
                    off.Add(FormattableString.Invariant($"{lang} '{name}' (widest word {widest:F1} in {room:F1}, {lines:F1} lines)"));
            }
        }
        Assert.True(off.Count == 0, "transition names that do not fit their tile in two lines: " + string.Join(", ", off));
        Assert.True(SectionStackTests.Under<System.Windows.Controls.TextBlock>(tile).Any(t => t.TextWrapping == TextWrapping.Wrap), "a name may take a second line");
        foreach (var (level, columns) in new[] { (Kairos.Ui.Edit.SizeLevel.Full, 3), (Kairos.Ui.Edit.SizeLevel.Small, 2) })
        {
            // Advanced's panel at that size, less its 1 px edge, the body's 16 + 8 margins and the sections' 8 beside its scroll bar (EditorView.xaml)
            EditorUiTests.Shot(host, (int)(Kairos.Ui.Edit.EditorLayout.Sizes(Kairos.Ui.Edit.EditorLook.Advanced, level).Properties - 33), 600);
            Assert.Equal(columns, grid.Columns, $"{level}: {columns} a row");
        }
    });

    /// <summary>
    /// The Media tab's four tiles: a library tile's name is one line (cut, it ends in an ellipsis), so each name fits its
    /// tile whole in every language in the library at its middle size.
    /// </summary>
    [Test]
    public static void Every_media_tile_name_fits_its_tile_whole()
    {
        // A third of the pane beside the 76 rail (the pane's own 14 + 14 off), less the 8 between tiles.
        double room = (Kairos.Ui.Edit.EditorLayout.Sizes(Kairos.Ui.Edit.EditorLook.Advanced, Kairos.Ui.Edit.SizeLevel.Compact).Library - 76 - 28 + 8) / 3 - 8;
        var off = new List<string>();
        foreach (string file in Directory.GetFiles(EditorLayoutTests.SourceFile("App", "Lang"), "*.json"))
        {
            string lang = Path.GetFileNameWithoutExtension(file);
            var face = new Typeface(UiFonts.Build(lang == "ar")!, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
            foreach (string key in new[] { "editor.add.video", "editor.add.sound", "editor.add.image", "editor.add.over" })
            {
                string name = json.RootElement.GetProperty(key).GetString()!;
                double width = new FormattedText(name, CultureInfo.InvariantCulture, lang == "ar" ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, face, 12, Brushes.White, 1)
                    .WidthIncludingTrailingWhitespace;
                if (width > room)
                    off.Add(FormattableString.Invariant($"{lang} '{name}' ({width:F1} in {room:F1})"));
            }
        }
        Assert.True(off.Count == 0, "Media tile names cut with an ellipsis: " + string.Join(", ", off));
    }

    [Test]
    public static void Every_style_name_fits_its_tile_whole() => OnSta(() =>
    {
        // Four style tiles a row only while each cell has FitGrid.MinCell (else three, wider): the narrowest name is that cell less
        // the tile's 5 gap and 2 edge. A name may take two lines; no word may be broken.
        const double room = Kairos.Ui.Edit.FitGrid.MinCell - 7;
        var off = new List<string>();
        foreach (string file in Directory.GetFiles(EditorLayoutTests.SourceFile("App", "Lang"), "*.json"))
        {
            string lang = Path.GetFileNameWithoutExtension(file);
            var face = new Typeface(UiFonts.Build(lang == "ar")!, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            FormattedText Shaped(string s, double width) => new(s, CultureInfo.InvariantCulture, lang == "ar" ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
                face, 11, Brushes.White, 1) { MaxTextWidth = width, TextAlignment = TextAlignment.Center };
            double line = Shaped("Ag", 1000).Height;
            using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
            foreach (var entry in json.RootElement.EnumerateObject().Where(e => e.Name.StartsWith("editor.effect.", StringComparison.Ordinal)))
            {
                string name = entry.Value.GetString()!;
                double widest = name.Split(' ').Max(w => Shaped(w, 1000).WidthIncludingTrailingWhitespace);
                double lines = Shaped(name, room).Height / line;
                if (widest > room || lines > 2.05)
                    off.Add(FormattableString.Invariant($"{lang} '{name}' (widest word {widest:F1}, {lines:F1} lines)"));
            }
        }
        Assert.True(off.Count == 0, "style names that do not fit their tile in two lines: " + string.Join(", ", off));
    });

    static double Width(string text, FontFamily family) =>
        new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            13, Brushes.White, 1).WidthIncludingTrailingWhitespace;

    [Test]
    public static void Text_is_a_step_larger_arabic_a_tenth_more_and_latin_is_inter() => OnSta(() =>
    {
        var font = UiFonts.Build(false);
        Assert.True(font != null && UiFonts.Build(true) != null, "the composite fonts are beside the program");
        var plex = new FontFamily(new Uri(UiFonts.Folder), "./#IBM Plex Sans Arabic");
        var inter = new FontFamily(new Uri(UiFonts.Folder), "./#Inter");
        double ratio = Width("حفظ المقطع", font!) / Width("حفظ المقطع", plex);
        Assert.Near(UiFonts.ArabicScale * UiFonts.TextScale, ratio, 0.02, $"Arabic in Plex, a step and a tenth larger ({ratio:F3})");
        Assert.True(Math.Abs(Width("حفظ المقطع", plex) - Width("حفظ المقطع", new FontFamily("Segoe UI"))) > 1, "Plex itself, not Windows' Arabic");
        Assert.Near(Width("Save clip", inter) * UiFonts.TextScale, Width("Save clip", font!), 0.05, "Latin in Inter, a step larger");
        Assert.Near(inter.LineSpacing * UiFonts.TextScale, font!.LineSpacing, 0.003, "Inter's line spacing at that scale");
        Assert.Near(inter.Baseline * UiFonts.TextScale, font.Baseline, 0.003, "and baseline");
        Assert.True(UiFonts.Build(true)!.LineSpacing > font.LineSpacing, "a little more in an Arabic window");
        Assert.True(Width("剪辑", font) > 10, "Chinese still drawn, by Windows' fonts");
    });
}
