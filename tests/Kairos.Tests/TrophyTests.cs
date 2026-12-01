using System.Diagnostics;
using System.Text.Json;
using Kairos.App;
using Kairos.Engine.Trophies;
using Kairos.Settings;

namespace Kairos.Tests;

/// <summary>Trophy notifications: tiers, the helper's lines, the watcher, the sounds taken from another notifier, the card and the settings.</summary>
public static class TrophyTests
{
    /// <summary>The card in the video sits where it shows on its screen: as far from the right and top edges, scaled as the screen fits the canvas.</summary>
    [Test]
    public static void The_card_in_the_video_sits_where_it_shows_on_screen()
    {
        var screen = new System.Drawing.Rectangle(0, 0, 2560, 1440);
        var card = new System.Drawing.Rectangle(1960, 36, 576, 128);
        Assert.Equal((1960f, 36f, 576f, 128f), Kairos.Engine.CardLayer.Place(card, screen, 2560, 1440), "a canvas the screen's size: the same place");
        Assert.Equal((1470f, 27f, 432f, 96f), Kairos.Engine.CardLayer.Place(card, screen, 1920, 1080), "a smaller canvas: scaled");
        var second = new System.Drawing.Rectangle(2560, 0, 2560, 1440);
        Assert.Equal((1960f, 36f, 576f, 128f), Kairos.Engine.CardLayer.Place(card with { X = 2560 + 1960 }, second, 2560, 1440), "on the second screen: from its own corner");
        var (x, _, w, _) = Kairos.Engine.CardLayer.Place(card, screen, 1080, 1920);
        Assert.True(x >= 0 && x + w <= 1080, "a 9:16 canvas: inside it, scaled to its width");
    }

    /// <summary>A game's crash reporter is never taken for the game, and a game called Crash still is one.</summary>
    [Test]
    public static void A_game_called_crash_is_found_and_its_crash_reporter_is_not()
    {
        Assert.True(!TrophyWatcher.IsCrashReporter(@"D:\Steam\steamapps\common\Crash Bandicoot N. Sane Trilogy\CrashBandicootNSaneTrilogy.exe"), "a game called Crash");
        foreach (string reporter in new[] { "UnityCrashHandler64.exe", "CrashReportClient.exe", "crashpad_handler.exe", "CrashSender1403.exe" })
            Assert.True(TrophyWatcher.IsCrashReporter(@"D:\Steam\steamapps\common\Game\" + reporter), reporter + ": a crash reporter");
    }

    /// <summary>A trophy's clip comes from the replay that runs: the quick clip only when it is on (off, none is made).</summary>
    [Test]
    public static void A_trophy_clip_comes_from_the_replay_when_the_quick_clip_is_off()
    {
        var replay = new ReplaySettings { QuickSeconds = 30 };
        Assert.Equal((false, 30), TrophyRules.ClipOf(replay), "the quick clip off: the replay's last 30 s");
        replay.QuickEnabled = true;
        Assert.Equal((true, 0), TrophyRules.ClipOf(replay), "on: the quick clip itself");
    }

    static string Temp(string name) => Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "kairos-tests", name + "-" + Guid.NewGuid().ToString("N"))).FullName;

    [Test]
    public static void Rarer_achievements_earn_better_tiers_and_the_last_one_a_platinum()
    {
        Assert.Equal(TrophyTier.Gold, TrophyRules.Tier(4.5f), "under 10 % of players: gold");
        Assert.Equal(TrophyTier.Silver, TrophyRules.Tier(10), "10 % up to 25 %: silver");
        Assert.Equal(TrophyTier.Silver, TrophyRules.Tier(24.9f), "just under 25 %: silver");
        Assert.Equal(TrophyTier.Bronze, TrophyRules.Tier(25), "25 % and more: bronze");
        Assert.Equal(TrophyTier.Bronze, TrophyRules.Tier(-1), "Steam gave no share: bronze");
        var last = new TrophyLine { Api = "END", Total = 12, Have = 12 };
        Assert.True(TrophyRules.Platinum(last), "the game's last one");
        Assert.True(!TrophyRules.Platinum(last with { Have = 11 }), "one still to go");
        Assert.True(!TrophyRules.Platinum(last with { Total = 1, Have = 1 }), "a game of one achievement has no platinum");
        Assert.True(!TrophyRules.Platinum(new TrophyLine { Total = 12, Have = 12 }), "the ready line of a game already done is no unlock");
    }

