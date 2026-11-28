using Kairos.App;

namespace Kairos.Tests;

public static class AppShellTests
{
    static readonly ScreenRect Monitor = new(0, 0, 2560, 1440);

    [Test]
    public static void Window_covering_monitor_is_fullscreen()
    {
        Assert.Equal(true, GameWatcher.IsFullscreen(new ScreenRect(0, 0, 2560, 1440), Monitor, "UnrealWindow"), "fullscreen");
        Assert.Equal(true, GameWatcher.IsFullscreen(new ScreenRect(-1, -1, 2561, 1441), Monitor, "SDL_app"), "oversized");
    }

    [Test]
    public static void Smaller_window_is_not_fullscreen()
    {
        Assert.Equal(false, GameWatcher.IsFullscreen(new ScreenRect(0, 0, 2560, 1400), Monitor, "Chrome_WidgetWin_1"), "maximized w/ taskbar");
    }

    [Test]
    public static void Desktop_and_shell_windows_are_never_games()
    {
        foreach (string cls in new[] { "Progman", "WorkerW", "Shell_TrayWnd" })
            Assert.Equal(false, GameWatcher.IsFullscreen(new ScreenRect(0, 0, 2560, 1440), Monitor, cls), cls);
    }

    /// <summary>
    /// "Only record while gaming" (a user's report): a maximized window with its title bar covers the screen when the taskbar
    /// hides itself, and a video in a browser or player fills it too; neither is a game. Kairos itself never is.
    /// </summary>
    [Test]
    public static void Only_a_real_full_screen_app_counts_as_a_game()
    {
        Assert.Equal(false, GameWatcher.IsFullscreen(new ScreenRect(-8, -8, 2568, 1448), Monitor, "CabinetWClass", framedMaximized: true),
            "a maximized window with a title bar (taskbar set to hide)");
        Assert.Equal(true, GameWatcher.IsFullscreen(new ScreenRect(0, 0, 2560, 1440), Monitor, "UnrealWindow", framedMaximized: false), "a borderless game");
        Assert.True(GameWatcher.IsGame("r5apex"), "a game");
        foreach (string notGame in new[] { "chrome", "msedge", "firefox", "brave", "vlc", "mpv", "wwahost", "msedgewebview2", "netflix", "Kairos", "explorer", ProcessList.SelfName })
            Assert.True(!GameWatcher.IsGame(notGame), notGame);
    }

    [Test]
    public static void Window_string_yields_decoded_exe_name()
    {
        Assert.Equal("Spotify", WindowTarget.ExeName("Spotify Premium:Chrome_WidgetWin_1:Spotify.exe"), "exe");
        Assert.Equal("obs64", WindowTarget.ExeName("OBS 32 - Profile#3A Untitled:Qt6111QWindowIcon:obs64.exe"), "encoded colon");
        Assert.Equal("Profile: Untitled", WindowTarget.Title("Profile#3A Untitled:Qt:x.exe"), "decoded title");
        Assert.Equal(null, WindowTarget.ExeName(""), "empty");
    }

    [Test]
    public static void Tray_menu_is_kept_while_its_inputs_do_not_change()
    {
        string a = TrayController.MenuKey(TrayState.Active, false, 30, paused: false, recording: false, "ar");
        string b = TrayController.MenuKey(TrayState.Active, false, 30, paused: false, recording: false, "ar");
        Assert.Equal(a, b, "same inputs");
        Assert.True(a != TrayController.MenuKey(TrayState.Paused, false, 30, paused: true, recording: false, "ar"), "pause changes menu");
        Assert.True(a != TrayController.MenuKey(TrayState.Active, true, 30, paused: false, recording: false, "ar"), "quick item changes menu");
        Assert.True(a != TrayController.MenuKey(TrayState.Active, false, 30, paused: false, recording: false, "en"), "language changes menu");
        Assert.True(a != TrayController.MenuKey(TrayState.Active, false, 30, paused: false, recording: false, "ar", canUndo: true), "a deletable last clip changes menu");
        Assert.True(a != TrayController.MenuKey(TrayState.Active, false, 30, paused: false, recording: false, "ar", canShare: true), "a shareable last clip changes menu");
        Assert.True(TrayController.MenuKey(TrayState.Active, false, 30, paused: false, recording: false, "ar", canShare: true, lastIsShot: true)
                    != TrayController.MenuKey(TrayState.Active, false, 30, paused: false, recording: false, "ar", canShare: true),
            "the last thing saved being a screenshot changes the menu (its share and delete items say so)");
        Assert.True(TrayController.MenuKey(TrayState.Active, false, 30, paused: false, recording: false, "ar", keys: "save=Alt+F8")
                    != TrayController.MenuKey(TrayState.Active, false, 30, paused: false, recording: false, "ar", keys: "save=Ctrl+F8"),
            "a new key changes the menu (each item shows its key)");
    }

    static readonly Dictionary<string, string> DefaultKeys =
        new Kairos.Settings.HotkeySettings().ByAction().Where(k => k.Key.Length > 0).ToDictionary(k => k.Id, k => k.Key);

