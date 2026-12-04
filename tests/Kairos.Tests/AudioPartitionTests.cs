using Kairos.App;
using Kairos.Engine;
using Kairos.Engine.Audio;
using Kairos.Settings;

namespace Kairos.Tests;

/// <summary>Which processes each sound row captures: no sound twice, none lost.</summary>
public static class AudioPartitionTests
{
    // explorer(10) ── steam(20) ── game(21)
    //              ├─ Discord(30) ── Discord(31), Discord(32)
    //              ├─ chrome(40) ── chrome(41: its audio)
    //              ├─ Spotify(50)
    //              ├─ Kairos(60, this engine) and Kairos(61, its settings window)
    //              └─ KairosTone(70)
    static readonly ProcInfo[] Processes =
    [
        new(10, 1, "explorer"), new(20, 10, "steam"), new(21, 20, "r5apex"),
        new(30, 10, "Discord"), new(31, 30, "Discord"), new(32, 30, "Discord"),
        new(40, 10, "chrome"), new(41, 40, "chrome"), new(50, 10, "Spotify"),
        new(60, 10, "Kairos"), new(61, 60, "Kairos"), new(70, 10, "KairosTone"),
    ];

    static PartitionInput Rows(uint game = 21, params AudioSource[] added) =>
        new(game, [.. AudioSettings.BuiltInSources(), .. added], SelfName: "Kairos");

    static string Other(IReadOnlyDictionary<string, uint[]> a) => string.Join(",", a.GetValueOrDefault("other", []).Order());

    [Test]
    public static void The_game_and_discord_are_their_rows_the_rest_is_other_sounds()
    {
        var a = AudioPartition.Assign(Processes, new HashSet<uint> { 21, 31, 41, 50, 60, 70 }, Rows());
        Assert.Equal("21", string.Join(",", a["game"]), "the game");
        Assert.Equal("30", string.Join(",", a["discord"]), "Discord's first process: its children with it");
        Assert.Equal("41,50,70", Other(a), "chrome's audio, Spotify, the helper; Kairos itself not");
    }

    /// <summary>
    /// A sound mixer app plays every other app's sound again (SteelSeries Sonar on the headphones): as Other sounds it
    /// put Discord and the game in the clip twice, a moment apart (measured with Sonar on, 2026-10-21; Discord in Other
    /// sounds with Logitech MIXLINE, a user's report 2026-10-24).
    /// </summary>
    [Test]
    public static void A_sound_mixer_app_is_never_other_sounds()
    {
        ProcInfo[] processes = [.. Processes, new(80, 10, "SteelSeriesSonar"), new(81, 10, "NVIDIA Broadcast"), new(82, 10, "voicemeeterpro"), new(83, 10, "MIXLINE")];
        var a = AudioPartition.Assign(processes, new HashSet<uint> { 31, 50, 80, 81, 82, 83 }, Rows());
        Assert.Equal("50", Other(a), "Spotify; not Sonar, Broadcast, Voicemeeter or MIXLINE (each app is heard from itself)");
    }

    [Test]
    public static void An_app_the_user_left_out_is_not_in_other_sounds()
    {
        var input = Rows() with { LeavesOut = name => name == "Spotify" };
        var a = AudioPartition.Assign(Processes, new HashSet<uint> { 41, 50, 70 }, input);
        Assert.Equal("41,70", Other(a), "Spotify left out by the user");
    }

    [Test]
    public static void A_mixer_app_kept_in_is_in_other_sounds()
    {
        ProcInfo[] processes = [.. Processes, new(80, 10, "SteelSeriesSonar")];
        var input = Rows() with { LeavesOut = name => name == "Spotify" };
        var a = AudioPartition.Assign(processes, new HashSet<uint> { 50, 80 }, input);
        Assert.Equal("80", Other(a), "Sonar kept in by the user's rule, Spotify left out");
    }

    [Test]
    public static void Other_sounds_lists_its_apps_and_the_left_out_ones()
    {
        ProcInfo[] processes = [.. Processes, new(80, 10, "SteelSeriesSonar"), new(81, 80, "SteelSeriesSonar")];
        var list = OtherApps.List(processes, new HashSet<uint> { 41, 50, 60, 81 }, [41, 50], [80], "Kairos");
        Assert.Equal("chrome:True,Spotify:True,SteelSeriesSonar:False", string.Join(",", list.Select(o => $"{o.Name}:{o.Recorded}")),
            "A-Z, recorded or left out, Kairos never");
    }

