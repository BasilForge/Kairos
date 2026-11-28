using Kairos.App;
using Kairos.Engine;

namespace Kairos.Tests;

/// <summary>
/// Which apps are games, by positive signs: a game library's folder or a short known list make a sure game (three hook
/// tries); a browser, a player, Windows' own or an app on a browser engine is none; anything else is unknown (one try).
/// </summary>
public static class GameDetectTests
{
    /// <summary>A folder of its own under the temp folder (each test a new path: <see cref="GameDetect"/> keeps what it found).</summary>
    static string Folder(params string[] files)
    {
        string dir = Path.Combine(Path.GetTempPath(), "kairos-tests", "game-detect-" + Guid.NewGuid().ToString("N"));
        foreach (string file in files)
        {
            string path = Path.Combine(dir, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, []);
        }
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Test]
    public static void A_game_in_a_library_folder_is_a_game()
    {
        string library = Folder();
        foreach (string game in new[]
                 {
                     @"SteamLibrary\steamapps\common\Apex Legends\r5apex.exe", @"Epic Games\Fortnite\FortniteClient-Win64-Shipping.exe",
                     @"Riot Games\VALORANT\live\ShooterGame\Binaries\Win64\VALORANT-Win64-Shipping.exe", @"XboxGames\Starfield\Content\Starfield.exe",
                 })
        {
            string path = Path.Combine(library, game);
            var kind = GameDetect.Kind(Path.GetFileNameWithoutExtension(path), path);
            Assert.Equal(AppKind.Game, kind, game);
            Assert.Equal(HookAttempts.MaxTries, GameDetect.HookTries(kind), $"{game}: all three tries (Riot's games too: the Vanguard rule)");
        }
        // An app on a browser engine inside a library is a game made that way.
        string electronGame = Folder(@"steamapps\common\Some Game\icudtl.dat");
        Assert.Equal(AppKind.Game, GameDetect.Kind("SomeGame", Path.Combine(electronGame, @"steamapps\common\Some Game\SomeGame.exe")), "a game on a browser engine in a library");
    }

    [Test]
    public static void An_electron_app_is_no_game()
    {
        string electron = Folder("icudtl.dat"), asar = Folder(@"resources\app.asar"), cef = Folder("chrome_100_percent.pak");
        Assert.Equal(AppKind.NotGame, GameDetect.Kind("Sam Chat", Path.Combine(electron, "Sam Chat.exe")), "Chromium's file beside it");
        Assert.Equal(AppKind.NotGame, GameDetect.Kind("Notes", Path.Combine(asar, "Notes.exe")), "Electron's app.asar");
        Assert.Equal(AppKind.NotGame, GameDetect.Kind("Viewer", Path.Combine(cef, "Viewer.exe")), "CEF's pak");
        Assert.True(!GameWatcher.IsGame("Sam Chat", Path.Combine(electron, "Sam Chat.exe")), "in full screen it is no game");
        Assert.True(!GameDetect.MayHook(AppKind.NotGame), "never hooked");
    }

    /// <summary>
    /// A browser not on the list (Zen, LibreWolf, Floorp, Waterfox) was unknown: its video filling the screen made it the
    /// Game row's game, and hooked it once. Firefox's engine file is beside every one of them.
    /// </summary>
    [Test]
    public static void A_firefox_family_browser_is_no_game()
    {
        string browser = Path.Combine(Folder("xul.dll"), "SamFox.exe");
        Assert.Equal(AppKind.NotGame, GameDetect.Kind("SamFox", browser), "Firefox's engine beside it");
        Assert.True(!GameWatcher.IsGame("SamFox", browser), "its full-screen video is no game");
    }

    /// <summary>
    /// A Chromium browser keeps its engine's files one folder down, in a folder named as its version (Thorium, Vivaldi,
    /// Arc and the next one): told by that. A game's own CEF folder has another name, and stays unknown.
    /// </summary>
    [Test]
    public static void A_chromium_browser_is_told_by_its_version_folder()
    {
        string browser = Folder(@"130.0.6723.174\chrome_100_percent.pak"), threeParts = Folder(@"7.1.3\chrome_100_percent.pak");
        Assert.Equal(AppKind.NotGame, GameDetect.Kind("SamBrowse", Path.Combine(browser, "SamBrowse.exe")), "its version folder holds Chromium's pak");
        Assert.Equal(AppKind.NotGame, GameDetect.Kind("AlexBrowse", Path.Combine(threeParts, "AlexBrowse.exe")), "a three-part version too");
        string game = Folder(@"cef\chrome_100_percent.pak"), dated = Folder(@"2026\chrome_100_percent.pak"), empty = Folder(@"1.2.3\readme.txt");
        Assert.Equal(AppKind.Unknown, GameDetect.Kind("SamQuest", Path.Combine(game, "SamQuest.exe")), "a game's own CEF folder: still unknown");
        Assert.Equal(AppKind.Unknown, GameDetect.Kind("AlexQuest", Path.Combine(dated, "AlexQuest.exe")), "a folder that is one number is no version");
        Assert.Equal(AppKind.Unknown, GameDetect.Kind("KimQuest", Path.Combine(empty, "KimQuest.exe")), "a version folder without Chromium's pak");
    }

