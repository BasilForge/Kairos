using Kairos.Settings;

namespace Kairos.Tests;

public static class ThemeChoiceTests
{
    static void SameAsKairos(ThemePalette p, string why)
    {
        var kairos = ThemePalette.From(ThemePalette.KairosSeed);
        Assert.Equal("kairos", p.Id, why + ": id");
        Assert.Equal(kairos.Keys.Count, p.Keys.Count, why + ": key count");
        foreach (string key in kairos.Keys)
            Assert.Equal(kairos[key], p[key], why + ": " + key);
        Assert.Equal(true, p.BgEnd == null, why + ": no gradient");
    }

    static uint Rgb(uint argb) => argb & 0xFFFFFF;

    static bool Near(uint a, uint b, int slack = 3) => new[] { 16, 8, 0 }.All(s => Math.Abs((int)(a >> s & 0xFF) - (int)(b >> s & 0xFF)) <= slack);

    [Test]
    public static void Appearance_round_trips_and_defaults_to_kairos()
    {
        var fresh = new AppSettings().Appearance;
        Assert.Equal("kairos", fresh.Theme, "default theme");
        Assert.Equal("#F48BA4", fresh.First, "default first colour");
        Assert.Equal(true, fresh.Second == null, "no second colour");

        var s = new AppSettings();
        s.Appearance = new AppearanceSettings { Theme = "custom", First = "#112233", Second = "#445566" };
        var back = SettingsStore.Deserialize(SettingsStore.Serialize(s)).Appearance;
        Assert.Equal("custom", back.Theme, "theme");
        Assert.Equal("#112233", back.First, "first");
        Assert.Equal("#445566", back.Second, "second");
        Assert.True(SettingsStore.Serialize(s).Contains("\"appearance\""), "saved as appearance");
        Assert.Equal(true, SettingsStore.Deserialize("""{"appearance":null}""").Appearance != null, "a null section becomes the defaults");
    }

    [Test]
    public static void An_unknown_theme_or_a_bad_colour_falls_back_without_throwing()
    {
        SameAsKairos(ThemeChoice.Resolve(new AppearanceSettings { Theme = "next-year" }), "an unknown theme");

        SameAsKairos(ThemeChoice.Resolve(new AppearanceSettings { Theme = "custom", First = "#zz" }), "a bad first colour");

        var noSecond = ThemeChoice.Resolve(new AppearanceSettings { Theme = "custom", Second = "" });
        Assert.Equal(true, noSecond.BgEnd == null, "an empty second colour means none");
    }

    [Test]
    public static void Old_ready_themes_and_windows_read_as_kairos()
    {
        foreach (string id in new[] { "catppuccin-mocha", "catppuccin-macchiato", "catppuccin-frappe", "dracula", "nord", "tokyo-night",
                     "rose-pine", "gruvbox", "windows" })
            SameAsKairos(ThemeChoice.Resolve(new AppearanceSettings { Theme = id }), id);
    }

    [Test]
    public static void Custom_keeps_its_colours()
    {
        var p = ThemeChoice.Resolve(new AppearanceSettings { Theme = "custom", First = "#FFFFFF", Second = "#FF69B4" });
        Assert.True(p.IsLight, "white first colour is a light theme");
        Assert.True(Near(Rgb(p.BgEnd!.Value), 0xFFC3E1), $"BgEnd #{Rgb(p.BgEnd!.Value):X6} is about #FFC3E1");
    }

    [Test]
    public static void Custom_without_a_readable_first_is_kairos()
    {
        SameAsKairos(ThemeChoice.Resolve(new AppearanceSettings { Theme = "custom", First = "nope" }), "nope");
    }

    [Test]
    public static void Beta_76_settings_still_load()
    {
        const string Custom = """{"Appearance":{"Theme":"custom","First":"#3366FF","Second":"#FF66AA","Direction":"Horizontal","Intensity":80,"Accent":"#00FF00"}}""";
        var s = SettingsStore.Deserialize(Custom);
        Assert.Equal("custom", s.Appearance.Theme, "the theme is kept");
        Assert.True(Near(Rgb(ThemeChoice.Resolve(s.Appearance)["Bg"]), 0x142966), "the first colour is Discord's dark base");

        var old = SettingsStore.Deserialize(Custom.Replace("\"custom\"", "\"dracula\""));
        SameAsKairos(ThemeChoice.Resolve(old.Appearance), "an old ready theme");
    }

    [Test]
    public static void No_removed_theme_leaves_a_licence()
    {
        string repo = Path.GetFullPath(EditorLayoutTests.SourceFile("..", ".."));
        foreach (string file in new[] { "Catppuccin-MIT.txt", "Dracula-MIT.txt", "TokyoNight-Apache-2.0.txt", "Nord-MIT.txt", "RosePine-MIT.txt", "Gruvbox-MIT.txt" })
            Assert.True(!File.Exists(Path.Combine(repo, "licenses", file)), file + " is gone");
        string notices = File.ReadAllText(Path.Combine(repo, "THIRD-PARTY-NOTICES.md"));
        foreach (string name in new[] { "Catppuccin", "Dracula", "Nord", "Tokyo Night", "Rosé Pine", "Gruvbox" })
            Assert.True(!notices.Contains(name, StringComparison.Ordinal), name + " is not in THIRD-PARTY-NOTICES.md");
    }

    [Test]
    public static void The_side_bar_has_no_appearance_entry()
    {
        string xaml = File.ReadAllText(EditorLayoutTests.SourceFile("Ui", "MainWindow.xaml"));
        Assert.True(!xaml.Contains("NavAppearance", StringComparison.Ordinal), "no NavAppearance");
        Assert.True(!xaml.Contains("Tag=\"palette\"", StringComparison.Ordinal), "no palette button");
    }

    [Test]
    public static void The_old_general_accent_is_still_ignored()
    {
        var s = SettingsStore.Deserialize("""{"general":{"accent":"red","language":"en"}}""");
        Assert.Equal("en", s.General.Language, "the rest is read");
        Assert.Equal("kairos", s.Appearance.Theme, "and the theme stays Kairos");
    }

    [Test]
    public static void A_theme_change_keeps_the_buffer()
    {
        var before = new AppSettings();
        var after = SettingsStore.Deserialize(SettingsStore.Serialize(before));
        after.Appearance.Theme = "custom";
        Assert.Equal(false, SettingsDiff.NeedsRebuild(before, after), "no rebuild");
        Assert.Equal("custom", SettingsDiff.LiveSave(before, after).Appearance.Theme, "written at once");
        // Beside a change that does need a rebuild, the theme still goes out.
        after.Video.Fps = 30;
        Assert.Equal(true, SettingsDiff.NeedsRebuild(before, after), "fps still rebuilds");
        var written = SettingsDiff.LiveSave(before, after);
        Assert.Equal("custom", written.Appearance.Theme, "theme is live");
        Assert.Equal(before.Video.Fps, written.Video.Fps, "fps waits");
    }
}