    /// <summary>The leave-out rule names Spotify, but only what Other sounds would take is left out: not the game, not a device row's app.</summary>
    [Test]
    public static void Only_what_other_sounds_would_take_is_left_out()
    {
        var music = new AudioSource { Id = "output:music", Kind = AudioSourceKind.Output, Target = "{music-device}", Label = "Music" };
        var input = Rows(50, music) with { OnOutputs = new Dictionary<uint, string> { [41] = "{music-device}" }, LeavesOut = n => n is "Spotify" or "chrome" or "r5apex" };
        var seen = new HashSet<uint> { 21, 41, 50, 70 };
        var real = AudioPartition.Assign(Processes, seen, input);
        var left = OtherApps.LeftOut(Processes, seen, input, real);
        var list = OtherApps.List(Processes, seen, real.GetValueOrDefault("other", []), left, "Kairos");
        Assert.Equal("KairosTone:True,r5apex:False", string.Join(",", list.Select(o => $"{o.Name}:{o.Recorded}")),
            "the game (Spotify here) and chrome on a device row are listed by neither; r5apex is Other sounds' and left out");
    }

    /// <summary>
    /// A mixer's output added as a row (GoXLR's Music, RØDECaster's Chat): what plays on it is heard from it, so the
    /// apps playing there leave Other sounds and their own rows (each sound once).
    /// </summary>
    [Test]
    public static void An_app_on_an_added_output_device_is_heard_from_that_device()
    {
        var music = new AudioSource { Id = "output:music", Kind = AudioSourceKind.Output, Target = "{music-device}", Label = "Music (GoXLR)" };
        // chrome's audio and Discord play on it
        var input = Rows(21, music) with { OnOutputs = new Dictionary<uint, string> { [41] = "{music-device}", [31] = "{music-device}" } };
        var heardOn = new Dictionary<string, string>();
        var a = AudioPartition.Assign(Processes, new HashSet<uint> { 21, 31, 41, 50 }, input, heardOn: heardOn);
        Assert.Equal("50", Other(a), "Spotify only: chrome is heard from the Music device");
        Assert.True(!a.ContainsKey("discord"), "Discord plays on that device: its row hears it there, not twice");
        Assert.Equal("21", string.Join(",", a["game"]), "the game elsewhere keeps its row");
        Assert.True(!a.ContainsKey(music.Id), "a device row is no process capture");
        Assert.Equal("{music-device}", heardOn.GetValueOrDefault("discord"), "Discord's row says which device row hears it");
        Assert.True(!heardOn.ContainsKey("game") && !heardOn.ContainsKey("other"), "the game is in its own row; Other sounds is no app's");

        // Discord's first process has a session too (idle, on another device): its tree holds the voice on the device row,
        // so Other sounds leaves it as the Discord row does (review 2026-11-14: the voice was heard twice).
        var parent = AudioPartition.Assign(Processes, new HashSet<uint> { 21, 30, 31, 50 }, input);
        Assert.Equal("50", Other(parent), "not Discord's parent: its capture would take the voice a second time");
    }

    /// <summary>
    /// A user's RØDECaster Duo: Main Stereo, Windows's default device, added as a row, and the game played there: the Game
    /// row stayed silent. It says the game is heard on that device's row.
    /// </summary>
    [Test]
    public static void A_game_on_a_device_row_is_said_to_be_heard_there()
    {
        var main = new AudioSource { Id = "output:main", Kind = AudioSourceKind.Output, Target = "{main}", Label = "Speakers (RODECaster Duo Main Stereo)" };
        var input = Rows(21, main) with { OnOutputs = new Dictionary<uint, string> { [21] = "{main}", [50] = "{main}" } };
        var heardOn = new Dictionary<string, string>();
        var a = AudioPartition.Assign(Processes, new HashSet<uint> { 21, 31, 50 }, input, heardOn: heardOn);
        Assert.True(!a.ContainsKey("game"), "the game is heard on Main Stereo's row, not twice");
        Assert.Equal("{main}", heardOn.GetValueOrDefault("game"), "and its row says so");
        Assert.Equal("30", string.Join(",", a["discord"]), "Discord elsewhere keeps its row");
    }

