using Kairos.Settings;

namespace Kairos.Tests;

public static class SettingsTests
{
    static string TempFile() => Path.Combine(Path.GetTempPath(), "kairos-tests", Guid.NewGuid().ToString("N"), "settings.json");

    [Test]
    public static void Defaults_match_spec()
    {
        var s = new AppSettings();
        Assert.Equal(CaptureMode.Screen, s.Capture.Mode, "mode");
        Assert.Equal(300, s.Replay.Seconds, "buffer seconds");
        Assert.Equal(OutputResolution.P1440, s.Video.Resolution, "resolution");
        Assert.Equal(60, s.Video.Fps, "fps");
        Assert.Equal(VideoCodec.H264, s.Video.Codec, "codec: H.264, plays everywhere");
        Assert.Equal(false, s.Video.Hdr, "HDR clips off: SDR, as the screen shows it");
        Assert.Equal(QualityPreset.Ultra, s.Video.Quality, "quality");
        Assert.Equal(true, s.Audio.System, "system audio");
        Assert.Equal(true, s.Audio.Mic, "mic on");
        Assert.Equal("default", s.Audio.MicDevice, "windows default mic");
        Assert.Equal("default", s.Audio.SystemDevice, "windows default output");
        Assert.Equal(true, s.Audio.SeparateTracks, "separate tracks");
        Assert.Equal("Alt+F8", s.Hotkeys.Save, "save hotkey");
        Assert.Equal("Alt+F6", s.Hotkeys.ToggleBuffer, "toggle hotkey");
        Assert.Equal("Alt+F7", s.Hotkeys.Record, "record hotkey");
        Assert.Equal(false, s.Replay.QuickEnabled, "quick clip");
        Assert.Equal(true, s.General.StartWithWindows, "autostart");
        Assert.Equal(true, s.General.SoundOnSave, "sound");
        Assert.Equal(true, s.General.ToastOnSave, "toast");
        Assert.Equal("ar", s.General.Language, "language");
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Kairos"), s.Output.Folder, "clips folder");
    }

    [Test]
    public static void First_run_language_follows_windows()
    {
        Assert.Equal("ar", AppSettings.DefaultLanguage(new System.Globalization.CultureInfo("ar-SA")), "arabic");
        Assert.Equal("ar", AppSettings.DefaultLanguage(new System.Globalization.CultureInfo("ar-EG")), "arabic egypt");
        Assert.Equal("en", AppSettings.DefaultLanguage(new System.Globalization.CultureInfo("en-US")), "english");
        Assert.Equal("fr", AppSettings.DefaultLanguage(new System.Globalization.CultureInfo("fr-FR")), "french");
        Assert.Equal("en", AppSettings.DefaultLanguage(new System.Globalization.CultureInfo("it-IT")), "other");
    }

    [Test]
    public static void Save_then_load_round_trips()
    {
        string path = TempFile();
        var s = new AppSettings();
        s.Capture.Mode = CaptureMode.Window;
        s.Video.Codec = VideoCodec.Hevc;
        s.Video.Hdr = true;
        s.Replay.Seconds = 120;
        s.Hotkeys.Save = "Alt+F7";
        s.Output.Folder = @"E:\Clips";
        SettingsStore.Save(path, s);

        var loaded = SettingsStore.Load(path);
        Assert.Equal(CaptureMode.Window, loaded.Capture.Mode, "mode");
        Assert.Equal(VideoCodec.Hevc, loaded.Video.Codec, "codec");
        Assert.Equal(true, loaded.Video.Hdr, "HDR clips");
        Assert.Equal(120, loaded.Replay.Seconds, "seconds");
        Assert.Equal("Alt+F7", loaded.Hotkeys.Save, "hotkey");
        Assert.Equal(@"E:\Clips", loaded.Output.Folder, "folder");
    }

    [Test]
    public static void Missing_file_gives_defaults()
    {
        var loaded = SettingsStore.Load(TempFile());
        Assert.Equal(300, loaded.Replay.Seconds, "seconds");
    }

