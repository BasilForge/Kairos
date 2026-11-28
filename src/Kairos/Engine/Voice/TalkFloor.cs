namespace Kairos.Engine.Voice;

/// <summary>
/// How close the user's own talk comes to a phrase, heard while listening: a save needs the phrase said clearly closer.
/// A tester's talk scored 0.09-0.10 against a line capped at 0.100 and saved a screenshot every minute or two
/// (2026-10-23, 80 saves in three hours); another voice's talk stayed at 0.114 and up. Each voice so sets its own line,
/// never above the sensitivity's (owner, 2026-11-26: "very accurate").
/// </summary>
public sealed class TalkFloor
{
    /// <summary>Until enough talk is heard, no line above this (the attempts measured scored 0.05-0.08).</summary>
    public const double StartCap = 0.085;

    /// <summary>The line stays this far under the closest tenth of the talk heard.</summary>
    public const double Margin = 0.010;

    /// <summary>Never under this: the phrase can always be said (the closest attempts measured 0.05).</summary>
    public const double Lowest = 0.050;

    const int Needed = 30, Kept = 200;
    readonly Queue<double> _scores = new();

    public int Count => _scores.Count;

    /// <summary>A score of talk that saved nothing.</summary>
    public void Add(double score)
    {
        if (!double.IsFinite(score))
            return;
        _scores.Enqueue(score);
        if (_scores.Count > Kept)
            _scores.Dequeue();
    }

    /// <summary>A new phrase: its talk is heard anew.</summary>
    public void Clear() => _scores.Clear();

    /// <summary>The line a score must be under: the sensitivity's <paramref name="threshold"/>, lowered to stay clear of this voice's talk.</summary>
    public double Limit(double threshold)
    {
        if (_scores.Count < Needed)
            return Math.Min(threshold, StartCap);
        double closeTalk = _scores.Order().ElementAt(_scores.Count / 10);
        return Math.Min(threshold, Math.Max(Lowest, closeTalk - Margin));
    }
}
