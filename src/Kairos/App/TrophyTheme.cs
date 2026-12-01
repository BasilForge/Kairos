using System.Drawing;
using System.Drawing.Text;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kairos.Engine.Trophies;
using Kairos.Settings;

namespace Kairos.App;

/// <summary>
/// The trophy look the user already set up in Steam Achievement Notifier, taken into Kairos's own folder (so it stays
/// when that app is removed): each tier's sound at the volume set there, and for its PS5 look the moving background, the
/// trophy beside the name, the platinum's icon, its two fonts and its words. Nothing of it ships with Kairos.
/// </summary>
public sealed partial class TrophyTheme : IDisposable
{
    /// <summary>What the folder holds (file names in it), written last: the theme is ready once this is there.</summary>
    public sealed record Files(string Background, string?[] Cups, string? PlatinumIcon, string Unlocked, string Congrats, string AllUnlocked);

    const string FilesName = "theme.json", TitleFont = "title.ttf", TextFont = "text.ttf";
    static readonly string[] Types = ["main", "semi", "rare"];

    public static string Folder => Path.Combine(SettingsStore.AppDataDir, "trophy-theme");

    /// <summary>The owner's theme, shipped in the program folder: everyone's look and sounds (2026-12-01).</summary>
    public static string BuiltIn => Path.Combine(AppContext.BaseDirectory, "trophy-theme");

    /// <summary>The theme whose look shows: the one the user took (<paramref name="own"/>), else the shipped one.</summary>
    public static string LookFolder(string? own = null, string? builtIn = null) => Ready(own ?? Folder) ? own ?? Folder : builtIn ?? BuiltIn;