    [Test]
    public static void Corrupt_json_gives_defaults_and_keeps_backup()
    {
        string path = TempFile();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{ not json");

        var loaded = SettingsStore.Load(path);
        Assert.Equal(300, loaded.Replay.Seconds, "seconds");
        string backup = Path.Combine(Path.GetDirectoryName(path)!, "settings.bad.json");
        Assert.True(File.Exists(backup), "settings.bad.json should exist");
        Assert.Equal("{ not json", File.ReadAllText(backup), "backup content");
    }

    [Test]
    public static void Buffer_seconds_are_clamped()
    {
        string path = TempFile();
        var s = new AppSettings();
        s.Replay.Seconds = 5;
        SettingsStore.Save(path, s);
        Assert.Equal(15, SettingsStore.Load(path).Replay.Seconds, "low clamp");

        s.Replay.Seconds = 99999;
        SettingsStore.Save(path, s);
        Assert.Equal(1200, SettingsStore.Load(path).Replay.Seconds, "high clamp");
    }

    [Test]
    public static void Unknown_enum_value_falls_back_to_default_and_keeps_other_fields()
    {
        string path = TempFile();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, """{ "video": { "codec": "vp9", "fps": 30 } }""");

        var loaded = SettingsStore.Load(path);
        Assert.Equal(VideoCodec.Av1, loaded.Video.Codec, "codec");
        Assert.Equal(30, loaded.Video.Fps, "fps");
    }

