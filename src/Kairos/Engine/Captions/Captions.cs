using System.Text.RegularExpressions;
using System.Windows;
using Kairos.Engine.Edit;

namespace Kairos.Engine.Captions;

/// <summary>One spoken line: when it is said (source seconds) and what.</summary>
public sealed record Caption(double Start, double End, string Text)
{
    /// <summary>Each word and when it is said (Whisper's token times; null: not known, the line's time is shared by length).</summary>
    public IReadOnlyList<CaptionWord>? Words { get; init; }

    /// <summary>The track it was heard in (a <see cref="CaptionSource.Key"/>; null: not known).</summary>
    public string? Source { get; init; }
}

/// <summary>A word of a line and when it is said, source seconds.</summary>
public sealed record CaptionWord(double Start, double End, string Text);

/// <summary>Why auto captions could not run: <see cref="Key"/> is the editor's translated line with the step that mends it,
/// the message (English, technical) goes to the log only.</summary>
public sealed class CaptionException(string message, string key = CaptionException.Failed) : Exception(message)
{
    public const string Failed = "editor.captions.failed", Files = "editor.captions.errFiles", Driver = "editor.captions.errDriver",
        Clip = "editor.captions.errClip", Download = "editor.captions.errDownload";

    public string Key { get; } = key;
}

/// <summary>Turns spoken lines into the editor's text items.</summary>
public static partial class Captions
{
    /// <summary>Longer lines become several items, each on screen for its share of the time.</summary>
    public const int MaxLine = 42;
    /// <summary>The space under a caption (share of the picture's height).</summary>
    public const double BottomMargin = 0.08;

    /// <summary>
    /// The tracks captions can listen to, each alone: every track after the mix. On without being asked: the microphone,
    /// Discord, the game, the system sound of a "Together" clip, and an added app. Off: Shared and Other sounds (the browser,
    /// music) and an app named like one; a microphone without a track of its own talks in Shared, which is then on. A clip
    /// whose tracks are not known is heard as its mix.
    /// </summary>
    public static IReadOnlyList<CaptionSource> Sources(Audio.TrackLayout layout)
    {
        bool ownMic = layout.Roles.Contains(Audio.TrackRole.Microphone);
        var sources = layout.Roles.Select((role, i) => new CaptionSource(i, role, layout.Labels[i], role switch
        {
            Audio.TrackRole.Shared => !ownMic,
            Audio.TrackRole.Other => false,
            Audio.TrackRole.App => !NotVoices.Any(name => layout.Labels[i].Contains(name, StringComparison.OrdinalIgnoreCase)),
            _ => true,
        })).Where(s => s.Role != Audio.TrackRole.Mix).ToList();
        return sources.Count > 0 ? sources : [new CaptionSource(0, Audio.TrackRole.Mix, Audio.TrackLayout.FileName(Audio.TrackRole.Mix), true)];
    }

    /// <summary>An app track whose name holds one of these plays a show or a song: not heard unless asked. The file cuts a
    /// name to 12 characters ("Google Chrom", "Microsoft Ed", "YouTube Musi").</summary>
    static readonly string[] NotVoices = ["brave", "chrom", "msedge", "microsoft ed", "firefox", "opera", "vivaldi", "spotify", "vlc", "itunes", "music", "youtube"];