    /// <summary>
    /// The game's root also holds a helper heard on a device row (its voice chat on the Chat device): the game itself is
    /// the Game row's, never Other sounds'.
    /// </summary>
    [Test]
    public static void A_game_beside_a_helper_on_a_device_row_keeps_its_row()
    {
        ProcInfo[] processes = [.. Processes, new(90, 10, "ow"), new(91, 90, "ow"), new(92, 90, "chat")];
        var chat = new AudioSource { Id = "output:chat", Kind = AudioSourceKind.Output, Target = "{chat}", Label = "Chat" };
        var input = Rows(91, chat) with { OnOutputs = new Dictionary<uint, string> { [92] = "{chat}" } };
        var a = AudioPartition.Assign(processes, new HashSet<uint> { 91, 92 }, input);
        Assert.Equal("91", string.Join(",", a.GetValueOrDefault("game", [])), "the game in its row (its root holds the chat helper)");
        Assert.True(!Other(a).Split(',').Contains("91"), "never in Other sounds");
    }

    /// <summary>
    /// The game's own child plays on a device row (its voice chat on the Chat device): Windows captures a process only with
    /// its children, so the game is still captured and that child heard a second time; the game's sound is never lost
    /// (the owner's call, 2026-11-26).
    /// </summary>
    [Test]
    public static void A_game_whose_own_child_plays_on_a_device_row_is_still_captured()
    {
        ProcInfo[] processes = [.. Processes, new(93, 21, "chat")];
        var chat = new AudioSource { Id = "output:chat", Kind = AudioSourceKind.Output, Target = "{chat}", Label = "Chat" };
        var input = Rows(21, chat) with { OnOutputs = new Dictionary<uint, string> { [93] = "{chat}" } };
        var heardOn = new Dictionary<string, string>();
        var a = AudioPartition.Assign(processes, new HashSet<uint> { 21, 93 }, input, heardOn: heardOn);
        Assert.Equal("21", string.Join(",", a.GetValueOrDefault("game", [])), "the game in its row, its chat child with it");
        Assert.True(!heardOn.ContainsKey("game"), "not said to be heard on the Chat row");
        Assert.True(!Other(a).Split(',').Intersect(["20", "21"]).Any(), "and neither it nor its launcher in Other sounds");
    }

    /// <summary>Kairos started by a program that stays and plays sound (Steam, Playnite): that program's tree would hold Kairos's own sounds.</summary>
    [Test]
    public static void Other_sounds_never_takes_a_program_above_Kairos()
    {
        ProcInfo[] processes = [.. Processes, new(100, 1, "Playnite"), new(101, 100, "Kairos"), new(102, 100, "Spotify")];
        var a = AudioPartition.Assign(processes, new HashSet<uint> { 100, 101, 102 }, Rows(0));
        Assert.Equal("102", Other(a), "Spotify; not Playnite, whose tree holds Kairos's chime");
    }

    /// <summary>
    /// A launcher above the game that plays sound itself (Riot Client plays VALORANT's voice chat, OBS users found) was
    /// heard nowhere: the Game row now takes its tree, the game in it. Never Windows's own processes, another row's app,
    /// or a launcher that also holds another row's app (that app would be heard twice).
    /// </summary>
    [Test]
    public static void A_launcher_that_plays_sound_is_heard_with_its_game()
    {
        // A game library is never taken with its game: its tree holds the store, overlays and other apps (review 2026-11-14).
        var a = AudioPartition.Assign(Processes, new HashSet<uint> { 20, 21 }, Rows());
        Assert.Equal("21", string.Join(",", a["game"]), "Steam is no launcher to take: the game alone");
        Assert.Equal("", Other(a), "Steam's tree holds the game: never Other sounds either");

        // RiotClientServices(80) ── VALORANT(81) ── VALORANT-Win64-Shipping(82); the client's UI(83) beside them
        ProcInfo[] riot = [.. Processes, new(80, 10, "RiotClientServices"), new(81, 80, "VALORANT"), new(82, 81, "VALORANT-Win64-Shipping"), new(83, 80, "Riot Client")];
        var r = AudioPartition.Assign(riot, new HashSet<uint> { 80, 82, 83, 50 }, Rows(82));
        Assert.Equal("80", string.Join(",", r["game"]), "the voice chat's process and the game");
        Assert.Equal("50", Other(r), "its UI is in the Game row's tree; Spotify still Other sounds");

        // A game started from Explorer: Windows's shell never joins it.
        ProcInfo[] desktop = [.. Processes, new(90, 10, "game")];
        Assert.Equal("90", string.Join(",", AudioPartition.Assign(desktop, new HashSet<uint> { 10, 90 }, Rows(90))["game"]), "not Explorer");

        // Riot Client also started Spotify, added as a row: the launcher's tree would record Spotify twice.
        ProcInfo[] both = [.. riot.Where(p => p.Pid != 50), new(50, 80, "Spotify")];
        var spotify = new AudioSource { Id = "app:spotify", Kind = AudioSourceKind.App, Target = "Spotify", Label = "Spotify" };
        var s = AudioPartition.Assign(both, new HashSet<uint> { 80, 82, 50 }, Rows(82, spotify));
        Assert.Equal("82", string.Join(",", s["game"]), "the game alone, not the launcher holding Spotify");
        Assert.Equal("50", string.Join(",", s["app:spotify"]), "Spotify once, in its row");

        Assert.Equal(80u, AudioPartition.WithLauncher(riot, 81, new HashSet<uint> { 80 }, "Kairos"), "game sound only: the same launcher");
        Assert.Equal(81u, AudioPartition.WithLauncher(riot, 81, new HashSet<uint>(), "Kairos"), "none playing: the game's own");
    }