    [Test]
    public static void The_helpers_lines_round_trip_and_anything_else_is_ignored()
    {
        byte[] pixel = [1, 2, 3, 255];
        var unlock = new TrophyLine { Api = "ACH_1", Name = "Первый шаг", Description = "d", Percent = 3.5f, Total = 40, Have = 7, IconWidth = 1, IconHeight = 1,
            Icon = Convert.ToBase64String(pixel) };
        string json = unlock.ToJson();
        Assert.Equal(unlock, TrophyLine.Parse(json), "an unlock comes back whole");
        Assert.True(!json.Contains("error") && json.Contains("\"api\":"), "camel case, nulls left out");
        Assert.Equal(-1f, TrophyLine.Parse("{\"total\":3,\"have\":1}")!.Percent, "no share said: -1");
        Assert.True(!TrophyLine.Parse("{\"total\":3}")!.IsUnlock, "the ready line is no unlock");
        Assert.True(TrophyLine.Parse("Steam says hello") == null && TrophyLine.Parse("{broken") == null && TrophyLine.Parse(null) == null, "other output ignored");
        var icon = TrophyCard.IconOf(unlock)!.Value;
        Assert.True(icon.Width == 1 && icon.Height == 1 && icon.Rgba.SequenceEqual(pixel), "the icon's pixels");
        Assert.True(TrophyCard.IconOf(unlock with { Icon = "not base 64!" }) == null && TrophyCard.IconOf(unlock with { IconWidth = 0 }) == null, "a damaged or missing icon: a cup");
        var said = new StringWriter();
        Assert.Equal(2, TrophyHelper.Run(["--trophies", "x"], said), "the helper started wrong");
        Assert.True(TrophyLine.Parse(said.ToString().Trim())?.Error?.Contains("usage") == true, "says so in a line the engine reads");
    }

    /// <summary>Steam as the helper reads it: the achievements' states unknown until <see cref="LoadedAfter"/> reads of its queue.</summary>
    sealed class FakeSteam : IAchievementSource
    {
        public readonly Dictionary<string, (bool Has, uint When)> State = [];
        public int LoadedAfter = 3, Polls, Requests;
        public bool NoAchievements;
        bool Loaded => Polls >= LoadedAfter;
        public ulong RequestUserStats(ulong steamId) => (ulong)++Requests;
        public ulong RequestGlobalPercentages() => 99;
        public bool Done(ulong call) => true;
        public List<int> Callbacks() => ++Polls == LoadedAfter ? [SteamStats.StatsReceived] : [];
        public int Count => NoAchievements ? 0 : State.Count;
        public string? Name(int index) => State.Keys.ElementAt(index);
        public bool? Achieved(string api, out uint unlockTime)
        {
            unlockTime = Loaded ? State[api].When : 0;
            return Loaded ? State[api].Has : null;
        }
        public string Attribute(string api, string key) => key == "name" ? "Name of " + api : "";
        public float? Percent(string api) => 7;
        public (int Width, int Height, byte[] Rgba)? Icon(string api) => (1, 1, new byte[4]);
    }

    static List<TrophyLine> Lines(StringWriter output) => [.. output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(TrophyLine.Parse).OfType<TrophyLine>()];

    [Test]
    public static void Trophies_the_user_already_had_never_pop_up_however_late_steam_loads_them()
    {
        const long now = 2_000_000_000;
        var steam = new FakeSteam { LoadedAfter = 60 }; // 15 s: past the 10 s the first helper waited before comparing
        steam.State["OLD"] = (true, 1_500_000_000); // had for years: unknown to Steam for the first reads
        steam.State["A"] = (false, 0);
        steam.State["LATE"] = (false, 0);
        steam.State["B"] = (false, 0);
        var output = new StringWriter();
        int sleeps = 0;
        TrophyHelper.Watch(steam, user: 1, () => sleeps < 120, output, _ =>
        {
            if (++sleeps == 90)
            {
                steam.State["A"] = ((true, (uint)now)); // unlocked now
                steam.State["LATE"] = ((true, 1_600_000_000)); // Steam's record caught up: an old one
            }
        }, () => now);
        var lines = Lines(output);
        Assert.Equal((4, 1), (lines[0].Total, lines[0].Have), "ready once Steam knew all four: one had");
        Assert.Equal("A", string.Join(",", lines.Where(l => l.IsUnlock).Select(l => l.Api)), "only the one unlocked now");
        var a = lines.Single(l => l.IsUnlock);
        Assert.Equal(("Name of A", 7f, 1), (a.Name, a.Percent, a.IconWidth), "with its name, share and icon");
        Assert.Equal(2, steam.Requests, "stats asked again once 10 s went by without them");
    }