    /// <param name="measure">The box a line needs at <paramref name="sizeRel"/> (the text and room around it), as shares of the
    /// picture's width and height.</param>
    /// <param name="effect">The text tool's style, <paramref name="font"/> its font: the lines look like the text tool says.</param>
    /// <param name="bottomMargin">The space under the lines: a 9:16 frame keeps them above the phone sites' own buttons.</param>
    public static IReadOnlyList<TextItem> ToItems(IEnumerable<Caption> captions, Func<string, Size> measure, string colorHex, double sizeRel,
        TextEffect effect, string font, double bottomMargin = BottomMargin)
    {
        var items = new List<TextItem>();
        var group = Guid.NewGuid(); // restyled together
        var last = new Dictionary<string, (string Key, int Item)>(); // each track's line before, and the item it ends in
        foreach (var caption in captions)
        {
            string text = Spoken(caption.Text);
            if (text.Length == 0 || caption.End <= caption.Start)
                continue;
            // Whisper sometimes writes the same line again right after: the line stays up instead of showing twice. Only a
            // track's own line before counts: two people saying the same thing are two lines.
            string key = Key(text), track = caption.Source ?? "";
            if (last.TryGetValue(track, out var before) && before.Key == key && caption.Start - items[before.Item].End < RepeatGap)
            {
                items[before.Item] = items[before.Item] with { End = Math.Max(items[before.Item].End, caption.End) };
                continue;
            }
            // With its words' times the lines are what was said, word for word, each from its first word on.
            var words = caption.Words is { } said ? SpokenWords(said) : null;
            if (words is { Count: > 0 })
                text = string.Join(' ', words.Select(w => w.Text));
            var lines = Lines(text, measure);
            double total = lines.Sum(l => l.Length), at = caption.Start;
            int word = 0;
            for (int i = 0; i < lines.Count; i++)
            {
                int count = TextWords.Ranges(lines[i]).Count;
                var lineWords = words is { Count: > 0 } && word + count <= words.Count ? words.Skip(word).Take(count).ToList() : null;
                word += count;
                double end = i == lines.Count - 1 ? caption.End
                    : lineWords != null && word < words!.Count ? Math.Clamp(words[word].Start, at, caption.End)
                    : at + (caption.End - caption.Start) * lines[i].Length / total;
                var item = new TextItem(Guid.NewGuid(), at, end, lines[i], Box(measure(lines[i]), bottomMargin), colorHex, sizeRel, effect, font, group)
                    { Source = caption.Source };
                items.Add(lineWords == null ? item : item with { WordStarts = [.. lineWords.Select(w => Math.Clamp(w.Start - at, 0, end - at))] });
                at = end;
            }
            if (lines.Count > 0)
                last[track] = (key, items.Count - 1);
        }
        return Stack(items, bottomMargin);
    }

    /// <summary>The space between two rows of captions, as a share of the picture's height.</summary>
    public const double RowGap = 0.01;

    /// <summary>A line that waited for a row is left out when less than this (s) of it would show.</summary>
    public const double MinShown = 0.4;

    /// <summary>
    /// The caption lines placed so that two said at once both show: a line that starts while another is up goes one row
    /// above it, each at its own time. With both rows taken a third waits for the first of them to end (its words still
    /// lit when they are said), and is left out when under <see cref="MinShown"/> of it would be left. A line the user
    /// moved off the rows stays where it is and takes no row. In the order they start. With <paramref name="keep"/>
    /// (lines placed again after the making, a voice turned on or off) none is left out: such a line stays as it was.
    /// </summary>
    public static IReadOnlyList<TextItem> Stack(IReadOnlyList<TextItem> captions, double bottomMargin, bool keep = false)
    {
        double floor = 1 - bottomMargin;
        bool OnRow(TextItem line, int row) => Row(line, bottomMargin) == row;
        double[] until = [double.NegativeInfinity, double.NegativeInfinity]; // when each row is free again
        double below = 0; // how high the line on the bottom row is
        var placed = new List<TextItem>(captions.Count);
        foreach (var line in captions.OrderBy(c => c.Start))
        {
            if (!OnRow(line, 0) && !OnRow(line, 1))
            {
                placed.Add(line);
                continue;
            }
            double start = line.Start;
            int row = until[0] <= start + 1e-9 ? 0 : until[1] <= start + 1e-9 ? 1 : -1;
            if (row < 0)
            {
                row = until[0] <= until[1] ? 0 : 1;
                start = until[row];
                if (line.End - start < MinShown)
                {
                    if (keep)
                        placed.Add(line);
                    continue;
                }
            }
            if (row == 0)
                below = line.Box.Height;
            double bottom = row == 0 ? floor : floor - below - RowGap;
            var at = Math.Abs(line.Box.Bottom - bottom) < 1e-9 && start == line.Start ? line
                : TextWords.Restarted(line with { Start = start, Box = new Rect(line.Box.X, Math.Max(0, bottom - line.Box.Height), line.Box.Width, line.Box.Height) }, line.Start);
            until[row] = at.End;
            placed.Add(at);
        }
        return placed;
    }

    /// <summary>
    /// The row a caption line stands on (0 the bottom one, 1 above it), or -1 when it was moved off the rows. The upper
    /// row stands a line's height and the gap above the floor (captions are one size: rows as high as a line).
    /// </summary>
    public static int Row(TextItem line, double bottomMargin)
    {
        double floor = 1 - bottomMargin;
        return Math.Abs(line.Box.Bottom - floor) < 1e-6 ? 0 : Math.Abs(line.Box.Bottom - (floor - line.Box.Height - RowGap)) < 1e-6 ? 1 : -1;
    }

    /// <summary>A repeat closer than this (s) to the line it repeats is the same line.</summary>
    const double RepeatGap = 1.0;

