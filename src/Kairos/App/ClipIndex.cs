using System.Text;

namespace Kairos.App;

/// <summary>
/// The clips Kairos itself saved, one full path per line, so the folder size limit only ever removes
/// Kairos's own clips and never other videos the user keeps in the same folder.
/// </summary>
public sealed class ClipIndex(string path)
{
    static readonly Encoding Utf8 = new UTF8Encoding(false);
    readonly object _gate = new();

    public static string DefaultPath => Path.Combine(Settings.SettingsStore.AppDataDir, "clips.txt");

    public void Add(string clip)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllText(path, Path.GetFullPath(clip) + Environment.NewLine, Utf8);
        }
    }

    /// <summary>Full paths, compared case-insensitively like Windows does.</summary>
    public HashSet<string> Load()
    {
        lock (_gate)
            return File.Exists(path)
                ? new HashSet<string>(File.ReadAllLines(path, Utf8).Where(l => l.Length > 0), StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Forgets clips that no longer exist (deleted, moved or recycled). They are looked for outside the lock (a clip on a
    /// sleeping disk holds no save's <see cref="Add"/> while it wakes), and the list is written only when it changes.
    /// </summary>
    public void Prune()
    {
        string[] lines;
        lock (_gate)
        {
            if (!File.Exists(path))
                return;
            lines = File.ReadAllLines(path, Utf8);
        }
        var gone = lines.Where(l => l.Length > 0 && !File.Exists(l)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (gone.Count == 0 && lines.All(l => l.Length > 0) && lines.Distinct(StringComparer.OrdinalIgnoreCase).Count() == lines.Length)
            return;
        lock (_gate) // read again: a line added meanwhile stays, and so does a gone name saved again since
            Write(File.ReadAllLines(path, Utf8).Where(l => l.Length > 0 && (!gone.Contains(l) || File.Exists(l)))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList());
    }

    /// <summary>The clips the user chose to keep (the star on their card): the folder size limit never removes them. The window writes it, the engine reads it.</summary>
    public static string KeptPath => Path.Combine(Settings.SettingsStore.AppDataDir, "kept.txt");

    /// <summary>Puts <paramref name="clip"/> on the list or takes it off (the whole list is written again: a reader never sees half a line).</summary>
    public void Set(string clip, bool on)
    {
        lock (_gate)
        {
            var list = Load();
            if (on ? list.Add(Path.GetFullPath(clip)) : list.Remove(Path.GetFullPath(clip)))
                Write(list);
        }
    }

    /// <summary>A clip renamed or moved keeps its place on the list under its new path.</summary>
    public void Rename(string from, string to)
    {
        lock (_gate)
        {
            var list = Load();
            if (list.Remove(Path.GetFullPath(from)))
            {
                list.Add(Path.GetFullPath(to));
                Write(list);
            }
        }
    }

    /// <summary>
    /// A rename the window tells the engine about (through the pipe, so checked): both full paths, the new one inside
    /// <paramref name="clipsFolder"/>, the old one on the list. False when refused or not listed.
    /// </summary>
    public bool RenameListed(string from, string to, string clipsFolder)
    {
        if (!Path.IsPathFullyQualified(from) || !Path.IsPathFullyQualified(to) || clipsFolder.Length == 0
            || !InstallPaths.IsInside(clipsFolder, to) || !Load().Contains(Path.GetFullPath(from)))
            return false;
        Rename(from, to);
        return true;
    }

    void Write(IEnumerable<string> clips)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = path + ".tmp";
        Engine.HeldFile.Retry(() =>
        {
            File.WriteAllLines(tmp, clips, Utf8);
            File.Move(tmp, path, overwrite: true);
        });
    }
}
