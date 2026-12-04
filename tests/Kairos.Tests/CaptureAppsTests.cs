using Kairos.App;
using Kairos.Engine;
using Kairos.Settings;
using Kairos.Ui;

namespace Kairos.Tests;

/// <summary>The Capture page's apps: their names read left to right in a right-to-left window.</summary>
public static class CaptureAppsTests
{
    [Test]
    public static void An_apps_name_keeps_its_brackets_in_a_right_to_left_window()
    {
        const string open = "Spotify:Chrome_WidgetWin_1:Spotify.exe", closed = "Old game:UnityWndClass:old.exe";
        Text.Language = "ar";
        try
        {
            var s = new AppSettings();
            s.Capture.Mode = CaptureMode.Window;
            s.Capture.Apps.AddRange([open, closed]);
            s.Normalize();
            var vm = new SettingsViewModel();
            vm.SeedSettings(s);
            vm.Seed(null, new CapsDto([], [new("[Spotify.exe]: Spotify", open), new("[notepad.exe]: Notes", "Notes:Notepad:notepad.exe")], [], [], [], "32.2.2"));
            static bool Wrapped(string label) => label.StartsWith('‎') && label.EndsWith('‎');
            Assert.True(vm.Windows.All(o => Wrapped(o.Label)), "the open windows to add");
            Assert.True(vm.ChosenApps.All(o => Wrapped(o.Label)), "the chosen apps, open and closed");
            Assert.Equal(2, vm.ChosenApps.Count, "both chosen apps listed");
        }
        finally
        {
            Text.Language = "en";
        }
    }

    [Test]
    public static void A_chosen_app_is_named_by_its_app_not_its_old_title()
    {
        var s = new AppSettings();
        s.Capture.Mode = CaptureMode.Window;
        s.Capture.Apps.AddRange(["#channel | Server - Discord:Chrome_WidgetWin_1:Discord.exe", "Some page - Brave:Chrome_WidgetWin_1:brave.exe"]);
        s.Normalize();
        var vm = new SettingsViewModel();
        vm.SeedSettings(s);
        vm.Seed(null, new CapsDto([], [new("Discord", "#other | Other - Discord:Chrome_WidgetWin_1:Discord.exe")], [], [], [], "32.2.2"));
        Assert.Equal("Discord", vm.ChosenApps[0].Label.Trim('‎'), "open: the app's name, though its title changed");
        Assert.Equal("brave", vm.ChosenApps[1].Label.Trim('‎'), "closed: the exe's name, not the page it was on");
    }

    [Test]
    public static void An_app_is_named_from_its_exe()
    {
        Assert.Equal("Steam", WindowTarget.AppName("steamwebhelper"), "Steam's window is its web helper's");
        Assert.Equal("kairos-missing", WindowTarget.AppName("kairos-missing"), "not running: the exe's name");
        var listed = WindowTarget.AppWindows([("[x.exe]: x", "Title:Cls:kairos-missing.exe")]);
        Assert.True(listed.Any(w => w is { Name: "kairos-missing", Value: "Title:Cls:kairos-missing.exe" }), "OBS's windows kept, named by app");
    }

    /// <summary>
    /// Windows 10 draws a yellow frame around a window recorded with Windows's own capture (Apps), and no app can turn
    /// it off there (Windows 11 lets Kairos turn it off): the Capture page says so, only on Windows 10 with Apps chosen.
    /// </summary>
    [Test]
    public static void Only_windows_10_with_apps_chosen_says_the_yellow_frame_is_not_in_the_clip()
    {
        bool was = WindowsCaptureFrame.Shown;
        try
        {
            var s = new AppSettings();
            s.Capture.Mode = CaptureMode.Window;
            var vm = new SettingsViewModel();
            vm.SeedSettings(s);
            WindowsCaptureFrame.Shown = true; // Windows 10
            Assert.True(vm.AppsYellowFrame, "Windows 10, Apps: said");
            vm.Mode = CaptureMode.Screen;
            Assert.True(!vm.AppsYellowFrame, "Windows 10, Games and screen: not said");
            vm.Mode = CaptureMode.Window;
            WindowsCaptureFrame.Shown = false; // Windows 11: Kairos turns the frame off
            Assert.True(!vm.AppsYellowFrame, "Windows 11, Apps: not said");
        }
        finally
        {
            WindowsCaptureFrame.Shown = was;
        }
    }

