using System.IO;
using System.Text.Json;
using Kairos.Settings;

namespace Kairos.App;

/// <summary>The names the user gave sound tracks (Game, Discord, an app's name...), by the track's own name, beside the settings.</summary>
public static class TrackNames
{
    public static string DefaultPath => Path.Combine(SettingsStore.AppDataDir, "track-names.json");

    static Dictionary<string, string>? _names;
    static readonly object Gate = new();

    static Dictionary<string, string> Names(string path)
    {
        if (_names != null)
            return _names;
        try
        {
            _names = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path)) ?? [];
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            _names = []; // none yet, or damaged: the tracks show their own names
        }
        return _names;
    }

    /// <summary>The user's name for a track; null: they gave none.</summary>
    public static string? Shown(string label)
    {
        lock (Gate)
            return Names(DefaultPath).GetValueOrDefault(label);
    }

    /// <summary>Sets a track's name (empty: its own again) and keeps it.</summary>
    public static void Set(string label, string name)
    {
        lock (Gate)
        {
            var names = Names(DefaultPath);
            name = name.Trim();
            if (name.Length == 0 || name == label)
                names.Remove(label);
            else
                names[label] = name;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(DefaultPath)!);
                File.WriteAllText(DefaultPath, JsonSerializer.Serialize(names));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Kept for this run only.
            }
        }
    }

    /// <summary>Forgets what was read (tests).</summary>
    internal static void Reload()
    {
        lock (Gate)
            _names = null;
    }
}
