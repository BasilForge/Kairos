using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Kairos.App;
using Kairos.Engine.Edit;
using Kairos.Settings;
using Kairos.Ui;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

/// <summary>A theme chosen while the app runs reaches every window at once: the colours are read live, never once.</summary>
public static class ThemeLiveTests
{
    static System.Windows.Media.Color Rgb(uint argb) => System.Windows.Media.Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);

    static ResourceDictionary WithTheme()
    {
        var r = new ResourceDictionary();
        r.MergedDictionaries.Add((ResourceDictionary)Application.LoadComponent(new Uri("/Kairos;component/Ui/Theme.xaml", UriKind.Relative)));
        return r;
    }

    static System.Windows.Media.Color Of(ResourceDictionary r, string key) => ((SolidColorBrush)r[key]).Color;

    /// <summary>A theme of the user's own: Discord's rules on one colour.</summary>
    static ThemePalette Pick(uint first) => ThemePalette.Discord(first, null);

    [Test]
    public static void Applying_a_theme_changes_the_window_resources() => OnSta(() =>
    {
        try
        {
            var r = WithTheme();
            var blue = Pick(0x3366CC);
            ThemeAccent.Apply(r, blue);
            foreach (string key in new[] { "Bg", "Surface", "Accent", "ContextMenuBackground" })
                Assert.Equal(Rgb(blue[key]), Of(r, key), key);
            Assert.Equal(Rgb(blue["Accent"] | 0xFF000000u), (System.Windows.Media.Color)r["SystemAccentColor"], "SystemAccentColor");
            Assert.Equal("custom", ThemeColors.Current.Id, "the code's colours follow");

            var kairos = ThemePalette.From(ThemePalette.KairosSeed);
            ThemeAccent.Apply(r, kairos);
            foreach (string key in new[] { "Bg", "Surface", "Accent", "ContextMenuBackground" })
                Assert.Equal(Rgb(kairos[key]), Of(r, key), key + " back to Kairos");
            Assert.Equal(Rgb(0xFF2E2726), Of(r, "Bg"), "today's window brown");
            Assert.Equal("kairos", ThemeColors.Current.Id, "the code's colours are back");
        }
        finally
        {
            ThemeColors.Use(ThemePalette.From(ThemePalette.KairosSeed));
        }
    });

    [Test]
    public static void Every_theme_colour_is_written_over_the_merged_ones() => OnSta(() =>
    {
        try
        {
            // Fluent's dictionary can be swapped in over Theme.xaml's (Windows' accent or mode changed): only the dictionary's own
            // entries are sure to hold, so a colour equal to Theme.xaml's is written too (a colour already written is not, again).
            var r = WithTheme();
            var kairos = ThemePalette.From(ThemePalette.KairosSeed);
            ThemeAccent.Apply(r, kairos);
            var own = r.Keys.Cast<object>().ToHashSet();
            var missing = kairos.Keys.Where(k => !own.Contains(k)).ToList();
            Assert.True(missing.Count == 0, "left to Theme.xaml: " + string.Join(", ", missing));
            Assert.True(own.Contains("SystemAccentColor") && own.Contains("AccentFillColorDefaultBrush") && own.Contains("HeroFadeColor"), "and Fluent's accent and the stops");
        }
        finally
        {
            ThemeColors.Use(ThemePalette.From(ThemePalette.KairosSeed));
        }
    });

    /// <summary>A pixel of <paramref name="bg"/> as drawn on an area reading <paramref name="flow"/>, 200x20 (opaque RGB).</summary>
    static Func<int, int, uint> Painted(Brush bg, FlowDirection flow)
    {
        // In a parent reading left to right, as a right-to-left window is to the screen: WPF mirrors the area's drawing.
        var root = new Grid { Children = { new Border { Background = bg, FlowDirection = flow } } };
        root.Measure(new System.Windows.Size(200, 20));
        root.Arrange(new Rect(0, 0, 200, 20));
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(200, 20, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(root);
        return (x, y) =>
        {
            var px = new byte[4];
            bmp.CopyPixels(new Int32Rect(x, y, 1, 1), px, 4, 0);
            return (uint)px[2] << 16 | (uint)px[1] << 8 | px[0];
        };
    }

    static bool Near(uint a, uint b) => new[] { 16, 8, 0 }.All(s => Math.Abs((int)(a >> s & 0xFF) - (int)(b >> s & 0xFF)) <= 3);

    [Test]
    public static void A_gradient_runs_top_to_bottom_in_either_reading_direction() => OnSta(() =>
    {
        try
        {
            var custom = ThemePalette.Discord(0xF48BA4, 0x4488CC);
            uint first = custom["Bg"] & 0xFFFFFF, second = custom.BgEnd!.Value & 0xFFFFFF;
            foreach (var (language, flow) in new[] { ("en", FlowDirection.LeftToRight), ("ar", FlowDirection.RightToLeft) })
                LanguageTests.WithLanguage(language, () =>
                {
                    var r = WithTheme();
                    ThemeAccent.Apply(r, custom);
                    var at = Painted((Brush)r["Bg"], flow);
                    uint top = at(100, 0), bottom = at(100, 19);
                    Assert.True(Near(top, first) && Near(bottom, second),
                        $"{language}: #{first:X6} at the top (drawn #{top:X6}), #{second:X6} at the foot (drawn #{bottom:X6})");
                });
        }
        finally
        {
            ThemeAccent.Apply(new ResourceDictionary(), ThemePalette.From(ThemePalette.KairosSeed));
        }
    });

    [Test]
    public static void A_menu_made_before_the_change_opens_in_the_new_colours() => OnSta(() =>
    {
        // Only the menu's own Resources hold the keys here; the Application-level proof is A_pop_up_menu_follows_the_theme_from_the_applications_resources.
        // Fluent's menu style, loaded by hand: an Application left by an earlier test belongs to a thread that is gone.
        var fluent = (ResourceDictionary)Application.LoadComponent(new Uri("/PresentationFramework.Fluent;component/Themes/Fluent.Dark.xaml", UriKind.Relative));
        try
        {
            var menu = new ContextMenu { Resources = WithTheme() };
            menu.Resources.MergedDictionaries.Insert(0, fluent);
            menu.Items.Add(new MenuItem { Header = "Open" });
            var purple = Pick(0x9966CC);
            ThemeAccent.Apply(menu.Resources, purple);
            menu.Measure(new System.Windows.Size(400, 400));
            Assert.Equal(Rgb(purple["ContextMenuBackground"]), ((SolidColorBrush)menu.Background).Color, "the menu wears the theme's ContextMenuBackground");
        }
        finally
        {
            ThemeColors.Use(ThemePalette.From(ThemePalette.KairosSeed));
        }
    });

    [Test]
    public static void The_engine_takes_the_saved_theme_without_a_rebuild()
    {
        var before = new AppSettings();
        var after = SettingsStore.Copy(before);
        after.Appearance.Theme = "custom";
        Assert.Equal("custom", EngineApp.PaletteFor(after).Id, "the saved theme");
        Assert.True(!SettingsDiff.NeedsRebuild(before, after), "a theme change never rebuilds the pipeline");
        after.Appearance.Theme = "windows";
        Assert.Equal("kairos", EngineApp.PaletteFor(after).Id, "a beta 76 theme reads as Kairos");
    }

    [Test]
    public static void The_tray_menu_is_rebuilt_when_the_theme_changes()
    {
        try
        {
            ThemeColors.Use(ThemePalette.From(ThemePalette.KairosSeed));
            string kairos = TrayController.MenuKey(TrayState.Active, true, 30, false, false, "en");
            ThemeColors.Use(Pick(0x7744AA));
            string picked = TrayController.MenuKey(TrayState.Active, true, 30, false, false, "en");
            Assert.True(kairos != picked, "another theme, another menu key");
            ThemeColors.Use(ThemePalette.Discord(0x112233, null));
            string one = TrayController.MenuKey(TrayState.Active, true, 30, false, false, "en");
            ThemeColors.Use(ThemePalette.Discord(0x112234, null));
            Assert.True(one != TrayController.MenuKey(TrayState.Active, true, 30, false, false, "en"), "the custom colours are in the key too");
        }
        finally
        {
            ThemeColors.Use(ThemePalette.From(ThemePalette.KairosSeed));
        }
    }

    [Test]
    public static void A_pop_up_menu_follows_the_theme_from_the_applications_resources() => OnSta(() =>
    {
        // Made as the app makes its menus (code, no resources of their own), so only the Application's keys can colour it.
        // Fluent's dark styles go in the Application's resources by hand (the app sets ThemeMode.Dark; an Application an earlier test left has none).
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var fluent = (ResourceDictionary)Application.LoadComponent(new Uri("/PresentationFramework.Fluent;component/Themes/Fluent.Dark.xaml", UriKind.Relative));
        var theme = WithTheme();
        app.Resources.MergedDictionaries.Add(fluent);
        app.Resources.MergedDictionaries.Add(theme);
        try
        {
            var purple = Pick(0x9966CC);
            ThemeAccent.Apply(app.Resources, purple);
            var menu = new ContextMenu { Items = { new MenuItem { Header = "Open" } } };
            menu.Measure(new System.Windows.Size(400, 400));
            Assert.Equal(Rgb(purple["ContextMenuBackground"]), ((SolidColorBrush)menu.Background).Color, "the menu wears the purple pick's ContextMenuBackground");
        }
        finally
        {
            ThemeAccent.Apply(app.Resources, ThemePalette.From(ThemePalette.KairosSeed));
            app.Resources.MergedDictionaries.Remove(theme);
            app.Resources.MergedDictionaries.Remove(fluent);
        }
    });

    [Test]
    public static void A_window_of_a_thread_that_has_gone_lets_the_theme_change() => OnSta(() =>
    {
        // Never closed: its handlers stay on, as a window of a test (or a window thread) that ended leaves them.
        OnSta(() =>
        {
            ThemeCardTests.WithApp();
            _ = new MainWindow(ThemeCardTests.Seeded(ThemeCardTests.TempSettings()));
        });
        try
        {
            ThemeColors.Use(Pick(0x3366CC));
        }
        finally
        {
            ThemeColors.Use(ThemePalette.From(ThemePalette.KairosSeed));
        }
    });

    [Test]
    public static void No_xaml_reads_a_theme_key_once()
    {
        string root = EditorLayoutTests.SourceFile();
        // Theme.xaml's own brushes, read here so a key added later is covered too.
        var keys = Regex.Matches(File.ReadAllText(Path.Combine(root, "Ui", "Theme.xaml")), "<SolidColorBrush x:Key=\"(\\w+)\"")
            .Select(m => m.Groups[1].Value).ToList();
        Assert.True(keys.Count >= 48, $"read Theme.xaml's brushes ({keys.Count})");
        var once = new Regex(@"\{StaticResource (" + string.Join("|", keys) + @")\}");
        var found = new List<string>();
        foreach (string file in Directory.EnumerateFiles(root, "*.xaml", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(root, file);
            if (relative.StartsWith("bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal) || relative.StartsWith("obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                continue;
            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
                foreach (Match m in once.Matches(lines[i]))
                    found.Add($"{relative}:{i + 1} {m.Value}");
        }
        Assert.True(found.Count == 0, $"{found.Count} places read a theme key once (use DynamicResource):\n" + string.Join("\n", found));
    }

    [Test]
    public static void The_toast_is_painted_in_the_current_theme() => OnSta(() =>
    {
        // The card's fill is its most common opaque pixel.
        static (int R, int G, int B) Fill()
        {
            using var bmp = Kairos.App.SaveToast.Paint("Saved", "Game", rtl: false, scale: 1f);
            var counts = new Dictionary<(int, int, int), int>();
            for (int x = 0; x < bmp.Width; x++)
                for (int y = 0; y < bmp.Height; y++)
                {
                    var p = bmp.GetPixel(x, y);
                    if (p.A >= 240)
                        counts[(p.R, p.G, p.B)] = counts.GetValueOrDefault((p.R, p.G, p.B)) + 1;
                }
            return counts.MaxBy(c => c.Value).Key;
        }
        try
        {
            var blue = Pick(0x3366CC);
            ThemeColors.Use(blue);
            // The card is 96 % opaque, so the bitmap's colour is off the theme's by a rounding step.
            var fill = Fill();
            uint card = blue["PanelSolid"]; // Hero stays the video's dark; a card of its own takes the theme's solid panel
            Assert.True(Math.Abs(fill.R - (int)(card >> 16 & 0xFF)) <= 1 && Math.Abs(fill.G - (int)(card >> 8 & 0xFF)) <= 1
                && Math.Abs(fill.B - (int)(card & 0xFF)) <= 1, $"the blue pick's PanelSolid #{card & 0xFFFFFF:X6}, not {fill}");
            ThemeColors.Use(ThemePalette.From(ThemePalette.KairosSeed));
            Assert.Equal((34, 28, 27), Fill(), "today's card");
        }
        finally
        {
            ThemeColors.Use(ThemePalette.From(ThemePalette.KairosSeed));
        }
    });

    [Test]
    public static void The_update_arrow_reads_on_its_disc() => OnSta(() =>
    {
        // The arrow on the accent disc: Kairos's window brown as before; a pick's button is made to carry white, and its window
        // is as dark as the button.
        static uint Arrow()
        {
            using var bmp = SaveToast.Paint("Kairos 1.2 is ready", "Restart to update", rtl: false, scale: 1f, ToastIcon.Update);
            var p = bmp.GetPixel(31, 30); // on the arrow's stroke, in the middle of the 30 px disc 16 px in
            return (uint)(p.R << 16 | p.G << 8 | p.B);
        }
        try
        {
            ThemeColors.Use(ThemePalette.From(ThemePalette.KairosSeed));
            Assert.Equal(0x2E2726u, Arrow(), "Kairos: the window's brown, as before");
            foreach (var (name, pick) in new[] { ("blue-pink", ThemePalette.Discord(0x3366FF, 0xFF66AA)), ("dark grey", Pick(0x202225)) })
            {
                ThemeColors.Use(pick);
                uint arrow = Arrow();
                double contrast = ThemeColors.Contrast(arrow, ThemeColors.Accent);
                Assert.True(contrast >= 4.5, $"{name}: the arrow #{arrow:X6} reads on its disc #{ThemeColors.Accent:X6} ({contrast:F1}:1)");
            }
        }
        finally
        {
            ThemeColors.Use(ThemePalette.From(ThemePalette.KairosSeed));
        }
    });

    /// <summary>The loading screen as it draws in the current theme, at 100 % (1100x700), left to right.</summary>
    static System.Drawing.Bitmap LoadingScreen()
    {
        string png = Path.Combine(Path.GetTempPath(), $"kairos-loading-{Guid.NewGuid():N}.png");
        try
        {
            LoadingWindow.Render(png, rtl: false, scale: 1);
            using var file = new System.Drawing.Bitmap(png);
            return new System.Drawing.Bitmap(file); // a copy, so the file can go
        }
        finally
        {
            File.Delete(png);
        }
    }

    [Test]
    public static void The_loading_screen_draws_a_see_through_card_as_it_shows_on_the_window() => OnSta(() =>
    {
        try
        {
            // The custom theme's cards are a white veil: on the loading screen, with no window under them, as over the background.
            var custom = ThemePalette.Discord(0x3366FF, 0xFF66AA);
            ThemeColors.Use(custom);
            uint surface = custom["Surface"];
            uint want = ThemeColors.Mix(custom["Bg"] & 0xFFFFFF, surface & 0xFFFFFF, (surface >> 24) / 255.0);
            using var screen = LoadingScreen();
            foreach (var (what, x, y) in new[] { ("the side bar", 110, 400), ("a card", 300, 640) })
            {
                uint drawn = (uint)screen.GetPixel(x, y).ToArgb() & 0xFFFFFF;
                Assert.True(Near(drawn, want), $"{what} is #{drawn:X6}, the veil over the background is #{want:X6}");
            }
        }
        finally
        {
            ThemeColors.Use(ThemePalette.From(ThemePalette.KairosSeed));
        }
    });

    [Test]
    public static void The_loading_screens_name_takes_the_accent_as_the_side_bars_does() => OnSta(() =>
    {
        // Rose, or rose blended into the side bar: red well over blue (Kairos's cards, a purple pick's cards and its button are not).
        static int Rose(System.Drawing.Bitmap b)
        {
            int n = 0;
            for (int x = 58; x < 208; x++) // the wordmark, right of the small ring
                for (int y = 22; y < 56; y++)
                    if (b.GetPixel(x, y) is var p && p.R > p.B + 20)
                        n++;
            return n;
        }
        try
        {
            ThemeColors.Use(ThemePalette.From(ThemePalette.KairosSeed));
            using (var kairos = LoadingScreen())
                Assert.True(Rose(kairos) > 20, $"Kairos's name has its rose letters ({Rose(kairos)} pixels)");
            ThemeColors.Use(Pick(0x9966CC));
            using var purple = LoadingScreen();
            Assert.Equal(0, Rose(purple), "no rose letter left in a purple pick");
        }
        finally
        {
            ThemeColors.Use(ThemePalette.From(ThemePalette.KairosSeed));
        }
    });

    [Test]
    public static void No_dialog_or_see_through_pop_up_wears_a_see_through_card()
    {
        // The custom theme's Surface, CardHover and Panel are white veils made to lie on the window's background. A card over a veil
        // (a question, the picker, Share) or in a pop-up of its own has a page or nothing under it: it is solid.
        string root = EditorLayoutTests.SourceFile();
        var opener = new Regex(@"<(Grid|Popup)\b[^>]*?(Background=""\{DynamicResource Scrim\w*\}""|AllowsTransparency=""True"")[^>]*>");
        var border = new Regex(@"<Border\b[^>]*>");
        var seeThrough = new Regex(@"Style=""\{StaticResource Card\}""|Background=""\{DynamicResource (Surface|CardHover|Panel)\}""");
        var found = new List<string>();
        foreach (string file in Directory.EnumerateFiles(root, "*.xaml", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(root, file);
            if (relative.StartsWith("bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal) || relative.StartsWith("obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                continue;
            string text = File.ReadAllText(file);
            foreach (Match m in opener.Matches(text))
                if (border.Match(text, m.Index + m.Length) is { Success: true } card && seeThrough.IsMatch(card.Value))
                    found.Add($"{relative}:{text[..card.Index].Count(c => c == '\n') + 1}");
        }
        Assert.True(found.Count == 0, $"{found.Count} cards over a veil or in a see-through pop-up are see-through in the custom theme:\n" + string.Join("\n", found));
    }

    [Test]
    public static void An_open_editor_takes_the_new_theme_but_its_video_stays_black() => OnSta(() =>
    {
        try
        {
            var vm = new EditorViewModel(EditProject.For(@"C:\Clips\a.mp4", 30), isPicture: false, EditorMode.Library, aspect: 16 / 9.0, audioStreams: 1);
            var timeline = new EditTimeline(vm);
            var olive = Pick(0x998833);
            ThemeColors.Use(olive);
            Assert.Equal(Rgb(olive["Surface"]), ((SolidColorBrush)timeline.SurfaceBrush).Color, "the open timeline's surface");
            Assert.Equal(Rgb(ThemeColors.Rgb("Panel") | 0xFF000000u), ((SolidColorBrush)timeline.PanelBrush).Color, "and its panel, as it shows over the page");
            Assert.True(ThemeColors.Rgb("Panel") != (olive["Hero"] & 0xFFFFFF), "not the video's dark");
        }
        finally
        {
            ThemeColors.Use(ThemePalette.From(ThemePalette.KairosSeed));
        }
        // A clip's colours are judged on it: the video area is Kairos's near black in every theme.
        var palettes = new[] { ThemePalette.From(ThemePalette.KairosSeed), Pick(0x3366CC), ThemePalette.Discord(0xFFFF00, 0x0000FF), ThemePalette.Discord(0xFFFFFF, null) };
        foreach (var p in palettes)
            Assert.Equal(0xFF171211u, p["Player"], p.Id + ": the video area");
    });

    [Test]
    public static void The_timelines_chosen_piece_is_todays_colour_in_kairos() => OnSta(() =>
    {
        ThemeColors.Use(ThemePalette.From(ThemePalette.KairosSeed));
        var timeline = new EditTimeline(new EditorViewModel(EditProject.For(@"C:\Clips\a.mp4", 30), isPicture: false, EditorMode.Library, aspect: 16 / 9.0, audioStreams: 1));
        Assert.Equal(Rgb(0xFF564A52), ((SolidColorBrush)timeline.ChosenPieceBrush).Color, "a chosen sound piece in Kairos");
    });

    /// <summary>Hex colours left in XAML outside Theme.xaml, each with why it is not a theme colour.</summary>
    static readonly (string File, string Hex, string Why)[] KeptHex =
    [
        ("ColourPicker.xaml", "*", "the picker's hues and shades are content colours"),
        ("ColourRow.xaml", "*", "the sample dots are colours a user picks for a text"),
        ("ThemeSquare.xaml", "*", "every colour on the first square while none is picked: content colours, as the picker's"),
        ("EditorSections.xaml", "*", "samples of the looks a text can take (shadow, glow, box)"),
        ("*", "#99000000", "a black dimmer over a picture or video"),
        ("*", "#B4000000", "a black dimmer over a picture or video"),
        ("*", "#A6000000", "a black dimmer over a picture or video"),
        ("ShareOverlay.xaml", "#5865F2", "Discord's own colour"),
        ("LooksPage.xaml", "#1686F5", "the Steam achievements badge is a picture: its blues stay in every theme"),
        ("LooksPage.xaml", "#4DB8FF", "the Steam achievements badge is a picture: its blues stay in every theme"),
        ("LooksPage.xaml", "#137CF0", "the Steam achievements badge is a picture: its blues stay in every theme"),
        ("MainWindow.xaml", "#E81123", "Windows' close button red"),
        ("MainWindow.xaml", "#B5101C", "Windows' close button red, held"),
        ("ShareOverlay.xaml", "#B0141010", "a badge over the video's picture"),
        ("ClipsPage.xaml", "#66FFFFFF", "the rim of a button over a clip's picture"),
        ("StatusPage.xaml", "#0D000000", "the stage's fade: an opacity mask's alpha, not a colour"),
    ];

    [Test]
    public static void No_theme_colour_is_left_in_xaml()
    {
        string root = EditorLayoutTests.SourceFile();
        var hex = new Regex(@"#[0-9A-Fa-f]{8}\b|#[0-9A-Fa-f]{6}\b");
        var left = new List<string>();
        foreach (string file in Directory.EnumerateFiles(root, "*.xaml", SearchOption.AllDirectories))
        {
            string name = Path.GetFileName(file);
            string relative = Path.GetRelativePath(root, file);
            if (name == "Theme.xaml" || relative.StartsWith("bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal) || relative.StartsWith("obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                continue;
            string text = Regex.Replace(File.ReadAllText(file), "<!--.*?-->", m => Regex.Replace(m.Value, @"[^\n]", " "), RegexOptions.Singleline);
            string[] lines = text.Split('\n');
            for (int i = 0; i < lines.Length; i++)
                foreach (Match m in hex.Matches(lines[i]))
                    if (!KeptHex.Any(k => (k.File == "*" || k.File == name) && (k.Hex == "*" || string.Equals(k.Hex, m.Value, StringComparison.OrdinalIgnoreCase))))
                        left.Add($"{relative}:{i + 1} {m.Value}");
        }
        Assert.True(left.Count == 0, $"{left.Count} theme colours written as hex in XAML (use a Theme.xaml key):\n" + string.Join("\n", left));
    }
}