    [Test]
    public static void A_process_inside_another_captured_tree_is_left_to_it()
    {
        var a = AudioPartition.Assign(Processes, new HashSet<uint> { 40, 41, 32 }, Rows());
        Assert.Equal("40", Other(a), "chrome's tree has its child; Discord's child goes with Discord");
    }

    [Test]
    public static void An_added_app_takes_its_process_out_of_other_sounds()
    {
        var spotify = new AudioSource { Id = "app:spotify", Kind = AudioSourceKind.App, Target = "Spotify", Label = "Spotify" };
        var a = AudioPartition.Assign(Processes, new HashSet<uint> { 50, 41 }, Rows(21, spotify));
        Assert.Equal("50", string.Join(",", a["app:spotify"]), "its own row");
        Assert.Equal("41", Other(a), "not in other sounds as well");
    }

    [Test]
    public static void When_the_game_changes_the_old_one_is_other_sounds_again()
    {
        var sound = new HashSet<uint> { 21, 50 };
        Assert.Equal("50", Other(AudioPartition.Assign(Processes, sound, Rows(game: 21))), "while it is the game");
        var later = AudioPartition.Assign(Processes, sound, Rows(game: 50));
        Assert.Equal("50", string.Join(",", later["game"]), "the new game");
        Assert.Equal("21", Other(later), "the old game: other sounds again (Steam, above it, is still left out)");
        Assert.Equal("", string.Join(",", AudioPartition.Assign(Processes, sound, Rows(game: 0)).GetValueOrDefault("game", [])), "no game: the row waits");
    }

    [Test]
    public static void A_process_that_plays_sound_has_a_session()
    {
        // This test process plays the self-test's tone for a moment (7 kHz at -85 dBFS: nobody hears it). Its session
        // stays listed after the sound ends, until the process does.
        if (CoreAudio.DefaultRenderId() is null)
            Assert.Skip("this PC has no sound output (a build machine)");
        Kairos.Engine.SelfTest.Tone(["--tone", "0.3"]);
        var pids = CoreAudio.ProcessesWithSound();
        Assert.True(pids.Contains((uint)Environment.ProcessId), $"this process ({Environment.ProcessId}) among {pids.Count}");
        Assert.True(!pids.Contains(0), "system sounds are not a process");
    }

    /// <summary>
    /// Other sounds took a process only while it had a sound session, looked at every 2 s: a sound that began after its
    /// app's session had closed (a browser closes its own after a few silent seconds) lost its start.
    /// </summary>
    [Test]
    public static void A_process_heard_once_stays_in_other_sounds_while_it_runs()
    {
        var kept = new HashSet<uint>();
        var silent = new HashSet<uint>();
        Assert.Equal("41", Other(AudioPartition.AssignKeeping(kept, Processes, new HashSet<uint> { 41 }, Rows(game: 0))), "chrome plays: captured");
        Assert.Equal("41", Other(AudioPartition.AssignKeeping(kept, Processes, silent, Rows(game: 0))), "its session has closed: still captured, so its next sound is whole");
        ProcInfo[] closed = [.. Processes.Where(p => p.Pid != 41)];
        Assert.Equal("", Other(AudioPartition.AssignKeeping(kept, closed, silent, Rows(game: 0))), "it has closed: dropped (its pid may be another program's next)");
        Assert.Equal(0, kept.Count, "and nothing of it is kept");
    }

