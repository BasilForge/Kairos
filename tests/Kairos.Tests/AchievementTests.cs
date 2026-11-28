using Kairos.Engine.Trophies;

namespace Kairos.Tests;

/// <summary>The Steam achievement manager: Steam's calls, the schema files, the stats a lock sets back, the helper, the list and the card.</summary>
public static class AchievementTests
{
    [Test]
    public static void Steams_table_entries_are_pinned()
    {
        // STEAMUSERSTATS_INTERFACE_VERSION013 as Steam Achievement Manager lays it out (the overloads in MSVC's order)
        Assert.Equal(0, StatsTable.GetStatFloat, "GetStat(float)");
        Assert.Equal(1, StatsTable.GetStatInt, "GetStat(int32)");
        Assert.Equal(2, StatsTable.SetStatFloat, "SetStat(float)");
        Assert.Equal(3, StatsTable.SetStatInt, "SetStat(int32)");
        Assert.Equal(6, StatsTable.SetAchievement, "SetAchievement");
        Assert.Equal(7, StatsTable.ClearAchievement, "ClearAchievement");
        Assert.Equal(8, StatsTable.AndUnlockTime, "GetAchievementAndUnlockTime");
        Assert.Equal(9, StatsTable.StoreStats, "StoreStats");
        Assert.Equal(10, StatsTable.Icon, "GetAchievementIcon");
        Assert.Equal(11, StatsTable.Attribute, "GetAchievementDisplayAttribute");
        Assert.Equal(13, StatsTable.Count, "GetNumAchievements");
        Assert.Equal(14, StatsTable.Name, "GetAchievementName");
        Assert.Equal(15, StatsTable.RequestUserStats, "RequestUserStats");
        Assert.Equal(33, StatsTable.RequestGlobal, "RequestGlobalAchievementPercentages");
        Assert.Equal(36, StatsTable.Percent, "GetAchievementAchievedPercent");
        var used = typeof(StatsTable).GetFields().Select(f => (int)f.GetValue(null)!).ToList();
        Assert.True(!used.Contains(20), "ResetAllStats is never one of them");
    }

    /// <summary>Writes Steam's binary KeyValues: a node's entries, each a type byte, a name and a value, ended by 8.</summary>
    sealed class Kv
    {
        readonly MemoryStream _bytes = new();

        void Text(string text)
        {
            _bytes.Write(System.Text.Encoding.UTF8.GetBytes(text));
            _bytes.WriteByte(0);
        }

        public Kv Node(string name, Action<Kv> inside)
        {
            _bytes.WriteByte(0);
            Text(name);
            inside(this);
            _bytes.WriteByte(8);
            return this;
        }

        public Kv Str(string name, string value)
        {
            _bytes.WriteByte(1);
            Text(name);
            Text(value);
            return this;
        }

        public Kv Int(string name, int value)
        {
            _bytes.WriteByte(2);
            Text(name);
            _bytes.Write(BitConverter.GetBytes(value));
            return this;
        }

        public Kv Float(string name, float value)
        {
            _bytes.WriteByte(3);
            Text(name);
            _bytes.Write(BitConverter.GetBytes(value));
            return this;
        }

        public Kv Progress(string stat, float unlocks) => Node("progress", p => p.Int("min_val", 0).Float("max_val", unlocks)
            .Node("value", v => v.Str("operation", "statvalue").Str("operand1", stat)));

        public byte[] Bytes()
        {
            _bytes.WriteByte(8);
            return _bytes.ToArray();
        }
    }

