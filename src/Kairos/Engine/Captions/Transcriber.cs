using System.Text;

namespace Kairos.Engine.Captions;

/// <summary>
/// Listens to a clip's voice tracks, each alone, and returns what was said, line by line, in source seconds, each line
/// with the track it was heard in. Every piece of speech gets its language; Arabic goes to the Arabic model when it is
/// on this PC, everything else to Whisper. One model is loaded at a time, and none when nobody talks.
/// </summary>
public static class Transcriber
{
    /// <summary>Reading the tracks and finding the speech is this share of the progress, guessing the languages the next; the words are the rest.</summary>
    const double FindShare = 0.15, GuessShare = 0.10;

    /// <summary>
    /// Whisper's longest line, which it counts in bytes: an Arabic letter is two, so twice <see cref="Captions.MaxLine"/>
    /// gives Arabic lines as many letters as English ones (longer English lines are split by <see cref="Captions"/>).
    /// </summary>
    public const int LineBytes = 2 * Captions.MaxLine;

    /// <summary>Whisper's own "no speech here" above this leaves the line out (high on purpose: it is for a whole 30 s window).</summary>
    internal const float NoSpeechLimit = 0.8f;

    internal static bool Keeps(float noSpeech) => noSpeech < NoSpeechLimit;

    /// <summary>Less speech than this (samples) is nothing to listen to.</summary>
    const int MinSpeech = TrackAudio.Rate / 4;

    /// <summary>Whisper guesses a language from a second of sound at least: a shorter piece gets quiet after it.</summary>
    const int GuessSamples = TrackAudio.Rate;

    /// <summary>Arabic is the Arabic model's when it is on this PC; every other language, and Arabic without it, is Whisper's.</summary>
    internal static SpeechModel ModelFor(string language, bool hasArabic) => language == "ar" && hasArabic ? SpeechModel.Arabic : SpeechModel.Whisper;

    /// <summary>A stretch of speech in one track: where it starts in the clip (source seconds) and its sound.</summary>
    sealed record Piece(CaptionSource Source, double Start, short[] Samples)
    {
        public double Seconds => Samples.Length / (double)TrackAudio.Rate;

        /// <summary>What its lines remember as their source: its track, or the game's characters (<see cref="VoiceChat"/>).</summary>
        public string Key { get; init; } = Source.Key;

        /// <summary>Its track in the log (<see cref="CaptionSource.LogName"/>), or the game's characters.</summary>
        public string LogName => Key == CaptionSource.Characters ? Key : Source.LogName;
    }

    /// <param name="sources">The tracks to hear, each alone (<see cref="Captions.Sources"/>).</param>
    /// <param name="language">A <see cref="CaptionLanguage"/> code, or auto (detected).</param>
    /// <param name="uiLanguage">Kairos's own language: what "detected" expects to hear, beside English.</param>
    /// <param name="engine">Default: the downloaded engine and models.</param>
    /// <param name="read">Default: <see cref="TrackAudio.Read(string, int, IProgress{double}?, CancellationToken)"/>.</param>
    /// <param name="regions">Default: <see cref="SpeechRegions.Find"/>.</param>
    /// <param name="note">Told each piece's source, time, language chances and choice (the log; never what was said).</param>
    /// <param name="wide">The sound of a game track's pieces (source seconds) at <see cref="VoiceChat.Rate"/>, to tell players
    /// from the game's characters. Default: <see cref="TrackAudio.ReadPieces"/>; with a made-up <paramref name="read"/>, none,
    /// and nothing is sorted.</param>
    public static IReadOnlyList<Caption> Run(string clip, IReadOnlyList<CaptionSource> sources, string language, string uiLanguage,
        IProgress<double>? progress, CancellationToken ct, ISpeechEngine? engine = null, Func<string, int, TrackSound>? read = null,
        Func<float[], IReadOnlyList<(double Start, double End)>>? regions = null, Action<string>? note = null,
        Func<CaptionSource, IReadOnlyList<(double Start, double End)>, IReadOnlyList<float[]>>? wide = null)
    {
        if (read == null)
            wide ??= (source, windows) => TrackAudio.ReadPieces(clip, source.Stream, windows, VoiceChat.Rate, ct);
        CrispEngine? own = null;
        engine ??= own = new CrispEngine(CaptionModel.Default.Path, CaptionModel.DefaultArabic.IsPresent ? CaptionModel.DefaultArabic.Path : null,
            CaptionRuntime.Default.Folder);
        try
        {
            var pieces = Pieces(clip, sources, progress, ct, read, regions, wide, note);
            progress?.Report(FindShare);
            if (pieces.Count == 0)
            {
                progress?.Report(1);
                return [];
            }
            string[] told = Languages(pieces, language, uiLanguage, engine, ct, note);
            progress?.Report(FindShare + GuessShare);

            bool hasArabic = engine.Has(SpeechModel.Arabic);
            var lines = new List<Caption>();
            double total = pieces.Sum(p => p.Seconds), done = 0, wordsFrom = FindShare + GuessShare;
            foreach (var model in new[] { SpeechModel.Whisper, SpeechModel.Arabic }) // Whisper is loaded already when it guessed
            {
                var mine = Enumerable.Range(0, pieces.Count).Where(i => ModelFor(told[i], hasArabic) == model).ToList();
                if (mine.Count == 0)
                    continue;
                double seconds = mine.Sum(i => pieces[i].Seconds);
                var share = progress == null ? null
                    : new ScaledProgress(progress, wordsFrom + (1 - wordsFrom) * done / total, wordsFrom + (1 - wordsFrom) * (done + seconds) / total);
                var heard = engine.Words(model, mine.Select(i => (pieces[i].Samples, told[i])).ToList(), share, ct);
                for (int k = 0; k < mine.Count; k++)
                    lines.AddRange(Lines(pieces[mine[k]], heard[k]));
                done += seconds;
            }
            progress?.Report(1);
            return [.. lines.OrderBy(l => l.Start)];
        }
        finally
        {
            own?.Dispose();
        }
    }