    [Test]
    public static void The_helper_asks_again_less_and_less_often_and_leaves_a_game_without_achievements()
    {
        var slow = new FakeSteam { LoadedAfter = 400 }; // 100 s of reads before Steam has them
        slow.State["A"] = (false, 0);
        int reads = 0;
        TrophyHelper.Watch(slow, 1, () => reads++ < 500, new StringWriter(), _ => { }, () => 0);
        Assert.Equal(4, slow.Requests, "at 0, 10, 30 and 70 s: not every moment");

        var none = new FakeSteam { NoAchievements = true };
        var output = new StringWriter();
        int left = 0;
        TrophyHelper.Watch(none, 1, () => left++ < 1000, output, _ => { }, () => 0);
        Assert.True(left < 20 && Lines(output).Single().Total == 0, "no achievements: says so and ends, not watching for nothing");
    }

    [Test]
    public static void Trophies_unlocked_together_each_get_their_whole_turn()
    {
        var shown = new List<string>();
        var timers = new Queue<Action>();
        var queue = new TrophyQueue(t => shown.Add(t.Name), (_, then) => timers.Enqueue(then), 5850);
        queue.Add(new("You earned a trophy", "A", TrophyTier.Bronze, null));
        queue.Add(new("You earned a trophy", "B", TrophyTier.Gold, null));
        queue.Add(new("Platinum", "Game", TrophyTier.Platinum, null));
        Assert.Equal("A", string.Join(",", shown), "the first at once, the others wait");
        timers.Dequeue()();
        Assert.Equal("A,B", string.Join(",", shown), "the next when the first had its time");
        timers.Dequeue()();
        timers.Dequeue()();
        Assert.Equal(("A,B,Game", 0), (string.Join(",", shown), timers.Count), "the platinum last, then nothing waits");
        queue.Add(new("You earned a trophy", "C", TrophyTier.Silver, null));
        Assert.Equal("A,B,Game,C", string.Join(",", shown), "a later one shows at once again");
    }

    [Test]
    public static void The_watcher_starts_one_helper_per_game_and_raises_its_unlocks()
    {
        // The helper is cmd here: it writes what the real one would, then waits as the real one waits for the game
        const string ready = "{\"total\":3,\"have\":1}", unlocked = "{\"api\":\"A\",\"name\":\"First\",\"percent\":5,\"total\":3,\"have\":2}";
        var got = new List<(TrophyLine Line, string Game)>();
        using var came = new ManualResetEventSlim();
        uint running = 0;
        string folder = Temp("game");
        using var watcher = new TrophyWatcher(a => a(), () => running, id => id == 440 ? ("Game", folder) : null, f => f == folder ? 1234 : null,
            (_, _) => new ProcessStartInfo("cmd.exe", $"/c echo {ready}& echo {unlocked}& ping -n 30 127.0.0.1 >nul"));
        watcher.Unlocked += (line, game) =>
        {
            lock (got)
                got.Add((line, game));
            came.Set();
        };
        watcher.Configure(true);
        watcher.Look();
        Assert.Equal(0, watcher.Starts, "no game running: nothing");
        running = 440;
        watcher.Look();
        watcher.Look();
        Assert.Equal(1, watcher.Starts, "one helper for the game");
        Assert.True(came.Wait(5000), "its unlock came");
        lock (got)
            Assert.Equal(("A", "First", 5f, "Game", 1), (got[0].Line.Api, got[0].Line.Name, got[0].Line.Percent, got[0].Game, got.Count), "the unlock alone, with the game's name");
        watcher.Configure(false);
        watcher.Configure(true);
        watcher.Look();
        Assert.Equal(2, watcher.Starts, "turned off and on during the same game: read again");
        watcher.Configure(false);
    }

