using Kairos.Engine.Audio;
using Kairos.Engine.Captions;

namespace Kairos.Tests;

/// <summary>
/// A captions run: each track heard alone, each piece of speech given its language, Arabic sent to the Arabic model and
/// the rest to Whisper. The models and the clip are stand-ins (made-up sound, made-up lines).
/// </summary>
public static class CaptionListenTests
{
    static readonly CaptionSource Mic = new(3, TrackRole.Microphone, "Microphone", true);
    static readonly CaptionSource Game = new(1, TrackRole.Game, "Game", true);

    /// <summary>Stands in for both models: remembers what it was asked and answers one line per piece.</summary>
    sealed class FakeEngine : ISpeechEngine
    {
        public bool HasArabic = true;
        /// <summary>The chances it gives the n-th piece it is asked about.</summary>
        public Func<int, Dictionary<string, float>> Guess = _ => new() { ["en"] = 0.9f };
        public int Guesses;
        public List<int> GuessedSamples = [];
        public List<(SpeechModel Model, List<(short[] Samples, string Language)> Pieces)> Calls = [];

        public IReadOnlyList<IReadOnlyDictionary<string, float>> Languages(IReadOnlyList<short[]> pieces, CancellationToken ct)
        {
            Guesses++;
            GuessedSamples.AddRange(pieces.Select(p => p.Length));
            return pieces.Select((_, i) => (IReadOnlyDictionary<string, float>)Guess(i)).ToList();
        }

        public IReadOnlyList<IReadOnlyList<Caption>> Words(SpeechModel model, IReadOnlyList<(short[] Samples, string Language)> pieces,
            IProgress<double>? progress, CancellationToken ct)
        {
            Calls.Add((model, pieces.ToList()));
            progress?.Report(1);
            // Half a second into the piece, half a second long, with one word.
            return pieces.Select(p => (IReadOnlyList<Caption>)[new Caption(0.5, 1, $"{model} {p.Language}") { Words = [new CaptionWord(0.6, 0.9, "word")] }]).ToList();
        }

        public bool Has(SpeechModel model) => model == SpeechModel.Whisper || HasArabic;

        public string Asked => string.Join(" | ", Calls.Select(c => $"{c.Model}: {string.Join(",", c.Pieces.Select(p => p.Language))}"));
    }

    /// <summary>A track of made-up sound: ten seconds at one level (the stream's number in tenths), so a piece shows its track.</summary>
    static TrackSound Sound(int stream, double start = 0) =>
        new(Enumerable.Repeat(stream / 10f, TrackAudio.Rate * 10).ToArray(), start);

    static IReadOnlyList<Caption> Run(FakeEngine engine, IReadOnlyList<CaptionSource> sources, string language, string ui,
        Func<float[], IReadOnlyList<(double, double)>> regions, Func<string, int, TrackSound>? read = null, IProgress<double>? progress = null) =>
        Transcriber.Run("clip.mp4", sources, language, ui, progress, CancellationToken.None, engine, read ?? ((_, stream) => Sound(stream)), regions);

    [Test]
    public static void Each_track_is_heard_alone_and_names_its_lines()
    {
        var engine = new FakeEngine();
        var read = new List<int>();
        var lines = Run(engine, [Mic, Game], "en", "en",
            samples => samples[0] > 0.2f ? [(2.0, 4.0)] : [(1.0, 3.0)], // the microphone talks from 2 s, the game from 1 s
            (_, stream) =>
            {
                read.Add(stream);
                return Sound(stream, stream == 3 ? 0.5 : 0); // the microphone's track starts half a second into the clip
            });
        Assert.Equal("3,1", string.Join(",", read), "each track read by itself");
        Assert.Equal("Game,Microphone", string.Join(",", lines.Select(l => l.Source)), "in time order, each line with its source");
        Assert.Near(1.5, lines[0].Start, 1e-6, "the game: the piece's start and the line's time in it");
        Assert.Near(3.0, lines[1].Start, 1e-6, "the microphone: its track's start too");
        Assert.Near(3.5, lines[1].End, 1e-6, "and its end");
        Assert.Near(3.1, lines[1].Words![0].Start, 1e-6, "words move with their line");
        var whisper = engine.Calls.Single();
        Assert.Equal(SpeechModel.Whisper, whisper.Model, "English: Whisper");
        Assert.Equal("9830,3277", string.Join(",", whisper.Pieces.Select(p => p.Samples[0])), "each piece holds its own track's sound");
        Assert.Equal(2 * TrackAudio.Rate, whisper.Pieces[0].Samples.Length, "only the spoken two seconds");
    }