    /// <summary>Each track read alone and cut into its pieces of speech; a track's sound is let go before the next is read
    /// (an hour of it is 230 MB).</summary>
    static List<Piece> Pieces(string clip, IReadOnlyList<CaptionSource> sources, IProgress<double>? progress, CancellationToken ct,
        Func<string, int, TrackSound>? read, Func<float[], IReadOnlyList<(double Start, double End)>>? regions,
        Func<CaptionSource, IReadOnlyList<(double Start, double End)>, IReadOnlyList<float[]>>? wide, Action<string>? note)
    {
        IProgress<double>? step = null; // the track being read, then searched, reports here
        read ??= (path, stream) => TrackAudio.Read(path, stream, step, ct);
        regions ??= samples => SpeechRegions.Find(samples, ct, step);
        var pieces = new List<Piece>();
        for (int i = 0; i < sources.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            double from = FindShare * i / sources.Count, to = FindShare * (i + 1) / sources.Count, found = from + (to - from) * 0.6;
            step = progress == null ? null : new ScaledProgress(progress, from, found);
            var sound = read(clip, sources[i].Stream);
            step = progress == null ? null : new ScaledProgress(progress, found, to);
            foreach (var (start, end) in SpeechPieces.From(regions(sound.Samples)))
            {
                int first = Math.Clamp((int)Math.Round(start * TrackAudio.Rate), 0, sound.Samples.Length);
                int last = Math.Clamp((int)Math.Round(end * TrackAudio.Rate), first, sound.Samples.Length);
                if (last - first < MinSpeech)
                    continue;
                var samples = new short[last - first];
                for (int k = 0; k < samples.Length; k++)
                    samples[k] = (short)Math.Round(Math.Clamp(sound.Samples[first + k], -1f, 1f) * short.MaxValue);
                pieces.Add(new Piece(sources[i], sound.Start + first / (double)TrackAudio.Rate, samples));
            }
            if (sources[i].Role == Audio.TrackRole.Game && wide != null)
                Sort(pieces, sources[i], wide, note);
        }
        return pieces;
    }

    /// <summary>
    /// A game track's pieces told apart: a short full-band one is a character's line (<see cref="VoiceChat"/>), and its
    /// lines are kept under the characters' own source.
    /// </summary>
    static void Sort(List<Piece> pieces, CaptionSource game, Func<CaptionSource, IReadOnlyList<(double Start, double End)>, IReadOnlyList<float[]>> wide,
        Action<string>? note)
    {
        // Longer talking is a player whatever it sounds like: only the short pieces are read again.
        var mine = Enumerable.Range(0, pieces.Count).Where(i => pieces[i].Source == game && pieces[i].Seconds < VoiceChat.MaxSeconds).ToList();
        if (mine.Count == 0)
            return;
        var sounds = wide(game, [.. mine.Select(i => (pieces[i].Start, pieces[i].Start + pieces[i].Seconds))]);
        int characters = 0;
        for (int k = 0; k < mine.Count && k < sounds.Count; k++)
        {
            var piece = pieces[mine[k]];
            double share = VoiceChat.HighShare(sounds[k], VoiceChat.Rate);
            bool character = VoiceChat.IsCharacter(share, piece.Seconds);
            // What the rule measured, never what was said: the rule can be tuned from a report.
            note?.Invoke(FormattableString.Invariant($"{game.LogName} at {piece.Start:0.0} s for {piece.Seconds:0.0} s: {share * 100:0.000} % above 8 kHz -> {(character ? "character" : "player")}"));
            if (!character)
                continue;
            pieces[mine[k]] = piece with { Key = CaptionSource.Characters };
            characters++;
        }
        note?.Invoke(FormattableString.Invariant($"{game.LogName}: {characters} of {mine.Count} short pieces taken for the game's characters (a rule checked on one game only)"));
    }