    /// <summary>
    /// Review 2026-11-25: every process heard was kept, one heard on a device row too. Once its session there closed it
    /// was captured as Other sounds as well, so its next sound on that device was recorded twice until the next look.
    /// Only what Other sounds took is kept.
    /// </summary>
    [Test]
    public static void A_process_heard_on_a_device_row_is_never_kept_for_other_sounds()
    {
        var music = new AudioSource { Id = "output:music", Kind = AudioSourceKind.Output, Target = "{music-device}", Label = "Music (GoXLR)" };
        var kept = new HashSet<uint>();
        var onMusic = Rows(0, music) with { OnOutputs = new Dictionary<uint, string> { [41] = "{music-device}" } };
        Assert.Equal("", Other(AudioPartition.AssignKeeping(kept, Processes, new HashSet<uint> { 41 }, onMusic)), "chrome plays on the Music device: heard from that row");
        var sessionClosed = Rows(0, music) with { OnOutputs = new Dictionary<uint, string>() };
        Assert.Equal("", Other(AudioPartition.AssignKeeping(kept, Processes, new HashSet<uint>(), sessionClosed)),
            "silent, its session there closed: no capture of its own waits to record its next sound a second time");

        // The same for one in a named row's tree: Discord's voice process, once Discord's row lets go of nothing.
        Assert.Equal("", Other(AudioPartition.AssignKeeping(kept, Processes, new HashSet<uint> { 31 }, Rows(game: 0))), "Discord's own process: its row's");
        Assert.Equal(0, kept.Count, "kept: only what Other sounds took");
    }

    /// <summary>The Game row's game after one look, as the watcher works it out: what the front app gives, then who is followed.</summary>
    static uint Next(uint following, bool fullscreen, uint front, string? frontExe, HashSet<uint> running, uint self)
    {
        var (filling, windowed) = GameFollow.Front(fullscreen, front, frontExe, self);
        return GameSound.Follow((following, false), filling, windowed, running.Contains).Pid;
    }

    /// <summary>
    /// A game in a window was never the Game row's (its sound sat in Other sounds, the row "Waiting for a game"): a sure
    /// game in front is, once it plays sound. A silent tool from a game library's folder is not, nor any other app.
    /// </summary>
    [Test]
    public static void A_sure_game_in_a_window_with_sound_is_the_game_rows()
    {
        Assert.Equal((0u, 30u), GameFollow.Front(fullscreen: false, front: 30, "cod", self: 60, hasSound: true), "a known game in a window, playing");
        Assert.Equal((0u, 0u), GameFollow.Front(fullscreen: false, front: 30, "cod", self: 60, hasSound: false), "silent: not yet");
        Assert.Equal((0u, 0u), GameFollow.Front(fullscreen: false, front: 30, "AlexPaint", self: 60, hasSound: true), "an unknown app in a window: never");
        Assert.Equal((0u, 0u), GameFollow.Front(fullscreen: false, front: 30, "brave", self: 60, hasSound: true), "a browser in a window: never");
        Assert.Equal((30u, 0u), GameFollow.Front(fullscreen: true, front: 30, "AlexPaint", self: 60), "filling its screen: as before, sound or not");
        Assert.Equal((0u, 0u), GameFollow.Front(fullscreen: false, front: 60, "cod", self: 60, hasSound: true), "Kairos itself: never");
    }

    [Test]
    public static void The_game_row_follows_the_full_screen_game_and_keeps_it_while_it_runs()
    {
        var running = new HashSet<uint> { 21, 50 };
        Assert.Equal(21u, Next(following: 0, fullscreen: true, front: 21, "r5apex", running, self: 60), "a full-screen game in front");
        Assert.Equal(21u, Next(following: 21, fullscreen: false, front: 30, "Discord", running, self: 60), "alt-tab to Discord: still the game");
        Assert.Equal(50u, Next(following: 21, fullscreen: true, front: 50, "VALORANT-Win64-Shipping", running, self: 60), "another full-screen game");
        Assert.Equal(0u, Next(following: 99, fullscreen: false, front: 30, "Discord", running, self: 60), "the game closed");
        Assert.Equal(21u, Next(following: 21, fullscreen: true, front: 60, "Kairos", running, self: 60), "Kairos itself is never the game");
    }