    /// <summary>
    /// Apps records at the primary screen's size (<see cref="SceneRules.CanvasScreen"/>), so the Quality page offers that
    /// screen's sizes, not those of a portrait screen picked once in Full screen and hidden in Apps.
    /// </summary>
    [Test]
    public static void Apps_offers_the_primary_screens_sizes_not_the_hidden_full_screen_choice()
    {
        var s = new AppSettings();
        s.Capture.Mode = CaptureMode.Window;
        s.Capture.Apps.Add("VALORANT:UnrealWindow:VALORANT-Win64-Shipping.exe");
        s.Capture.MonitorId = "id-lg";
        s.Normalize();
        var vm = new SettingsViewModel();
        vm.SeedSettings(s);
        vm.Seed(null, new CapsDto([new("id-lg", "LG FULL HD: 1080x1920 @ 2560,0", 1080, 1920, false),
            new("id-samsung", "LS27AG55x: 2560x1440 @ 0,0 (Primary Monitor)", 2560, 1440, true)], [], [], [], [], "32.2.2"));
        Assert.True(vm.Resolutions[0].Label.Contains("2560×1440"), "Apps: the primary's own size");
        Assert.Equal("", vm.ResolutionHint, "no 4K note for the 1440p primary");
        vm.Mode = CaptureMode.Screen;
        Assert.True(vm.Resolutions[0].Label.Contains("1080×1920"), "Full screen: the screen chosen there");
        vm.Mode = CaptureMode.Window;
        Assert.True(vm.Resolutions[0].Label.Contains("2560×1440"), "Apps again: the primary's");
    }

    /// <summary>
    /// The frame rate note reads the screen each mode records (its own refresh rate), not the one the engine was built
    /// for when the page opened: a switch to Apps warned of the 60 Hz portrait screen it no longer records.
    /// </summary>
    [Test]
    public static void The_frame_rate_note_follows_the_screen_each_mode_records()
    {
        Text.Language = "en";
        var s = new AppSettings();
        s.Capture.MonitorId = "id-lg";
        s.Normalize();
        var vm = new SettingsViewModel();
        vm.SeedSettings(s);
        vm.Seed(null, new CapsDto([new("id-lg", "LG FULL HD: 1080x1920 @ 2560,0", 1080, 1920, false, Hz: 60),
            new("id-samsung", "LS27AG55x: 2560x1440 @ 0,0 (Primary Monitor)", 2560, 1440, true, Hz: 165)], [], [], [], [], "32.2.2", RefreshHz: 165));
        vm.Fps = 120;
        Assert.Equal("Your screen shows 60 frames a second: more are never seen", vm.FpsWarning, "Full screen: the 60 Hz screen chosen there");
        vm.Mode = CaptureMode.Window;
        Assert.Equal("", vm.FpsWarning, "Apps: the 165 Hz primary it records");
        vm.Seed(null, new CapsDto([new("id-lg", "LG FULL HD: 1080x1920 @ 2560,0", 1080, 1920, false)], [], [], [], [], "32.2.2", RefreshHz: 60));
        Assert.Equal("Your screen shows 60 frames a second: more are never seen", vm.FpsWarning, "no rate per screen: the engine's, as before");
    }

