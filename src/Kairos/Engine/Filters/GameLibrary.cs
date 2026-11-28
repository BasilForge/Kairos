using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Kairos.Engine.Filters;

/// <summary>An installed game: its name, install folder, the program that draws it and a picture (Steam's header), when known.</summary>
public sealed record InstalledGame(string Name, string Folder, string Exe, string? Picture);

/// <summary>
/// The games installed through Steam, GOG Galaxy and the Epic launcher, read from their own files and settings (nothing
/// is started or looked up online). Each game's program is the biggest one in its folder that is no helper, an Unreal
/// game's shipped program before that.
/// </summary>
public static partial class GameLibrary
{
    public static IReadOnlyList<InstalledGame> Find() =>
        [.. Steam().Concat(Gog()).Concat(Epic()).DistinctBy(g => g.Exe, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)];

    static IEnumerable<InstalledGame> Steam()
    {
        if (SteamFolder() is not { } steam)
            yield break;
        foreach (string library in SteamLibraries(steam))
        {
            string apps = Path.Combine(library, "steamapps");
            foreach (string manifest in Directory.EnumerateFiles(apps, "appmanifest_*.acf"))
            {
                var (id, name, dir) = Acf(File.ReadAllText(manifest));
                if (id == null || name == null || dir == null || SteamTools.Contains(id))
                    continue;
                string folder = Path.Combine(apps, "common", dir);
                if (Program(folder, name) is { } exe)
                    yield return new InstalledGame(name, folder, exe, SteamPicture(steam, id));
            }
        }
    }