    [Test]
    public static void The_old_list_still_counts()
    {
        string anywhere = Folder();
        foreach (string notGame in new[] { "chrome", "msedge", "brave", "vlc", "claude", "Code", "Spotify", "explorer", "SnippingTool", "Kairos", "EpicGamesLauncher" })
        {
            Assert.Equal(AppKind.NotGame, GameDetect.Kind(notGame, null), $"{notGame}, no path");
            Assert.Equal(AppKind.NotGame, GameDetect.Kind(notGame, Path.Combine(anywhere, notGame + ".exe")), $"{notGame}, a path");
        }
        string launcher = Path.Combine(Folder(), @"Riot Games\Riot Client\RiotClientServices.exe");
        Assert.Equal(AppKind.NotGame, GameDetect.Kind("RiotClientServices", launcher), "a launcher in a library's folder is no game");
    }

    [Test]
    public static void Overlays_are_never_hooked_but_count_as_their_game()
    {
        foreach (string host in new[] { "NVIDIA Overlay", "GameBar", "RadeonSoftware", "Overwolf" })
        {
            var kind = GameDetect.Kind(host, null);
            Assert.Equal(AppKind.Overlay, kind, host);
            Assert.True(!GameDetect.MayHook(kind), $"{host}: never hooked");
            Assert.True(GameWatcher.IsGame(host), $"{host} in front of a full-screen game: still playing");
        }
    }

    [Test]
    public static void A_known_game_without_a_path_is_a_game()
    {
        Assert.Equal(AppKind.Game, GameDetect.Kind("GenshinImpact", null), "its anti-cheat keeps its path: its name");
        Assert.Equal(AppKind.Game, GameDetect.Kind("RobloxPlayerBeta", Path.Combine(Folder(), "RobloxPlayerBeta.exe")), "outside any library");
        Assert.Equal(AppKind.Unknown, GameDetect.Kind("SomeGuardedGame", null), "an unknown name: unknown");
    }

    [Test]
    public static void An_app_in_the_windows_folder_is_no_game()
    {
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        Assert.Equal(AppKind.NotGame, GameDetect.Kind("SamTool", Path.Combine(windows, "System32", "SamTool.exe")), "System32");
        Assert.Equal(AppKind.NotGame, GameDetect.Kind("AlexHost", Path.Combine(windows, "SystemApps", "Alex", "AlexHost.exe")), "Windows' own apps");
    }

    [Test]
    public static void Anything_else_is_unknown()
    {
        string path = Path.Combine(Folder(), "ffplay.exe");
        var kind = GameDetect.Kind("ffplay", path);
        Assert.Equal(AppKind.Unknown, kind, "no sign either way");
        Assert.True(GameDetect.MayHook(kind), "hooked");
        Assert.Equal(1, GameDetect.HookTries(kind), "but tried once");
        Assert.True(GameWatcher.IsGame("ffplay", path), "in full screen it counts as playing (Only record while gaming)");
    }

    /// <summary>Runs <paramref name="test"/> with <paramref name="listed"/> as the program files Windows lists as games.</summary>
    static void WithWindowsGames(Func<IEnumerable<string>> listed, Action test)
    {
        var real = WindowsGames.Read;
        try
        {
            WindowsGames.Read = listed;
            test();
        }
        finally
        {
            WindowsGames.Read = real;
        }
    }

    /// <summary>A game first played while Kairos runs: Windows lists it a little later, and it is a game from then on, no restart.</summary>
    [Test]
    public static void A_program_Windows_lists_later_becomes_a_game()
    {
        string game = Path.Combine(Folder(), @"Games\Bar\bar.exe");
        var listed = new List<string>();
        WithWindowsGames(() => listed, () =>
        {
            Assert.Equal(AppKind.Unknown, GameDetect.Kind("bar", game), "first seen: no sign yet");
            listed.Add(game);
            WindowsGames.Read = () => listed; // read again, as a minute later
            Assert.Equal(AppKind.Game, GameDetect.Kind("bar", game), "listed since: a game");
        });
    }

