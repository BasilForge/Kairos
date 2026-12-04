using Kairos.Engine.Audio;
using Kairos.Settings;

namespace Kairos.Tests;

/// <summary>The log's "audio map": where each of a game's sounds plays and which row records it, no device named.</summary>
public static class SoundMapTests
{
    // explorer(10) ── steam(20) ── cod(21) ── voice(22)
    //              ├─ Discord(30) ── Discord(31)
    //              ├─ Spotify(50), SteelSeriesSonar(80), Kairos(60)
    // Playnite(100) ── Kairos(101)
    static readonly ProcInfo[] Processes =
    [
        new(10, 1, "explorer"), new(20, 10, "steam"), new(21, 20, "cod"), new(22, 21, "voice"),
        new(30, 10, "Discord"), new(31, 30, "Discord"), new(50, 10, "Spotify"), new(80, 10, "SteelSeriesSonar"), new(60, 10, "Kairos"),
        new(100, 1, "Playnite"), new(101, 100, "Kairos"),
    ];
    const string Main = "{0.0.0.00000000}.{main-id}", Calls = "{0.0.0.00000000}.{headset-id}", Chat = "{0.0.0.00000000}.{chat-id}",
        Usb = "{0.0.0.00000000}.{usb-id}";
    static readonly AudioSource[] Rows = [.. AudioSettings.BuiltInSources()];
    static readonly Dictionary<string, uint[]> Recorded = new() { ["game"] = [21], ["discord"] = [30], ["other"] = [50] };

    static string? Note(SoundMap map, params SoundMap.Session[] sessions) =>
        map.Note(21, Processes, sessions, Recorded, Rows, "Kairos", Main, Calls);

    [Test]
    public static void The_games_own_sounds_are_named_with_their_device_and_row()
    {
        string? line = Note(new SoundMap(), new(Main, 21, true), new(Calls, 22, true), new(Main, 20, false), new(Main, 31, true),
            new(Main, 50, true), new(Main, 60, true));
        Assert.True(line != null && line.StartsWith("audio map: cod: "), line ?? "nothing written");
        Assert.True(line!.Contains("cod (the game) default playing -> Game"), line);
        Assert.True(line.Contains("voice (under the game) calls playing -> Game"), line);
        Assert.True(line.Contains("steam (above the game) default quiet -> none"), line);
        Assert.True(line.EndsWith("other sounds: Spotify"), line);
        Assert.True(!line.Contains("Discord") && !line.Contains("Kairos"),
            "only Other sounds' apps are named, Kairos never: " + line);
    }

    [Test]
    public static void The_map_names_the_apps_other_sounds_records()
    {
        ProcInfo[] processes = [.. Processes, new(90, 10, "brave")];
        var recorded = new Dictionary<string, uint[]> { ["game"] = [21], ["discord"] = [30], ["other"] = [50, 90] };
        string? line = new SoundMap().Note(21, processes, [new(Main, 21, true), new(Main, 50, true), new(Main, 90, true)], recorded, Rows, "Kairos", Main, Calls);
        Assert.True(line!.EndsWith("other sounds: brave, Spotify"), line);
    }

    [Test]
    public static void A_game_with_no_sound_says_so()
    {
        string? line = Note(new SoundMap(), [new(Main, 50, true)]);
        Assert.True(line != null && line.Contains("cod (the game) no sound -> Game"), line ?? "nothing written");
    }

    [Test]
    public static void An_app_no_row_records_is_named_with_why_and_no_device_by_its_id()
    {
        var chat = new AudioSource { Id = "output:chat", Kind = AudioSourceKind.Output, Target = Chat, Label = "Chat (GoXLR)" };
        string? line = new SoundMap().Note(21, Processes,
            [new(Main, 21, true), new(Chat, 22, true), new(Main, 80, true), new(Usb, 50, true), new(Main, 100, true)],
            new Dictionary<string, uint[]> { ["game"] = [21] }, [.. Rows, chat], "Kairos", Main, Calls);
        Assert.True(line!.Contains("voice (under the game) device row 1 playing -> Game"), line);
        Assert.True(line.Contains("SteelSeriesSonar default playing -> none (sound mixer)"), line);
        Assert.True(line.Contains("Spotify device 1 playing -> none"), line);
        Assert.True(line.Contains("Playnite default playing -> none (above Kairos)"), line);
        Assert.True(!line.Contains("{0.0.0") && !line.Contains("GoXLR"), "no device by its id or name: " + line);
    }

    [Test]
    public static void A_line_is_written_only_when_a_sound_comes_or_goes()
    {
        var map = new SoundMap();
        Assert.True(Note(map, [new(Main, 21, true)]) != null, "the first look");
        Assert.True(Note(map, [new(Main, 21, false)]) == null, "playing to quiet alone: nothing");
        Assert.True(Note(map, new(Main, 21, false), new(Calls, 22, true)) != null, "a sound comes");
        Assert.True(Note(map, [new(Main, 21, false)]) != null, "one goes");
    }

    [Test]
    public static void A_game_gets_twenty_lines_at_most()
    {
        var map = new SoundMap();
        var lines = Enumerable.Range(0, 30).Select(i => Note(map, new(Main, 21, true), new(i % 2 == 0 ? Main : Calls, 22, true)))
            .OfType<string>().ToList();
        Assert.Equal(SoundMap.PerGame, lines.Count, "lines");
        Assert.True(lines[^1].EndsWith("(no more for this game)"), lines[^1]);
        Assert.True(map.Note(31, Processes, [new(Main, 31, true)], Recorded, Rows, "Kairos", Main, Calls) != null, "another game starts afresh");
    }
}