    [Test]
    public static void The_tray_tip_says_the_state_and_the_key() => LanguageTests.WithLanguage("en", () =>
    {
        Assert.Equal("Kairos · Instant replay on (5:00) · Alt+F8 saves a clip", TrayController.Tip(TrayState.Active, false, 300, DefaultKeys), "on");
        Assert.Equal("Kairos · Instant replay on (2:00)", TrayController.Tip(TrayState.Active, false, 120, new Dictionary<string, string>()), "on, no save key");
        Assert.Equal("Kairos · Waiting for a game", TrayController.Tip(TrayState.Waiting, false, 300, DefaultKeys), "waiting");
        Assert.Equal("Kairos · Instant replay is paused · Alt+F6 resumes it", TrayController.Tip(TrayState.Paused, false, 300, DefaultKeys), "paused");
        Assert.Equal("Kairos · Instant replay is off", TrayController.Tip(TrayState.Paused, true, 300, DefaultKeys), "turned off in Capture");
        Assert.Equal("Kairos · Recording now · Alt+F7 stops it", TrayController.Tip(TrayState.Recording, false, 300, DefaultKeys), "recording");
        Assert.Equal("Kairos · Starting…", TrayController.Tip(TrayState.Starting, false, 300, DefaultKeys), "starting");
        Assert.Equal("Kairos · Something went wrong", TrayController.Tip(TrayState.Error, false, 300, DefaultKeys), "error");
    });

    /// <summary>Windows shows 127 characters of a tray tooltip (WinForms refuses more): every state, language and longest key fits.</summary>
    [Test]
    public static void Every_tray_tip_fits_in_every_language() => TestKit.OnSta(() => // WinForms parts on their own thread (see below)
    {
        var longest = DefaultKeys.ToDictionary(k => k.Key, _ => "Ctrl+Alt+Shift+F12");
        using var icon = new System.Windows.Forms.NotifyIcon(); // never shown
        foreach (var language in Text.Languages)
            LanguageTests.WithLanguage(language.Code, () =>
            {
                foreach (var state in Enum.GetValues<TrayState>())
                    foreach (bool off in new[] { false, true })
                    {
                        string tip = TrayController.Tip(state, off, 1200, longest);
                        Assert.True(tip.Length <= 127, $"{language.Code} {state}: {tip.Length} characters");
                        Assert.True(!tip.Contains('{'), $"{language.Code} {state}: every blank filled");
                        icon.Text = tip;
                    }
            });
    });

    /// <summary>The shell lays a tooltip out left to right: an Arabic one is one right-to-left run, so its parts keep their order.</summary>
    [Test]
    public static void An_arabic_tray_tip_keeps_its_reading_order()
    {
        string arabic = "", english = "";
        LanguageTests.WithLanguage("ar", () => arabic = TrayController.Tip(TrayState.Active, false, 300, DefaultKeys));
        LanguageTests.WithLanguage("en", () => english = TrayController.Tip(TrayState.Active, false, 300, DefaultKeys));
        Assert.True(arabic.StartsWith('\u202B') && arabic.EndsWith('\u202C'), "Arabic: wrapped right to left");
        Assert.True(arabic.Contains("Alt+F8") && arabic.Contains("Kairos"), "with the key and the name");
        Assert.True(!english.Contains('\u202B'), "English as it is");
    }

    /// <summary>
    /// Each action in the tray menu shows its key; while recording, the pause item shows the recording's pause key. On its own
    /// thread: a WinForms control puts WinForms' context on the thread that makes it, and a later test that waits on a task
    /// there would wait forever for that context's messages.
    /// </summary>
    [Test]
    public static void The_tray_menu_shows_each_actions_key() => TestKit.OnSta(() => LanguageTests.WithLanguage("en", () =>
    {
        string Keys(bool recording)
        {
            using var menu = TrayController.Menu(null, quickEnabled: false, 30, paused: false, recording, canUndo: false, canShare: false,
                recordingPaused: false, lastIsShot: false, update: null, DefaultKeys);
            return string.Join(" | ", menu.Items.OfType<System.Windows.Forms.ToolStripMenuItem>()
                .Where(i => !string.IsNullOrEmpty(i.ShortcutKeyDisplayString)).Select(i => $"{i.Text}={i.ShortcutKeyDisplayString}"));
        }
        Assert.Equal("Save clip=Alt+F8 | Take screenshot=Alt+F12 | Pause instant replay=Alt+F6 | Start recording=Alt+F7", Keys(recording: false), "idle");
        Assert.Equal("Save clip=Alt+F8 | Take screenshot=Alt+F12 | Pause recording=Alt+Shift+F7 | Stop recording=Alt+F7", Keys(recording: true), "recording");
    }));

    [Test]
    public static void Autostart_command_quotes_path_and_runs_in_background()
    {
        Assert.Equal("\"D:\\Kairos\\bin\\64bit\\Kairos.exe\" --background", Autostart.CommandFor(@"D:\Kairos\bin\64bit\Kairos.exe"), "command");
    }
}
