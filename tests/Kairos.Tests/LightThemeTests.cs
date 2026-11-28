using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Xml.Linq;
using Kairos.Engine.Edit;
using Kairos.Settings;
using Kairos.Ui;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

/// <summary>Light picks make every window light: Fluent's own controls, the window frames, the accent as text; video keeps its dark.</summary>
public static class LightThemeTests
{
    static readonly ThemePalette Kairos = ThemePalette.From(ThemePalette.KairosSeed);
    static readonly ThemePalette White = ThemePalette.Discord(0xFFFFFF, null);
    static readonly ThemePalette DarkGrey = ThemePalette.Discord(0x202225, null);
    static readonly ThemePalette WhitePink = ThemePalette.Discord(0xFFFFFF, 0xFF69B4);

    static Color Argb(uint c) => Color.FromArgb((byte)(c >> 24), (byte)(c >> 16), (byte)(c >> 8), (byte)c);

    static Color Of(object? brush) => brush is SolidColorBrush s ? s.Color : throw new Exception("not a solid brush: " + (brush?.GetType().Name ?? "none"));

    static uint Rgb(Color c) => (uint)c.R << 16 | (uint)c.G << 8 | c.B;

    static ResourceDictionary Theme() => (ResourceDictionary)Application.LoadComponent(new Uri("/Kairos;component/Ui/Theme.xaml", UriKind.Relative));

    /// <summary>Theme.xaml with <paramref name="palette"/> written over it, as a window's own resources.</summary>
    static ResourceDictionary WithTheme(ThemePalette palette)
    {
        var r = new ResourceDictionary();
        r.MergedDictionaries.Add(Theme());
        ThemeAccent.Apply(r, palette);
        return r;
    }

    const string AloneVariable = "KAIROS_TEST_ALONE";

    /// <summary>
    /// <paramref name="test"/> in a test run of its own (hidden, below normal), whose thread makes the Application: Fluent's mode
    /// is set on the Application's own thread only, and the one an earlier test made belongs to a thread that has gone.
    /// </summary>
    static void OnOwnApplication(string name, Action test)
    {
        if (Environment.GetEnvironmentVariable(AloneVariable) == name)
        {
            OnSta(test);
            return;
        }
        string full = $"{nameof(LightThemeTests)}.{name}";
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        start.ArgumentList.Add(full);
        start.Environment[AloneVariable] = name;
        using var run = Process.Start(start)!;
        try
        {
            run.PriorityClass = ProcessPriorityClass.BelowNormal;
        }
        catch (InvalidOperationException)
        {
            // already done
        }
        var said = run.StandardOutput.ReadToEndAsync();
        if (!run.WaitForExit(120_000))
        {
            run.Kill();
            throw new Exception(full + ": its own run took over two minutes");
        }
        Assert.True(run.ExitCode == 0 && said.Result.Contains("PASS " + full), "its own run: " + said.Result.Trim());
    }

