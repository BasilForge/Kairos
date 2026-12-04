using Kairos.App;
using Kairos.Engine;
using Kairos.Settings;

namespace Kairos.Tests;

/// <summary>What the canvas shows when the chosen capture has no picture: the screen, never black.</summary>
public static class SceneRulesTests
{
    /// <summary>An app the game capture may hook, known by its name alone (<see cref="GameDetect"/>).</summary>
    static bool MayHook(string exe) => GameDetect.MayHook(GameDetect.Kind(exe, null));

    [Test]
    public static void Window_mode_without_a_window_records_the_screen()
    {
        Assert.Equal(CaptureMode.Screen, SceneRules.BuildMode(new CaptureSettings { Mode = CaptureMode.Window, Apps = [] }), "empty");
        Assert.Equal(CaptureMode.Screen, SceneRules.BuildMode(new CaptureSettings { Mode = CaptureMode.Window, Apps = ["  "] }), "blank");
        Assert.Equal(CaptureMode.Window, SceneRules.BuildMode(new CaptureSettings { Mode = CaptureMode.Window, Apps = ["VALORANT:UnrealWindow:VALORANT-Win64-Shipping.exe"] }), "chosen");
        Assert.Equal(CaptureMode.Screen, SceneRules.BuildMode(new CaptureSettings { Mode = CaptureMode.Game }), "Games before 1.2: games and screen");
    }

    /// <summary>
    /// Apps shows no screen picker: its canvas is the primary screen's, never the one Full screen keeps. A VALORANT player
    /// had once picked his portrait LG there, so every Apps clip came out 810x1440 with the game a thin band in it.
    /// </summary>
    [Test]
    public static void Apps_take_the_primary_screen_not_the_hidden_full_screen_choice()
    {
        const string lg = "id-lg";
        var apps = new CaptureSettings { Mode = CaptureMode.Window, Apps = ["VALORANT:UnrealWindow:VALORANT-Win64-Shipping.exe"], MonitorId = lg };
        var full = new CaptureSettings { Mode = CaptureMode.Screen, MonitorId = lg };
        Assert.Equal("", SceneRules.CanvasScreen(apps), "Apps: the primary");
        Assert.Equal("", SceneRules.CanvasScreen(new CaptureSettings { Mode = CaptureMode.Window, Apps = [], MonitorId = lg }), "Apps with no app chosen: the primary too");
        Assert.Equal(lg, SceneRules.CanvasScreen(full), "Full screen: the screen chosen there");

        List<MonitorInfo> screens =
        [
            new(lg, "LG FULL HD: 1080x1920 @ 2560,0", 1080, 1920, false),
            new("id-samsung", "LS27AG55x: 2560x1440 @ 0,0 (Primary Monitor)", 2560, 1440, true),
        ];
        var canvas = VideoMath.PickMonitor(screens, SceneRules.CanvasScreen(apps))!;
        Assert.Equal((2560, 1440), VideoMath.OutputSize(canvas.Width, canvas.Height, OutputResolution.P1440), "Apps at 1440p: the primary's 16:9, the game fills it");
        var chosen = VideoMath.PickMonitor(screens, SceneRules.CanvasScreen(full))!;
        Assert.Equal((810, 1440), VideoMath.OutputSize(chosen.Width, chosen.Height, OutputResolution.P1440), "Full screen on the LG: portrait, as chosen");
    }

    /// <summary>"Only record while gaming" shows in Games and screen only, and only there does the replay wait for a game.</summary>
    [Test]
    public static void Only_while_gaming_waits_in_games_and_screen_only()
    {
        foreach (var mode in new[] { CaptureMode.Screen, CaptureMode.Window })
        {
            var s = new AppSettings();
            s.Capture.Mode = mode;
            s.General.OnlyWhenGaming = true;
            Assert.Equal(mode == CaptureMode.Screen, SceneRules.PausesWithoutGame(s), $"{mode}, on");
            s.General.OnlyWhenGaming = false;
            Assert.True(!SceneRules.PausesWithoutGame(s), $"{mode}, off: it keeps recording");
        }
    }