    [Test]
    public static void Changes_made_in_the_window_show_no_trophy()
    {
        var now = new DateTime(2026, 11, 22, 12, 0, 0);
        using var watcher = new TrophyWatcher(a => a(), () => 0, now: () => now);
        Assert.True(!watcher.Quieted(480), "nothing said: trophies show");
        watcher.Quiet(480);
        now = now.AddSeconds(TrophyWatcher.QuietSeconds - 1);
        Assert.True(watcher.Quieted(480) && !watcher.Quieted(620), "the window changes that game's achievements: no trophy for them");
        now = now.AddSeconds(2);
        Assert.True(!watcher.Quieted(480), "a while after: trophies show again");
    }

    [Test]
    public static void A_helper_that_failed_is_not_started_again_for_the_same_game()
    {
        string folder = Temp("game");
        int pid = int.MaxValue - 3; // ids no process has (Windows ignores an id's low two bits: never one near a real one)
        using var watcher = new TrophyWatcher(a => a(), () => 440, _ => ("Game", folder), _ => pid,
            (_, _) => new ProcessStartInfo("cmd.exe", "/c echo {\"error\":\"no stats\"}"));
        watcher.Configure(true);
        watcher.Look();
        Thread.Sleep(600); // it wrote its error and ended
        watcher.Look();
        watcher.Look();
        Assert.Equal(1, watcher.Starts, "never again while that game runs");
        pid = int.MaxValue - 7; // the game started again
        watcher.Look();
        Assert.Equal(2, watcher.Starts, "a new game process: tried again");
        watcher.Configure(false);
    }

    /// <summary>Its helper ended while the game runs (no achievements, Steam said no): Steam's files and every process are not read again each 2 s.</summary>
    [Test]
    public static void A_helper_that_ended_while_its_game_runs_does_not_look_again()
    {
        string folder = Temp("game-runs");
        int scans = 0;
        using var watcher = new TrophyWatcher(a => a(), () => 440, _ => ("Game", folder),
            _ => { Interlocked.Increment(ref scans); return Environment.ProcessId; }, // the game: a process that runs
            (_, _) => new ProcessStartInfo("cmd.exe", "/c echo {\"total\":0}"));
        watcher.Configure(true);
        watcher.Look();
        Thread.Sleep(600); // no achievements: it said so and ended
        int before = Volatile.Read(ref scans);
        watcher.Look();
        watcher.Look();
        Assert.Equal(before, Volatile.Read(ref scans), "its game still runs: not looked for again");
        Assert.Equal(1, watcher.Starts, "nor started again");
        watcher.Configure(false);
    }

    /// <summary>An unlock the settings window made while its quiet is still on its way to the engine's thread: judged after it there, no trophy.</summary>
    [Test]
    public static void An_unlock_is_judged_on_the_engines_thread_after_a_quiet_on_its_way()
    {
        string folder = Temp("quiet-race");
        var queue = new System.Collections.Concurrent.ConcurrentQueue<Action>();
        using var watcher = new TrophyWatcher(queue.Enqueue, () => 440, _ => ("Game", folder), _ => Environment.ProcessId,
            (_, _) => new ProcessStartInfo("cmd.exe", "/c echo {\"api\":\"ACH_1\",\"name\":\"First\"}"));
        int trophies = 0;
        watcher.Unlocked += (_, _) => trophies++;
        watcher.Configure(true);
        watcher.Look();
        Assert.True(SpinWait.SpinUntil(() => !queue.IsEmpty, 5000), "the helper's unlock came, its trophy on the engine's queue");
        watcher.Quiet(440); // the window's quiet, queued on the engine's thread before that trophy runs
        while (queue.TryDequeue(out var run))
            run();
        Assert.Equal(0, trophies, "made in Kairos's window: no trophy");
        watcher.Configure(false);
    }

    /// <summary>
    /// The owner's trophy look ships with Kairos (the program folder's trophy-theme\), so everyone sees and hears what the
    /// owner made (2026-12-01); one the user took from Steam Achievement Notifier shows in its place.
    /// </summary>
    [Test]
    public static void The_shipped_theme_shows_unless_the_user_took_their_own()
    {
        using (var shipped = TrophyTheme.Load(TrophyTheme.BuiltIn))
            Assert.True(shipped is { PlatinumIcon: not null } && shipped.Cups.All(cup => cup != null), "the shipped look is whole: background, three cups, the platinum");
        foreach (var tier in Enum.GetValues<TrophyTier>())
            Assert.True(SaveSound.ReadValid(TrophyTheme.SoundPath(tier, TrophyTheme.BuiltIn)) != null, $"its {tier} sound");
        Assert.True(TrophyTheme.PlatinumPath(TrophyTheme.BuiltIn) != null, "the Gaming hub's trophy picture");

        string own = Temp("own"), builtIn = Temp("built-in");
        Assert.Equal(builtIn, TrophyTheme.LookFolder(own, builtIn), "none taken: the shipped look");
        File.WriteAllText(Path.Combine(own, "theme.json"), "{}");
        Assert.Equal(own, TrophyTheme.LookFolder(own, builtIn), "their own taken: theirs");
    }