    [Test]
    public static void Arabic_goes_to_the_arabic_model_and_the_rest_to_Whisper()
    {
        var engine = new FakeEngine { Guess = i => i == 1 ? new() { ["en"] = 0.8f, ["ar"] = 0.1f } : new() { ["ar"] = 0.7f, ["en"] = 0.2f } };
        var lines = Run(engine, [Mic], "ar", "en", _ => [(0, 2), (4, 6), (8, 9.5)]);
        Assert.Equal(1, engine.Guesses, "one pass over all the pieces");
        Assert.Equal("Whisper: en | Arabic: ar,ar", engine.Asked, "Whisper first, then the Arabic model, each loaded once");
        Assert.Equal("Arabic ar|Whisper en|Arabic ar", string.Join("|", lines.Select(l => l.Text)), "back in time order");
    }

    /// <summary>Arabic turns out to be spoken and its model is not on the PC: Whisper writes it, nothing fails, nothing is fetched.</summary>
    [Test]
    public static void Without_the_arabic_model_Arabic_stays_with_Whisper()
    {
        var engine = new FakeEngine { HasArabic = false, Guess = i => i == 1 ? new() { ["en"] = 0.8f } : new() { ["ar"] = 0.7f } };
        var lines = Run(engine, [Mic], "ar", "en", _ => [(0, 2), (4, 6), (8, 9.5)]);
        Assert.Equal("Whisper: ar,en,ar", engine.Asked, "one model, each piece told its language");
        Assert.Equal(3, lines.Count, "every line is there");
    }

    [Test]
    public static void One_candidate_needs_no_guess()
    {
        var engine = new FakeEngine();
        Run(engine, [Mic], "en", "ar", _ => [(0, 2), (4, 6)]);
        Assert.Equal(0, engine.Guesses, "English chosen: nothing to choose between");
        Assert.Equal("Whisper: en,en", engine.Asked, "all told English");
    }

    [Test]
    public static void With_detected_the_clips_main_language_joins_the_candidates()
    {
        var engine = new FakeEngine { Guess = i => i == 2 ? new() { ["en"] = 0.9f } : new() { ["fr"] = 0.9f, ["en"] = 0.05f } };
        Run(engine, [Mic], "auto", "en", _ => [(0, 2), (4, 6), (8, 9)]);
        Assert.Equal("Whisper: fr,fr,en", engine.Asked, "a French clip in an English Kairos is written in French");
    }

    [Test]
    public static void Nothing_said_loads_no_model()
    {
        var engine = new FakeEngine();
        double reached = 0;
        var lines = Run(engine, [Mic, Game], "auto", "ar", _ => [], progress: new InlineProgress(v => reached = v));
        Assert.Equal(0, lines.Count, "no lines");
        Assert.True(engine.Guesses == 0 && engine.Calls.Count == 0, "neither model was asked for anything");
        Assert.Near(1, reached, 1e-9, "and the run says it is done");
    }

    [Test]
    public static void A_piece_shorter_than_a_second_is_padded_for_the_guess()
    {
        var engine = new FakeEngine { Guess = _ => new() { ["ar"] = 0.9f } };
        Run(engine, [Mic], "ar", "en", _ => [(1.0, 1.5)]);
        Assert.Equal(TrackAudio.Rate, engine.GuessedSamples.Single(), "a second at least: Whisper guesses from nothing shorter");
        Assert.Equal(TrackAudio.Rate / 2, engine.Calls.Single().Pieces.Single().Samples.Length, "the words are heard in the piece as it is");
    }

