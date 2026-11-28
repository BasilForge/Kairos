using Kairos.Engine.Audio;
using Kairos.Engine.Captions;

namespace Kairos.Tests;

/// <summary>
/// A player in the game's voice chat or one of the game's own characters: voice chat is sent narrow (nothing above
/// 8 kHz), a character's line is full-band and short. The sound here is made up.
/// </summary>
public static class VoiceChatTests
{
    /// <summary>Tones spread from 200 Hz up to <paramref name="top"/>, each at its own phase: speech-shaped enough for the rule.</summary>
    static float[] Sound(double top, double seconds)
    {
        var random = new Random(7);
        var tones = Enumerable.Range(0, 40).Select(i => (Hz: 200 + (top - 200) * i / 39, Phase: random.NextDouble() * Math.Tau)).ToList();
        var samples = new float[(int)(seconds * VoiceChat.Rate)];
        for (int n = 0; n < samples.Length; n++)
            samples[n] = (float)(tones.Sum(t => Math.Sin(Math.Tau * t.Hz * n / VoiceChat.Rate + t.Phase)) / tones.Count);
        return samples;
    }

    [Test]
    public static void Voice_chat_has_nothing_above_8_kHz()
    {
        var chat = Sound(top: 7000, seconds: 2);
        Assert.True(VoiceChat.HighShare(chat, VoiceChat.Rate) < 0.001, "narrow sound: next to nothing up there");
        Assert.True(!VoiceChat.IsCharacter(chat, VoiceChat.Rate, 2), "a player");
    }

    [Test]
    public static void A_short_full_band_line_is_a_character()
    {
        var line = Sound(top: 20000, seconds: 2);
        Assert.True(VoiceChat.HighShare(line, VoiceChat.Rate) > 0.3, "full-band sound: a good part of it above 8 kHz");
        Assert.True(VoiceChat.IsCharacter(line, VoiceChat.Rate, 2), "a character");
    }

    [Test]
    public static void Long_speech_is_a_player_whatever_it_sounds_like()
    {
        var line = Sound(top: 20000, seconds: 1);
        Assert.True(VoiceChat.IsCharacter(line, VoiceChat.Rate, 4.9), "under five seconds");
        Assert.True(!VoiceChat.IsCharacter(line, VoiceChat.Rate, 5), "five seconds of talking: characters do not go on that long");
    }

    [Test]
    public static void Too_little_sound_decides_nothing()
    {
        Assert.True(!VoiceChat.IsCharacter(new float[VoiceChat.Rate], VoiceChat.Rate, 1), "silence");
        Assert.True(!VoiceChat.IsCharacter(Sound(20000, 0.02), VoiceChat.Rate, 0.02), "less than one frame");
        Assert.True(!VoiceChat.IsCharacter([], VoiceChat.Rate, 0), "nothing");
    }

    /// <summary>Stands in for both models: one line per piece.</summary>
    sealed class Engine : ISpeechEngine
    {
        public IReadOnlyList<IReadOnlyDictionary<string, float>> Languages(IReadOnlyList<short[]> pieces, CancellationToken ct) =>
            [.. pieces.Select(_ => (IReadOnlyDictionary<string, float>)new Dictionary<string, float> { ["en"] = 0.9f })];

        public IReadOnlyList<IReadOnlyList<Caption>> Words(SpeechModel model, IReadOnlyList<(short[] Samples, string Language)> pieces,
            IProgress<double>? progress, CancellationToken ct) => [.. pieces.Select(_ => (IReadOnlyList<Caption>)[new Caption(0.2, 0.8, "line")])];

        public bool Has(SpeechModel model) => model == SpeechModel.Whisper;
    }