    /// <summary>
    /// A game Kairos cannot hook (run as administrator, guarded) in front on a second screen: Games and screen records that
    /// screen once the game stays there 3 s, and the chosen one once it has been gone 3 s (a click elsewhere moves nothing).
    /// </summary>
    [Test]
    public static void An_unhookable_game_on_another_screen_takes_that_screen()
    {
        var t0 = new DateTime(2026, 11, 9, 1, 0, 0, DateTimeKind.Utc);
        var other = new OtherScreen();
        Assert.True(!other.Update(null, t0) && other.Device == null, "no such game: the chosen screen");
        Assert.True(!other.Update(@"\\.\DISPLAY2", t0.AddSeconds(1)), "just came: an overlay's wait");
        Assert.True(!other.Update(@"\\.\DISPLAY2", t0.AddSeconds(3)), "2 s");
        Assert.True(other.Update(@"\\.\display2", t0.AddSeconds(4)) && other.Device == @"\\.\DISPLAY2", "3 s there, any case: that screen");
        Assert.True(!other.Update(null, t0.AddSeconds(5)) && !other.Update(null, t0.AddSeconds(7)), "a click elsewhere for 2 s: kept");
        Assert.True(!other.Update(@"\\.\DISPLAY2", t0.AddSeconds(8)) && other.Device == @"\\.\DISPLAY2", "back in the game");
        Assert.True(!other.Update(null, t0.AddSeconds(9)) && !other.Update(null, t0.AddSeconds(11)), "left: waiting");
        Assert.True(other.Update(null, t0.AddSeconds(12)) && other.Device == null, "gone 3 s: the chosen screen again");
        Assert.True(!other.Update(@"\\.\DISPLAY3", t0.AddSeconds(13)) && !other.Update(@"\\.\DISPLAY2", t0.AddSeconds(15)), "moved on: its wait starts again");
        Assert.True(!other.Update(@"\\.\DISPLAY2", t0.AddSeconds(17)) && other.Update(@"\\.\DISPLAY2", t0.AddSeconds(18)), "3 s on the new one");
    }

    /// <summary>
    /// "Only the app or game sound" with all the PC's sound together: the game capture's own sound in Games and screen
    /// (it was hidden in Full screen), the apps' own in Apps, and never with each app on its own row.
    /// </summary>
    [Test]
    public static void Game_sound_only_is_the_game_captures_own_sound_in_games_and_screen()
    {
        static AppSettings Made(CaptureMode mode, AudioLayout layout, bool only) =>
            new() { Capture = new CaptureSettings { Mode = mode }, Audio = new AudioSettings { Layout = layout, SourceAudioOnly = only } };
        Assert.True(SceneRules.GameSoundOnly(Made(CaptureMode.Screen, AudioLayout.Together, true)), "games and screen, together, on");
        Assert.True(!SceneRules.GameSoundOnly(Made(CaptureMode.Screen, AudioLayout.Together, false)), "off: all the PC's sound");
        Assert.True(!SceneRules.GameSoundOnly(Made(CaptureMode.Window, AudioLayout.Together, true)), "Apps: the apps' own sound instead");
        Assert.True(!SceneRules.GameSoundOnly(Made(CaptureMode.Screen, AudioLayout.Separate, true)), "each app on its own: rows, not this switch");
    }

    [Test]
    public static void A_window_that_is_gone_shows_the_screen_after_two_checks()
    {
        var w = new WindowPresence();
        Assert.True(!w.Update(false) && !w.ShowScreen, "one miss: a window still starting");
        Assert.True(w.Update(false) && w.ShowScreen, "two misses: the screen");
        Assert.True(!w.Update(false) && w.ShowScreen, "still gone: no change");
    }

    [Test]
    public static void A_window_that_comes_back_hides_the_screen_at_once()
    {
        var w = new WindowPresence();
        w.Update(false);
        w.Update(false);
        Assert.True(w.Update(true) && !w.ShowScreen, "a picture hides the screen on the first check");
    }

    [Test]
    public static void A_window_missing_at_the_start_shows_the_screen_at_once()
    {
        var w = new WindowPresence(showScreen: true);
        Assert.True(w.ShowScreen, "closed when recording starts: the screen from the first frame");
        Assert.True(w.Update(true) && !w.ShowScreen, "the app opens: its window at once");
    }