    /// <summary>A 1.2.3 file (written before HDR clips was a switch, its user under Windows HDR): SDR in the format it chose.</summary>
    [Test]
    public static void A_file_from_before_the_HDR_switch_records_SDR()
    {
        string path = TempFile();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, """
            {"version":4,"capture":{"mode":"Screen"},"video":{"auto":false,"codec":"H264","fps":60,"resolution":"P1440","quality":"High","customCq":22,"customMbps":40,"preset":"p5"},
             "replay":{"enabled":true,"seconds":300},"general":{"language":"ar"}}
            """);
        var loaded = SettingsStore.Load(path);
        Assert.True(!loaded.Video.Hdr && loaded.Video.Codec == VideoCodec.H264, "HDR clips off, H.264 kept");
    }

    [Test]
    public static void The_chosen_app_becomes_the_first_of_the_apps()
    {
        var old = SettingsStore.Deserialize("""{"Capture":{"Mode":"Window","Window":"Roblox:WINDOWSCLIENT:RobloxPlayerBeta.exe"}}""");
        Assert.True(old.Capture.Apps!.SequenceEqual(["Roblox:WINDOWSCLIENT:RobloxPlayerBeta.exe"]), "kept as the first app");
        old.Capture.Apps = [];
        old.Normalize();
        Assert.Equal("", old.Capture.Window, "all removed: none chosen");
        Assert.Equal(CaptureMode.Screen, Kairos.Engine.SceneRules.BuildMode(old.Capture), "and the screen is recorded");
        var many = new AppSettings();
        many.Capture.Apps = ["a:b:one.exe", "a:b:two.exe", "a:b:three.exe", "a:b:four.exe", "a:b:five.exe", "a:b:six.exe", "a:b:one.exe"];
        many.Normalize();
        Assert.Equal(5, many.Capture.Apps!.Count, "five at most, each once");
        Assert.Equal("a:b:one.exe", many.Capture.Window, "the first one, for what reads one app");
    }

    /// <summary>The settings file 1.0.1 wrote, read the way the engine and the window read it (Load, not Deserialize).</summary>
    [Test]
    public static void A_1_0_1_settings_file_keeps_its_chosen_app_when_loaded()
    {
        string path = TempFile();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, """{"capture":{"mode":"Window","window":"Roblox:WINDOWSCLIENT:RobloxPlayerBeta.exe"},"general":{"language":"ar"}}""");
        var loaded = SettingsStore.Load(path);
        Assert.True(loaded.Capture.Apps.SequenceEqual(["Roblox:WINDOWSCLIENT:RobloxPlayerBeta.exe"]), "kept as the first app");
        Assert.Equal(CaptureMode.Window, Kairos.Engine.SceneRules.BuildMode(loaded.Capture), "and that app is still what is recorded");
        Assert.Equal("ar", loaded.General.Language, "the rest kept");
    }

    [Test]
    public static void Starting_fresh_after_a_save_is_off_and_needs_no_rebuild()
    {
        var a = new AppSettings();
        Assert.True(!a.Replay.FreshAfterSave, "off by default");
        var b = SettingsStore.Copy(a);
        b.Replay.FreshAfterSave = true;
        Assert.True(!SettingsDiff.NeedsRebuild(a, b), "read when a clip is saved: no rebuild");
        var c = SettingsStore.Copy(a);
        c.Capture.Apps = ["a:b:roblox.exe"];
        c.Normalize();
        Assert.True(SettingsDiff.NeedsRebuild(a, c), "another app: rebuilt");
    }

    [Test]
    public static void Automatic_is_gone_and_a_file_on_it_records_its_own_picks_as_choices()
    {
        string dir = Path.Combine(Path.GetTempPath(), "kairos-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string Write(string name, string video)
        {
            string path = Path.Combine(dir, name);
            File.WriteAllText(path, "{\"Version\":1,\"Video\":{" + video + "},\"Replay\":{\"Seconds\":120}}");
            return path;
        }
        const string old = "\"Codec\":\"Av1\",\"Fps\":60,\"Resolution\":\"P1440\",\"Quality\":\"Ultra\",\"CustomCq\":22,\"CustomMbps\":40,\"Preset\":\"p5\"";

        // Automatic's own picks (owner, 2026-11-26: nobody used it): H.264 at High, 1440p at most, 60 fps.
        static bool AutomaticsPicks(VideoSettings v) => v is { Auto: false, Codec: VideoCodec.H264, Quality: QualityPreset.High, Resolution: OutputResolution.P1440, Fps: 60 };
        var untouched = SettingsStore.Load(Write("a.json", old));
        Assert.True(AutomaticsPicks(untouched.Video), "1.0.1's own defaults, never changed: what Automatic recorded");
        Assert.Equal(AppSettings.CurrentVersion, untouched.Version, "marked done");
        Assert.Equal(120, untouched.Replay.Seconds, "everything else kept");

        var chosen = SettingsStore.Load(Write("b.json", old.Replace("\"Fps\":60", "\"Fps\":120")));
        Assert.True(!chosen.Video.Auto && chosen.Video.Fps == 120, "anything changed: the user's choice stays");

        string done = Path.Combine(dir, "c.json");
        File.WriteAllText(done, "{\"Version\":" + AppSettings.CurrentVersion + ",\"Video\":{" + old + ",\"Auto\":false}}");
        Assert.True(!SettingsStore.Load(done).Video.Auto, "Automatic turned off after the update: stays off");

        // A 1.1 build's file before this (Version 1, but Automatic already a choice in it): left as it is.
        string tried = Write("d.json", old + ",\"Auto\":false");
        Assert.True(!SettingsStore.Load(tried).Video.Auto, "a 1.1 tester who turned Automatic off: still off");

        string missing = Path.Combine(dir, "new", "settings.json");
        Assert.Equal(AppSettings.CurrentVersion, SettingsStore.Load(missing).Version, "a new install: current");

        // As 1.0.1 itself wrote it: no version at all (found by updating a real 1.0.1 install, 2026-10-21).
        string real = Path.Combine(dir, "real-1.0.1.json");
        File.WriteAllText(real, """
            {"capture":{"mode":"Screen"},"video":{"codec":"Av1","fps":60,"resolution":"P1440","quality":"Ultra","customCq":22,"customMbps":40,"preset":"p5"},
             "replay":{"enabled":true,"seconds":300},"general":{"language":"en"}}
            """);
        var updated = SettingsStore.Load(real);
        Assert.True(AutomaticsPicks(updated.Video), "a real 1.0.1 file on its own defaults: what Automatic recorded");
        Assert.Equal(AppSettings.CurrentVersion, updated.Version, "and marked done");

        // 1.2's own file on Automatic (version 3): its picks become the choices; one turned off keeps its own.
        string onAuto = Path.Combine(dir, "v3.json");
        File.WriteAllText(onAuto, "{\"Version\":3,\"Video\":{\"Auto\":true,\"Codec\":\"Av1\",\"Fps\":144,\"Resolution\":\"Native\",\"Quality\":\"Ultra\"}}");
        Assert.True(AutomaticsPicks(SettingsStore.Load(onAuto).Video), "on Automatic: its picks");
        File.WriteAllText(onAuto, "{\"Version\":3,\"Video\":{\"Auto\":false,\"Codec\":\"Av1\",\"Fps\":144,\"Resolution\":\"Native\",\"Quality\":\"Ultra\"}}");
        Assert.True(SettingsStore.Load(onAuto).Video is { Auto: false, Codec: VideoCodec.Av1, Fps: 144 }, "chosen by hand: kept");
    }

    /// <summary>
    /// The engine's own change (a game told about Borderless, a mixer set up) goes onto the file as saved: its copy can be
    /// older (a Save whose "apply" never reached it), and writing it whole undid the user's Save (a folder "went back").
    /// </summary>
    [Test]
    public static void An_engine_change_keeps_what_the_window_saved_since()
    {
        string path = TempFile();
        var engine = new AppSettings();
        engine.Normalize();
        var window = SettingsStore.Copy(engine);
        window.Output.Folder = @"D:\clip 2"; // saved by the window, never applied to the engine
        SettingsStore.Save(path, window);
        SettingsStore.Update(path, s => s.Audio.MixersSetUp.Add("MIXLINE"));
        var now = SettingsStore.Load(path);
        Assert.Equal(@"D:\clip 2", now.Output.Folder, "the window's Save kept");
        Assert.True(now.Audio.MixersSetUp.SequenceEqual(["MIXLINE"]), "the engine's change in");
    }

    /// <summary>The test runner's own data folder and pipe: no test reads the installed Kairos's settings or talks to its engine.</summary>
    [Test]
    public static void The_tests_run_on_a_data_folder_of_their_own()
    {
        Assert.True(SettingsStore.OwnDataFolder, "KAIROS_DATA set");
        string temp = Path.GetFullPath(Path.GetTempPath());
        Assert.True(Path.GetFullPath(SettingsStore.AppDataDir).StartsWith(temp, StringComparison.OrdinalIgnoreCase), "settings in the temp folder");
        Assert.True(Path.GetFullPath(SettingsStore.LocalDataDir).StartsWith(temp, StringComparison.OrdinalIgnoreCase), "working files too");
        Assert.True(Kairos.App.Ipc.PipeName != AppInfo.PipeName, "a pipe of its own, never the running engine's");
    }

    /// <summary>The measures and the engine's self-tests refuse the installed Kairos's data folder; renders and the product's modes do not ask.</summary>
    [Test]
    public static void The_engine_self_tests_need_a_data_folder_of_their_own()
    {
        foreach (string mode in new[] { "--perf", "--selftest", "--selftest-host", "--selftest-record", "--selftest-screenshot",
                     "--selftest-disk-rebuild", "--selftest-scene", "--selftest-process-audio", "--selftest-reload", "--selftest-blackbox" })
            Assert.True(Kairos.Program.NeedsOwnData(mode), mode);
        foreach (string mode in new[] { "", "--background", "--settings", "--captions", "--send", "--render", "--render-toast",
                     "--voice-info", "--selftest-toast", "--selftest-share" })
            Assert.True(!Kairos.Program.NeedsOwnData(mode), mode);
    }

    /// <summary>A published Kairos refuses every development mode (it would otherwise start an engine) and keeps its own.</summary>
    [Test]
    public static void A_published_kairos_refuses_the_development_modes_only()
    {
        foreach (string mode in new[] { "--selftest", "--selftest-scene", "--selftest-toast", "--selftest-share", "--selftest-accounts",
                     "--render", "--render-toast", "--render-tray", "--perf", "--write-icon", "--tone", "--voice-info" })
            Assert.True(Kairos.Program.DevelopmentMode(mode), mode);
        foreach (string mode in new[] { "", "--background", "--settings", "--captions", "--send", "--veloapp-install", "--after" })
            Assert.True(!Kairos.Program.DevelopmentMode(mode), mode);
    }

    [Test]
    public static void A_save_keeps_the_last_file_as_its_backup()
    {
        string path = TempFile();
        var s = new AppSettings();
        s.Replay.Seconds = 120;
        SettingsStore.Save(path, s);
        Assert.True(!File.Exists(path + ".bak"), "the first save has nothing to keep");
        s.Replay.Seconds = 240;
        SettingsStore.Save(path, s);
        Assert.Equal(240, SettingsStore.Load(path).Replay.Seconds, "the file is the second save");
        Assert.Equal(120, SettingsStore.Deserialize(File.ReadAllText(path + ".bak")).Replay.Seconds, "its backup the first");
        Assert.True(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp").Length == 0, "no working file left");
    }

    /// <summary>A file a power cut or a hand edit broke: its last good copy comes back, quietly (no note: nothing to do).</summary>
    [Test]
    public static void A_broken_settings_file_loads_its_backup_quietly()
    {
        string path = TempFile();
        var s = new AppSettings();
        s.Hotkeys.Save = "Ctrl+F8";
        SettingsStore.Save(path, s);
        SettingsStore.Save(path, s); // the good copy is the .bak now
        File.WriteAllText(path, "\0\0\0\0");
        var loaded = SettingsStore.Load(path);
        Assert.Equal("Ctrl+F8", loaded.Hotkeys.Save, "the backup's settings");
        Assert.Equal("\0\0\0\0", File.ReadAllText(Path.Combine(Path.GetDirectoryName(path)!, "settings.bad.json")), "the broken file kept aside");
        Assert.Equal(File.ReadAllText(path + ".bak"), File.ReadAllText(path), "the file is its good copy again");
    }

    [Test]
    public static void A_broken_file_without_a_backup_starts_like_a_new_install()
    {
        string path = TempFile();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "");
        var loaded = SettingsStore.Load(path);
        Assert.Equal(AppSettings.DefaultLanguage(System.Globalization.CultureInfo.CurrentUICulture), loaded.General.Language, "the Windows language");
        Assert.Equal(AudioLayout.Separate, loaded.Audio.Layout, "a new install's sound rows");
        Assert.True(loaded.Video.Quality == QualityPreset.High && loaded.Output.FreeLocalCopies, "and its other choices");
    }

    /// <summary>The hidden Riot guard is gone (Riot's games are hooked like any game): a file that turned it on still loads.</summary>
    [Test]
    public static void An_old_file_with_the_riot_guard_still_loads()
    {
        string path = TempFile();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, """{ "capture": { "mode": "Window", "screenForRiotGames": true, "captureCursor": false }, "replay": { "seconds": 120 } }""");
        var loaded = SettingsStore.Load(path);
        Assert.Equal(CaptureMode.Window, loaded.Capture.Mode, "the rest of the capture section read");
        Assert.Equal(false, loaded.Capture.CaptureCursor, "cursor");
        Assert.Equal(120, loaded.Replay.Seconds, "seconds");
        SettingsStore.Save(path, loaded);
        Assert.True(!File.ReadAllText(path).Contains("screenForRiotGames", StringComparison.OrdinalIgnoreCase), "not written back");
    }

    /// <summary>A settings file as a Kairos before 1.2 wrote it: its capture mode and the two switches it had.</summary>
    static AppSettings Before12(string mode, bool screenWhenNoGame, bool onlyWhileGaming)
    {
        string path = TempFile();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, $$"""
            { "version": 2, "capture": { "mode": "{{mode}}", "gameFallbackToScreen": {{(screenWhenNoGame ? "true" : "false")}} },
              "general": { "onlyWhenGaming": {{(onlyWhileGaming ? "true" : "false")}} } }
            """);
        return SettingsStore.Load(path);
    }

    /// <summary>Games mode joined Full screen in 1.2: "Show the screen when no game runs" off recorded games only.</summary>
    [Test]
    public static void A_games_file_without_the_screen_becomes_only_while_gaming()
    {
        var s = Before12("Game", screenWhenNoGame: false, onlyWhileGaming: false);
        Assert.Equal(CaptureMode.Screen, s.Capture.Mode, "games and screen");
        Assert.True(s.General.OnlyWhenGaming, "only while gaming: nothing kept with no game, as before");
        Assert.True(Kairos.Engine.SceneRules.PausesWithoutGame(s), "the replay waits for a game");
    }

    [Test]
    public static void A_games_file_with_the_screen_keeps_recording_the_desktop()
    {
        var s = Before12("Game", screenWhenNoGame: true, onlyWhileGaming: true); // a switch only Full screen read
        Assert.Equal(CaptureMode.Screen, s.Capture.Mode, "games and screen");
        Assert.True(!s.General.OnlyWhenGaming, "the screen with no game, as Games recorded it");
        Assert.True(!Kairos.Engine.SceneRules.PausesWithoutGame(s), "the replay keeps running");
    }

    [Test]
    public static void A_full_screen_file_keeps_its_switch()
    {
        foreach (bool only in new[] { true, false })
        {
            var s = Before12("Screen", screenWhenNoGame: false, onlyWhileGaming: only); // a Games switch left off earlier
            Assert.Equal(CaptureMode.Screen, s.Capture.Mode, "games and screen");
            Assert.Equal(only, s.General.OnlyWhenGaming, $"only while gaming {only}: as chosen");
        }
        var apps = Before12("Window", screenWhenNoGame: false, onlyWhileGaming: true);
        Assert.Equal(CaptureMode.Window, apps.Capture.Mode, "Apps stays Apps");
        Assert.True(apps.General.OnlyWhenGaming && !Kairos.Engine.SceneRules.PausesWithoutGame(apps), "its switch kept, never read by Apps");
    }

    /// <summary>Normalize runs at every load, copy and change: the merge reads the old switch once and changes nothing after.</summary>
    [Test]
    public static void The_merge_runs_once()
    {
        var s = Before12("Game", screenWhenNoGame: false, onlyWhileGaming: false);
        string once = SettingsStore.Serialize(s);
        s.Normalize();
        Assert.Equal(once, SettingsStore.Serialize(s), "normalized again: the same");
        Assert.True(s.Capture.GameFallbackToScreen, "the old switch is spent: written back as on");
        s.General.OnlyWhenGaming = false; // turned off on the Capture page
        s.Normalize();
        Assert.True(!s.General.OnlyWhenGaming, "the user's later choice is never undone");
        Assert.Equal(CaptureMode.Screen, SettingsStore.Copy(s).Capture.Mode, "and survives a copy");
    }

    /// <summary>
    /// Full screen before 1.2 never read "only the app or game sound" (its switch hidden there), so a value left from Apps
    /// must not turn on game-only sound in Games and screen; a Games or Apps file meant it, and 1.2's own choice stays.
    /// </summary>
    [Test]
    public static void A_full_screen_file_drops_the_unseen_game_sound_switch_once()
    {
        AppSettings Load(int? version, string mode)
        {
            string path = TempFile();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, $$"""
                { {{(version is { } v ? $"\"version\": {v}," : "")}} "capture": { "mode": "{{mode}}" }, "audio": { "layout": "Together", "sourceAudioOnly": true } }
                """);
            return SettingsStore.Load(path);
        }

        var screen = Load(2, "Screen");
        Assert.True(!screen.Audio.SourceAudioOnly && !Kairos.Engine.SceneRules.GameSoundOnly(screen), "1.1's Full screen: all the PC's sound, as before");
        Assert.True(!Load(null, "screen").Audio.SourceAudioOnly, "1.0.1's (no version, any case) too");
        var games = Load(2, "Game");
        Assert.True(games.Audio.SourceAudioOnly && Kairos.Engine.SceneRules.GameSoundOnly(games), "1.1's Games: still the game's sound only");
        Assert.True(Load(2, "Window").Audio.SourceAudioOnly, "Apps: still the apps' own sound");
        var chosen = Load(AppSettings.CurrentVersion, "Screen");
        Assert.True(Kairos.Engine.SceneRules.GameSoundOnly(chosen), "turned on in Games and screen: stays on at every load");
    }

    [Test]
    public static void A_new_install_records_only_while_gaming()
    {
        var s = SettingsStore.NewInstall();
        s.Normalize();
        Assert.True(s.General.OnlyWhenGaming && Kairos.Engine.SceneRules.PausesWithoutGame(s), "a new install waits for a game");
        string path = Path.Combine(Path.GetTempPath(), $"kairos-newinstall-{Guid.NewGuid():N}", "settings.json");
        try
        {
            Assert.True(SettingsStore.Load(path).General.OnlyWhenGaming, "no settings file: the same");
        }
        finally
        {
            if (Directory.Exists(Path.GetDirectoryName(path)))
                Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    [Test]
    public static void A_file_without_the_switch_keeps_the_desktop()
    {
        var s = SettingsStore.Deserialize($$"""{ "version": {{AppSettings.CurrentVersion}}, "general": { "language": "en" } }""");
        Assert.True(!s.General.OnlyWhenGaming, "an existing install keeps recording the desktop");
    }

    /// <summary>The replay length's line: what that length takes (on the disk or in memory), said to be an estimate.</summary>
    [Test]
    public static void The_replay_length_shows_its_estimated_cost() => LanguageTests.WithLanguage("en", () =>
    {
        var s = new AppSettings();
        s.Video.Auto = false;
        s.Replay.OnDisk = true;
        s.Normalize();
        var vm = new Kairos.Ui.SettingsViewModel
        {
            SettingsPath = Path.Combine(Path.GetTempPath(), "kairos-cost-" + Guid.NewGuid().ToString("N") + ".json"),
            Send = (_, _) => null,
        };
        vm.SeedSettings(s);
        string disk = vm.LengthCost;
        Assert.True(disk.StartsWith("About ") && disk.EndsWith(" on the disk (estimated from the quality settings)"), disk);
        vm.SecondsIndex = 0; // 15 s
        Assert.True(vm.LengthCost != disk, "a shorter replay takes less: " + vm.LengthCost);
        vm.ReplayOnDisk = false;
        Assert.True(vm.LengthCost.EndsWith(" of memory (estimated from the quality settings)"), "in RAM: " + vm.LengthCost);
    });
}
