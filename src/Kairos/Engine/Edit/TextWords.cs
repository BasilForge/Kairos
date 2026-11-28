namespace Kairos.Engine.Edit;

/// <summary>
/// The words of a "word by word" text and when each is lit: a caption's own times when they still fit its words, else the
/// text's time shared by the words' lengths (a typed text, or a caption whose words were changed).
/// </summary>
public static class TextWords
{
    /// <summary>Each word's characters (start, length) in the text, words being split by spaces (as caption lines are).</summary>
    public static IReadOnlyList<(int Start, int Length)> Ranges(string text)
    {
        var ranges = new List<(int, int)>();
        int i = 0;
        while (i < text.Length)
        {
            while (i < text.Length && text[i] == ' ')
                i++;
            int start = i;
            while (i < text.Length && text[i] != ' ')
                i++;
            if (i > start)
                ranges.Add((start, i - start));
        }
        return ranges;
    }

    /// <summary>When each word starts, in seconds after the text's start.</summary>
    public static IReadOnlyList<double> Starts(TextItem text)
    {
        var ranges = Ranges(text.Text);
        if (text.WordStarts is { } own && own.Count == ranges.Count)
            return own;
        double length = Math.Max(0, text.End - text.Start), letters = Math.Max(1, ranges.Sum(r => r.Length)), at = 0;
        var starts = new List<double>(ranges.Count);
        foreach (var (_, count) in ranges)
        {
            starts.Add(at);
            at += length * count / letters;
        }
        return starts;
    }

    /// <summary>The word lit at a source moment: the last one started (the first before any; -1: no words).</summary>
    public static int At(TextItem text, double source)
    {
        var starts = Starts(text);
        int lit = starts.Count == 0 ? -1 : 0;
        for (int i = 1; i < starts.Count; i++)
            if (text.Start + starts[i] <= source + 1e-9)
                lit = i;
        return lit;
    }

    /// <summary>The text's time cut where its lit word changes: each window (source seconds) and the word lit in it, end to end.</summary>
    public static IReadOnlyList<(double Start, double End, int Word)> Windows(TextItem text)
    {
        var starts = Starts(text);
        var windows = new List<(double, double, int)>();
        for (int i = 0; i < starts.Count; i++)
        {
            double from = i == 0 ? text.Start : Math.Clamp(text.Start + starts[i], text.Start, text.End);
            double to = i == starts.Count - 1 ? text.End : Math.Clamp(text.Start + starts[i + 1], from, text.End);
            if (to - from > 1e-9)
                windows.Add((from, to, i));
        }
        if (windows.Count == 0)
            windows.Add((text.Start, text.End, 0));
        return windows;
    }

    /// <summary>The text's start dragged: its words stay where they are said.</summary>
    public static TextItem Restarted(TextItem moved, double oldStart) => moved.WordStarts is { } starts && moved.Start != oldStart
        ? moved with { WordStarts = [.. starts.Select(s => Math.Max(0, s - (moved.Start - oldStart)))] }
        : moved;
}