    [Test]
    public static void A_window_counts_the_way_obs_finds_it()
    {
        // OBS's window capture (priority 2) goes by the exe: a visible top-level window that is not a tool window. A
        // minimized window counts: it keeps its last picture (recording the desktop instead would show other windows).
        Assert.True(WindowTarget.Counts(visible: true, style: 0, exStyle: 0), "an app window");
        Assert.True(WindowTarget.Counts(visible: true, style: 0x20000000 /* WS_MINIMIZE */, exStyle: 0), "minimized: still the app's");
        Assert.True(!WindowTarget.Counts(visible: false, style: 0, exStyle: 0), "hidden");
        Assert.True(!WindowTarget.Counts(visible: true, style: 0, exStyle: 0x80 /* WS_EX_TOOLWINDOW */), "a tool window");
        Assert.True(!WindowTarget.Counts(visible: true, style: 0x40000000 /* WS_CHILD */, exStyle: 0), "a child window");
        Assert.True(!WindowTarget.IsOpen("Kairos selftest:none:kairos-missing.exe"), "an app that isn't running");
        Assert.True(!WindowTarget.IsOpen(""), "no app chosen");
    }

    [Test]
    public static void Clips_go_under_the_chosen_app_only_while_it_is_recorded()
    {
        var c = new CaptureSettings { Mode = CaptureMode.Window, Apps = ["VALORANT:UnrealWindow:VALORANT-Win64-Shipping.exe"] };
        Assert.True(SceneRules.RecordsChosenWindow(c, captureNotice: null), "its window is recorded");
        Assert.True(!SceneRules.RecordsChosenWindow(c, "status.captureGone"), "closed: the screen is recorded, filed like it");
        Assert.True(!SceneRules.RecordsChosenWindow(new CaptureSettings { Mode = CaptureMode.Screen }, null), "full screen");
        Assert.True(!SceneRules.RecordsChosenWindow(new CaptureSettings { Mode = CaptureMode.Window, Apps = [] }, null), "no app chosen");
    }

    /// <summary>
    /// Games run as administrator (or guarded by their anti-cheat) cannot be opened, so not hooked: libobs tried every
    /// 2 s for ever (a user's log, 6,000 lines). Kairos tells them apart first and leaves them to the screen.
    /// </summary>
    [Test]
    public static void Games_kairos_cannot_open_are_told_apart()
    {
        Assert.True(ProcessList.CanBeHooked((uint)Environment.ProcessId), "a process of the user's own");
        Assert.True(!ProcessList.CanBeHooked(4), "the System process: no rights, as a game run as administrator");
        Assert.Equal(ProcessList.SelfName, ProcessList.NameOf((uint)Environment.ProcessId), "its name from the snapshot");
        Assert.Equal(null, ProcessList.NameOf(uint.MaxValue - 2), "none: null");
    }

    [Test]
    public static void The_running_list_has_this_process()
    {
        string self = Path.GetFileNameWithoutExtension(Environment.ProcessPath!);
        Assert.True(ProcessList.Any((_, name) => name.Equals(self, StringComparison.OrdinalIgnoreCase)), "the test runner itself");
        Assert.True(!ProcessList.Any((_, name) => name == "kairos-no-such-process"), "a name nothing has");
    }

    [Test]
    public static void A_screen_pipeline_has_no_capture_notice()
    {
        // Not built (no libobs here) and so not disposed: a new pipeline starts with nothing to say.
        var pipeline = new CapturePipeline(new AppSettings());
        Assert.Equal(null, pipeline.CaptureNotice, "nothing to say about the full screen");
    }

    /// <summary>
    /// A fullscreen game over the screen (or the chosen app's own window): the layer takes the game's window when it fills
    /// the screen, shows once it has a picture, hides on alt-tab, and hooks again when no picture comes for 8 s.
    /// </summary>
    [Test]
    public static void The_game_layer_follows_the_fullscreen_window()
    {
        var t0 = new DateTime(2026, 10, 20, 1, 0, 0, DateTimeKind.Utc);
        var layer = new GameOverlay();
        Assert.Equal((null, false), layer.Update(null, hasPicture: false, t0), "no game: nothing hooked, nothing shown");
        Assert.Equal(("VALORANT:UnrealWindow:VALORANT-Win64-Shipping.exe", false),
            layer.Update("VALORANT:UnrealWindow:VALORANT-Win64-Shipping.exe", false, t0), "a game fills the screen: it is targeted");
        Assert.Equal((null, true), layer.Update("VALORANT:UnrealWindow:VALORANT-Win64-Shipping.exe", true, t0.AddSeconds(1)), "its picture shows");
        Assert.Equal((null, false), layer.Update(null, true, t0.AddSeconds(2)), "alt-tab: the desktop shows at once, the target is kept");
        Assert.Equal((null, true), layer.Update("VALORANT:UnrealWindow:VALORANT-Win64-Shipping.exe", true, t0.AddSeconds(3)), "back in the game");
        Assert.Equal((null, false), layer.Update("Other:Cls:other.exe", true, t0.AddSeconds(4)), "another game over the one with a picture: not yet");
        Assert.Equal(("Other:Cls:other.exe", false), layer.Update("Other:Cls:other.exe", true, t0.AddSeconds(7)), "3 s in front: targeted anew");
        Assert.Equal((null, false), layer.Update("Other:Cls:other.exe", false, t0.AddSeconds(11)), "waiting for its picture");
        Assert.Equal(("Other:Cls:other.exe", false), layer.Update("Other:Cls:other.exe", false, t0.AddSeconds(16)), "8 s without a picture: hooked again");
        Assert.Equal((null, false), layer.Update("Other:Cls:other.exe", false, t0.AddSeconds(17)), "and waits again");
    }

