using System.Windows.Media;
using Kairos.App;
using Kairos.Settings;
using Kairos.Ui;

namespace Kairos.Tests;

public static class AppearanceTests
{
    [Test]
    public static void Kairos_has_one_theme_rose_on_warm_brown()
    {
        Assert.Equal(0xF48BA4u, ThemeColors.Accent, "rose (the user's pick, palette 1)");
        Assert.Equal(0x2E2726u, ThemeColors.Background, "warm brown-grey window");
    }

    [Test]
    public static void Settings_saved_with_a_theme_color_still_load()
    {
        var s = SettingsStore.Deserialize("""{"general":{"accent":"red","language":"en"}}""");
        Assert.Equal("en", s.General.Language, "the rest is read; the old color choice is ignored");
    }

    [Test]
    public static void Text_on_the_accent_stays_readable()
    {
        Assert.True(ThemeColors.Contrast(ThemeColors.Accent, ThemeColors.OnAccent) >= 4.5,
            $"dark text on rose: {ThemeColors.Contrast(ThemeColors.Accent, ThemeColors.OnAccent):F1}:1");
        Assert.True(ThemeColors.Contrast(ThemeColors.Accent, 0xFFFFFF) < 3, "white on rose would not be (so it is not used)");
    }

    [Test]
    public static void Hover_is_lighter_and_the_soft_tint_stays_a_tint_of_the_background()
    {
        Assert.True(ThemeColors.Luminance(ThemeColors.Hover) > ThemeColors.Luminance(ThemeColors.Accent), "hover");
        Assert.True(ThemeColors.Contrast(ThemeColors.Soft, ThemeColors.Background) < 1.6, "soft is a tint, not a fill");
        Assert.True(ThemeColors.Contrast(ThemeColors.Soft, 0xF5ECEA) >= 7, "text stays easy to read on it");
    }

    [Test]
    public static void Theme_resources_take_the_one_theme_and_fluent_controls_follow_it()
    {
        var r = new System.Windows.ResourceDictionary();
        ThemeAccent.Apply(r);
        Assert.Equal(Color.FromRgb(0xF4, 0x8B, 0xA4), ((SolidColorBrush)r["Accent"]).Color, "accent");
        Assert.Equal(Color.FromRgb(0x22, 0x1C, 0x1B), ((SolidColorBrush)r["OnAccent"]).Color, "dark text on rose");
        Assert.Equal(Color.FromRgb(0xF4, 0x8B, 0xA4), (Color)r["SystemAccentColor"], "sliders and switches, not the Windows accent");
        Assert.True(r.Contains("AccentHover") && r.Contains("AccentSoft"), "hover and soft");
    }

    [Test]
    public static void The_tray_icon_stays_kairos_rose_with_any_theme() => OnSta(() =>
    {
        try
        {
            ThemeColors.Use(ThemePalette.Discord(0x3366CC, null));
            Assert.Equal(0xF48BA4u, TrayController.ColorFor("active"), "active");
            Assert.Equal(0xF48BA4u, TrayController.ColorFor("recording"), "recording");
            Assert.Equal(0x2ED47Au, TrayController.ColorFor("saved"), "saved stays green");
            Assert.Equal(0xFFB020u, TrayController.ColorFor("error"), "error stays amber");
        }
        finally
        {
            ThemeColors.Use(ThemePalette.From(ThemePalette.KairosSeed));
        }
    });

    [Test]
    public static void Appearance_language_sound_and_hotkeys_keep_the_buffer()
    {
        var before = new AppSettings();
        var after = SettingsStore.Deserialize(SettingsStore.Serialize(before));
        after.General.Language = "en";
        after.General.SoundOnSave = false;
        after.General.ToastOnSave = false;
        after.General.StartWithWindows = false;
        after.Hotkeys.Save = "Ctrl+F8";
        Assert.Equal(false, SettingsDiff.NeedsRebuild(before, after), "no restart");
    }

    /// <summary>
    /// The mouse cursor on or off is set on the running captures: building them again let a full-screen game left with
    /// Alt+Tab go, and it was never hooked again (a user's Overwatch, 2026-10-25).
    /// </summary>
    [Test]
    public static void The_cursor_is_set_on_the_running_captures()
    {
        var before = new AppSettings();
        var after = SettingsStore.Deserialize(SettingsStore.Serialize(before));
        after.Capture.CaptureCursor = !before.Capture.CaptureCursor;
        Assert.Equal(false, SettingsDiff.NeedsRebuild(before, after), "no rebuild");
    }

    [Test]
    public static void Capture_and_output_changes_restart_the_buffer()
    {
        var before = new AppSettings();
        AppSettings Changed(Action<AppSettings> change)
        {
            var s = SettingsStore.Deserialize(SettingsStore.Serialize(before));
            change(s);
            return s;
        }
        Assert.Equal(true, SettingsDiff.NeedsRebuild(before, Changed(s => s.Video.Fps = 30)), "fps");
        Assert.Equal(true, SettingsDiff.NeedsRebuild(before, Changed(s => s.Replay.Seconds = 120)), "length");
        Assert.Equal(true, SettingsDiff.NeedsRebuild(before, Changed(s => s.Audio.Mic = false)), "mic");
        // The replay's ring follows the clips folder's drive: a folder on another drive than the default one's, whichever this PC keeps Videos on.
        string other = Path.GetPathRoot(before.Output.Folder)!.StartsWith("C", StringComparison.OrdinalIgnoreCase) ? @"D:\Other" : @"C:\Other";
        Assert.Equal(true, SettingsDiff.NeedsRebuild(before, Changed(s => s.Output.Folder = other)), "folder (on another drive)");
        Assert.Equal(true, SettingsDiff.NeedsRebuild(before, Changed(s => s.General.OnlyWhenGaming = !s.General.OnlyWhenGaming)), "games only");
    }
}
