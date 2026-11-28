using System.Text.Json;

namespace Kairos.Engine.Edit;

/// <summary>One of Kairos's stickers: its file's name, the group it shows under, and its words in each language (its name first, then what else finds it, commas between).</summary>
public sealed record Sticker(string Name, string Group, IReadOnlyDictionary<string, string> Words)
{
    /// <summary>Its words in a language (one it has none in: the English ones).</summary>
    public string WordsIn(string language) => Words.GetValueOrDefault(language) ?? Words.GetValueOrDefault("en") ?? Name;

    /// <summary>Its name in a language: the first of its words.</summary>
    public string NameIn(string language) => WordsIn(language).Split(',')[0].Trim();
}

/// <summary>
/// Kairos's own stickers: the pictures in stickers\ beside the program and their names.json (written by
/// tools\fetch-stickers.ps1; while that folder is not there, there are none). An edit keeps one as
/// <c>kairos:sticker/&lt;name&gt;</c>, never as a path: the program's folder changes with every update, so the name is turned
/// into the file (<see cref="Resolve"/>) only where a picture is opened.
/// </summary>
public static class Stickers
{
    const string Prefix = "kairos:sticker/";

    static string s_folder = System.IO.Path.Combine(AppContext.BaseDirectory, "stickers");
    static IReadOnlyList<Sticker>? s_all;

    /// <summary>Where the set is read from (tests point it at a set of their own); set, it is read again.</summary>
    internal static string Folder
    {
        get => s_folder;
        set
        {
            s_folder = value;
            s_all = null;
        }
    }

    /// <summary>The stickers that have a picture, in the order the library shows them.</summary>
    public static IReadOnlyList<Sticker> All => s_all ??= Read();

    /// <summary>The stickers one of whose words in <paramref name="language"/> has what was typed in it.</summary>
    public static IEnumerable<Sticker> Find(string words, string language) =>
        All.Where(s => s.WordsIn(language).Contains(words.Trim(), StringComparison.CurrentCultureIgnoreCase));

    /// <summary>A sticker's picture beside the program.</summary>
    public static string Path(string name) => System.IO.Path.Combine(Folder, name + ".png");

    /// <summary>What an edit keeps for a sticker: its name, no path.</summary>
    public static string File(string name) => Prefix + name;

    /// <summary>The sticker an edit keeps as <paramref name="file"/> (null: not one of Kairos's stickers).</summary>
    public static Sticker? Of(string file) =>
        file.StartsWith(Prefix, StringComparison.Ordinal) ? All.FirstOrDefault(s => s.Name == file[Prefix.Length..]) : null;

    /// <summary>The file to open for what an edit keeps: a sticker by its name, anything else as it is (a name that is not ours leads to no file).</summary>
    public static string Resolve(string file) => Of(file) is { } sticker ? Path(sticker.Name) : file;

    static IReadOnlyList<Sticker> Read()
    {
        try
        {
            var listed = JsonSerializer.Deserialize<List<Sticker>>(System.IO.File.ReadAllText(System.IO.Path.Combine(Folder, "names.json")),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];
            // A name is a file's name in this folder and nothing else; one without its picture is left out.
            return [.. listed.Where(s => s is { Name.Length: > 0, Group: not null, Words: not null } && s.Name.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-')
                && System.IO.File.Exists(Path(s.Name)))];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return []; // no set here (not fetched yet), or one that cannot be read
        }
    }
}