    /// <summary>
    /// A made-up game 480: stats kills (int), time (float, only goes up), rank (protected); achievements on kills at 10,
    /// 50 and 100 (the last one hidden), one on time, one protected, one plain. <paramref name="numbers"/>: the stats'
    /// types as numbers, the achievements' through type_int over a wrong type.
    /// </summary>
    static byte[] Schema(bool numbers = false) => new Kv().Node("480", app => app
        .Str("gamename", "Test Game")
        .Int("version", 3)
        .Node("stats", stats => stats
            .Node("1", s => (numbers ? s.Int("type", 1) : s.Str("type", "INT")).Str("name", "kills").Int("default", 0))
            .Node("2", s => (numbers ? s.Int("type", 2) : s.Str("type", "FLOAT")).Str("name", "time").Float("default", 0).Int("incrementonly", 1))
            .Node("3", s => (numbers ? s.Int("type", 1) : s.Str("type", "INT")).Str("name", "rank").Int("permission", 2))
            .Node("4", s => (numbers ? s.Int("type", 99).Int("type_int", 4) : s.Str("type", "ACHIEVEMENTS")).Node("bits", bits => bits
                .Node("0", a => a.Str("name", "ACH_10").Node("display", d => d.Int("hidden", 0)).Progress("kills", 10))
                .Node("1", a => a.Str("name", "ACH_50").Progress("kills", 50))
                .Node("2", a => a.Str("name", "ACH_100").Node("display", d => d.Int("hidden", 1)).Progress("kills", 100))
                .Node("3", a => a.Str("name", "ACH_TIME").Progress("time", 5.5f))
                .Node("4", a => a.Str("name", "ACH_PROT").Int("permission", 1))
                .Node("5", a => a.Str("name", "ACH_PLAIN")))))).Bytes();