    /// <summary>The platinum trophy's picture of the theme in <paramref name="folder"/>; null: no theme, or one without it.</summary>
    public static string? PlatinumPath(string? folder = null)
    {
        folder ??= LookFolder();
        try
        {
            return Ready(folder) && JsonSerializer.Deserialize<Files>(File.ReadAllText(Path.Combine(folder, FilesName)))?.PlatinumIcon is { } name
                   && Path.Combine(folder, name) is var path && File.Exists(path) ? path : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>The look (more than the sounds) is there.</summary>
    public static bool Ready(string? folder = null) => File.Exists(Path.Combine(folder ?? Folder, FilesName));

    /// <summary>The tier's own sound in the folder (a bronze, silver, gold or platinum WAV).</summary>
    public static string SoundPath(TrophyTier tier, string? folder = null) =>
        Path.Combine(folder ?? Folder, tier.ToString().ToLowerInvariant() + ".wav");

    /// <summary>
    /// Takes Steam Achievement Notifier's sounds and, when it shows the PS5 look, that look, into <paramref name="folder"/>.
    /// True when the look came; the sounds come either way, each only if not taken before.
    /// </summary>
    /// <param name="localAppData">Where its settings folder is (tests pass their own).</param>
    public static bool Import(string? localAppData = null, string? folder = null)
    {
        folder ??= Folder;
        localAppData ??= Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        try
        {
            using var config = ReadConfig(localAppData);
            if (config == null)
                return false;
            var root = config.RootElement;
            if (!root.TryGetProperty("customisation", out var all))
                return false;
            Directory.CreateDirectory(folder);
            JsonElement? Type(string name) => all.TryGetProperty(name, out var one) ? one : null;

            // Each tier's sound, as loud as it is set there
            foreach (var (type, tier) in new[] { ("main", TrophyTier.Bronze), ("semi", TrophyTier.Silver), ("rare", TrophyTier.Gold), ("plat", TrophyTier.Platinum) })
                if (Type(type) is { } one && String(one, "soundmode") is null or "file" && String(one, "soundfile") is { } sound && File.Exists(sound)
                    && SoundPath(tier, folder) is var target && !File.Exists(target))
                    SaveSound.Import(sound, target, gain: (Number(one, "volume") ?? 100) / 100, maxSeconds: 10);

            if (Ready(folder) || Type("main") is not { } main || String(main, "preset") != "ps5" || Type("plat") is not { } plat)
                return Ready(folder);
            string? background = String(main, "bgstyle") == "bgimg" ? Copy(String(main, "bgimg"), folder, "background") : null;
            if (background == null)
                return false;
            // The trophy beside the name: each tier from its own type's list (SAN picks bronze, silver, gold by rarity)
            var cups = new string?[3];
            for (int i = 0; i < 3; i++)
                if (Type(Types[i]) is { } one && (Number(one, "decorationpos") ?? 1) > 0 && Decoration(one, i) is { } cup)
                    cups[i] = Copy(cup, folder, Types[i] switch { "main" => "bronze", "semi" => "silver", _ => "gold" });
            string? platinumIcon = plat.TryGetProperty("customicons", out var icons) && String(icons, "plat") is { } icon
                ? Copy(icon, folder, "platinum-icon") : null;

            string? resources = ResourcesFolder(root, localAppData);
            string asar = resources == null ? "" : Path.Combine(resources, "app.asar");
            CopyBytes(AsarFile.Read(asar, "fonts/SourceSansPro-Light.ttf"), Path.Combine(folder, TitleFont));
            CopyBytes(AsarFile.Read(asar, "fonts/SourceSansPro-ExtraLight.ttf"), Path.Combine(folder, TextFont));
            string lang = String(root, "lang") is { } l && LangName().IsMatch(l) ? l : "english";
            string? Word(string key) => LangWord(AsarFile.Read(asar, $"dist/lang/{lang}.js"), key) ?? LangWord(AsarFile.Read(asar, "dist/lang/english.js"), key);
            var files = new Files(background, cups, platinumIcon,
                Word("achievementunlocked") ?? "Achievement unlocked", Word("congrats") ?? "Congratulations!",
                Word("gamecompletedesc") ?? "You've unlocked all achievements!");
            File.WriteAllText(Path.Combine(folder, FilesName), JsonSerializer.Serialize(files));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            Engine.ObsLog.Info($"trophy theme: not taken ({e.GetType().Name}: {e.Message})");
            return false;
        }
    }

    static JsonDocument? ReadConfig(string localAppData)
    {
        if (!Directory.Exists(localAppData))
            return null;
        foreach (string folder in Directory.EnumerateDirectories(localAppData, "Steam Achievement Notifier*").OrderDescending())
            if (Path.Combine(folder, "config.json") is var config && File.Exists(config))
                return JsonDocument.Parse(File.ReadAllText(config));
        return null;
    }

    static string? String(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;

    static double? Number(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    /// <summary>The type's PS5 decoration for rarity <paramref name="index"/> (0 bronze, 1 silver, 2 gold).</summary>
    static string? Decoration(JsonElement type, int index) =>
        type.TryGetProperty("customicons", out var icons) && icons.TryGetProperty("ps5", out var ps5) && ps5.TryGetProperty("decoration", out var list)
        && list.ValueKind == JsonValueKind.Array && list.GetArrayLength() > index && list[index].ValueKind == JsonValueKind.String
            ? list[index].GetString() : null;

    /// <summary>
    /// Copies a picture GDI+ can draw as <paramref name="name"/> with its own extension; its file name, or null. Not an SVG,
    /// nor a WebP (GDI+ has no decoder for it: the whole theme would fail to load at the first trophy).
    /// </summary>
    static string? Copy(string? source, string folder, string name)
    {
        if (source == null || !File.Exists(source) || Path.GetExtension(source).ToLowerInvariant() is not (".png" or ".gif" or ".jpg" or ".jpeg" or ".bmp"))
            return null;
        string file = name + Path.GetExtension(source).ToLowerInvariant();
        File.Copy(source, Path.Combine(folder, file), overwrite: true);
        return file;
    }

    static void CopyBytes(byte[]? bytes, string target)
    {
        if (bytes != null)
            File.WriteAllBytes(target, bytes);
    }

    /// <summary>The notifier's install (its "resources" folder): from a picture of its own its settings name, else the usual place.</summary>
    static string? ResourcesFolder(JsonElement root, string localAppData)
    {
        if (root.TryGetProperty("customisation", out var all) && all.TryGetProperty("main", out var main) && main.TryGetProperty("customicons", out var icons)
            && icons.TryGetProperty("default", out var def) && String(def, "logo") is { } logo
            && Path.GetDirectoryName(Path.GetDirectoryName(logo)) is { } resources && File.Exists(Path.Combine(resources, "app.asar")))
            return resources;
        string programs = Path.Combine(localAppData, "Programs");
        return Directory.Exists(programs)
            ? Directory.EnumerateDirectories(programs, "steamachievementnotifier*").OrderDescending()
                .Select(d => Path.Combine(d, "resources")).FirstOrDefault(r => File.Exists(Path.Combine(r, "app.asar")))
            : null;
    }

    /// <summary><c>key: "text",</c> out of the notifier's language file (JavaScript); null when it is not there.</summary>
    internal static string? LangWord(byte[]? js, string key)
    {
        if (js == null)
            return null;
        var match = Regex.Match(System.Text.Encoding.UTF8.GetString(js), $@"(?<![\w$]){Regex.Escape(key)}\s*:\s*""((?:[^""\\]|\\.)*)""");
        if (!match.Success)
            return null;
        try
        {
            return JsonSerializer.Deserialize<string>($"\"{match.Groups[1].Value}\"");
        }
        catch (JsonException)
        {
            return match.Groups[1].Value;
        }
    }

    [GeneratedRegex(@"^[a-z_]+$")]
    private static partial Regex LangName();

    // ---- The theme as loaded, for the card ----

    public required Files Names { get; init; }
    public required Image Background { get; init; }
    /// <summary>Bronze, silver, gold (null where there is none).</summary>
    public required Image?[] Cups { get; init; }
    public Image? PlatinumIcon { get; init; }
    public required FontFamily Title { get; init; }
    public required FontFamily Text { get; init; }
    List<PrivateFontCollection> _fonts = [];

    /// <summary>The theme in <paramref name="folder"/>; null when it was never taken or a file of it is damaged.</summary>
    public static TrophyTheme? Load(string? folder = null)
    {
        folder ??= LookFolder();
        if (!Ready(folder))
            return null;
        var opened = new List<IDisposable>(); // let go when a later file fails: no picture left holding its file
        try
        {
            var names = JsonSerializer.Deserialize<Files>(File.ReadAllText(Path.Combine(folder, FilesName)));
            if (names == null || names.Cups.Length != 3)
                return null;
            Image? Picture(string? file)
            {
                if (file == null)
                    return null;
                var image = Image.FromFile(Path.Combine(folder, file));
                opened.Add(image);
                return image;
            }
            var fonts = new List<PrivateFontCollection>();
            // One collection each: a collection lists its families by name, not in the order they came
            FontFamily Family(string file, string fallback)
            {
                string path = Path.Combine(folder, file);
                if (File.Exists(path))
                {
                    var one = new PrivateFontCollection();
                    fonts.Add(one);
                    opened.Add(one);
                    one.AddFontFile(path);
                    if (one.Families.Length > 0)
                        return one.Families[0];
                }
                return new FontFamily(fallback);
            }
            return new TrophyTheme
            {
                Names = names,
                Background = Picture(names.Background)!,
                Cups = names.Cups.Select(Picture).ToArray(),
                PlatinumIcon = Picture(names.PlatinumIcon),
                Title = Family(TitleFont, "Segoe UI Light"),
                Text = Family(TextFont, "Segoe UI Light"),
                _fonts = fonts,
            };
        }
        // GDI+ says "not a picture" as an OutOfMemoryException or an ExternalException ("an object could not be created").
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or OutOfMemoryException or ArgumentException
                                       or System.Runtime.InteropServices.ExternalException)
        {
            foreach (var item in opened)
                item.Dispose();
            Engine.ObsLog.Info($"trophy theme: not loaded ({e.GetType().Name}: {e.Message})");
            return null;
        }
    }

    public void Dispose()
    {
        Background.Dispose();
        foreach (var cup in Cups)
            cup?.Dispose();
        PlatinumIcon?.Dispose();
        foreach (var fonts in _fonts)
            fonts.Dispose();
    }
}