    [Test]
    public static void A_game_Windows_lists_is_a_sure_game()
    {
        string game = Path.Combine(Folder(), @"Games\Foo\foo.exe"), other = Path.Combine(Folder(), @"Games\Foo\tool.exe");
        WithWindowsGames(() => [game.ToUpperInvariant()], () =>
        {
            Assert.Equal(AppKind.Game, GameDetect.Kind("foo", game), "its exact program file, whatever the letters' case");
            Assert.Equal(AppKind.Unknown, GameDetect.Kind("tool", other), "another program in a folder of the same name is not listed");
        });
    }

    [Test]
    public static void A_registry_that_cannot_be_read_changes_nothing()
    {
        string game = Path.Combine(Folder(), @"Games\Bar\bar.exe");
        WithWindowsGames(() => throw new UnauthorizedAccessException("no"), () =>
            Assert.Equal(AppKind.Unknown, GameDetect.Kind("bar", game), "unknown as before"));
    }

    [Test]
    public static void A_pro_app_Windows_lists_is_still_no_game()
    {
        string editor = Path.Combine(Folder(), @"Blackmagic Design\DaVinci Resolve\Resolve.exe");
        WithWindowsGames(() => [editor], () =>
        {
            Assert.Equal(AppKind.NotGame, GameDetect.Kind("Resolve", editor), "the list of non-games is asked first");
            Assert.True(!GameWatcher.IsGame("Resolve", editor, fullscreen: true), "a video editor in full screen is no game");
        });
    }

    [Test]
    public static void An_app_on_a_browser_engine_Windows_lists_is_still_no_game()
    {
        string app = Path.Combine(Folder("icudtl.dat", "UnityPlayer.dll"), "SamNotes.exe");
        WithWindowsGames(() => [app], () =>
            Assert.Equal(AppKind.NotGame, GameDetect.Kind("SamNotes", app), "marked as a game in the Game Bar once: its browser engine says otherwise"));
    }

    [Test]
    public static void An_Unreal_shipping_exe_is_a_game()
    {
        Assert.Equal(AppKind.Game, GameDetect.Kind("Sam-Win64-Shipping", Path.Combine(Folder(), @"Sam\Binaries\Win64\Sam-Win64-Shipping.exe")), "outside any library");
        Assert.Equal(AppKind.Game, GameDetect.Kind("Sam-WinGDK-Shipping", null), "the Xbox app's build, its path kept by an anti-cheat");
        Assert.Equal(AppKind.Unknown, GameDetect.Kind("Sam", Path.Combine(Folder(), @"Sam\Sam.exe")), "its small starter is not the game");
    }

    [Test]
    public static void The_Unreal_editor_is_no_game_though_Unreal_games_are()
    {
        foreach (string editor in new[] { "UnrealEditor", "UE4Editor", "Unity", "Unity Hub", "blender", "AfterFX", "Photoshop" })
            Assert.Equal(AppKind.NotGame, GameDetect.Kind(editor, Path.Combine(Folder(), editor + ".exe")), editor);
        Assert.True(!GameWatcher.IsGame("UnrealEditor", null, fullscreen: true), "in full screen too");
    }

    [Test]
    public static void A_Unity_player_beside_the_exe_is_a_game()
    {
        string unity = Folder("UnityPlayer.dll");
        Assert.Equal(AppKind.Game, GameDetect.Kind("SamQuest", Path.Combine(unity, "SamQuest.exe")), "a Unity build");
        Assert.True(GameWatcher.IsGame("SamQuest", Path.Combine(unity, "SamQuest.exe"), fullscreen: false), "in a window too");
    }

    [Test]
    public static void Minecraft_Java_is_a_game_by_its_window()
    {
        string java = Path.Combine(Folder(), @"runtime\bin\javaw.exe");
        Assert.Equal(AppKind.Game, GameDetect.Kind("javaw", java, "GLFW30"), "today's Minecraft");
        Assert.Equal(AppKind.Game, GameDetect.Kind("javaw", null, "LWJGL"), "an old one");
        Assert.True(GameWatcher.IsGame("javaw", java, fullscreen: false, windowClass: "GLFW30"), "in a window");
    }

    [Test]
    public static void Plain_java_without_that_window_is_unknown()
    {
        string java = Path.Combine(Folder(), @"runtime\bin\javaw.exe");
        Assert.Equal(AppKind.Game, GameDetect.Kind("javaw", java, "GLFW30"), "the game first");
        Assert.Equal(AppKind.Unknown, GameDetect.Kind("javaw", java, "SunAwtFrame"), "a Java desktop app from the same program: nothing was kept for its path");
        Assert.Equal(AppKind.Unknown, GameDetect.Kind("notepad2", Path.Combine(Folder(), "notepad2.exe"), "GLFW30"), "the window alone makes no game");
    }