    /// <summary>
    /// The language each piece is told. One candidate (English chosen): that one, without a guess. Otherwise Whisper's
    /// chances for each piece, held to the candidates; with "detected", what the clip mostly speaks is a candidate too.
    /// </summary>
    static string[] Languages(List<Piece> pieces, string language, string uiLanguage, ISpeechEngine engine, CancellationToken ct, Action<string>? note)
    {
        var candidates = CaptionLanguage.Candidates(language, uiLanguage);
        bool detected = CaptionLanguage.Known(language) == CaptionLanguage.Auto;
        if (!detected && candidates.Count == 1)
            return [.. pieces.Select(_ => candidates[0])];
        var chances = engine.Languages([.. pieces.Select(p => Padded(p.Samples))], ct);
        if (detected)
            candidates = CaptionLanguage.Candidates(language, uiLanguage, CaptionLanguage.Dominant(pieces.Zip(chances, (p, c) => (p.Seconds, c))));
        var told = new string[pieces.Count];
        for (int i = 0; i < told.Length; i++)
        {
            told[i] = CaptionLanguage.Pick(candidates, chances[i]);
            var c = chances[i];
            note?.Invoke(FormattableString.Invariant($"{pieces[i].LogName} at {pieces[i].Start:0.0} s for {pieces[i].Seconds:0.0} s: ") +
                         string.Join(" ", candidates.Select(code => FormattableString.Invariant($"{code} {c.GetValueOrDefault(code):0.000}"))) + " -> " + told[i]);
        }
        return told;
    }

    static short[] Padded(short[] samples)
    {
        if (samples.Length >= GuessSamples)
            return samples;
        var padded = new short[GuessSamples];
        samples.CopyTo(padded, 0);
        return padded;
    }

    /// <summary>A piece's lines in the clip's time, each named for its track, without the loops a model makes (an empty line goes).</summary>
    static IEnumerable<Caption> Lines(Piece piece, IReadOnlyList<Caption> heard)
    {
        foreach (var line in heard)
        {
            string text = CaptionGuard.Text(line.Text);
            if (text.Length == 0)
                continue;
            double start = Math.Max(0, piece.Start + Math.Clamp(line.Start, 0, piece.Seconds));
            double end = Math.Max(start, piece.Start + Math.Clamp(line.End, 0, piece.Seconds));
            var words = line.Words == null ? null : CaptionGuard.Words(line.Words).Select(w =>
            {
                double s = Math.Clamp(piece.Start + w.Start, start, end);
                return new CaptionWord(s, Math.Clamp(piece.Start + w.End, s, end), w.Text);
            }).ToList();
            yield return new Caption(start, end, text) { Words = words is { Count: > 0 } ? words : null, Source = piece.Key };
        }
    }

    /// <summary>
    /// Tokens made into words: a token starting with a space starts a new word; a word's bytes are joined before they are
    /// read (an Arabic letter can be split between two tokens); its time runs from its first token's start to its last's end.
    /// </summary>
    internal static List<(string Text, long T0, long T1)> JoinWords(IEnumerable<(byte[] Bytes, long T0, long T1)> tokens)
    {
        var words = new List<(string, long, long)>();
        var bytes = new List<byte>();
        long t0 = 0, t1 = 0;
        void Flush()
        {
            string word = Encoding.UTF8.GetString([.. bytes]).Trim();
            if (word.Length > 0)
                words.Add((word, t0, t1));
            bytes.Clear();
        }
        foreach (var (token, start, end) in tokens)
        {
            if (token.Length == 0)
                continue;
            if (token[0] == (byte)' ' || bytes.Count == 0)
            {
                Flush();
                t0 = start;
            }
            bytes.AddRange(token);
            t1 = end;
        }
        Flush();
        return words;
    }
}