    /// <summary>
    /// A user's RTX 3060 Ti in ARC Raiders: the screen was copied under the hooked game, every picture of the game taken
    /// twice, and the encoder skipped 76-99 % of them (a frozen picture with sound). The screen is copied only while no
    /// game gives its picture (what OBS does with a game capture alone), and then always: never black, even with "Only
    /// record while gaming" (the replay waits for a game instead; a game Kairos cannot hook is recorded from the screen).
    /// </summary>
    [Test]
    public static void The_screen_records_whenever_no_game_gives_a_picture()
    {
        Assert.True(!SceneRules.ScreenUnderGame(gamePicture: true), "the game shows: not copied");
        Assert.True(SceneRules.ScreenUnderGame(gamePicture: false), "no game, or one that gives no picture: the screen");
        Assert.True(!MayHook("SnippingTool") && !MayHook("snippingtool"), "the snipping tool's overlay is never hooked");
        Assert.True(!MayHook("Kairos"), "Kairos's own player in full screen is no game");
        Assert.True(MayHook("PioneerGame"), "ARC Raiders is");
    }

    /// <summary>
    /// Full screen records the screen: a user alt-tabbed from their game to the desktop and VLC, and the clips and
    /// screenshots held the game behind (the owner, 2026-12-01). Another app in front lets the game's hook go.
    /// </summary>
    [Test]
    public static void Alt_tabbing_out_of_the_game_records_the_screen()
    {
        Assert.True(SceneRules.LeftGame("ffplay", "explorer"), "the desktop in front: the screen");
        Assert.True(SceneRules.LeftGame("re9", "vlc"), "another app in front: the screen");
        Assert.True(!SceneRules.LeftGame("re9", "RE9"), "the game itself in front, in a window or not: the game");
        Assert.True(!SceneRules.LeftGame("re9", null), "the app in front not known: left as it was");
        Assert.True(!SceneRules.LeftGame(null, "vlc"), "no game kept: nothing to leave");
    }

    [Test]
    public static void A_window_string_is_written_the_way_libobs_reads_it()
    {
        Assert.Equal("VALORANT  #3A #22 1:UnrealWindow:VALORANT-Win64-Shipping.exe",
            Kairos.App.WindowTarget.Encode("VALORANT  : # 1", "UnrealWindow", "VALORANT-Win64-Shipping.exe"), "':' and '#' escaped");
        Assert.Equal("VALORANT-Win64-Shipping", Kairos.App.WindowTarget.ExeName(Kairos.App.WindowTarget.Encode("a:b", "c", "VALORANT-Win64-Shipping.exe")), "read back");
    }

    [Test]
    public static void A_game_whose_title_changes_is_not_hooked_again()
    {
        var t0 = new DateTime(2026, 10, 20, 1, 0, 0, DateTimeKind.Utc);
        var layer = new GameOverlay();
        Assert.Equal(("Game 60 fps:Cls:game.exe", false), layer.Update("Game 60 fps:Cls:game.exe", false, t0), "targeted");
        Assert.Equal((null, false), layer.Update("Game 59 fps:Cls:game.exe", false, t0.AddSeconds(1)), "its title changed: the same window, no new hook");
        Assert.Equal((null, true), layer.Update("Game 61 fps:Cls:game.exe", true, t0.AddSeconds(2)), "its picture shows");
        Assert.Equal((null, false), layer.Update("Game:Other:other.exe", true, t0.AddSeconds(3)), "another window: not at once");
        Assert.Equal(("Game:Other:other.exe", false), layer.Update("Game:Other:other.exe", true, t0.AddSeconds(6)), "3 s in front: targeted anew");
    }