    [Test]
    public static void Only_the_games_own_track_is_sorted_into_players_and_characters()
    {
        CaptionSource game = new(1, TrackRole.Game, "Game", true), mic = new(3, TrackRole.Microphone, "Microphone", true);
        var asked = new List<string>();
        var notes = new List<string>();
        var lines = Transcriber.Run("clip.mp4", [game, mic], "en", "en", null, CancellationToken.None, new Engine(),
            read: (_, stream) => new TrackSound(Enumerable.Repeat(0.3f, TrackAudio.Rate * 20).ToArray(), stream == 1 ? 0.5 : 0),
            regions: _ => [(1.0, 3.0), (10.0, 12.0)],
            note: notes.Add,
            wide: (source, windows) =>
            {
                asked.Add($"{source.Key} {string.Join(" ", windows.Select(w => FormattableString.Invariant($"{w.Start:0.#}-{w.End:0.#}")))}");
                return [Sound(20000, 2), Sound(7000, 2)]; // the first piece full-band, the second narrow
            });
        Assert.Equal("Game 1.5-3.5 10.5-12.5", string.Join("|", asked), "the game's pieces are read wide, at their place in the clip; the microphone's never");
        Assert.Equal("Microphone,Game.Characters,Microphone,Game", string.Join(",", lines.Select(l => l.Source)), "the full-band piece is a character's line");
        Assert.True(notes.Any(n => n.Contains("one game only")), "the log says how far the rule was checked");
        Assert.Equal(2, notes.Count(n => n.Contains("% above 8 kHz")), "and what it measured in each piece, to tune the rule from reports");
        Assert.True(notes.Any(n => n.EndsWith("-> character", StringComparison.Ordinal)) && notes.Any(n => n.EndsWith("-> player", StringComparison.Ordinal)), "with what it took each for");
    }

    [Test]
    public static void A_piece_too_long_for_a_character_is_not_read_again()
    {
        CaptionSource game = new(1, TrackRole.Game, "Game", true);
        var asked = new List<string>();
        Transcriber.Run("clip.mp4", [game], "en", "en", null, CancellationToken.None, new Engine(),
            read: (_, _) => new TrackSound(Enumerable.Repeat(0.3f, TrackAudio.Rate * 30).ToArray(), 0),
            regions: _ => [(1.0, 3.0), (10.0, 18.0)],
            wide: (_, windows) =>
            {
                asked.Add(string.Join(" ", windows.Select(w => FormattableString.Invariant($"{w.Start:0.#}-{w.End:0.#}"))));
                return [.. windows.Select(_ => Sound(20000, 2))];
            });
        Assert.Equal("1-3", string.Join("|", asked), "eight seconds of talking is a player whatever it sounds like: only the short piece is read wide");
    }

    /// <summary>The log names a track by what it is, never by an app's or a device's name.</summary>
    [Test]
    public static void The_log_never_names_an_app_or_a_device()
    {
        CaptionSource app = new(4, TrackRole.App, "Studio Mic X", true);
        var notes = new List<string>();
        var lines = Transcriber.Run("clip.mp4", [app], CaptionLanguage.Auto, "en", null, CancellationToken.None, new Engine(),
            read: (_, _) => new TrackSound(Enumerable.Repeat(0.3f, TrackAudio.Rate * 20).ToArray(), 0), regions: _ => [(1.0, 3.0)], note: notes.Add);
        Assert.Equal("App:Studio Mic X", lines[0].Source, "the line keeps its track");
        Assert.True(notes.Count > 0 && notes.All(n => !n.Contains("Studio")), "the log does not name it");
        Assert.True(notes.Any(n => n.StartsWith("App 4 at ", StringComparison.Ordinal)), "it says which track by its number");
    }

    [Test]
    public static void Without_a_wide_read_every_game_line_stays_the_games()
    {
        CaptionSource game = new(1, TrackRole.Game, "Game", true);
        var lines = Transcriber.Run("clip.mp4", [game], "en", "en", null, CancellationToken.None, new Engine(),
            read: (_, _) => new TrackSound(Enumerable.Repeat(0.3f, TrackAudio.Rate * 20).ToArray(), 0), regions: _ => [(1.0, 3.0)]);
        Assert.Equal("Game", string.Join(",", lines.Select(l => l.Source)), "made-up sound has no wide read: nothing is sorted");
    }
}