    [Test]
    public static void Fluent_follows_light_and_dark_live() => OnOwnApplication(nameof(Fluent_follows_light_and_dark_live), () =>
    {
#pragma warning disable WPF0001
        // As SettingsApp makes it: Fluent's dark first, Kairos's dictionary over it.
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.ThemeMode = ThemeMode.Dark;
        app.Resources.MergedDictionaries.Add(Theme());
        ThemeAccent.Apply(app.Resources, Kairos);
        // The field is made and drawn before the switch, in a window of the app (off screen, never active).
        var field = new TextBox { Text = "Kairos", Width = 200 };
        var window = WindowPlacement.OffScreen(new Window { Width = 400, Height = 300, WindowStyle = WindowStyle.None, Content = new StackPanel { Children = { field } } });
        // A menu as one opens (never opened here: an open menu is a pop-up on the screen). A closed one sits in no window, so it
        // takes the theme's colours as it joins its pop-up, when it opens.
        static Color Menu()
        {
            var menu = new ContextMenu { Items = { new MenuItem { Header = "Open" } } };
            menu.Measure(new Size(400, 400));
            return Of(menu.Background);
        }
        try
        {
            window.Show();
            window.UpdateLayout();
            Assert.Equal(Argb(Kairos["ContextMenuBackground"]), Menu(), "Kairos: the menu's own brown");
            Assert.True(ThemeColors.Luminance(Rgb(Of(field.Foreground))) > 0.5, "Kairos: a field's words are light");

            ThemeAccent.Apply(app.Resources, White);
            window.UpdateLayout();
            Assert.Equal(ThemeMode.Light, app.ThemeMode, "white: Fluent's light");
            Assert.Equal(Argb(White["ContextMenuBackground"]), Menu(), "a menu wears the light one's");
            Assert.True(ThemeColors.Luminance(Rgb(Of(field.Foreground))) < 0.2, $"white: the open field's words turn dark (#{Rgb(Of(field.Foreground)):X6})");
            Assert.Equal(Argb(White["FieldFill"]), Of(field.Background), "and its fill is still Kairos's key");

            ThemeAccent.Apply(app.Resources, DarkGrey);
            window.UpdateLayout();
            Assert.Equal(ThemeMode.Dark, app.ThemeMode, "dark grey: Fluent's dark again");
            Assert.Equal(Argb(DarkGrey["ContextMenuBackground"]), Menu(), "a menu wears the dark one's");
            Assert.True(ThemeColors.Luminance(Rgb(Of(field.Foreground))) > 0.5, "dark grey: a field's words are light again");
        }
        finally
        {
            window.Close();
            ThemeAccent.Apply(app.Resources, Kairos);
        }
#pragma warning restore WPF0001
    });

    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);

    /// <summary>The window's DWMWA_USE_IMMERSIVE_DARK_MODE as Windows holds it.</summary>
    static int DarkFrame(Window window)
    {
        int hr = DwmGetWindowAttribute(new WindowInteropHelper(window).Handle, 20, out int value, sizeof(int));
        Assert.True(hr == 0, $"Windows reads the frame back (0x{hr:X8})");
        return value;
    }

    [Test]
    public static void Window_frames_follow_the_theme() => OnSta(() =>
    {
        var windows = new List<Window>();
        Window Shown()
        {
            var w = WindowPlacement.OffScreen(new Window { Width = 300, Height = 200 });
            w.Show(); // the frame is set as it first sizes, within Show
            windows.Add(w);
            return w;
        }
        try
        {
            ThemeAccent.Apply(new ResourceDictionary(), Kairos); // the frames follow from the first theme on
            var first = Shown();
            Assert.Equal(1, DarkFrame(first), "Kairos: a dark frame");
            ThemeAccent.Apply(new ResourceDictionary(), White);
            Assert.Equal(0, DarkFrame(first), "white: the open window's frame turns light");
            Assert.Equal(0, DarkFrame(Shown()), "and a window opened now starts light");
            ThemeAccent.Apply(new ResourceDictionary(), DarkGrey);
            Assert.True(windows.All(w => DarkFrame(w) == 1), "dark grey: every frame dark again");
        }
        finally
        {
            foreach (var w in windows)
                w.Close();
            ThemeColors.Use(Kairos);
        }
    });

    [Test]
    public static void No_foreground_uses_the_fill_accent()
    {
        // Accent is the fill that carries white (buttons, the chosen item); words and icons in it take AccentText, which reads.
        string root = EditorLayoutTests.SourceFile();
        var fill = new Regex(@"Foreground=""\{DynamicResource Accent\}""|Property=""Foreground"" Value=""\{DynamicResource Accent\}""|ForegroundProperty, ""Accent""");
        var found = new List<string>();
        foreach (string file in Directory.EnumerateFiles(Path.Combine(root, "Ui"), "*", SearchOption.AllDirectories).Where(f => f.EndsWith(".xaml") || f.EndsWith(".cs")))
        {
            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
                if (fill.IsMatch(lines[i]))
                    found.Add($"{Path.GetRelativePath(root, file)}:{i + 1}");
        }
        Assert.True(found.Count == 0, $"{found.Count} words or icons in the fill accent (use AccentText):\n" + string.Join("\n", found));
    }

    /// <summary>A picture editor (no video to start), off screen in a window wearing <paramref name="palette"/>.</summary>
    static void WithEditor(ThemePalette palette, Action<EditorView> check) => OnSta(() =>
    {
        ThemeCardTests.WithApp();
        Window? window = null;
        try
        {
            var vm = new EditorViewModel(EditProject.For(@"C:\Clips\a.png", 0), isPicture: true, EditorMode.Library, aspect: 16 / 9.0, audioStreams: 0);
            var view = new EditorView(vm);
            window = WindowPlacement.OffScreen(new Window { Width = 1280, Height = 800, WindowStyle = WindowStyle.None, Resources = WithTheme(palette), Content = view });
            window.Show();
            window.UpdateLayout();
            check(view);
        }
        finally
        {
            window?.Close();
            ThemeColors.Use(Kairos);
        }
    });

    [Test]
    public static void The_editor_frame_follows_and_the_picture_stays_dark() => WithEditor(WhitePink, view =>
    {
        Assert.Equal(Argb(WhitePink["EditorFrame"]), Of(view.Background), "the frame round the editor follows the theme");
        // Simple: the room is the player's near black; Advanced: the room is see-through over the picture's own card
        bool card = Of(view.PictureRoom.Background).A == 0;
        var dark = Argb(card ? Kairos["Hero"] : Kairos["Player"]);
        Assert.Equal(dark, Of(card ? view.PictureCard.Background : view.PictureRoom.Background), "the room round the picture keeps the video's dark");
        Assert.Equal(dark, Of(view.PictureCorners.Fill), "and the picture's round corners are the room's");
        Assert.Equal(Argb(WhitePink["EditorFrame"]), Of(view.TimelineCorners.Fill), "the timeline card's corners are the frame's");
        Assert.Equal(Argb(WhitePink["Surface"]), Of(view.PropertiesPanel.Background), "a panel is a card of the theme");
    });

    [Test]
    public static void Marks_on_video_use_the_video_keys() => OnSta(() =>
    {
        ThemeCardTests.WithApp();
        Window? window = null;
        try
        {
            var viewer = new VideoViewer();
            window = WindowPlacement.OffScreen(new Window { Width = 1280, Height = 800, WindowStyle = WindowStyle.None, Resources = WithTheme(WhitePink), Content = viewer });
            window.Show();
            window.UpdateLayout();
            var text = Argb(WhitePink["OnVideoText"]);
            var mark = Argb(WhitePink["OnVideoAccent"]);
            Assert.Equal(text, Of(viewer.SeekTipTime.Foreground), "the seek time");
            Assert.Equal(text, Of(viewer.PrevButton.Foreground), "the player bar's buttons");
            Assert.Equal(mark, Of(viewer.Bar.FindResource("AccentText")), "the seek line and its handle");
            Assert.Equal(Argb(Kairos["TextSecondary"]), Of(viewer.Time.Foreground), "the bar's time in Kairos's secondary text");

            // The selection's handles on the picture.
            var canvas = new EditCanvas(TestKit.Video());
            var pen = (Pen)typeof(EditCanvas).GetField("_selection", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(canvas)!;
            Assert.Equal(mark, Of(pen.Brush), "the handles on the picture");

            // The clip-length badge sits in a card's template: read from the page.
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var page = XElement.Load(EditorLayoutTests.SourceFile("Ui", "Pages", "ClipsPage.xaml"));
            var badge = page.Descendants().Single(e => (string?)e.Attribute(x + "Name") == "Badge");
            var marks = badge.Descendants().Where(e => e.Attribute("Foreground") != null).Select(e => (string)e.Attribute("Foreground")!).ToList();
            Assert.True(marks.Count == 2 && marks.All(m => m == "{DynamicResource OnVideoText}"), "the clip's length and the camera mark: " + string.Join(", ", marks));
        }
        finally
        {
            window?.Close();
            ThemeColors.Use(Kairos);
        }
    });

    /// <summary>Something Bg may fill: its file (under Ui), the element (with its x:Name; a style's setter by its style), why, how many.</summary>
    sealed record PageColour(string File, string Element, string Reason, int Count = 1);

    const string ThePage = "the page itself";

    static readonly PageColour[] PageColours =
    [
        new("MainWindow.xaml", "Window", ThePage + ": the settings window"),
        new("ShareSiteWindow.xaml", "Window", ThePage + ": the share site's window"),
        new("Edit/VideoViewer.xaml", "Grid Scrim", ThePage + ": the player, over the whole window"),
        new("PictureViewer.xaml", "Grid Scrim", ThePage + ": the picture viewer, over the whole window"),
    ];

    [Test]
    public static void Nothing_paints_the_page_colour_to_imitate_the_page()
    {
        // A two-colour Bg is a gradient over each element's own box: corners, rings or a fade painted with it show an edge. Clip
        // and fade the thing itself, so the real window shows through. Bg fills the page itself, and only what is listed above.
        string ui = EditorLayoutTests.SourceFile("Ui");
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        const string bg = "{DynamicResource Bg}";
        var found = new List<string>();
        var uses = new Dictionary<(string File, string Element), int>();
        foreach (string file in Directory.EnumerateFiles(ui, "*.xaml", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(ui, file).Replace('\\', '/');
            // Read as XML, so an element written over several lines counts too.
            foreach (var e in XElement.Load(file).DescendantsAndSelf())
            {
                bool setter = e.Name.LocalName == "Setter" && (string?)e.Attribute("Property") is "Fill" or "Background" && (string?)e.Attribute("Value") == bg;
                if (!setter && (string?)e.Attribute("Fill") != bg && (string?)e.Attribute("Background") != bg)
                    continue;
                var style = e.Ancestors().FirstOrDefault(a => a.Name.LocalName == "Style");
                string element = setter ? $"Setter in {(string?)style?.Attribute(x + "Key") ?? (string?)style?.Attribute("TargetType")}"
                    : e.Name.LocalName + (e.Attribute(x + "Name") is { } name ? " " + name.Value : "");
                uses[(relative, element)] = uses.GetValueOrDefault((relative, element)) + 1;
            }
        }
        foreach (var ((file, element), count) in uses)
            if (PageColours.SingleOrDefault(p => p.File == file && p.Element == element)?.Count != count)
                found.Add($"{file}: {count} {element} in the page's colour");
        found.AddRange(PageColours.Where(p => !uses.ContainsKey((p.File, p.Element))).Select(p => $"{p.File}: {p.Element} listed, but gone"));
        Assert.True(found.Count == 0, $"{found.Count} things in the page's colour that are not the page:\n" + string.Join("\n", found));
    }

    [Test]
    public static void A_round_clip_follows_its_size() => OnSta(() =>
    {
        var stage = new Border { Width = 300, Height = 120 };
        RoundClip.SetRadius(stage, 28);
        var window = WindowPlacement.OffScreen(new Window { Width = 400, Height = 300, WindowStyle = WindowStyle.None, Content = new Grid { Children = { stage } } });
        try
        {
            window.Show();
            window.UpdateLayout();
            var clip = stage.Clip as RectangleGeometry ?? throw new Exception("no round clip");
            Assert.True(clip.Rect == new Rect(0, 0, 300, 120) && clip.RadiusX == 28 && clip.RadiusY == 28, $"its own shape: {clip.Rect} r{clip.RadiusX}");
            stage.Width = 200;
            window.UpdateLayout();
            Assert.Equal(new Rect(0, 0, 200, 120), ((RectangleGeometry)stage.Clip).Rect, "a new size, a new clip");
            RoundClip.SetRadius(stage, 0);
            Assert.True(stage.Clip == null, "no radius, no clip (full screen)");
        }
        finally
        {
            window.Close();
        }
    });

    [Test]
    public static void The_text_styles_show_on_a_piece_of_video()
    {
        // Each style's sample is text on a picture: on the video's dark, in its light words, in every theme. The tile's name
        // under it and the chosen tile's colour stay the theme's.
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml", wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var styles = XElement.Load(EditorLayoutTests.SourceFile("Ui", "Edit", "EditorStyles.xaml"));
        XElement Style(string key) => styles.Descendants(wpf + "Style").Single(s => (string?)s.Attribute(x + "Key") == key);
        string? Setter(XElement style, string property) => (string?)style.Elements(wpf + "Setter").SingleOrDefault(s => (string?)s.Attribute("Property") == property)?.Attribute("Value");
        var stage = Style("SampleStage");
        Assert.True(Setter(stage, "Background") == "{DynamicResource Player}" && Setter(stage, "l:OnVideo.Area") == "True", "the stage: the player's dark, an on-video area");
        Assert.Equal("{DynamicResource OnVideoText}", Setter(Style("Sample"), "Foreground"), "the sample's words: the video's light text");

        var sections = XElement.Load(EditorLayoutTests.SourceFile("Ui", "Edit", "EditorSections.xaml"));
        var tiles = sections.Descendants(wpf + "RadioButton").Where(r => (string?)r.Attribute("GroupName") == "effect").ToList();
        Assert.Equal(8, tiles.Count, "eight styles");
        foreach (var tile in tiles)
        {
            string name = (string)tile.Attribute("AutomationProperties.Name")!;
            var samples = tile.Descendants(wpf + "TextBlock").Where(t => (string?)t.Attribute("Style") == "{StaticResource Sample}").ToList();
            Assert.True(samples.Count > 0 && samples.All(s => s.Ancestors(wpf + "Border").Any(b => (string?)b.Attribute("Style") == "{StaticResource SampleStage}")),
                name + ": every sample on the stage");
            Assert.True(tile.Descendants(wpf + "TextBlock").Where(t => t.Attribute("Style") == null)
                    .All(t => !t.Ancestors(wpf + "Border").Any(b => (string?)b.Attribute("Style") == "{StaticResource SampleStage}")),
                name + ": its name under the stage, in the theme's words");
        }
    }

    [Test]
    public static void Simples_timeline_card_is_a_solid_card_of_the_theme() => WithEditor(WhitePink, view =>
    {
        view.Model.EditorLayout = EditorLook.Simple;
        view.UpdateLayout();
        Assert.Equal(Argb(WhitePink["TimelineCard"]), Of(view.TimelinePanel.Background), "Simple's timeline card");
    });

    [Test]
    public static void The_preparing_ring_keeps_the_videos_colours()
    {
        // The ring turns on the card's dark disc: its track is Kairos's, never a light theme's faint black.
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml", wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var page = XElement.Load(EditorLayoutTests.SourceFile("Ui", "Pages", "ClipsPage.xaml"));
        var preparing = page.Descendants(wpf + "DataTemplate").Single(t => (string?)t.Attribute(x + "Key") == "CardPreparing");
        var disc = preparing.Elements().Single();
        Assert.Equal("True", disc.Attributes().FirstOrDefault(a => a.Name.LocalName == "OnVideo.Area")?.Value, "the disc is an on-video area");
    }

    [Test]
    public static void Areas_share_one_dictionary_and_Kairos_writes_none() => OnSta(() =>
    {
        ThemeCardTests.WithApp();
        try
        {
            ThemeColors.Use(WhitePink);
            var a = new Border();
            var b = new Border();
            OnVideo.SetArea(a, true);
            OnVideo.SetArea(b, true);
            Assert.True(a.Resources.Count == 0 && b.Resources.Count == 0, "no brushes of an area's own");
            var shared = a.Resources.MergedDictionaries.Single();
            Assert.True(ReferenceEquals(shared, b.Resources.MergedDictionaries.Single()), "one dictionary for every area of the thread");
            Assert.Equal(Argb(WhitePink["OnVideoAccent"]), Of(a.FindResource("AccentText")), "an area's accent as text is the video's");
            Assert.Equal(1, shared.MergedDictionaries.Count(d => d.Source?.OriginalString.EndsWith("Dark.xaml") == true), "Fluent's dark once, in a light theme");
            ThemeColors.Use(DarkGrey);
            Assert.Equal(0, shared.MergedDictionaries.Count(d => d.Source?.OriginalString.EndsWith("Dark.xaml") == true), "none in a dark one");
            ThemeColors.Use(Kairos);
            Assert.True(shared.MergedDictionaries.Count == 0 && shared.Count == 0, "Kairos: nothing written, the page's own colours are the video's");
            OnVideo.SetArea(a, false);
            Assert.True(a.Resources.MergedDictionaries.Count == 0, "an area no more lets go");
        }
        finally
        {
            ThemeColors.Use(Kairos);
        }
    });

    [Test]
    public static void Words_with_no_colour_of_their_own_read_in_an_area() => OnSta(() =>
    {
        // The Status page's quality chip: "1440p60" has no colour of its own, and came black onto the dark chip in a light theme.
        ThemeCardTests.WithApp();
        try
        {
            ThemeColors.Use(WhitePink);
            var words = new TextBlock();
            var area = new Border { Child = words };
            var page = new Border { Child = area };
            System.Windows.Documents.TextElement.SetForeground(page, new SolidColorBrush(Argb(WhitePink["TextPrimary"]))); // the page's dark words
            OnVideo.SetArea(area, true);
            Assert.Equal(Argb(WhitePink["OnVideoText"]), Of(words.Foreground), "words in an area: the video's light text, not the page's handed down");
            OnVideo.SetArea(area, false);
            Assert.Equal(Argb(WhitePink["TextPrimary"]), Of(words.Foreground), "an area no more: the page's words again");
        }
        finally
        {
            ThemeColors.Use(Kairos);
        }
    });

    [Test]
    public static void A_first_pick_reaches_areas_already_worn() => OnSta(() =>
    {
        // A first use: Status and the player bar are made in Kairos's look (the island empty), then a colour is picked
        // live. Their words and marks follow only if a change in the island's own merged dictionaries reaches them.
        ThemeCardTests.WithApp();
        var app = Application.Current!;
        ThemeAccent.Apply(app.Resources, Kairos);
        var words = new TextBlock { Text = "1440p60" };
        var mark = new PhIcon();
        mark.SetResourceReference(PhIcon.ForegroundProperty, "AccentText");
        var area = new StackPanel { Children = { words, mark } };
        OnVideo.SetArea(area, true);
        var window = WindowPlacement.OffScreen(new Window { Width = 300, Height = 200, WindowStyle = WindowStyle.None, Content = area });
        try
        {
            window.Show();
            window.UpdateLayout();
            Assert.Equal(Argb(Kairos["TextPrimary"]), Of(words.Foreground), "Kairos: the page's own words");
            ThemeAccent.Apply(app.Resources, WhitePink);
            window.UpdateLayout();
            Assert.Equal(Argb(WhitePink["OnVideoText"]), Of(words.Foreground), "white-pink: the words already there take the video's light text");
            Assert.Equal(Argb(WhitePink["OnVideoAccent"]), Of(mark.Foreground), "and the mark the video's accent");
            ThemeAccent.Apply(app.Resources, Kairos);
            window.UpdateLayout();
            Assert.Equal(Argb(Kairos["TextPrimary"]), Of(words.Foreground), "Kairos again: the page's words");
            Assert.Equal(Argb(Kairos["AccentText"]), Of(mark.Foreground), "and its rose");
        }
        finally
        {
            window.Close();
            ThemeAccent.Apply(app.Resources, Kairos);
        }
    });

    [Test]
    public static void Under_Kairos_the_video_keys_change_nothing()
    {
        // The parts over video wear Kairos's palette with the on-video accent: for Kairos itself, every key as it is.
        var island = OnVideo.PaletteFor(Kairos["OnVideoAccent"] & 0xFFFFFF);
        foreach (string key in Kairos.Keys)
            Assert.Equal(Kairos[key], island[key], key);
        Assert.Equal(WhitePink["OnVideoAccent"], OnVideo.PaletteFor(WhitePink["OnVideoAccent"] & 0xFFFFFF)["Accent"], "a pick's on-video accent is the island's accent");
    }

    [Test]
    public static void The_editors_play_bar_reads_over_the_picture() => WithEditor(WhitePink, view =>
    {
        Assert.Equal(Argb(WhitePink["OnVideoText"]), Of(view.PictureRoom.FindResource("TextPrimary")), "words over the picture: the video's light text");
        Assert.Equal(Argb(WhitePink["OnVideoAccent"]), Of(view.PictureRoom.FindResource("AccentText")), "marks over the picture: the video's accent");
    });
}