    /// <summary>
    /// The Capture page's mode is two buttons side by side, Full screen (the default) then Apps, and the rows under it
    /// follow it: two big cards read as two pages, a list for two choices hid them (the owner's choices, 2026-11-24).
    /// </summary>
    [Test]
    public static void The_capture_mode_is_full_screen_by_default()
    {
        string was = Text.Language;
        try
        {
            Text.Language = "en";
            var vm = new SettingsViewModel();
            vm.SeedSettings(new AppSettings());
            Assert.Equal("Full screen", Text.Get("mode.screen"), "no longer \"Games and screen\"");
            Assert.True(vm.Mode == CaptureMode.Screen, "full screen by default");
        }
        finally
        {
            Text.Language = was;
        }
    }

    /// <summary>Windows 10 copies the screen with DXGI where it can (<see cref="WindowsCaptureFrame.ScreenMethod"/>).</summary>
    [Test]
    public static void Windows_10_copies_the_screen_without_the_yellow_frame_when_it_can()
    {
        Assert.Equal(1L, WindowsCaptureFrame.ScreenMethod(wgc: false, frameShown: true, dxgiCopies: true), "Windows 10, DXGI copies the screen: DXGI");
        Assert.Equal(0L, WindowsCaptureFrame.ScreenMethod(wgc: false, frameShown: true, dxgiCopies: false), "Windows 10, DXGI cannot: Automatic (WGC)");
        Assert.Equal(0L, WindowsCaptureFrame.ScreenMethod(wgc: false, frameShown: false, dxgiCopies: true), "Windows 11: Automatic, as before");
        Assert.Equal(2L, WindowsCaptureFrame.ScreenMethod(wgc: true, frameShown: true, dxgiCopies: true), "DXGI was black: WGC");
    }

    /// <summary>
    /// A chosen sure game is hooked in its window too, and its window capture let go while the hook gives the picture:
    /// the hook copies at most twice the recording's rate, Windows's capture every screen refresh.
    /// </summary>
    [Test]
    public static void A_chosen_game_is_hooked_even_in_a_window()
    {
        Assert.True(AppTargets.HookWindow(AppKind.Game, open: true, fullscreen: false, windowPicture: true), "windowed, its window gives a picture");
        Assert.True(AppTargets.HookGivesPicture(AppKind.Game, fullscreen: false), "the hook gives the picture: the window capture goes");
        Assert.True(AppTargets.HookWindow(AppKind.Game, open: true, fullscreen: true, windowPicture: false), "full screen");
        Assert.True(!AppTargets.HookWindow(AppKind.Game, open: false, fullscreen: false, windowPicture: false), "closed: nothing to hook");
    }

    /// <summary>
    /// Any other app keeps its window capture in a window: an unknown one is hooked only full screen or when its window
    /// gives no picture (and then its window is kept, coming back the moment it does); a known non-game or an overlay never.
    /// </summary>
    [Test]
    public static void A_chosen_app_that_is_no_game_keeps_its_window_capture()
    {
        Assert.True(!AppTargets.HookWindow(AppKind.Unknown, open: true, fullscreen: false, windowPicture: true), "unknown, windowed");
        Assert.True(AppTargets.HookWindow(AppKind.Unknown, open: true, fullscreen: true, windowPicture: true), "unknown, full screen");
        Assert.True(AppTargets.HookGivesPicture(AppKind.Unknown, fullscreen: true), "full screen: its hook gives the picture");
        Assert.True(AppTargets.HookWindow(AppKind.Unknown, open: true, fullscreen: false, windowPicture: false), "unknown, its window gives no picture");
        Assert.True(!AppTargets.HookGivesPicture(AppKind.Unknown, fullscreen: false), "but its window is kept");
        foreach (var kind in new[] { AppKind.NotGame, AppKind.Overlay })
        {
            Assert.True(!AppTargets.HookWindow(kind, open: true, fullscreen: true, windowPicture: false), $"{kind}: never hooked");
            Assert.True(!AppTargets.HookGivesPicture(kind, fullscreen: true), $"{kind}: its window gives the picture");
        }
    }
}