    /// <summary>The words alone (no case, no punctuation), to tell a repeated line.</summary>
    static string Key(string text) =>
        Spaces().Replace(new string(text.Select(c => char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ').ToArray()), " ").Trim();

    /// <summary>The text without what Whisper writes for sounds ("[Music]", "(laughs)", "♪") or the credit lines it makes up,
    /// and a word said over and over kept three times.</summary>
    static string Spoken(string text)
    {
        text = NotSpeech().Replace(text, " ").Replace('�', ' ');
        text = Spaces().Replace(text, " ").Trim();
        if (!text.Any(char.IsLetterOrDigit))
            return "";
        string key = Key(text);
        return Credits.Any(key.Contains) ? "" : Repeats(text);
    }

    /// <summary>Lines nobody says that Whisper learnt from subtitle files, as <see cref="Key"/> writes them (not "thanks for
    /// watching" or "subscribe": a player may say those).</summary>
    static readonly string[] Credits =
    [
        "نانسي قنقر", "amara org", "dimatorzok", "редактор субтитров", "untertitel im auftrag des zdf", "zdf für funk",
        "sous titrage st 501", "castingwords", "明镜与点点栏目", "優優獨播劇場",
    ];

    /// <summary>The words that are speech (no "[Music]" and the like), a word said more than three times in a row kept three times
    /// (as <see cref="Repeats"/> does for a line).</summary>
    static List<CaptionWord> SpokenWords(IReadOnlyList<CaptionWord> words)
    {
        var kept = new List<CaptionWord>(words.Count);
        int run = 0;
        foreach (var w in words)
        {
            string text = Spaces().Replace(NotSpeech().Replace(w.Text, " ").Replace('�', ' '), " ").Trim();
            if (!text.Any(char.IsLetterOrDigit))
                continue;
            run = kept.Count > 0 && Key(text) == Key(kept[^1].Text) ? run + 1 : 1;
            if (run <= 3)
                kept.Add(w with { Text = text.Replace(" ", "") }); // one word stays one word
        }
        return kept;
    }

    /// <summary>A word said more than three times in a row is kept three times: Whisper's loops go, a real "no no no" stays.</summary>
    static string Repeats(string text)
    {
        var words = text.Split(' ');
        var kept = new List<string>(words.Length);
        for (int i = 0, run = 0; i < words.Length; i++)
        {
            run = i > 0 && Key(words[i]) == Key(words[i - 1]) ? run + 1 : 1;
            if (run <= 3)
                kept.Add(words[i]);
        }
        return string.Join(' ', kept);
    }

    /// <summary>Words in order, in as few lines of at most <see cref="MaxLine"/> characters as fit, of even lengths
    /// (a single longer word stays whole); a line also ends before it gets wider than <see cref="MaxWidth"/> of the picture
    /// (a 9:16 frame, a wide font).</summary>
    static List<string> Lines(string text, Func<string, Size> measure)
    {
        bool Wide(string line) => measure(line).Width > MaxWidth;
        if (text.Length <= MaxLine && !Wide(text))
            return [text];
        int count = (int)Math.Ceiling(text.Length / (double)MaxLine);
        double target = text.Length / (double)count;
        var lines = new List<string>();
        string line = "";
        foreach (string word in text.Split(' '))
        {
            string longer = line.Length == 0 ? word : line + " " + word;
            // A new line once this one has its share, or when the word would not fit.
            bool full = lines.Count < count - 1 && Math.Abs(longer.Length - target) > Math.Abs(line.Length - target);
            if (line.Length > 0 && (longer.Length > MaxLine || full || Wide(longer)))
            {
                lines.Add(line);
                line = word;
            }
            else
                line = longer;
        }
        lines.Add(line);
        return lines;
    }

    /// <summary>The widest a caption line gets, as a share of the picture's width.</summary>
    public const double MaxWidth = 0.92;

    /// <summary>The space under captions on a 9:16 frame: above TikTok's and Shorts' own buttons.</summary>
    public const double TallBottomMargin = 0.22;

    /// <summary>Centred near the bottom.</summary>
    static Rect Box(Size size, double bottomMargin)
    {
        double w = Math.Min(1, size.Width), h = Math.Min(1, size.Height);
        return new Rect((1 - w) / 2, Math.Max(0, 1 - bottomMargin - h), w, h);
    }

    [GeneratedRegex(@"\[[^\]]*\]|\([^)]*\)|\*[^*]*\*|[♪♫]")]
    private static partial Regex NotSpeech();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
