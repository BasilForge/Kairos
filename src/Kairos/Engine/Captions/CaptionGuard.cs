using System.Text;

namespace Kairos.Engine.Captions;

/// <summary>
/// What a model wrote, without its loops. Given sound that is not speech in the language it was told (a laugh, a show in
/// another language, gunfire), every model holds a letter, repeats a sentence or writes rows of brackets.
/// </summary>
public static class CaptionGuard
{
    /// <summary>The most a model may write for each second of a piece, in its own tokens (fast speech is under 10): a loop ends early.</summary>
    public const float TokensPerSecond = 16;
    /// <summary>And never fewer than this for a piece: a short one still gets its sentence.</summary>
    public const int MinTokens = 24;

    /// <summary>A character more than <see cref="MaxRun"/> times in a row is kept <see cref="KeptRun"/> times (digits are left: 100000).</summary>
    const int MaxRun = 4, KeptRun = 3;
    /// <summary>Words said together more than this many times in a row are kept this many times.</summary>
    const int KeptPhrases = 2;

    /// <summary>The line without held letters, repeated phrases and what is not a word at all (empty: nothing was said).</summary>
    public static string Text(string text) =>
        string.Join(' ', Phrases(text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Runs).Where(Spoken).ToList(), word => word));

    /// <summary>A line's words, cut the same way; a word that stays keeps its time.</summary>
    public static IReadOnlyList<CaptionWord> Words(IReadOnlyList<CaptionWord> words) =>
        Phrases(words.Select(w => w with { Text = Runs(w.Text) }).Where(w => Spoken(w.Text)).ToList(), w => w.Text);

    static bool Spoken(string word) => word.Any(char.IsLetterOrDigit);

    static string Runs(string word)
    {
        var kept = new StringBuilder(word.Length);
        for (int i = 0, end; i < word.Length; i = end)
        {
            for (end = i + 1; end < word.Length && word[end] == word[i]; end++)
            {
            }
            int run = end - i;
            kept.Append(word[i], run > MaxRun && !char.IsDigit(word[i]) ? KeptRun : run);
        }
        return kept.ToString();
    }

    /// <summary>Two words or more said again and again in a row: the first <see cref="KeptPhrases"/> times stay. A single
    /// word said over and over is <see cref="Captions"/>'s to cut (a real "no no no" stays).</summary>
    static List<T> Phrases<T>(List<T> items, Func<T, string> text)
    {
        var keys = items.Select(i => Key(text(i))).ToList();
        for (int n = 2; n <= items.Count / (KeptPhrases + 1); n++)
            for (int at = 0; at + (KeptPhrases + 1) * n <= items.Count; at++)
            {
                int times = 1;
                while (at + (times + 1) * n <= items.Count && Same(keys, at, at + times * n, n))
                    times++;
                if (times <= KeptPhrases)
                    continue;
                int from = at + KeptPhrases * n, count = (times - KeptPhrases) * n;
                items.RemoveRange(from, count);
                keys.RemoveRange(from, count);
            }
        return items;
    }

    static bool Same(List<string> keys, int a, int b, int n)
    {
        for (int i = 0; i < n; i++)
            if (keys[a + i] != keys[b + i])
                return false;
        return true;
    }

    /// <summary>A word without its case and punctuation ("Left," is "left").</summary>
    static string Key(string word) => new(word.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
}