    /// <summary>
    /// A browser's full-screen video took the Game row (Brave's sound on the game's track, then back in Other sounds once
    /// the Claude app went full screen and took it in turn): only an app the game capture would hook is followed.
    /// </summary>
    [Test]
    public static void The_game_row_never_follows_a_browser_or_an_app_in_full_screen()
    {
        var running = new HashSet<uint> { 21, 50 };
        Assert.Equal(21u, Next(following: 21, fullscreen: true, front: 50, "brave", running, self: 60), "Brave's full-screen video: still the game");
        Assert.Equal(0u, Next(following: 0, fullscreen: true, front: 50, "claude", running, self: 60), "the Claude app in full screen: no game");
        Assert.Equal(21u, Next(following: 21, fullscreen: true, front: 50, "NVIDIA Overlay", running, self: 60), "an overlay over the game: still the game");
        Assert.Equal(21u, Next(following: 21, fullscreen: true, front: 50, null, running, self: 60), "a front app not in the list: the game stays");
    }

    /// <summary>A sound is never in two named rows: the game pid inside a tree another row claims leaves the Game row empty.</summary>
    [Test]
    public static void Two_rows_never_capture_the_same_tree()
    {
        var sound = new HashSet<uint> { 21, 31, 41, 50 };
        var spotify = new AudioSource { Id = "app:spotify", Kind = AudioSourceKind.App, Target = "Spotify" };
        var a = AudioPartition.Assign(Processes, sound, Rows(game: 50, spotify));
        Assert.Equal("50", string.Join(",", a["app:spotify"]), "the added app keeps its row");
        Assert.True(!a.ContainsKey("game"), "the Game row waits: the full-screen app is Spotify, already a row");
        var discord = AudioPartition.Assign(Processes, sound, Rows(game: 31));
        Assert.True(!discord.ContainsKey("game") && discord["discord"].Single() == 30, "Discord full screen: Discord's row, not the game's");
    }

    /// <summary>An app with two root processes: the first is its row, the others are heard as Other sounds (nothing lost).</summary>
    [Test]
    public static void Extra_roots_of_an_app_are_other_sounds()
    {
        ProcInfo[] two = [.. Processes, new(80, 10, "Discord"), new(81, 80, "Discord")];
        var a = AudioPartition.Assign(two, new HashSet<uint> { 31, 81 }, Rows(game: 0));
        Assert.Equal("30", string.Join(",", a["discord"]), "the first Discord");
        Assert.Equal("80", Other(a), "the second one is other sounds");
    }

    /// <summary>A parent pid that was reused (it started after its child) is no launcher of that child.</summary>
    [Test]
    public static void A_reused_parent_pid_is_not_a_launcher()
    {
        // chrome(40) got Discord's old parent id: Discord(30) says parent 40, but 40 started after 30.
        ProcInfo[] reused = [new(10, 1, "explorer"), new(40, 10, "chrome"), new(41, 40, "chrome"), new(30, 40, "Discord"), new(60, 10, "Kairos")];
        var sound = new HashSet<uint> { 40, 30 };
        Assert.Equal("", Other(AudioPartition.Assign(reused, sound, Rows(game: 0))), "without start times chrome counts as Discord's launcher");
        var a = AudioPartition.Assign(reused, sound, Rows(game: 0), startedAt: pid => pid == 40 ? 200 : 100);
        Assert.Equal("40", Other(a), "with them, chrome is heard");
    }

    /// <summary>
    /// Every 2 s on a PC with hundreds of processes: a start time is asked (a process opened) only along the trees the
    /// rows claim and the sound makers' parents, each process at most once; never every process (the game's anti-cheat
    /// among them).
    /// </summary>
    [Test]
    public static void Start_times_are_asked_only_where_they_decide_something_and_once()
    {
        var many = Processes.Concat(Enumerable.Range(0, 400).Select(i => new ProcInfo((uint)(1000 + i), 4, "svchost"))).ToArray();
        var asked = new List<uint>();
        var a = AudioPartition.Assign(many, new HashSet<uint> { 21, 31, 41, 50 }, Rows(), startedAt: pid => { asked.Add(pid); return 100; });
        Assert.Equal("21", string.Join(",", a["game"]), "the same rows");
        Assert.Equal("41,50", Other(a), "the same other sounds");
        Assert.True(asked.Count < 40, $"few processes opened ({asked.Count} of {many.Length})");
        Assert.Equal(asked.Count, asked.Distinct().Count(), "each at most once");
    }

