using System.Globalization;
using System.Text;

namespace Kairos.App;

/// <summary>
/// The moments marked in saved clips and recordings (the "Mark the moment" key), one line per file:
/// its full path, a tab, then the seconds into it ("12.5;40.0"). The engine writes it, the player reads it. Kept as a list
/// beside the settings, not as MP4 chapters: the clips are written by libobs's muxer, which Kairos does not drive.
/// </summary>
public sealed class ClipMarks(string path)
{
    static readonly Encoding Utf8 = new UTF8Encoding(false);
    readonly object _gate = new();

    public static string DefaultPath => Path.Combine(Settings.SettingsStore.AppDataDir, "marks.txt");

    public void Add(string clip, IReadOnlyList<double> seconds)
    {
        if (seconds.Count == 0)
            return;
        string line = Path.GetFullPath(clip) + "\t" + string.Join(';', seconds.Order().Select(s => s.ToString("0.0", CultureInfo.InvariantCulture)));
        lock (_gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            Engine.HeldFile.Retry(() => File.AppendAllText(path, line + Environment.NewLine, Utf8)); // an antivirus a moment
        }
    }

    /// <summary>
    /// The list opened to read, leaving it open to the engine's writes (another process): a read that shared reading only
    /// made the engine's line fail while the player looked, and the engine's write made the player see no marks.
    /// </summary>
    internal FileStream Reading() => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    /// <summary>The marks in <paramref name="clip"/>, in order (its last line wins); [] when none. Never throws.</summary>
    public IReadOnlyList<double> For(string clip)
    {
        try
        {
            string key = Path.GetFullPath(clip) + "\t";
            string? last = null;
            lock (_gate)
                if (File.Exists(path))
                {
                    using var reader = new StreamReader(Reading(), Utf8);
                    for (string? line; (line = reader.ReadLine()) != null;)
                        if (line.StartsWith(key, StringComparison.OrdinalIgnoreCase))
                            last = line;
                }
            if (last == null)
                return [];
            return [.. last[key.Length..].Split(';').Select(s => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : double.NaN)
                .Where(double.IsFinite).Order()];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return [];
        }
    }

    /// <summary>A renamed clip keeps its marks under its new path (the whole file written again).</summary>
    public void Rename(string from, string to)
    {
        string next = Path.GetFullPath(to) + "\t";
        Rewrite(from, marks => next + marks);
    }

    /// <summary>A clip replaced by its edit (saved in place of the original): its marks were timed to the original, they go.</summary>
    public void Forget(string clip) => Rewrite(clip, _ => null);

    /// <summary>Each line of <paramref name="clip"/> becomes what <paramref name="change"/> makes of its marks (null: gone).</summary>
    void Rewrite(string clip, Func<string, string?> change)
    {
        lock (_gate)
        {
            if (!File.Exists(path))
                return;
            string key = Path.GetFullPath(clip) + "\t";
            var lines = new List<string>();
            bool any = false;
            using (var reader = new StreamReader(Reading(), Utf8))
                for (string? line; (line = reader.ReadLine()) != null;)
                    if (!line.StartsWith(key, StringComparison.OrdinalIgnoreCase))
                        lines.Add(line);
                    else
                    {
                        any = true;
                        if (change(line[key.Length..]) is { } kept)
                            lines.Add(kept);
                    }
            if (!any)
                return;
            string tmp = path + ".tmp";
            Engine.HeldFile.Retry(() =>
            {
                File.WriteAllLines(tmp, lines, Utf8);
                File.Move(tmp, path, overwrite: true);
            });
        }
    }
}

/// <summary>When the mark key was pressed, kept as long as the longest replay holds (20 minutes) and a minute more.</summary>
public sealed class MarkLog
{
    static readonly TimeSpan Keep = TimeSpan.FromMinutes(21);
    readonly List<DateTime> _marks = [];

    public void Add(DateTime utc)
    {
        _marks.RemoveAll(m => utc - m > Keep);
        _marks.Add(utc);
    }

    /// <summary>
    /// The marks inside a clip of <paramref name="clipSeconds"/> that ends at <paramref name="endUtc"/>, as seconds into it.
    /// A mark after its end (cut off with Smart Save's phrase) or before its start is not in it.
    /// </summary>
    public List<double> ForClip(DateTime endUtc, double clipSeconds) =>
        [.. _marks.Where(m => m <= endUtc && (endUtc - m).TotalSeconds < clipSeconds)
            .Select(m => Math.Clamp(clipSeconds - (endUtc - m).TotalSeconds, 0, clipSeconds))];
}
