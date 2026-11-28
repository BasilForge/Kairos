using Kairos.App;
using Kairos.Settings;
using Kairos.Ui;

namespace Kairos.Tests;

/// <summary>
/// Game colours against a made-up driver (never the real screen's colours): each screen's level goes up for a listed game in
/// front and its own level back when it is left, ended or Kairos ends; a crash's note puts it right; vibranceGUI is left alone.
/// </summary>
public static class GameColoursTests
{
    /// <summary>Two NVIDIA screens (levels 0..63, the first one's own level 10) and a laptop's own panel with no colour setting.</summary>
    sealed class FakeDisplays : IDisplayColours
    {
        public readonly Dictionary<string, int> Level = new() { [@"\\.\DISPLAY1"] = 10, [@"\\.\DISPLAY2"] = 0 };
        public readonly List<string> Writes = [];
        public int Reads, Forgets;

        public ColourLevel? Read(string device)
        {
            Reads++;
            return Level.TryGetValue(device, out int now) ? new ColourLevel(now, 0, 63) : null;
        }

        public bool Write(string device, int level)
        {
            Writes.Add($"{device}={level}");
            if (!Level.ContainsKey(device))
                return false;
            Level[device] = level;
            return true;
        }

        public void Forget() => Forgets++;
    }

    const string D1 = @"\\.\DISPLAY1", D2 = @"\\.\DISPLAY2", Panel = @"\\.\DISPLAY3";

    sealed class Rig : IDisposable
    {
        public readonly FakeDisplays Displays = new();
        public readonly string Marker = Path.Combine(Path.GetTempPath(), "kairos-tests", $"colours-{Guid.NewGuid():N}.txt");
        public readonly Dictionary<uint, string> Processes = new() { [100] = "VALORANT-Win64-Shipping", [200] = "Discord", [300] = "r5apex" };
        public bool OtherTool;
        public readonly List<bool> Hook = [];
        public readonly List<double> Looks = [];
        public GameColours Colours = null!;

        public Rig Start(params (string Exe, int Level)[] games)
        {
            Colours = new GameColours(Displays, Marker, () => OtherTool, pid => Processes.GetValueOrDefault(pid), Hook.Add);
            Colours.LookChanged += Looks.Add;
            Colours.Configure(Settings(games));
            return this;
        }

        public static ColourSettings Settings((string Exe, int Level)[] games, bool onRecording = false) =>
            new() { Games = [.. games.Select(g => new GameColour { Exe = g.Exe, Level = g.Level })], OnRecording = onRecording };

        public void Dispose()
        {
            Colours.Dispose();
            File.Delete(Marker);
        }
    }

    [Test]
    public static void Nothing_listed_touches_no_screen_and_hooks_nothing()
    {
        using var rig = new Rig().Start();
        rig.Colours.Front(100, "VALORANT-Win64-Shipping", D1);
        rig.Colours.Tick();
        Assert.Equal(0, rig.Displays.Reads + rig.Displays.Writes.Count, "no driver call");
        Assert.True(rig.Hook.Count == 0, "no foreground hook while no game is listed");
    }

    [Test]
    public static void A_listed_game_in_front_raises_its_screen_and_the_hook_follows_the_list()
    {
        using var rig = new Rig().Start(("VALORANT-Win64-Shipping", 100));
        Assert.Equal("True", string.Join(",", rig.Hook), "the hook goes on with the first listed game");
        rig.Colours.Front(100, "valorant-win64-shipping", D1);
        Assert.Equal(63, rig.Displays.Level[D1], "100 %: the driver's most");
        Assert.True(File.Exists(rig.Marker), "the screen's own level is noted before it changes");
        rig.Colours.Configure(new ColourSettings());
        Assert.Equal(10, rig.Displays.Level[D1], "unlisted: its own level back");
        Assert.Equal("True,False", string.Join(",", rig.Hook), "no game listed: the hook goes off");
    }

    [Test]
    public static void Levels_map_from_the_screens_own_to_the_drivers_most()
    {
        Assert.Equal(0, GameColours.LevelFor(new ColourLevel(5, 0, 63), 50), "NVIDIA 50 %: its own (0)");
        Assert.Equal(32, GameColours.LevelFor(new ColourLevel(5, 0, 63), 75), "NVIDIA 75 %");
        Assert.Equal(200, GameColours.LevelFor(new ColourLevel(100, 100, 200), 100), "AMD 100 %: its most saturation");
        Assert.Equal(150, GameColours.LevelFor(new ColourLevel(100, 100, 200), 75), "AMD 75 %");
        Assert.Near(0, GameColours.Saturation(50), 1e-9, "no colour filter at 50 %");
        Assert.Near(1, GameColours.Saturation(100), 1e-9, "twice the colour at 100 %");
    }