    /// <summary>A process whose sound cannot be captured is tried again ever less often, not on every 2 s ask (a thread and a log line each).</summary>
    [Test]
    public static void A_failing_capture_is_tried_again_less_and_less_often()
    {
        var waits = Enumerable.Range(0, 8).Select(ProcessAudioSource.RetryAfter).Select(t => (int)t.TotalSeconds).ToList();
        Assert.Equal("2,4,8,16,32,60,60,60", string.Join(",", waits), "2 s, doubling, a minute at most");
    }

    /// <summary>
    /// A user's Discord, once heard on a playback device added as a row (Wave Link's Game), stayed out of its own row until
    /// it was started again: Windows keeps an app's idle session on a device. An app idle on a device row stays heard there
    /// (its sound comes back there, never twice) until it plays on another device; then the idle session no longer counts.
    /// </summary>
    [Test]
    public static void An_app_that_plays_on_another_device_comes_back_to_its_own_row()
    {
        var players = new DeviceRowPlayers();
        var none = new Dictionary<uint, string>();
        var onGame = new Dictionary<uint, string> { [40] = "game-device" };
        Assert.Equal("40=game-device", Text(players.Update(onGame, none, new HashSet<uint>())), "Discord plays on the Game device: heard there");
        Assert.Equal("40=game-device", Text(players.Update(none, onGame, new HashSet<uint>())), "quiet, its session there idle: still there");
        Assert.Equal("", Text(players.Update(none, onGame, new HashSet<uint> { 40 })), "plays on another device: its own row at once");
        Assert.Equal("", Text(players.Update(none, onGame, new HashSet<uint>())), "quiet again: the old idle session no longer counts");
        Assert.Equal("40=game-device", Text(players.Update(onGame, none, new HashSet<uint>())), "plays on the Game device again: heard there");
        Assert.Equal("", Text(players.Update(none, none, new HashSet<uint>())), "its session there ended");
        Assert.Equal("40=game-device", Text(new DeviceRowPlayers().Update(none, onGame, new HashSet<uint>())),
            "idle there when Kairos starts, heard nowhere else: heard there, as before");
        Assert.Equal("null", Text(players.Update(null)), "no device row: nothing heard on one");
    }

    /// <summary>
    /// A game that sends its voice chat to a mixer's Chat device (a row) and its own sound to the speakers was held by the
    /// Chat row alone: the game's sound was in no row. Playing on both, it keeps its own row, which hears all of it.
    /// </summary>
    [Test]
    public static void An_app_playing_on_a_device_row_and_elsewhere_keeps_its_own_row()
    {
        var players = new DeviceRowPlayers();
        var none = new Dictionary<uint, string>();
        var onChat = new Dictionary<uint, string> { [40] = "chat-device", [41] = "chat-device" };
        var game = new HashSet<uint> { 40 };
        Assert.Equal("41=chat-device", Text(players.Update(onChat, none, game, onMain: game)), "the game plays there and on the speakers: its own row; the chat app only there: the Chat row");
        Assert.Equal("40,41", string.Join(",", players.Update(onChat, none, new HashSet<uint>())!.Keys.Order()), "its other sound stopped: the Chat row hears it again");
        Assert.Equal("41=chat-device", Text(players.Update(onChat, none, game, onMain: game)), "and back");
    }

    /// <summary>
    /// The other way round: a game on a mixer's Game device (a row) that keeps a silent chat stream open on another
    /// device stays the Game row's, recorded once, as before.
    /// </summary>
    [Test]
    public static void A_stream_left_open_on_a_device_that_is_not_the_default_changes_nothing()
    {
        var players = new DeviceRowPlayers();
        var onGame = new Dictionary<uint, string> { [40] = "game-device" };
        Assert.Equal("40=game-device", Text(players.Update(onGame, new Dictionary<uint, string>(), new HashSet<uint> { 40 }, onMain: new HashSet<uint>())),
            "elsewhere, but not on the default device: the Game row keeps it");
    }