    /// <summary>Steam's own folder, when it is installed.</summary>
    public static string? SteamFolder() =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) is string steam && steam.Length > 0 && Directory.Exists(steam)
            ? Path.GetFullPath(steam) : null;

    /// <summary>Steam's library folders that have a steamapps folder: its own, then those libraryfolders.vdf lists.</summary>
    static IEnumerable<string> SteamLibraries(string steam)
    {
        var libraries = new List<string> { steam };
        string vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        if (File.Exists(vdf))
            libraries.AddRange(VdfPaths(File.ReadAllText(vdf)));
        return libraries.Distinct(StringComparer.OrdinalIgnoreCase).Where(l => Directory.Exists(Path.Combine(l, "steamapps")));
    }

    /// <summary>A Steam app's name and install folder, from its manifest in whichever library holds it; null when none does.</summary>
    /// <param name="steam">Steam's folder (null: this PC's).</param>
    public static (string Name, string Folder)? SteamApp(uint id, string? steam = null)
    {
        steam ??= SteamFolder();
        if (steam == null)
            return null;
        foreach (string library in SteamLibraries(steam))
        {
            string manifest = Path.Combine(library, "steamapps", $"appmanifest_{id}.acf");
            if (File.Exists(manifest) && Acf(File.ReadAllText(manifest)) is { Name: { } name, Dir: { } dir })
                return (name, Path.Combine(library, "steamapps", "common", dir));
        }
        return null;
    }

    /// <summary>
    /// Steam's header picture for the installed Steam game whose folder holds <paramref name="program"/> (a process name,
    /// "r5apex_dx12": Apex Legends), as deep as <see cref="Program"/> looks; null when none does. Reads every game's folder.
    /// </summary>
    /// <param name="steam">Steam's folder (null: this PC's).</param>
    public static string? SteamPictureFor(string program, string? steam = null)
    {
        try
        {
            steam ??= SteamFolder();
            if (steam == null)
                return null;
            var deep = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true };
            foreach (string library in SteamLibraries(steam))
            {
                string apps = Path.Combine(library, "steamapps");
                foreach (string manifest in Directory.EnumerateFiles(apps, "appmanifest_*.acf"))
                    if (Acf(File.ReadAllText(manifest)) is { Id: { } id, Dir: { Length: > 0 } dir } && !SteamTools.Contains(id)
                        && Path.Combine(apps, "common", dir) is var folder && Directory.Exists(folder)
                        && Directory.EnumerateFiles(folder, program + ".exe", deep).Any())
                        return SteamPicture(steam, id);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
        }
        return null;
    }

    /// <summary>Steam's own runtimes and tools that land in steamapps\common like games.</summary>
    static readonly HashSet<string> SteamTools = ["228980", "1070560", "1391110", "1628350", "250820", "431960", "1493710", "2180100", "2805730", "961940"];

    /// <summary>The library folders listed in Steam's libraryfolders.vdf ("path" entries, backslashes doubled).</summary>
    internal static IEnumerable<string> VdfPaths(string vdf) =>
        VdfPath().Matches(vdf).Select(m => m.Groups[1].Value.Replace(@"\\", @"\"));

    /// <summary>An app manifest's id, name and folder under steamapps\common.</summary>
    internal static (string? Id, string? Name, string? Dir) Acf(string acf)
    {
        string? Field(string key) => Regex.Match(acf, "\"" + key + "\"\\s+\"([^\"]*)\"", RegexOptions.IgnoreCase) is { Success: true } m ? m.Groups[1].Value : null;
        return (Field("appid"), Field("name"), Field("installdir"));
    }

    [GeneratedRegex("\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex VdfPath();

    /// <summary>Steam's header picture for an app, wherever its library cache keeps it (the newer cache nests it a folder deeper).</summary>
    internal static string? SteamPicture(string steam, string id)
    {
        string folder = Path.Combine(steam, "appcache", "librarycache", id);
        if (File.Exists(folder + "_header.jpg"))
            return folder + "_header.jpg"; // the older cache: files beside each other
        if (!Directory.Exists(folder))
            return null;
        foreach (string name in new[] { "header.jpg", "library_header.jpg", "library_600x900.jpg" })
            if (Directory.EnumerateFiles(folder, name, SearchOption.AllDirectories).FirstOrDefault() is { } found)
                return found;
        return null;
    }

    static IEnumerable<InstalledGame> Gog()
    {
        using var games = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games");
        if (games == null)
            yield break;
        foreach (string id in games.GetSubKeyNames())
        {
            using var game = games.OpenSubKey(id);
            if (game?.GetValue("gameName") is string name && game.GetValue("path") is string folder && Directory.Exists(folder))
            {
                string? exe = game.GetValue("exe") as string;
                exe = exe != null && File.Exists(exe) ? exe : Program(folder, name);
                if (exe != null)
                    yield return new InstalledGame(name, folder, exe, null);
            }
        }
    }

    static IEnumerable<InstalledGame> Epic()
    {
        string manifests = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Epic", "EpicGamesLauncher", "Data", "Manifests");
        if (!Directory.Exists(manifests))
            yield break;
        foreach (string item in Directory.EnumerateFiles(manifests, "*.item"))
        {
            InstalledGame? game = null;
            try
            {
                using var json = JsonDocument.Parse(File.ReadAllText(item));
                var root = json.RootElement;
                string? name = root.TryGetProperty("DisplayName", out var n) ? n.GetString() : null;
                string? folder = root.TryGetProperty("InstallLocation", out var f) ? f.GetString() : null;
                string? launch = root.TryGetProperty("LaunchExecutable", out var l) ? l.GetString() : null;
                if (name != null && folder != null && Directory.Exists(folder))
                {
                    string? exe = Program(folder, name) ?? (launch != null ? Path.Combine(folder, launch) : null);
                    if (exe != null && File.Exists(exe))
                        game = new InstalledGame(name, folder, exe, null);
                }
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
            {
            }
            if (game != null)
                yield return game;
        }
    }

    /// <summary>Programs in a game's folder that are not the game: crash reporters, installers, launchers, runtimes, anti-cheats.</summary>
    static readonly Regex Helper = new(@"crash|unins|setup|redist|launcher|helper|report|vc_?redist|dxsetup|dotnet|ue4prereq|prereq|anticheat|battleye|beservice|start_protected|installer|cefprocess|webhelper|update", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// The program that draws a game in <paramref name="folder"/> (three folders deep at most): an Unreal game's shipped
    /// program first (its small starter at the top only starts it), then the biggest one named like the game or its
    /// folder (a mod tool can be bigger than Skyrim's SkyrimSE.exe), else the biggest program that is no helper.
    /// </summary>
    /// <param name="name">The game's name as its launcher shows it, when known.</param>
    public static string? Program(string folder, string? name = null)
    {
        try
        {
            var exes = new DirectoryInfo(folder).EnumerateFiles("*.exe", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true })
                .Where(f => !Helper.IsMatch(f.Name)).ToList();
            string[] names = [.. new[] { name, Path.GetFileName(folder.TrimEnd('\\')) }.Where(n => !string.IsNullOrEmpty(n)).Select(n => Plain(n!))];
            int Depth(FileInfo f) => Path.GetRelativePath(folder, f.FullName).Count(c => c == '\\');
            // Then the shallowest, the biggest of those: a game's own program sits at its top (Portal's small hl2.exe
            // over a bigger tool in bin\, an RPG Maker game's Game.exe over a translator three folders down)
            FileInfo? Best(IEnumerable<FileInfo> files) => files.OrderBy(Depth).ThenByDescending(f => f.Length).FirstOrDefault();
            int Named(FileInfo f) => names.Max(n => Alike(Plain(Path.GetFileNameWithoutExtension(f.Name)), n));
            return (exes.FirstOrDefault(f => f.Name.Contains("-Win64-Shipping", StringComparison.OrdinalIgnoreCase))
                    ?? Best(exes.Where(f => Named(f) == 2))
                    ?? Best(exes.Where(f => Named(f) == 1))
                    ?? Best(exes))?.FullName;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Letters and digits only, lower case ("The Witcher 3" is "thewitcher3").</summary>
    static string Plain(string text) => new([.. text.ToLowerInvariant().Where(char.IsLetterOrDigit)]);

    /// <summary>
    /// 2 when one name holds the other ("stardewvalley"), 1 when they only start alike for 4 letters or more ("skyrimse"
    /// and "skyrimspecialedition", but also "stardewmoddingapi"), 0 otherwise.
    /// </summary>
    static int Alike(string exe, string game) =>
        exe.Length < 3 || game.Length < 3 ? 0
        : game.Contains(exe) || exe.Contains(game) ? 2
        : exe.Zip(game).TakeWhile(p => p.First == p.Second).Count() >= 4 ? 1 : 0;
}
