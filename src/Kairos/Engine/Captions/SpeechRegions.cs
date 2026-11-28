using Kairos.Engine.Voice;

namespace Kairos.Engine.Captions;

/// <summary>
/// Where someone is talking in a sound track, from the speech detector Smart Save already ships (Silero VAD). Whisper
/// hears only these parts: in long quiet stretches it writes things nobody said, and it starts a line where the previous
/// one ended instead of where the talking starts.
/// </summary>
public static class SpeechRegions
{
    /// <summary>Room kept before and after each part (s), so first and last sounds are not cut.</summary>
    public const double Before = 0.25, After = 0.35;
    const float Threshold = 0.5f;
    /// <summary>A pause shorter than this stays inside one part (a breath, a short stop).</summary>
    const double MaxPause = 0.8;
    /// <summary>Less talking than this is a click or a bump, not speech.</summary>
    const double MinSpeech = 0.25;
    /// <summary>Talking that goes on longer than this (s) without a pause is cut in two, at its weakest moment in the
    /// last <see cref="CutWithin"/> seconds before it: a model hears no more in one go, and a blind cut goes through a word.</summary>
    const double MaxPart = 24, CutWithin = 6;
    const int Chunk = 512; // 32 ms at 16 kHz, what the detector takes

    /// <summary>The spoken parts of 16 kHz mono sound (seconds from its start), with the progress through it.</summary>
    /// <param name="modelsDirectory">Default: Kairos's models; only the speech detector is loaded.</param>
    public static IReadOnlyList<(double Start, double End)> Find(float[] samples, CancellationToken ct, IProgress<double>? progress = null,
        string? modelsDirectory = null)
    {
        using var models = new SpeechModels(modelsDirectory ?? SpeechModels.DefaultDirectory, vadOnly: true);
        var state = models.NewVad();
        int count = samples.Length / Chunk, every = Math.Max(1, count / 100);
        var chances = new List<float>(count + 1);
        for (int n = 0; n < count; n++)
        {
            if (n % every == 0)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report(n / (double)count);
            }
            chances.Add(models.SpeechProbability(state, samples.AsSpan(n * Chunk, Chunk)));
        }
        progress?.Report(1);
        return From(chances, Chunk / (double)TrackAudio.Rate);
    }

    /// <summary>The spoken parts from the detector's chance of speech per frame of <paramref name="frame"/> seconds.</summary>
    public static IReadOnlyList<(double Start, double End)> From(IReadOnlyList<float> chances, double frame)
    {
        // Runs of speech frames, joined across short pauses.
        var runs = new List<(int First, int Last, int Speech)>();
        for (int i = 0; i < chances.Count; i++)
        {
            if (chances[i] < Threshold)
                continue;
            if (runs.Count > 0 && (i - runs[^1].Last - 1) * frame < MaxPause)
                runs[^1] = (runs[^1].First, i, runs[^1].Speech + 1);
            else
                runs.Add((i, i, 1));
        }
        double length = chances.Count * frame;
        int most = (int)(MaxPart / frame), within = (int)(CutWithin / frame);
        var parts = new List<(double Start, double End)>();
        foreach (var run in runs.Where(r => r.Speech * frame >= MinSpeech))
        {
            int first = run.First;
            double start = Math.Max(0, first * frame - Before);
            while (run.Last - first + 1 > most)
            {
                int cut = first + most - within;
                for (int i = cut + 1; i <= first + most; i++)
                    if (chances[i] <= chances[cut])
                        cut = i; // as weak: the later one, the longer part
                parts.Add((start, cut * frame)); // no room around a cut: the next part starts right here
                first = cut;
                start = cut * frame;
            }
            parts.Add((start, Math.Min(length, (run.Last + 1) * frame + After)));
        }
        return parts;
    }
}

/// <summary>
/// The spoken parts as pieces a model hears one at a time: parts a short pause apart are one piece (a sentence keeps its
/// words together), and no piece is longer than the models hear well in one go.
/// </summary>
public static class SpeechPieces
{
    public static IReadOnlyList<(double Start, double End)> From(IReadOnlyList<(double Start, double End)> regions, double maxPiece = 25,
        double joinGap = 1.0)
    {
        var pieces = new List<(double Start, double End)>();
        foreach (var (start, end) in regions)
            for (double at = start; at < end; at += maxPiece)
            {
                double to = Math.Min(end, at + maxPiece);
                if (pieces.Count > 0 && at - pieces[^1].End < joinGap && to - pieces[^1].Start <= maxPiece)
                    pieces[^1] = (pieces[^1].Start, to);
                else
                    pieces.Add((at, to));
            }
        return pieces;
    }
}