    [Test]
    public static void Tarkov_by_its_folder_and_by_its_name()
    {
        Assert.Equal(AppKind.Game, GameDetect.Kind("SomeGame", Path.Combine(Folder(), @"Battlestate Games\EFT\SomeGame.exe")), "its library's folder");
        Assert.Equal(AppKind.Game, GameDetect.Kind("EscapeFromTarkov", null), "its anti-cheat keeps its path: its name");
        Assert.Equal(AppKind.NotGame, GameDetect.Kind("BsgLauncher", Path.Combine(Folder(), @"Battlestate Games\BsgLauncher\BsgLauncher.exe")), "its launcher in that folder is no game");
    }

    [Test]
    public static void A_windowed_library_game_counts_and_a_windowed_app_does_not()
    {
        string library = Path.Combine(Folder(), @"GOG Galaxy\Games\Sam Quest\SamQuest.exe"), app = Path.Combine(Folder(), "AlexPaint.exe");
        Assert.True(GameWatcher.IsGame("SamQuest", library, fullscreen: false), "a library game in a window");
        Assert.True(!GameWatcher.IsGame("AlexPaint", app, fullscreen: false), "an unknown app in a window");
        Assert.True(GameWatcher.IsGame("AlexPaint", app, fullscreen: true), "the same app in full screen");
        Assert.True(!GameWatcher.IsGame("chrome", null, fullscreen: true), "a browser in full screen");
    }

    [Test]
    public static void The_self_tests_mark_their_window_as_a_game()
    {
        try
        {
            GameDetect.ForTest = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ffplay" };
            Assert.Equal(AppKind.Game, GameDetect.Kind("ffplay", Path.Combine(Folder(), "ffplay.exe")), "marked");
        }
        finally
        {
            GameDetect.ForTest = null;
        }
        Assert.Equal(AppKind.Unknown, GameDetect.Kind("ffplay", null), "unmarked");
    }

    [Test]
    public static void Emulator_frontends_are_no_games()
    {
        foreach (string frontend in new[] { "emulationstation", "retrobat", "es-de", "launchbox", "bigbox", "playnite.fullscreenapp", "playnite.desktopapp", "pegasus-fe" })
            Assert.Equal(AppKind.NotGame, GameDetect.Kind(frontend, Path.Combine(Folder(), frontend + ".exe")), frontend + ": a menu of games, not one");
        foreach (string tool in new[] { "wallpaper32", "wallpaper64", "wallpaperui" })
            Assert.Equal(AppKind.NotGame, GameDetect.Kind(tool, Path.Combine(Folder(), $@"steamapps\common\Tool\{tool}.exe")), tool + ": a tool sold on Steam, no game");
        Assert.Equal(AppKind.Overlay, GameDetect.Kind("LosslessScaling", Path.Combine(Folder(), @"steamapps\common\Lossless Scaling\LosslessScaling.exe")),
            "Lossless Scaling draws over a game: in front, the game still plays and keeps its folder");
    }

    [Test]
    public static void Emulators_are_sure_games()
    {
        foreach (string emulator in new[] { "eden", "duckstation", "xemu", "xenia", "azahar", "melonDS", "shadps4", "Vita3K", "sudachi", "pcsx2-qt" })
        {
            Assert.Equal(AppKind.Game, GameDetect.Kind(emulator, null), emulator);
            Assert.True(GameDetect.IsEmulator(emulator), emulator + " is an emulator");
        }
        Assert.True(!GameDetect.IsEmulator("r5apex"), "a game is no emulator");
    }

    [Test]
    public static void Only_a_sure_game_names_a_folder()
    {
        Assert.True(GameDetect.NamesFolder("SamQuest", Path.Combine(Folder(), @"GOG Galaxy\Games\Sam Quest\SamQuest.exe")), "a library game");
        Assert.True(GameDetect.NamesFolder("SamGuarded", null), "a process its anti-cheat keeps closed: a game");
        Assert.True(!GameDetect.NamesFolder("brave", null), "a browser, even unopened");
        Assert.True(!GameDetect.NamesFolder("AlexPaint", Path.Combine(Folder(), "AlexPaint.exe")), "an unknown app: Desktop");
        Assert.True(!GameDetect.NamesFolder("nvidia overlay", null), "an overlay: the game behind it names the clip");
    }
}