    /// <summary>
    /// An overlay over a hooked game (NVIDIA's Alt+Z, the Game Bar, a full-screen app clicked on a second screen) does not
    /// take the game's capture: another window takes it only after 3 s in front, and the overlay hosts never.
    /// </summary>
    [Test]
    public static void An_overlay_over_a_hooked_game_does_not_take_its_capture()
    {
        var t0 = new DateTime(2026, 10, 30, 1, 0, 0, DateTimeKind.Utc);
        const string game = "Cyberpunk 2077:Cls:Cyberpunk2077.exe", overlay = "Overlay:Cls:other.exe";
        var layer = new GameOverlay();
        Assert.Equal((game, false), layer.Update(game, false, t0), "the game: targeted");
        Assert.Equal((null, true), layer.Update(game, true, t0.AddSeconds(1)), "hooked");
        Assert.Equal((null, false), layer.Update(overlay, true, t0.AddSeconds(2)), "an overlay comes up: the game keeps its capture");
        Assert.Equal((null, false), layer.Update(overlay, true, t0.AddSeconds(4)), "2 s on: still the game's");
        Assert.Equal((null, true), layer.Update(game, true, t0.AddSeconds(5)), "the overlay goes: the game, never hooked again");
        Assert.Equal((null, false), layer.Update(overlay, true, t0.AddSeconds(6)), "up again: its 3 s start over");
        Assert.Equal((null, false), layer.Update(overlay, true, t0.AddSeconds(8)), "2 s on");
        Assert.Equal((overlay, false), layer.Update(overlay, true, t0.AddSeconds(9)), "3 s in front: a window of its own, taken");
        foreach (string host in new[] { "NVIDIA Overlay", "NVIDIA Share", "GameBar", "GameBarFTServer", "RadeonSoftware", "Overwolf" })
            Assert.True(!MayHook(host), $"{host}: an overlay, never hooked");
    }

    /// <summary>
    /// A user's Call of Duty took the hook and dropped it, again and again: hooked anew every 8 s for four hours (1,900
    /// tries, a 3 MB log). With no picture the waits double, up to five minutes; a picture starts them over.
    /// </summary>
    [Test]
    public static void A_game_that_never_gives_a_picture_is_hooked_less_and_less_often()
    {
        var t0 = new DateTime(2026, 10, 24, 0, 0, 0, DateTimeKind.Utc);
        const string cod = "Call of Duty:Cls:cod.exe";
        var layer = new GameOverlay();
        var at = t0;
        Assert.Equal((cod, false), layer.Update(cod, false, at), "targeted");
        var waits = new List<double>();
        for (int s = 1; s <= 3600 && waits.Count < 8; s++)
            if (layer.Update(cod, false, t0.AddSeconds(s)).Retarget != null)
            {
                waits.Add((t0.AddSeconds(s) - at).TotalSeconds);
                at = t0.AddSeconds(s);
            }
        Assert.Equal("8,16,32,64,128,256,300,300", string.Join(",", waits), "the waits double up to five minutes");
        Assert.Equal((null, true), layer.Update(cod, true, at.AddSeconds(1)), "a picture at last");
        Assert.Equal((cod, false), layer.Update(cod, false, at.AddSeconds(10)), "lost again: 8 s again");
    }

    [Test]
    public static void Browsers_and_players_in_fullscreen_are_not_hooked_as_games()
    {
        Assert.True(!MayHook("brave") && !MayHook("chrome") && !MayHook("msedge") && !MayHook("firefox"),
            "a browser in F11: left to the screen (OBS leaves them too)");
        Assert.True(!MayHook("vlc") && !MayHook("explorer") && !MayHook("Discord"), "players and the shell too");
        Assert.True(!MayHook("claude") && !MayHook("Code") && !MayHook("Spotify"), "desktop apps on a browser engine too");
        Assert.True(MayHook("VALORANT-Win64-Shipping") && MayHook("r5apex"), "games are hooked");
    }

