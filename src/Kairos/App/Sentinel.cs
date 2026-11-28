namespace Kairos.App;

/// <summary>
/// running.txt while an engine runs ("&lt;version&gt;|&lt;early ends&gt;|&lt;healthy 0/1&gt;"), deleted when it leaves: a start
/// that finds it knows the last engine ended without a clean exit (a crash, a power cut, the process ended), and counts
/// the ends of one version that came before it ran ten minutes (a version that cannot run looks for a fixed one first).
/// </summary>
static class Sentinel
{
    public static string DefaultPath => Path.Combine(Settings.SettingsStore.AppDataDir, "running.txt");

    /// <summary>After this long running, an end of this engine is no early one.</summary>
    public static readonly TimeSpan HealthyAfter = TimeSpan.FromMinutes(10);

    /// <summary>What the last engine left (<paramref name="text"/>: the file, null when there is none) says to <paramref name="version"/>.</summary>
    internal static (bool Unclean, int Early) Read(string? text, string version)
    {
        if (text == null)
            return (false, 0);
        string[] parts = text.Trim().Split('|');
        bool earlyEnd = parts.Length == 3 && parts[0] == version && parts[2] == "0";
        return (true, earlyEnd && int.TryParse(parts[1], out int before) && before >= 0 ? before + 1 : 0);
    }

    /// <summary>At the engine's start: what the last one left, and this one's file written.</summary>
    public static (bool Unclean, int Early) Begin(string path, string version)
    {
        try
        {
            var found = Read(File.Exists(path) ? File.ReadAllText(path) : null, version);
            File.WriteAllText(path, $"{version}|{found.Early}|0");
            return found;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (false, 0);
        }
    }

    /// <summary>The engine ran <see cref="HealthyAfter"/>: an end from here on is no early one.</summary>
    public static void Healthy(string path, string version, int early)
    {
        try { File.WriteAllText(path, $"{version}|{early}|1"); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>A clean exit: the last thing an engine does before it leaves (a kill while leaving counts as unclean).</summary>
    public static void End(string path)
    {
        try { File.Delete(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
