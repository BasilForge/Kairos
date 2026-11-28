namespace Kairos.Engine.Edit;

/// <summary>Where an added sound comes from: a file of the user's, one of Kairos's own, a voice-over take.</summary>
public enum SoundKind { File, Kairos, Voice }

/// <summary>
/// Kairos's own sound effects (made by tools\make-sounds.py, shipped in sounds\ beside the program). An edit keeps one as
/// <c>kairos:sound/&lt;name&gt;</c>, never as a path: the program's folder changes with every update, so the name is turned
/// into the file (<see cref="Resolve"/>) only where a sound is opened.
/// </summary>
public static class KairosSounds
{
    const string Prefix = "kairos:sound/";

    static readonly string[] Names =
    [
        "whoosh", "whoosh-low", "pop", "click", "ding", "hit", "boom", "riser", "drop", "scratch",
        "camera", "swipe", "tick", "error", "success", "laser", "coin", "glitch", "rewind", "heartbeat",
    ];

    /// <summary>Each sound's name and the key of its word, in the order the library shows them.</summary>
    public static IReadOnlyList<(string Name, string Key)> All { get; } = [.. Names.Select(name => (name, "editor.sfx." + name))];

    /// <summary>A sound's file beside the program.</summary>
    public static string Path(string name) => System.IO.Path.Combine(AppContext.BaseDirectory, "sounds", name + ".wav");

    /// <summary>What an edit keeps for a sound: its name, no path.</summary>
    public static string File(string name) => Prefix + name;

    /// <summary>The key of the word for what an edit keeps (null: not one of Kairos's sounds).</summary>
    public static string? KeyOf(string file) =>
        file.StartsWith(Prefix, StringComparison.Ordinal) && Array.IndexOf(Names, file[Prefix.Length..]) >= 0 ? "editor.sfx." + file[Prefix.Length..] : null;

    /// <summary>The file to open for what an edit keeps: one of Kairos's sounds by its name, anything else as it is (a name that is not ours leads to no file).</summary>
    public static string Resolve(string file) => KeyOf(file) != null ? Path(file[Prefix.Length..]) : file;
}