    [Test]
    public static void A_trophy_sounds_as_the_user_took_it_else_as_Kairos_ships_it()
    {
        string own = Temp("own-sound"), builtIn = Temp("built-in-sound");
        byte[] bells = TrophySound.Of(TrophyTier.Gold, own, builtIn), tip = Chime.TipWav();
        Assert.True(bells.Length > 44 && !bells.SequenceEqual(tip), "neither: Kairos's bells");
        File.WriteAllBytes(TrophyTheme.SoundPath(TrophyTier.Gold, builtIn), tip);
        Assert.True(TrophySound.Of(TrophyTier.Gold, own, builtIn).SequenceEqual(tip), "none taken: the shipped one");
        File.WriteAllBytes(TrophyTheme.SoundPath(TrophyTier.Gold, own), bells);
        Assert.True(TrophySound.Of(TrophyTier.Gold, own, builtIn).SequenceEqual(bells), "their own taken: theirs");
    }

    /// <summary>The PS5 card held in place: drawn once, not again every 15 ms over the game.</summary>
    [Test]
    public static void The_ps5_card_draws_again_only_when_its_picture_changes()
    {
        TestFfmpeg.Load();
        string folder = Temp("theme-held");
        Assert.True(TrophyTheme.Import(FakeNotifier(), folder), "a theme");
        using var theme = TrophyTheme.Load(folder)!;
        using var card = new Ps5Card(theme, new TrophyShown("", "A held one", TrophyTier.Bronze, (2, 2, new byte[16])), 1f);
        card.Frame(2.5, out _);
        Assert.True(card.Changed, "the first picture: drawn");
        card.Frame(2.5, out _);
        Assert.True(!card.Changed, "the same moment again: not drawn again");
        card.Frame(5.8, out _);
        Assert.True(card.Changed, "sliding out: drawn");
    }

