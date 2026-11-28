using Kairos.Engine;

namespace Kairos.Tests;

/// <summary>A clip goes to its game's folder or to Desktop: no folder for Discord and other apps.</summary>
public static class ClipFolderRuleTests
{
    [Test]
    public static void Only_a_game_gets_its_own_folder()
    {
        Assert.Equal(ClipOrganizer.Desktop, Kairos.App.ForegroundApp.Folder((uint)Environment.ProcessId, "Kairos tests"), "an app that is no game (this test run)");
        Assert.Equal(ClipOrganizer.Desktop, Kairos.App.ForegroundApp.FolderForExe("brave", "Sam's page"), "a browser, running or not");
        Assert.Equal("Overwatch", Kairos.App.ForegroundApp.FolderForExe("Overwatch", null), "a known game that is not running: its name");
    }

    [Test]
    public static void The_game_last_in_front_keeps_the_folder_it_had_while_it_ran()
    {
        var at = new DateTime(2026, 11, 26, 14, 0, 0, DateTimeKind.Utc);
        int lookups = 0;
        Func<string> Look(string name) => () => { lookups++; return name; };
        var seen = ClipOrganizer.SeenInFront(null, 10, "retroarch", AppKind.Game, Look("Super Metroid"), at);
        seen = ClipOrganizer.SeenInFront(seen, 10, "retroarch", AppKind.Game, Look("retroarch"), at.AddSeconds(1));
        Assert.Equal("Super Metroid", seen?.Folder ?? "", "looked up while it runs: kept once it closed (its ROM unreadable then)");
        Assert.Equal(1, lookups, "one lookup for one process");
        seen = ClipOrganizer.SeenInFront(seen, 11, "NVIDIA Overlay", AppKind.Overlay, Look(ClipOrganizer.Desktop), at.AddSeconds(2));
        Assert.Equal("Super Metroid", seen?.Folder ?? "", "an overlay over the game leaves it");
        seen = ClipOrganizer.SeenInFront(seen, 12, "retroarch", AppKind.Game, Look("Zelda"), at.AddSeconds(3));
        Assert.Equal("Zelda", seen?.Folder ?? "", "the emulator's next game: a new process, looked up again");
        seen = ClipOrganizer.SeenInFront(seen, 13, "IndieQuest", AppKind.Unknown, Look(ClipOrganizer.Desktop), at.AddSeconds(4));
        Assert.Equal(ClipOrganizer.Desktop, ClipOrganizer.SaveFolderName(ClipOrganizer.Desktop, () => false, () => seen!.Value.Folder, TimeSpan.Zero, double.MaxValue),
            "a screenshot of an app it cannot tell, after a sure game: not the sure game's folder");
        seen = ClipOrganizer.SeenInFront(seen, 14, "emulationstation", AppKind.NotGame, Look("ES"), at.AddSeconds(5));
        Assert.Equal(13u, seen?.Pid ?? 0, "a frontend in front changes nothing");
    }

    [Test]
    public static void An_app_in_front_after_a_game_still_saves_to_the_game()
    {
        string front = ClipOrganizer.Desktop; // what Discord in front gives
        string folder = ClipOrganizer.SaveFolderName(front, () => false, () => "ARC Raiders", TimeSpan.FromSeconds(20), 60);
        Assert.Equal("ARC Raiders", folder, "the game was in front within the clip");
        string later = ClipOrganizer.SaveFolderName(front, () => false, () => "ARC Raiders", TimeSpan.FromSeconds(300), 60);
        Assert.Equal(ClipOrganizer.Desktop, later, "the game left long before the clip");
    }

    [Test]
    public static void A_rom_names_an_emulator_game()
    {
        string dir = TestKit.Folder();
        string Made(string name)
        {
            string path = Path.Combine(dir, name);
            File.WriteAllBytes(path, []);
            return path;
        }
        string snes = Made("Super Metroid (USA, Europe) [!].sfc"), core = Made("snes9x_libretro.dll"), config = Made("retroarch.cfg");
        string ps2 = Made("God of War II (USA).iso"), wii = Made("Super Mario Galaxy (USA).rvz"), nsp = Made("Zelda.nsp");
        Assert.Equal("Super Metroid", ClipOrganizer.RomName(["retroarch.exe", "-L", core, "--config", config, snes], File.Exists) ?? "", "RetroArch: never its core or config");
        Assert.Equal("God of War II", ClipOrganizer.RomName(["pcsx2-qt.exe", "-batch", "-fullscreen", "-nogui", ps2], File.Exists) ?? "", "PCSX2");
        Assert.Equal("Super Mario Galaxy", ClipOrganizer.RomName(["Dolphin.exe", "-b", "-e", wii], File.Exists) ?? "", "Dolphin");
        Assert.Equal("Zelda", ClipOrganizer.RomName(["eden.exe", "-f", "-g", nsp], File.Exists) ?? "", "Eden");
        Assert.True(ClipOrganizer.RomName(["pcsx2-qt.exe"], File.Exists) == null, "opened from its own menu: no game on the line");
        Assert.True(ClipOrganizer.RomName(["pcsx2-qt.exe", Path.Combine(dir, "gone.iso")], File.Exists) == null, "a file that is not there");
        Assert.True(ClipOrganizer.RomName(["retroarch.exe", "-L", core], File.Exists) == null, "a core alone is no game");
    }

    [Test]
    public static void Tags_come_off_a_rom_name()
    {
        Assert.Equal("Final Fantasy X", ClipOrganizer.Untagged("Final Fantasy X (USA) (Rev 1) [!]"), "region, revision and dump tags");
        Assert.Equal("(Prototype)", ClipOrganizer.Untagged("(Prototype)"), "a name that is all tag stays");
    }

    [Test]
    public static void A_game_without_a_product_name_takes_its_folder_name()
    {
        Assert.Equal("Some Game", ClipOrganizer.InstallName(@"D:\Games\Some Game\bin\x64\Game.exe") ?? "", "bin and x64 skipped, as NVIDIA skips them");
        Assert.Equal("Hollow Knight", ClipOrganizer.InstallName(@"D:\SteamLibrary\steamapps\common\Hollow Knight\hollow_knight.exe") ?? "", "a library game's own folder");
        Assert.True(ClipOrganizer.InstallName(@"D:\x64\Game.exe") == null, "nothing but generic folders up to the drive");
    }

    [Test]
    public static void The_command_line_of_this_process_is_read()
    {
        string[]? args = Kairos.App.ForegroundApp.Arguments(Environment.ProcessId);
        Assert.True(args is { Length: > 0 } && Path.GetFileNameWithoutExtension(args[0]).Equals(Path.GetFileNameWithoutExtension(Environment.ProcessPath), StringComparison.OrdinalIgnoreCase),
            "its own exe first: " + string.Join(" | ", args ?? []));
    }
}