    [Test]
    public static void The_chosen_app_in_front_is_recorded()
    {
        string[] apps = ["Roblox:WINDOWSCLIENT:RobloxPlayerBeta.exe", "Minecraft:GLFW30:javaw.exe"];
        var open = new HashSet<string> { "RobloxPlayerBeta", "javaw" };
        bool IsOpen(string w) => open.Contains(WindowTarget.ExeName(w)!);
        Assert.Equal(apps[1], AppTargets.Pick(apps, "javaw", IsOpen, apps[0]), "the one in front");
        Assert.Equal(apps[1], AppTargets.Pick(apps, "discord", IsOpen, apps[1]), "another app in front: the last one stays");
        open.Remove("javaw");
        Assert.Equal(apps[0], AppTargets.Pick(apps, "discord", IsOpen, apps[1]), "it closed: an open one");
        open.Clear();
        Assert.Equal(apps[1], AppTargets.Pick(apps, null, IsOpen, apps[1]), "none open: kept (the screen shows)");
        Assert.Equal(apps[0], AppTargets.Pick(apps, null, IsOpen, null), "none yet: the first");
        Assert.Equal(null, AppTargets.Pick([], "javaw", IsOpen, null), "no apps");
    }

    /// <summary>
    /// The scene stayed on the canvas while nothing recorded (paused, waiting for a game), so every capture kept copying:
    /// the screen, the Apps window at the screen's rate, a game's hook. It is attached only while something records.
    /// </summary>
    [Test]
    public static void The_picture_is_attached_only_while_something_records()
    {
        Assert.True(SceneRules.Attached(bufferWanted: true, recording: false), "the replay runs");
        Assert.True(!SceneRules.Attached(bufferWanted: false, recording: false), "paused or waiting for a game: let go");
        Assert.True(SceneRules.Attached(bufferWanted: false, recording: true), "a full recording alone");
        Assert.True(SceneRules.Attached(bufferWanted: true, recording: true), "both");
        Assert.True(!new CapturePipeline(new AppSettings()).PictureAttached, "a pipeline starts let go: nothing records yet");
    }

    /// <summary>
    /// The black check read a scene attached a moment before as black (a screen copy has its size before its first frame)
    /// and would have switched the screen to Windows Graphics Capture: a look counts only once the scene has settled.
    /// </summary>
    [Test]
    public static void A_black_check_ignores_a_scene_just_attached()
    {
        Assert.True(!SceneRules.LookCounts(attached: true, TimeSpan.Zero), "just attached: no look");
        Assert.True(!SceneRules.LookCounts(attached: true, TimeSpan.FromMilliseconds(300)), "within the pre-roll: no look");
        Assert.True(SceneRules.LookCounts(attached: true, SceneRules.AttachSettle), "settled: the look counts");
        Assert.True(!SceneRules.LookCounts(attached: false, TimeSpan.FromMinutes(5)), "let go: the canvas holds nothing");
        Assert.True(!new CapturePipeline(new AppSettings()).PictureSettled, "a pipeline starts let go: nothing settled");
    }

    [Test]
    public static void A_second_source_of_one_name_gets_a_number_of_its_own()
    {
        var names = new SourceNames();
        Assert.Equal("Desktop audio", names.Next("Desktop audio"), "the first keeps its name: libobs's lines are read by it");
        Assert.Equal("Other sounds,Other sounds 2,Other sounds 3", string.Join(",", names.Next("Other sounds"), names.Next("Other sounds"), names.Next("Other sounds")),
            "one source a process: each later one numbered here, so libobs has nothing to rename");
        Assert.Equal("Screen", names.Next("Screen"), "each name counts on its own");
    }

    [Test]
    public static void The_screen_is_watched_while_it_is_the_picture_in_both_modes()
    {
        Assert.True(SceneRules.ScreenIsPicture(CaptureMode.Screen, showScreen: false, gamePicture: false), "Games and screen, no game");
        Assert.True(!SceneRules.ScreenIsPicture(CaptureMode.Screen, showScreen: false, gamePicture: true), "a game gives the picture: the screen is not even copied");
        Assert.True(SceneRules.ScreenIsPicture(CaptureMode.Window, showScreen: true, gamePicture: false), "One app: the screen stands in for the app");
        Assert.True(!SceneRules.ScreenIsPicture(CaptureMode.Window, showScreen: false, gamePicture: false), "One app: its own window is never watched");
        Assert.True(!SceneRules.ScreenIsPicture(CaptureMode.Window, showScreen: true, gamePicture: true), "One app: its game layer gives the picture");
    }
}