    [Test]
    public static void A_loop_never_reaches_the_lines()
    {
        var engine = new LoopEngine();
        var lines = Transcriber.Run("clip.mp4", [Mic], "en", "en", null, CancellationToken.None, engine, (_, stream) => Sound(stream), _ => [(0, 2), (4, 6)]);
        Assert.Equal("Haaa", string.Join("|", lines.Select(l => l.Text)), "a held letter is cut, a line of brackets is dropped");
    }

    /// <summary>Answers what a model answers to noise.</summary>
    sealed class LoopEngine : ISpeechEngine
    {
        int _n;
        public IReadOnlyList<IReadOnlyDictionary<string, float>> Languages(IReadOnlyList<short[]> pieces, CancellationToken ct) => [];
        public IReadOnlyList<IReadOnlyList<Caption>> Words(SpeechModel model, IReadOnlyList<(short[] Samples, string Language)> pieces,
            IProgress<double>? progress, CancellationToken ct) =>
            pieces.Select(_ => (IReadOnlyList<Caption>)[new Caption(0, 1, _n++ == 0 ? "Haaaaaaaaaa" : "((((((((((((")]).ToList();
        public bool Has(SpeechModel model) => true;
    }

    [Test]
    public static void The_model_follows_the_language()
    {
        Assert.Equal(SpeechModel.Arabic, Transcriber.ModelFor("ar", hasArabic: true), "Arabic, with its model");
        Assert.Equal(SpeechModel.Whisper, Transcriber.ModelFor("ar", hasArabic: false), "Arabic, without it");
        Assert.Equal(SpeechModel.Whisper, Transcriber.ModelFor("en", hasArabic: true), "every other language");
    }

    /// <summary>
    /// A clip of this PC through the whole listening with the real models, for a check by reading: named by
    /// KAIROS_CAPTIONS_CHECK = clip|interface language|Arabic model file|output.json. Nothing of the clip is kept here.
    /// </summary>
    [Test]
    public static void A_named_clip_is_heard_track_by_track()
    {
        if (Environment.GetEnvironmentVariable("KAIROS_CAPTIONS_CHECK")?.Split('|') is not { Length: 4 } named || !CaptionModel.Default.IsPresent)
        {
            throw new SkipException("no clip is named for the check");
        }
        TestFfmpeg.Load();
        var names = Mp4TrackNames.Read(named[0]);
        var heard = Captions.Sources(TrackLayout.Of(names, names.Count)).Where(s => s.On).ToList();
        Console.WriteLine($"  hears: {string.Join(", ", heard.Select(s => $"{s.Stream}:{s.Key}"))}");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        using var engine = new CrispEngine(CaptionModel.Default.Path, File.Exists(named[2]) ? named[2] : null,
            CaptionRuntimeTests.EngineFolder() ?? CaptionRuntime.Default.Folder);
        var lines = Transcriber.Run(named[0], heard, CaptionLanguage.Auto, named[1], null, CancellationToken.None, engine,
            note: line => Console.WriteLine("  note " + line));
        Console.WriteLine($"  {lines.Count} lines in {clock.Elapsed.TotalSeconds:F0} s");
        File.WriteAllText(named[3], System.Text.Json.JsonSerializer.Serialize(lines));
        Console.WriteLine("  taken for characters at: " + string.Join(", ", lines.Where(l => l.Source == CaptionSource.Characters).Select(l => l.Start.ToString("F1", System.Globalization.CultureInfo.InvariantCulture))));
        Assert.True(lines.All(l => heard.Any(s => s.Key == l.Source) || l.Source == CaptionSource.Characters), "every line names a track that was heard, or the game's characters");
        Assert.True(lines.Zip(lines.Skip(1)).All(p => p.Second.Start >= p.First.Start), "in time order");
    }
}