    [Test]
    public static void The_level_read_before_goes_back_never_zero()
    {
        using var rig = new Rig().Start(("r5apex", 75));
        rig.Displays.Level[D1] = 21; // the user's own vibrance in NVIDIA's control panel
        rig.Colours.Front(300, "r5apex", D1);
        Assert.Equal(32, rig.Displays.Level[D1], "75 %");
        rig.Colours.Front(200, "Discord", D1);
        Assert.Equal(21, rig.Displays.Level[D1], "another window on that screen: the level read before, not the driver's 0");
        Assert.True(!File.Exists(rig.Marker), "nothing left to give back: no note");
        rig.Colours.Front(300, "r5apex", D1);
        Assert.Equal(32, rig.Displays.Level[D1], "back in the game: up again");
    }

    [Test]
    public static void A_window_on_another_screen_keeps_the_games_colours()
    {
        using var rig = new Rig().Start(("r5apex", 100));
        rig.Colours.Front(300, "r5apex", D1);
        rig.Colours.Front(200, "Discord", D2);
        Assert.Equal(63, rig.Displays.Level[D1], "Discord on the second screen: the game's screen keeps its colours");
        Assert.Equal(0, rig.Displays.Level[D2], "and the second screen is not touched");
        rig.Colours.Front(300, "r5apex", D2);
        Assert.Equal(10, rig.Displays.Level[D1], "the game moved: its old screen gets its own level back");
        Assert.Equal(63, rig.Displays.Level[D2], "and its new screen goes up");
    }

    [Test]
    public static void A_game_that_ends_or_kairos_ending_gives_the_level_back()
    {
        using (var rig = new Rig().Start(("r5apex", 100)))
        {
            rig.Colours.Front(300, "r5apex", D1);
            rig.Colours.Tick();
            Assert.Equal(63, rig.Displays.Level[D1], "still running: kept");
            rig.Processes.Remove(300);
            rig.Colours.Tick();
            Assert.Equal(10, rig.Displays.Level[D1], "the game ended (nothing else came to the front): its own level back");
        }
        var leaving = new Rig().Start(("r5apex", 100));
        leaving.Colours.Front(300, "r5apex", D1);
        leaving.Dispose();
        Assert.Equal(10, leaving.Displays.Level[D1], "Kairos ends: its own level back");
        Assert.Equal("True,False", string.Join(",", leaving.Hook), "and the hook goes");
    }

    [Test]
    public static void A_crash_note_gives_the_level_back_at_the_next_start()
    {
        var rig = new Rig().Start(("r5apex", 100));
        rig.Colours.Front(300, "r5apex", D1);
        Assert.Equal($@"{D1}|10", File.ReadAllText(rig.Marker).Trim(), "the screen's own level, noted");
        // A crash: no Dispose. The next start finds the note.
        var next = new GameColours(rig.Displays, rig.Marker, () => false, _ => null, _ => { });
        Assert.Equal(10, rig.Displays.Level[D1], "the next start puts the screen's own level back");
        Assert.True(!File.Exists(rig.Marker), "and the note goes");
        next.Dispose();
    }

    [Test]
    public static void Vibrancegui_running_means_kairos_steps_aside()
    {
        using var rig = new Rig().Start(("r5apex", 100));
        rig.OtherTool = true;
        rig.Colours.Front(300, "r5apex", D1);
        Assert.True(rig.Displays.Writes.Count == 0, "vibranceGUI sets the colours: Kairos writes nothing");
        rig.OtherTool = false;
        rig.Colours.Front(300, "r5apex", D1);
        rig.OtherTool = true;
        rig.Colours.Front(300, "r5apex", D1);
        Assert.Equal(10, rig.Displays.Level[D1], "vibranceGUI started meanwhile: Kairos's own level goes back once, then nothing");
        int writes = rig.Displays.Writes.Count;
        rig.Colours.Front(200, "Discord", D1);
        Assert.Equal(writes, rig.Displays.Writes.Count, "and it stays out of the way");
    }

    [Test]
    public static void A_panel_without_a_colour_setting_is_skipped_silently()
    {
        using var rig = new Rig().Start(("r5apex", 100));
        rig.Colours.Front(300, "r5apex", Panel); // an NVIDIA laptop's own panel: no NVIDIA handle
        Assert.True(rig.Displays.Writes.Count == 0 && !File.Exists(rig.Marker), "nothing written, nothing noted");
        rig.Colours.Front(300, "r5apex", D1);
        Assert.Equal(63, rig.Displays.Level[D1], "an external screen on the NVIDIA card still goes up");
    }