    static string Temp(string name) => Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "kairos-tests", name + "-" + Guid.NewGuid().ToString("N"))).FullName;

    static AchievementSchema Read(byte[] bytes)
    {
        string file = Path.Combine(Temp("schema"), "UserGameStatsSchema_480.bin");
        File.WriteAllBytes(file, bytes);
        return AchievementSchema.Read(file) ?? throw new InvalidDataException("the made-up schema did not read");
    }

    [Test]
    public static void The_schema_gives_names_hidden_protected_and_linked_stats()
    {
        foreach (bool numbers in new[] { false, true })
        {
            var schema = Read(Schema(numbers));
            Assert.Equal(480u, schema.AppId, $"the app (types as numbers: {numbers})");
            Assert.Equal("Test Game", schema.Name, "its name");
            Assert.Equal("ACH_10,ACH_50,ACH_100,ACH_TIME,ACH_PROT,ACH_PLAIN", string.Join(",", schema.Achievements.Select(a => a.Api)), "in the file's order");
            var by = schema.Achievements.ToDictionary(a => a.Api);
            Assert.True(by["ACH_100"].Hidden && !by["ACH_10"].Hidden, "hidden");
            Assert.True(by["ACH_PROT"].Protected && !by["ACH_PLAIN"].Protected, "protected: permission & 3");
            Assert.Equal("kills", by["ACH_10"].Stat, "linked to its stat");
            Assert.Equal(10d, by["ACH_10"].Unlocks, "at the value that unlocks it");
            Assert.Equal(5.5d, by["ACH_TIME"].Unlocks, "a float value");
            Assert.True(by["ACH_PLAIN"].Stat == null && by["ACH_PROT"].Stat == null, "no progress: no stat");
            Assert.True(schema.Stats["time"].IsFloat && schema.Stats["time"].IncrementOnly && !schema.Stats["kills"].IsFloat, "the stats' kinds");
            Assert.True(schema.Stats["rank"].Protected && !schema.Stats["kills"].Protected, "a protected stat");
        }
    }

    [Test]
    public static void A_broken_schema_file_is_no_game()
    {
        byte[] whole = Schema();
        string folder = Temp("broken");
        string Write(string name, byte[] bytes)
        {
            string file = Path.Combine(folder, name);
            File.WriteAllBytes(file, bytes);
            return file;
        }
        Assert.True(AchievementSchema.Read(Write("half.bin", whole[..(whole.Length / 2)])) == null, "cut at half");
        Assert.True(AchievementSchema.Read(Write("empty.bin", [])) == null, "empty");
        byte[] unknown = [.. whole];
        unknown[Array.IndexOf(unknown, (byte)2)] = 9; // the first int's type byte (inside the root's name nothing is 2)
        Assert.True(AchievementSchema.Read(Write("unknown.bin", unknown)) == null, "an unknown type");
        Assert.True(AchievementSchema.Read(Path.Combine(folder, "missing.bin")) == null, "missing");
    }

    [Test]
    public static void Locking_sets_its_linked_stat_back_just_enough()
    {
        var schema = Read(Schema());
        string Resets(string[] locking, string[] stayUnlocked, double kills, double time = 9) =>
            string.Join(";", schema.Resets(locking, stayUnlocked.Contains, stat => stat == "kills" ? kills : stat == "time" ? time : null)
                .Select(r => $"{r.Stat}={r.Value}"));
        Assert.Equal("kills=50", Resets(["ACH_100"], ["ACH_10", "ACH_50"], 150), "the highest still unlocked below it");
        Assert.Equal("kills=10", Resets(["ACH_100", "ACH_50"], ["ACH_10"], 150), "below the lowest locked");
        Assert.Equal("kills=0", Resets(["ACH_10", "ACH_50", "ACH_100"], [], 150), "all locked: the stat's default");
        Assert.Equal("", Resets(["ACH_100"], ["ACH_10", "ACH_50"], 40), "already below: left alone");
        Assert.Equal("", Resets(["ACH_TIME"], [], 150), "a stat that only goes up is never written");
        Assert.True(schema.Keeps("ACH_TIME") && !schema.Keeps("ACH_10") && !schema.Keeps("ACH_PLAIN"), "only that one may come back");
        Assert.Equal("", Resets(["ACH_PLAIN", "ACH_PROT"], [], 150), "no stat linked: nothing");
    }

    /// <summary>Steam as the achievement helper changes it: every call it takes written down, each kind it refuses listed.</summary>
    sealed class FakeSteam : IAchievementEditor
    {
        public readonly Dictionary<string, bool> Has = [];
        public readonly Dictionary<string, double> Stats = [];
        public readonly HashSet<string> Refuse = [];
        public readonly List<string> Calls = [];
        public int Stores;

        public FakeSteam(params string[] unlocked)
        {
            foreach (string api in new[] { "ACH_10", "ACH_50", "ACH_100", "ACH_TIME", "ACH_PROT", "ACH_PLAIN" })
                Has[api] = unlocked.Contains(api);
        }

        public ulong RequestUserStats(ulong steamId) => 1;
        public ulong RequestGlobalPercentages() => 2;
        public bool Done(ulong call) => true;
        public List<int> Callbacks() => [SteamStats.StatsReceived];
        public int Count => Has.Count;
        public string? Name(int index) => Has.Keys.ElementAt(index);
        public bool? Achieved(string api, out uint unlockTime)
        {
            unlockTime = Has[api] ? 1_700_000_000u : 0;
            return Has[api];
        }
        public string Attribute(string api, string key) => key switch { "name" => "Name of " + api, "hidden" => api == "ACH_100" ? "1" : "0", _ => "" };
        public float? Percent(string api) => 12.5f;
        public (int Width, int Height, byte[] Rgba)? Icon(string api) => (1, 1, [Has[api] ? (byte)255 : (byte)0, 0, 0, 255]);

        bool Change(string api, bool on)
        {
            Calls.Add($"{(on ? "set" : "clear")} {api}");
            if (Refuse.Contains(api))
                return false;
            Has[api] = on;
            return true;
        }

        public bool Set(string api) => Change(api, true);
        public bool Clear(string api) => Change(api, false);
        public bool Store()
        {
            Stores++;
            return !Refuse.Contains("store");
        }
        public double? Stat(string name, bool isFloat) => Stats.TryGetValue(name, out double value) ? value : null;
        public bool SetStat(string name, bool isFloat, double value)
        {
            Calls.Add($"stat {name}={value}");
            Stats[name] = value;
            return true;
        }
    }

    /// <summary>The helper's lines for <paramref name="commands"/> (taken one per wait, then it ends).</summary>
    static List<AchievementLine> Serve(FakeSteam steam, params AchievementCommand[] commands)
    {
        var waiting = new Queue<string>(commands.Select(c => c.ToJson()));
        var output = new StringWriter();
        int left = commands.Length + 2; // a couple of quiet waits after the last command: late icons
        AchievementHelper.Serve(steam, Read(Schema()), user: 1, _ => waiting.Count > 0 ? waiting.Dequeue() : null, () => left-- > 0, output, _ => { });
        return [.. output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(AchievementLine.Parse).OfType<AchievementLine>()];
    }

    [Test]
    public static void The_helper_lists_then_sets_and_clears_storing_once()
    {
        var steam = new FakeSteam("ACH_10");
        var lines = Serve(steam, new AchievementCommand(1, true, "ACH_PLAIN"), new AchievementCommand(2, false, "ACH_10"));
        int ready = lines.FindIndex(l => l.Ready != null);
        Assert.Equal(6, ready, "a row for each achievement, then ready");
        Assert.Equal(6, lines[ready].Ready, "with how many");
        var rows = lines.Take(ready).ToDictionary(l => l.Api!);
        Assert.True(rows["ACH_10"].Achieved && rows["ACH_10"].Time == 1_700_000_000u && !rows["ACH_PLAIN"].Achieved, "each state and time");
        Assert.True(rows["ACH_100"].Hidden && rows["ACH_PROT"].Protected && !rows["ACH_10"].Protected, "hidden from Steam, protected from the schema");
        Assert.True(rows["ACH_10"].Linked && !rows["ACH_PLAIN"].Linked && rows["ACH_TIME"].Keeps && !rows["ACH_10"].Keeps, "linked stats and the one that may come back");
        Assert.Equal("Name of ACH_10", rows["ACH_10"].Name, "Steam's name");
        Assert.Equal(12.5f, rows["ACH_10"].Percent, "its share");
        Assert.True(rows["ACH_10"].IconWidth == 1 && rows["ACH_10"].Icon != null, "its icon");
        Assert.Equal("set ACH_PLAIN,clear ACH_10", string.Join(",", steam.Calls), "one change each");
        Assert.Equal(2, steam.Stores, "stored once per command");
        var after = lines.Skip(ready + 1).ToList();
        Assert.True(after.Any(l => l.Api == "ACH_PLAIN" && l.Achieved) && after.Any(l => l.Done == 1 && l.Error == null), "its new row, then done");
        Assert.True(after.Any(l => l.Api == "ACH_10" && !l.Achieved) && after.Any(l => l.Done == 2 && l.Error == null), "the second");
    }

    [Test]
    public static void Lock_all_skips_protected_and_sets_linked_stats_back()
    {
        var steam = new FakeSteam("ACH_10", "ACH_50", "ACH_100", "ACH_TIME", "ACH_PROT", "ACH_PLAIN");
        steam.Stats["kills"] = 150;
        steam.Stats["time"] = 9;
        var lines = Serve(steam, new AchievementCommand(2, false, null));
        Assert.Equal("clear ACH_10,clear ACH_50,clear ACH_100,clear ACH_TIME,clear ACH_PLAIN,stat kills=0", string.Join(",", steam.Calls),
            "every one but the protected, then the stat to its start; time (only goes up) never written");
        Assert.Equal(1, steam.Stores, "stored once");
        Assert.True(lines.Any(l => l.Done == 2 && l.Error == null), "done");
        steam.Calls.Clear();
        Serve(steam, new AchievementCommand(3, false, "ACH_PROT"));
        Assert.Equal(0, steam.Calls.Count, "a protected one is never asked for");
    }

    [Test]
    public static void A_refused_change_answers_with_its_error()
    {
        var steam = new FakeSteam();
        steam.Refuse.Add("ACH_PLAIN");
        var lines = Serve(steam, new AchievementCommand(3, true, "ACH_PLAIN"));
        var done = lines.Single(l => l.Done == 3);
        Assert.True(done.Error != null && done.Error.Contains("ACH_PLAIN"), "the error names it");
        Assert.True(lines.Last(l => l.Api == "ACH_PLAIN") is { Achieved: false }, "and its row says Steam's real state again");
        Assert.True(AchievementCommand.Parse("not json") == null && AchievementLine.Parse("Steam says hi") == null, "anything else is ignored");
    }

    /// <summary>A made-up schema of <paramref name="count"/> plain achievements (the name left out when empty).</summary>
    static byte[] Game(uint id, string name, int count) => new Kv().Node(id.ToString(System.Globalization.CultureInfo.InvariantCulture), app =>
    {
        if (name.Length > 0)
            app.Str("gamename", name);
        app.Node("stats", stats => stats.Node("1", s => s.Str("type", "ACHIEVEMENTS").Node("bits", bits =>
        {
            for (int i = 0; i < count; i++)
                bits.Node(i.ToString(System.Globalization.CultureInfo.InvariantCulture), a => a.Str("name", $"A{i}"));
        })));
    }).Bytes();

    [Test]
    public static void The_games_are_the_signed_in_accounts_newest_played_first()
    {
        string steam = Temp("steam");
        string stats = Directory.CreateDirectory(Path.Combine(steam, "appcache", "stats")).FullName;
        foreach (var (id, name, count) in new[] { (10u, "Zeta", 2), (20u, "Alpha", 1), (30u, "Empty", 0), (40u, "Other's", 1), (50u, "", 1), (60u, "Never", 1) })
            File.WriteAllBytes(Path.Combine(stats, $"UserGameStatsSchema_{id}.bin"), Game(id, name, count));
        foreach (string mine in new[] { "UserGameStats_7_10.bin", "UserGameStats_7_20.bin", "UserGameStats_7_30.bin", "UserGameStats_9_40.bin" })
            File.WriteAllBytes(Path.Combine(stats, mine), [8]);
        string config = Directory.CreateDirectory(Path.Combine(steam, "userdata", "7", "config")).FullName;
        File.WriteAllText(Path.Combine(config, "localconfig.vdf"), """
            "UserLocalConfigStore"
            {
            	"Software" { "Valve" { "Steam" { "apps"
            	{
            		"10" { "cloud" { "last_sync_state" "synchronized" } "LastPlayed" "100" }
            		"20" { "LastPlayed" "300" "Playtime" "5" }
            		"50" { "LastPlayed" "200" }
            	} } } }
            	"friends" { "LastPlayed" "999" }
            }
            """);
        var games = AchievementGames.Find(steam, 7);
        Assert.Equal("20,50,10", string.Join(",", games.Select(g => g.AppId)), "this account's games with achievements, newest played first");
        Assert.Equal("Alpha,App 50,Zeta", string.Join(",", games.Select(g => g.Name)), "the schema's name, else the app's");
        Assert.Equal("1,1,2", string.Join(",", games.Select(g => g.Count)), "how many each has");
        Assert.Equal(7u, AchievementGames.SignedInAccount(steam, active: 0), "Steam closed: the account last written");
        Assert.Equal(9u, AchievementGames.SignedInAccount(steam, active: 9), "the one Steam says is signed in");
    }

    /// <summary>
    /// A schema's own name is often the studio's code name ("Youka" for DARK SOULS: REMASTERED, "Cannula" for SILENT HILL):
    /// each game is named as Steam's app info names it (format 29, and 28 before it), the schema's name only where it has none.
    /// </summary>
    [Test]
    public static void Each_game_is_named_as_steam_names_it_not_by_its_code_name()
    {
        foreach (string format in new[] { "29", "28", "broken" })
        {
            string steam = Temp("steam-names");
            string stats = Directory.CreateDirectory(Path.Combine(steam, "appcache", "stats")).FullName;
            foreach (var (id, name) in new[] { (570940u, "Youka"), (374320u, "Solstice"), (480u, "Spacewar") })
            {
                File.WriteAllBytes(Path.Combine(stats, $"UserGameStatsSchema_{id}.bin"), Game(id, name, 1));
                File.WriteAllBytes(Path.Combine(stats, $"UserGameStats_7_{id}.bin"), [8]);
            }
            byte[] info = AppInfo(format == "29", (100, "Another game"), (570940, "DARK SOULS™: REMASTERED"), (374320, "DARK SOULS™ III"));
            File.WriteAllBytes(Path.Combine(steam, "appcache", "appinfo.vdf"), format == "broken" ? info[..^40] : info);
            var names = AchievementGames.Find(steam, 7).ToDictionary(g => g.AppId, g => g.Name);
            if (format == "broken")
            {
                Assert.Equal("Spacewar", names[480], "a cut app info file: the games still listed, by the names it gave or their own");
                continue;
            }
            Assert.Equal("DARK SOULS™: REMASTERED", names[570940], $"format {format}: Steam's name, not the schema's code name");
            Assert.Equal("DARK SOULS™ III", names[374320], $"format {format}: each its own");
            Assert.Equal("Spacewar", names[480], $"format {format}: none in Steam's app info, the schema's own");
        }
    }

    /// <summary>Steam's <c>appcache\appinfo.vdf</c> with each app's common name: format 29 (keys in a table at the end) or 28.</summary>
    static byte[] AppInfo(bool v29, params (uint App, string Name)[] apps)
    {
        string[] table = ["appinfo", "common", "name", "type"];
        var bytes = new MemoryStream();
        var w = new BinaryWriter(bytes);
        w.Write(v29 ? 0x07564429u : 0x07564428u);
        w.Write(1u); // the universe
        if (v29)
            w.Write(0L); // where the key table is, written once known
        foreach (var (app, name) in apps)
        {
            var kv = new MemoryStream();
            var k = new BinaryWriter(kv);
            void Key(string key)
            {
                if (v29)
                    k.Write(Array.IndexOf(table, key));
                else
                {
                    k.Write(System.Text.Encoding.UTF8.GetBytes(key));
                    k.Write((byte)0);
                }
            }
            void Text(string text)
            {
                k.Write(System.Text.Encoding.UTF8.GetBytes(text));
                k.Write((byte)0);
            }
            k.Write((byte)0);
            Key("appinfo");
            k.Write((byte)0);
            Key("common");
            k.Write((byte)2);
            Key("type");
            k.Write(1);
            k.Write((byte)1);
            Key("name");
            Text(name);
            k.Write([8, 8, 8]);
            w.Write(app);
            w.Write((uint)(60 + kv.Length));
            w.Write(new byte[60]); // its state, dates, token and checksums
            w.Write(kv.ToArray());
        }
        w.Write(0u);
        if (v29)
        {
            long at = bytes.Position;
            w.Write((uint)table.Length);
            foreach (string key in table)
            {
                w.Write(System.Text.Encoding.UTF8.GetBytes(key));
                w.Write((byte)0);
            }
            bytes.Position = 8;
            w.Write(at);
        }
        return bytes.ToArray();
    }

    /// <summary>A helper process as the session sees it: what was sent to it, whether it was let go, and its lines.</summary>
    sealed class FakeHelper(Action<string?> line) : Kairos.Ui.IHelperProcess
    {
        public readonly List<string> Sent = [];
        public bool Gone;
        public void Send(string text) => Sent.Add(text);
        public void Dispose() => Gone = true;
        public void Write(AchievementLine said) => line(said.ToJson());
        public void End() => line(null);
    }

    static (Kairos.Ui.AchievementSession Session, List<FakeHelper> Started, Action<double> Wait, List<AchievementLine> Got) Session()
    {
        var started = new List<FakeHelper>();
        var now = new DateTime(2026, 11, 22, 12, 0, 0);
        var got = new List<AchievementLine>();
        var session = new Kairos.Ui.AchievementSession(run => run(), (_, line) =>
        {
            var helper = new FakeHelper(line);
            started.Add(helper);
            return helper;
        }, () => now);
        session.Received += got.Add;
        return (session, started, seconds => now = now.AddSeconds(seconds), got);
    }

    [Test]
    public static void The_session_lets_go_after_a_minute_and_reconnects_for_the_next_change()
    {
        var (session, started, wait, got) = Session();
        session.Open(480);
        started[0].Write(new AchievementLine { Ready = 3 });
        wait(59);
        session.Tick();
        Assert.True(session.Connected && !started[0].Gone, "under a minute: still connected");
        wait(2);
        session.Tick();
        Assert.True(!session.Connected && started[0].Gone, "a minute without a change: let go");
        Assert.Equal(1, got.Count, "the window hears nothing of it (its rows stay)");
        int id = session.Send(true, "A");
        Assert.Equal(2, started.Count, "the next change connects again");
        Assert.Equal(0, started[1].Sent.Count, "nothing sent before it is ready");
        started[1].Write(new AchievementLine { Ready = 3 });
        Assert.Equal(new AchievementCommand(id, true, "A"), AchievementCommand.Parse(started[1].Sent.Single()), "then the change, once");
        Assert.Equal(480u, session.App, "the same game");
    }

    [Test]
    public static void Changes_made_before_ready_go_out_in_order_once()
    {
        var (session, started, _, _) = Session();
        session.Open(480);
        int first = session.Send(true, "A"), second = session.Send(false, null);
        Assert.Equal(0, started[0].Sent.Count, "waiting for ready");
        started[0].Write(new AchievementLine { Ready = 3 });
        started[0].Write(new AchievementLine { Ready = 3 });
        Assert.Equal($"{first},{second}", string.Join(",", started[0].Sent.Select(s => AchievementCommand.Parse(s)!.Id)), "in order, once each");
        session.Open(620);
        Assert.True(started[0].Gone && started.Count == 2, "another game: the first helper let go, a new one started");
        started[0].Write(new AchievementLine { Api = "LATE" });
        Assert.True(started[1].Sent.Count == 0, "and a line the old one still wrote is dropped");
    }

    [Test]
    public static void A_helper_that_ends_says_so()
    {
        var (session, started, _, got) = Session();
        session.Open(480);
        started[0].Write(new AchievementLine { Error = SteamStats.NotRunning });
        started[0].End();
        Assert.Equal(SteamStats.NotRunning, got[0].Error, "what it said");
        Assert.Equal(Kairos.Ui.AchievementSession.Ended, got[1].Error, "then that it ended");
        Assert.True(!session.Connected, "not connected");
        session.Stop();
        Assert.Equal(0u, session.App, "stopped: no game");
    }

    /// <summary>The card with game 480 picked: its helpers, what it told the engine, and whether Steam is up.</summary>
    static (Kairos.Ui.AchievementsCard Card, List<FakeHelper> Helpers, List<string> Sent, Action<bool> SteamUp) Card()
    {
        var helpers = new List<FakeHelper>();
        var sent = new List<string>();
        bool up = false;
        var card = new Kairos.Ui.AchievementsCard(run => run(), sent.Add, (_, line) =>
        {
            var helper = new FakeHelper(line);
            helpers.Add(helper);
            return helper;
        }, games: () => [], running: _ => false, steamUp: () => up);
        card.PickCommand.Execute(new Kairos.Ui.AchievementGameItem(new AchievementGame(480, "Test Game", 5, null)));
        return (card, helpers, sent, on => up = on);
    }

    static AchievementLine Row(string api, bool achieved = false, bool hidden = false, bool locked = false, string? name = null, string description = "") =>
        new() { Api = api, Name = name ?? "Name of " + api, Description = description, Achieved = achieved, Time = achieved ? 1_700_000_000u : 0, Hidden = hidden, Protected = locked, Percent = 30 };

    [Test]
    public static void Search_never_shows_a_hidden_achievement_until_revealed()
    {
        var (card, helpers, _, _) = Card();
        helpers[0].Write(Row("BOSS", hidden: true, name: "The End", description: "Defeat the final boss"));
        helpers[0].Write(Row("A", achieved: true, name: "First steps", description: "Finish the opening"));
        Assert.True(card.Loading && card.Rows.Count == 0, "the rows wait for ready");
        helpers[0].Write(new AchievementLine { Ready = 2 });
        Assert.Equal(2, card.Rows.Count, "then show");
        var hidden = card.Rows.Single(r => r.Api == "BOSS");
        Assert.True(hidden.HiddenLocked && !hidden.Name.Contains("The End") && !hidden.Description.Contains("boss"), "its real words hidden");
        card.Search = "boss";
        Assert.Equal(0, card.Rows.Count, "and the search never finds it by them");
        hidden.ShowCommand.Execute(null);
        card.Search = "boss";
        Assert.Equal("BOSS", card.Rows.Single().Api, "shown: found");
        Assert.True(hidden.Name.Contains("The End"), "with its name");
    }

    [Test]
    public static void Filter_counts_and_bulk_buttons()
    {
        var (card, helpers, sent, _) = Card();
        foreach (var row in new[] { Row("A", achieved: true), Row("B", achieved: true), Row("C"), Row("D"), Row("P", locked: true) })
            helpers[0].Write(row);
        helpers[0].Write(new AchievementLine { Ready = 5 });
        card.Filter = 1;
        Assert.Equal("A,B", string.Join(",", card.Rows.Select(r => r.Api)), "unlocked");
        card.Filter = 2;
        Assert.Equal("C,D,P", string.Join(",", card.Rows.Select(r => r.Api)), "locked");
        card.Filter = 0;
        Assert.Equal(0.4, card.Share, "2 of 5");
        Assert.True(card.CanUnlockAll && card.CanLockAll, "both bulk buttons");
        card.UnlockAllCommand.Execute(null);
        Assert.True(card.ConfirmingAll, "asks first");
        Assert.Equal(Kairos.App.Text.Format("achievements.confirmUnlock", Kairos.App.Text.Count("count.achievements", 2)), card.ConfirmAllText,
            "saying how many: the protected one left out");
        card.CancelAllCommand.Execute(null);
        card.LockAllCommand.Execute(null);
        card.ConfirmAllCommand.Execute(null);
        Assert.True(!card.ConfirmingAll && sent.Contains("trophy-quiet 480"), "the engine told: no trophy");
        helpers[0].Write(new AchievementLine { Ready = 5 }); // a second ready changes nothing
        Assert.Equal(new AchievementCommand(1, false, null), AchievementCommand.Parse(helpers[0].Sent.Single()), "one command for all");
        Assert.True(card.Rows.Where(r => r.Api is "A" or "B").All(r => !r.IsOn), "shown locked while Steam answers");

        var (only, onlyHelpers, _, _) = Card();
        onlyHelpers[0].Write(Row("P", locked: true));
        onlyHelpers[0].Write(new AchievementLine { Ready = 1 });
        Assert.True(!only.CanUnlockAll && !only.CanLockAll && only.HasNote, "only a protected one: nothing to change, and it says so");
    }

    /// <summary>A key in the search or a filter changes the list in place: never emptied and filled again (its visuals and focus kept).</summary>
    [Test]
    public static void The_list_changes_in_place()
    {
        var (card, helpers, _, _) = Card();
        foreach (var row in new[] { Row("A", achieved: true, name: "Alpha"), Row("B", name: "Beta"), Row("C", name: "Gamma") })
            helpers[0].Write(row);
        helpers[0].Write(new AchievementLine { Ready = 3 });
        var first = card.Rows.ToList();
        int resets = 0;
        card.Rows.CollectionChanged += (_, e) => resets += e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset ? 1 : 0;
        card.Search = "Gam";
        Assert.Equal("C", string.Join(",", card.Rows.Select(r => r.Api)), "searched");
        card.Search = "";
        Assert.Equal("A,B,C", string.Join(",", card.Rows.Select(r => r.Api)), "all again, in Steam's order");
        card.Filter = 2;
        Assert.Equal("B,C", string.Join(",", card.Rows.Select(r => r.Api)), "locked");
        card.Filter = 0;
        Assert.True(card.Rows.SequenceEqual(first), "the same rows, in their order");
        Assert.Equal(0, resets, "never emptied and filled again");
    }

    /// <summary>The 5 s look for the game reads Steam's files and every process off the window's thread (a sleeping drive never freezes it).</summary>
    [Test]
    public static void The_game_is_looked_for_off_the_windows_thread()
    {
        int window = Environment.CurrentManagedThreadId, seen = 0;
        bool on = false;
        var card = new Kairos.Ui.AchievementsCard(run => run(), _ => { }, (_, line) => new FakeHelper(line), games: () => [],
            running: _ => { seen = Environment.CurrentManagedThreadId; return on; }, steamUp: () => false);
        card.PickCommand.Execute(new Kairos.Ui.AchievementGameItem(new AchievementGame(480, "Test Game", 5, null)));
        on = true; // the game started
        card.Tick();
        Assert.True(SpinWait.SpinUntil(() => card.GameRunning, 5000), "told the window");
        Assert.True(seen != window, "read on another thread");
    }

    [Test]
    public static void A_refused_switch_goes_back()
    {
        var (card, helpers, _, steamUp) = Card();
        helpers[0].Write(Row("C"));
        helpers[0].Write(Row("D"));
        helpers[0].Write(new AchievementLine { Ready = 2 });
        var c = card.Rows.Single(r => r.Api == "C");
        c.IsOn = true;
        Assert.True(c.IsOn && c.Pending == 1, "on while Steam answers");
        helpers[0].Write(Row("C"));
        helpers[0].Write(new AchievementLine { Done = 1, Error = "Steam refused C" });
        Assert.True(!c.IsOn && card.HasNote, "refused: back off, and the card says so");

        var d = card.Rows.Single(r => r.Api == "D");
        d.IsOn = true;
        helpers[0].Write(new AchievementLine { Error = SteamStats.NotRunning });
        helpers[0].End();
        Assert.True(!d.IsOn && card.SteamClosed, "Steam closed meanwhile: back off, and the Open Steam line");
        card.Tick();
        Assert.Equal(1, helpers.Count, "not again while Steam is closed");
        steamUp(true);
        card.Tick();
        Assert.True(helpers.Count == 2 && card.Loading && !card.SteamClosed, "Steam up again: the list comes again");
    }
}