    /// <summary>
    /// A Steam Achievement Notifier install as the PS5 look sets it up (made-up pictures, Segoe UI standing in for its
    /// fonts inside a made-up app.asar); its settings folder is under the returned folder.
    /// </summary>
    static string FakeNotifier(string preset = "ps5")
    {
        string local = Temp("local");
        string app = Path.Combine(local, "Steam Achievement Notifier (V1.9)");
        string assets = Directory.CreateDirectory(Path.Combine(app, "userthemes", "PS5", "assets")).FullName;
        string resources = Directory.CreateDirectory(Path.Combine(local, "Programs", "steamachievementnotifierv1.9", "resources")).FullName;
        string Picture(string name, int w, int h, System.Drawing.Imaging.ImageFormat format)
        {
            string path = Path.Combine(assets, name);
            using var bmp = new System.Drawing.Bitmap(w, h);
            using (var g = System.Drawing.Graphics.FromImage(bmp))
                g.Clear(System.Drawing.Color.FromArgb(255, 30, 40, 60));
            bmp.Save(path, format);
            return path;
        }
        string back = Picture("ps5.gif", 120, 20, System.Drawing.Imaging.ImageFormat.Gif);
        string bronze = Picture("PS5 Bronze.png", 8, 10, System.Drawing.Imaging.ImageFormat.Png);
        string silver = Picture("PS5 Silver.png", 8, 10, System.Drawing.Imaging.ImageFormat.Png);
        string gold = Picture("PS5 Gold.png", 8, 10, System.Drawing.Imaging.ImageFormat.Png);
        string platIcon = Picture("Plat Icon.png", 15, 15, System.Drawing.Imaging.ImageFormat.Png);
        string sound = Path.Combine(assets, "PS5 Achievement.wav"), platSound = Path.Combine(assets, "PS5 100%.wav");
        File.WriteAllBytes(sound, Chime.Wav());
        File.WriteAllBytes(platSound, Chime.TipWav());
        byte[] font = File.ReadAllBytes(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "segoeui.ttf"));
        WriteAsar(Path.Combine(resources, "app.asar"), new()
        {
            ["fonts/SourceSansPro-Light.ttf"] = font,
            ["fonts/SourceSansPro-ExtraLight.ttf"] = font,
            ["dist/lang/english.js"] = "global: { congrats: \"Well done!\", achievementunlocked: \"Trophy \\\"got\\\"\", gamecompletedesc: \"All of them!\" }"u8.ToArray(),
        });
        object Type(string file, string[] cups, int decorationpos) => new
        {
            preset, soundmode = "file", soundfile = file, volume = 30, bgstyle = "bgimg", bgimg = back, decorationpos,
            customicons = new { plat = platIcon, ps5 = new { decoration = cups }, @default = new { logo = Path.Combine(resources, "img", "logo.svg") } },
        };
        File.WriteAllText(Path.Combine(app, "config.json"), JsonSerializer.Serialize(new
        {
            lang = "english",
            customisation = new
            {
                main = Type(sound, [bronze, bronze, "gold.svg"], 1), semi = Type(sound, [bronze, silver, "gold.svg"], 1),
                rare = Type(sound, [bronze, silver, gold], 1), plat = Type(platSound, ["a.svg", "b.svg", gold], 0),
            },
        }));
        return local;
    }

    /// <summary>An Electron app.asar of these files: its JSON header (in a pickle), then their bytes.</summary>
    static void WriteAsar(string path, Dictionary<string, byte[]> files)
    {
        var root = new Dictionary<string, object>();
        using var data = new MemoryStream();
        foreach (var (name, bytes) in files)
        {
            var node = root;
            string[] parts = name.Split('/');
            foreach (string part in parts[..^1])
            {
                var children = (Dictionary<string, object>)(node.TryGetValue("files", out var f) ? f : node["files"] = new Dictionary<string, object>());
                node = (Dictionary<string, object>)(children.TryGetValue(part, out var c) ? c : children[part] = new Dictionary<string, object>());
            }
            var list = (Dictionary<string, object>)(node.TryGetValue("files", out var l) ? l : node["files"] = new Dictionary<string, object>());
            list[parts[^1]] = new Dictionary<string, object> { ["size"] = bytes.Length, ["offset"] = data.Length.ToString() };
            data.Write(bytes);
        }
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(root);
        int pad = (4 - json.Length % 4) % 4;
        using var file = new BinaryWriter(File.Create(path));
        file.Write(4u);
        file.Write((uint)(8 + json.Length + pad));
        file.Write((uint)(4 + json.Length + pad));
        file.Write(json.Length);
        file.Write(json);
        file.Write(new byte[pad]);
        file.Write(data.ToArray());
    }

    static int Peak(byte[] wav) => System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(wav.AsSpan(44, (wav.Length - 44) & ~1)).ToArray().Max(s => Math.Abs((int)s));

    [Test]
    public static void Another_notifiers_ps5_look_and_sounds_become_kaiross_own_once()
    {
        TestFfmpeg.Load();
        string local = FakeNotifier(), mine = Temp("theme");
        Assert.True(TrophyTheme.Import(local, mine) && TrophyTheme.Ready(mine), "its look came");
        foreach (string file in new[] { "background.gif", "bronze.png", "silver.png", "gold.png", "platinum-icon.png", "title.ttf", "text.ttf" })
            Assert.True(File.Exists(Path.Combine(mine, file)), file);
        foreach (var tier in Enum.GetValues<TrophyTier>())
            Assert.True(SaveSound.ReadValid(TrophyTheme.SoundPath(tier, mine)) != null, $"its {tier} sound, as Kairos plays them");
        string full = Path.Combine(mine, "full.wav");
        SaveSound.Import(Path.Combine(local, "Steam Achievement Notifier (V1.9)", "userthemes", "PS5", "assets", "PS5 Achievement.wav"), full, maxSeconds: 10);
        double ratio = Peak(File.ReadAllBytes(TrophyTheme.SoundPath(TrophyTier.Bronze, mine))) / (double)Peak(File.ReadAllBytes(full));
        Assert.True(ratio is > 0.28 and < 0.32, $"as loud as its 30 % volume ({ratio:0.000})");

        using (var theme = TrophyTheme.Load(mine))
        {
            Assert.True(theme != null, "it loads");
            Assert.Equal(("Trophy \"got\"", "Well done!", "All of them!"), (theme!.Names.Unlocked, theme.Names.Congrats, theme.Names.AllUnlocked), "its words, in its language");
            Assert.True(theme.Cups.All(c => c != null) && theme.PlatinumIcon != null, "a trophy for each tier (each from its own type), the platinum's icon");
            Assert.Equal("Segoe UI", theme.Title.Name, "the fonts out of its app.asar");
        }

        File.WriteAllBytes(TrophyTheme.SoundPath(TrophyTier.Gold, mine), Chime.TipWav());
        Assert.True(TrophyTheme.Import(local, mine), "still ready");
        Assert.True(File.ReadAllBytes(TrophyTheme.SoundPath(TrophyTier.Gold, mine)).SequenceEqual(Chime.TipWav()), "nothing taken twice");

        string other = Temp("other");
        Assert.True(!TrophyTheme.Import(FakeNotifier("xboxone"), other) && !TrophyTheme.Ready(other), "another look than the PS5's: Kairos's own card");
        Assert.True(SaveSound.ReadValid(TrophyTheme.SoundPath(TrophyTier.Platinum, other)) != null, "with that notifier's sounds still");
        Assert.True(!TrophyTheme.Import(Temp("none"), Temp("nothing")) && TrophyTheme.Load(Temp("nothing")) == null, "none installed: nothing");
    }

    /// <summary>A theme whose cup is damaged loads as none and lets go of the pictures it opened first (no file held).</summary>
    [Test]
    public static void A_theme_that_fails_partway_holds_no_file()
    {
        TestFfmpeg.Load();
        string folder = Temp("theme");
        Assert.True(TrophyTheme.Import(FakeNotifier(), folder), "a theme");
        File.WriteAllText(Path.Combine(folder, "silver.png"), "not a picture");
        Assert.True(TrophyTheme.Load(folder) == null, "a damaged cup: no theme");
        string background = Path.Combine(folder, "background.gif");
        bool free = true;
        try
        {
            File.Delete(background);
        }
        catch (IOException)
        {
            free = false;
        }
        Assert.True(free && !File.Exists(background), "the background opened before it is let go");
    }

    [Test]
    public static void Files_are_read_out_of_an_app_asar_and_words_out_of_its_language_file()
    {
        string asar = Path.Combine(Temp("asar"), "app.asar");
        WriteAsar(asar, new() { ["a/b.txt"] = "bee"u8.ToArray(), ["c.txt"] = "sea"u8.ToArray() });
        Assert.Equal("bee", System.Text.Encoding.UTF8.GetString(AsarFile.Read(asar, "a/b.txt")!), "a file in a folder");
        Assert.Equal("sea", System.Text.Encoding.UTF8.GetString(AsarFile.Read(asar, "c.txt")!), "after it");
        Assert.True(AsarFile.Read(asar, "a/none.txt") == null && AsarFile.Read(asar + "x", "c.txt") == null, "a file or an archive not there: null");
        string notAsar = Path.Combine(Temp("asar"), "x.asar");
        File.WriteAllText(notAsar, "hello world, not an archive");
        Assert.True(AsarFile.Read(notAsar, "c.txt") == null, "not an archive: null");
        byte[] js = "{ xcongrats: \"no\", congrats: \"\\u00a1Bien!\", other: \"x\" }"u8.ToArray();
        Assert.Equal("¡Bien!", TrophyTheme.LangWord(js, "congrats"), "the key's own text, escapes read");
        Assert.True(TrophyTheme.LangWord(js, "missing") == null && TrophyTheme.LangWord(null, "congrats") == null, "none: null");
    }

    [Test]
    public static void The_ps5_card_slides_in_and_out_with_its_moving_background()
    {
        TestFfmpeg.Load();
        string folder = Temp("theme");
        Assert.True(TrophyTheme.Import(FakeNotifier(), folder), "a theme");
        using var theme = TrophyTheme.Load(folder)!;
        Assert.True(Math.Abs(Ps5Card.Ease(0.5) - 0.8024) < 0.001 && Ps5Card.Ease(0) == 0 && Ps5Card.Ease(1) == 1, "CSS's ease");
        Assert.Equal((690 / 8.5f, 0.0), Ps5Card.Motion(0), "starts to the right, clear");
        Assert.Equal((0f, 1.0), Ps5Card.Motion(0.4), "in place after 0.4 s");
        Assert.Equal((0f, 1.0), Ps5Card.Motion(5.5), "held");
        Assert.True(Ps5Card.Motion(5.8) is { Right: > 0, Opacity: > 0 and < 1 } && Ps5Card.Motion(6).Opacity == 0, "out to the right by 6 s");

        foreach (var tier in Enum.GetValues<TrophyTier>())
        {
            using var card = new Ps5Card(theme, new TrophyShown("", "Every Last One of the Hollow Knights Who Stood Guard at the Gate", tier, (2, 2, new byte[16])), 1.5f);
            var place = card.Place(new System.Drawing.Rectangle(0, 0, 1920, 1080));
            Assert.Equal((1920, 38), (place.Right, place.Top), "25 points from the top, to the right edge");
            var frame = card.Frame(3, out byte alpha);
            Assert.Equal((place.Width, place.Height), (frame.Width, frame.Height), "the window's size");
            Assert.True(alpha == 255 && frame.GetPixel(0, 0).A == 0 && frame.GetPixel(500, 86).A == 255, $"{tier}: round corners, a solid card");
            Assert.True(frame.GetPixel(place.Width - 10, 86).A == 0, "the 25 points to the edge stay clear");
            card.Frame(0, out alpha);
            Assert.Equal((byte)0, alpha, "clear as it starts");
        }

        using var bmp = new System.Drawing.Bitmap(1, 1);
        using var g = System.Drawing.Graphics.FromImage(bmp);
        using var font = new System.Drawing.Font(theme.Title, 31, System.Drawing.GraphicsUnit.Pixel);
        Assert.Equal(1, Ps5Card.Lines(g, "A sample trophy", font, 438, 2).Count, "a short name: one line");
        var lines = Ps5Card.Lines(g, "one two three four five six seven eight nine ten eleven twelve thirteen fourteen fifteen sixteen seventeen", font, 300, 2);
        Assert.True(lines.Count == 2 && lines[1].EndsWith("seventeen") && lines[0].Length > 0, "a long one: two lines, the rest on the second (cut with … as drawn)");
    }

    [Test]
    public static void The_card_is_drawn_at_the_screens_scale_on_either_side()
    {
        foreach (bool rtl in new[] { false, true })
            foreach (var tier in Enum.GetValues<TrophyTier>())
            {
                using var card = TrophyCard.Paint("You earned a trophy", "A very long achievement name that cannot fit on one line at all", tier, (2, 2, new byte[16]), rtl, 1.5f);
                Assert.Equal((600, 126), (card.Width, card.Height), "400 x 84 at 1.5x");
                Assert.True(card.GetPixel(0, 0).A == 0 && card.GetPixel(300, 63).A > 200, "rounded corners, a solid card");
            }
        Assert.True(TrophyCard.TierColor(TrophyTier.Gold) != TrophyCard.TierColor(TrophyTier.Bronze), "each tier its colour");
        Assert.True(TrophyCard.StartsLeftToRight("ELDEN RING™") && TrophyCard.StartsLeftToRight("100% Первый") && !TrophyCard.StartsLeftToRight("كأس تجريبي")
                    && !TrophyCard.StartsLeftToRight("123"), "a name's own direction, from its first letter");
        Assert.Equal(new System.Drawing.Point(1920 - 300 - 16, 16), SaveToast.Place(new System.Drawing.Rectangle(0, 0, 1920, 1080), new System.Drawing.Size(300, 50), 16), "top right");
    }

    [Test]
    public static void Trophies_are_kept_in_the_settings_and_set_live()
    {
        var s = new AppSettings();
        Assert.True(!s.Trophies.On && !s.Trophies.SaveClip, "off on a new install");
        s.Trophies.On = true;
        s.Trophies.SaveClip = true;
        var back = SettingsStore.Copy(s);
        Assert.Equal((true, true), (back.Trophies.On, back.Trophies.SaveClip), "round trips");
        var after = SettingsStore.Copy(s);
        after.Trophies.On = false;
        Assert.True(!SettingsDiff.NeedsRebuild(s, after), "no rebuild: the engine starts or stops its watcher");
    }
}