    [Test]
    public static void Screens_changing_are_looked_up_again_and_the_level_set_again()
    {
        using var rig = new Rig().Start(("r5apex", 100));
        rig.Colours.Front(300, "r5apex", D1);
        rig.Displays.Level[D1] = 10; // the driver put its own back with the new mode
        rig.Colours.DisplaysChanged();
        Assert.Equal(1, rig.Displays.Forgets, "the screens looked up again");
        Assert.Equal(63, rig.Displays.Level[D1], "the game's level again");
        rig.Colours.Front(200, "Discord", D1);
        Assert.Equal(10, rig.Displays.Level[D1], "and its first own level is what goes back");
        rig.Colours.Front(300, "r5apex", D1);
        rig.Displays.Level.Remove(D1); // unplugged
        rig.Colours.DisplaysChanged();
        Assert.True(!File.Exists(rig.Marker), "a screen that is gone is let go");
    }

    [Test]
    public static void The_same_look_in_clips_follows_the_raised_screen()
    {
        using var rig = new Rig().Start();
        rig.Colours.Configure(Rig.Settings([("r5apex", 75)], onRecording: true));
        Assert.Near(0, rig.Colours.RecordingSaturation, 1e-9, "nothing up: no filter");
        rig.Colours.Front(300, "r5apex", D1);
        Assert.Near(0.5, rig.Colours.RecordingSaturation, 1e-9, "75 %: half again the colour");
        rig.Colours.Front(200, "Discord", D1);
        Assert.Equal("0.5,0", string.Join(",", rig.Looks.Select(l => l.ToString(System.Globalization.CultureInfo.InvariantCulture))), "on with the game, off when it is left");
        rig.Colours.Configure(Rig.Settings([("r5apex", 75)]));
        rig.Colours.Front(300, "r5apex", D1);
        Assert.Near(0, rig.Colours.RecordingSaturation, 1e-9, "the switch off: clips keep their plain colours");
    }

    [Test]
    public static void Settings_keep_one_row_per_game_in_range_and_apply_live()
    {
        var s = new AppSettings();
        s.Colours.Games = [new() { Exe = "r5apex", Level = 140 }, new() { Exe = "R5Apex", Level = 60 }, new() { Exe = " " }, null!];
        s.Normalize();
        Assert.Equal(1, s.Colours.Games.Count, "one row per game, empty ones dropped");
        Assert.Equal(100, s.Colours.Games[0].Level, "clamped to 100 %");
        s.Normalize();
        Assert.Equal(1, s.Colours.Games.Count, "normalizing again changes nothing");
        var after = SettingsStore.Copy(s);
        after.Colours.Games[0].Level = 80;
        after.Colours.OnRecording = true;
        Assert.True(!SettingsDiff.NeedsRebuild(s, after), "a level or the clips switch is set on the running engine: no rebuild");
        Assert.True(SettingsStore.Copy(new AppSettings()).Colours.Games.Count == 0, "a new install lists no game: off");
    }

    [Test]
    public static void The_card_adds_open_games_only_and_rows_set_their_level()
    {
        var vm = new SettingsViewModel();
        var s = new AppSettings();
        s.Normalize();
        vm.SeedSettings(s);
        var open = new List<NameValue> { new("Apex Legends", "r5apex"), new("Google Chrome", "chrome") };
        var was = SettingsViewModel.OpenApps;
        SettingsViewModel.OpenApps = () => open;
        try
        {
            Assert.Equal("Apex Legends", string.Join(",", vm.AddColourGames.Select(o => o.Label)), "a browser is no game");
            vm.AddColourGameCommand.Execute(open[0]);
            Assert.Equal(1, vm.ColourGames.Count, "one row");
            Assert.True(vm.HasColourGames, "the clips switch shows with a game listed");
            Assert.Equal(ColourSettings.Start, (int)vm.ColourGames[0].Level, "a new row starts at 75 %");
            Assert.True(vm.AddColourGames.Count == 0, "a listed game is not offered again");
            var row = vm.ColourGames[0];
            row.Level = 92.4;
            Assert.Equal(92, (int)row.Level, "the slider's value, as a whole percent");
            vm.RemoveColourGameCommand.Execute(row);
            Assert.True(vm.ColourGames.Count == 0 && !vm.HasColourGames, "removed: off for that game");
        }
        finally
        {
            SettingsViewModel.OpenApps = was;
        }
    }
}