    static string Text(IReadOnlyDictionary<uint, string>? d) => d == null ? "null" : string.Join(",", d.Select(e => $"{e.Key}={e.Value}"));

    /// <summary>
    /// A game's voice chat played by its own launcher or by a helper beside the game window's process (users' Call of Duty
    /// clips had no voices): the game's capture takes the tree from the top process inside its install folder, never
    /// Steam's or another library's launcher above it.
    /// </summary>
    [Test]
    public static void The_game_is_captured_from_the_top_of_its_own_processes()
    {
        // steam(20) ── cod(22, the bootstrapper) ── cod-mp(23, the window), voice(24)
        ProcInfo[] processes = [.. Processes, new(22, 20, "cod"), new(23, 22, "cod-mp"), new(24, 22, "voice")];
        var paths = new Dictionary<uint, string>
        {
            [20] = @"C:\Program Files (x86)\Steam\steam.exe",
            [22] = @"D:\SteamLibrary\steamapps\common\Call of Duty HQ\cod.exe",
            [23] = @"D:\SteamLibrary\steamapps\common\Call of Duty HQ\mp\cod-mp.exe",
            [24] = @"D:\SteamLibrary\steamapps\common\Call of Duty HQ\voice.exe",
        };
        string? Path(uint pid) => paths.GetValueOrDefault(pid);
        Assert.Equal(22u, AudioPartition.GameRoot(processes, 23, pathOf: Path), "the bootstrapper in the game's folder, not Steam");
        var a = AudioPartition.Assign(processes, new HashSet<uint> { 23, 24 }, Rows(23), pathOf: Path);
        Assert.Equal("22", string.Join(",", a["game"]), "the Game row takes the whole tree");
        Assert.Equal("", Other(a), "the voice helper is in the game's tree, not Other sounds");
        Assert.Equal(23u, AudioPartition.GameRoot(processes, 23), "without program files: only parents of the same name");
        // Ubisoft Connect holds its games in a folder of its own: the launcher stays out.
        ProcInfo[] ubi = [new(10, 1, "explorer"), new(90, 10, "upc"), new(91, 90, "RainbowSix")];
        var ubiPaths = new Dictionary<uint, string>
        {
            [90] = @"C:\Program Files (x86)\Ubisoft\Ubisoft Game Launcher\upc.exe",
            [91] = @"C:\Program Files (x86)\Ubisoft\Ubisoft Game Launcher\games\Rainbow Six Siege\RainbowSix.exe",
        };
        Assert.Equal(91u, AudioPartition.GameRoot(ubi, 91, pathOf: pid => ubiPaths.GetValueOrDefault(pid)), "not Ubisoft Connect");
        // A parent started after its child is another process that took a closed launcher's id.
        Assert.Equal(23u, AudioPartition.GameRoot(processes, 23, pid => pid == 22 ? 100 : 50, Path), "a reused pid");
        Assert.Equal(@"D:\SteamLibrary\steamapps\common\Call of Duty HQ", GameDetect.InstallFolder(paths[23]), "a library game's folder");
        Assert.Equal(@"C:\Games\Old", GameDetect.InstallFolder(@"C:\Games\Old\old.exe"), "elsewhere: its program's folder");
    }

    /// <summary>
    /// A row whose app's sound cannot be captured is heard as all the PC's sound meanwhile: in the mix in place of the
    /// app rows and Other sounds (all of them are in it, so nothing is heard twice), the devices and the microphone as
    /// they were.
    /// </summary>
    [Test]
    public static void A_failing_row_falls_back_to_all_pc_sound_with_nothing_twice()
    {
        var a = new AudioSettings { Layout = AudioLayout.Separate, Sources = AudioSettings.BuiltInSources() };
        var apps = a.Sources.Where(r => !r.Kind.IsDevice()).ToList();
        var plan = RowFallback.Plan([.. apps.Select((r, i) => new FallbackRow(r.Id, Failing: i == 0, Muted: false, OffDefaultDevice: false))]);
        Assert.True(plan.Use, "the first app row fails: the stand-in runs");
        foreach (var row in a.Sources)
            Assert.Equal(!row.Kind.IsDevice(), plan.LeaveMix.Contains(row.Id), $"{row.Id} during the fallback (the rules: RowFallbackTests)");
    }
}
