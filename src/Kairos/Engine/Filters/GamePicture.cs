namespace Kairos.Engine.Filters;

/// <summary>Where the picture the looks are shown on came from.</summary>
public enum PictureFrom { Clip, Store, Steam, Art, None }

/// <summary>
/// A picture from inside a game: the newest clip or screenshot Kairos saved of it (its folder is the game's name), else
/// the Steam store's shot from inside it (<see cref="SteamStore"/>), else the newest screenshot the user took of it in
/// Steam, else the game's art in Steam's library. Only ones from before its filters first went in: later ones already
/// carry a look.
/// </summary>
public static class GamePicture
{
    static readonly string[] Pictures = [".png", ".jpg", ".jpeg"];
    static readonly string[] Videos = [".mp4", ".mkv", ".mov"];

    public static bool IsVideo(string path) => Videos.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <param name="exe">The game's program.</param>
    /// <param name="label">Its name as listed.</param>
    /// <param name="clipsFolder">Kairos's clips folder.</param>
    /// <param name="steam">Steam's folder (null: not installed).</param>
    /// <param name="before">When the filters first went in (UTC), or null.</param>
    /// <param name="art">The game's picture already known (Steam's header), the last resort.</param>
    /// <param name="store">The store's shot of a Steam game by its id, kept on this PC (null: none, or not asked).</param>
    public static (string? Path, PictureFrom From) Find(string exe, string label, string clipsFolder, string? steam, DateTime? before, string? art,
        Func<string, string?>? store = null)
    {
        bool Fits(FileInfo f) => before is not { } b || f.LastWriteTimeUtc < b;

        var clips = ClipFolders(exe, label, clipsFolder).SelectMany(folder => Files(folder, 2)).Where(Fits).ToList();
        if ((clips.Where(f => Pictures.Contains(f.Extension, StringComparer.OrdinalIgnoreCase)).MaxBy(f => f.LastWriteTimeUtc)
             ?? clips.Where(f => IsVideo(f.FullName)).MaxBy(f => f.LastWriteTimeUtc)) is { } clip)
            return (clip.FullName, PictureFrom.Clip);

        if (steam != null && SteamId(exe) is { } id)
        {
            if (store?.Invoke(id) is { } fromStore)
                return (fromStore, PictureFrom.Store);
            string users = Path.Combine(steam, "userdata");
            if (Directory.Exists(users)
                && Directory.EnumerateDirectories(users).Select(u => Path.Combine(u, "760", "remote", id, "screenshots")).Where(Directory.Exists)
                    .SelectMany(folder => Files(folder, 0)).Where(f => Pictures.Contains(f.Extension, StringComparer.OrdinalIgnoreCase) && Fits(f))
                    .MaxBy(f => f.LastWriteTimeUtc) is { } shot)
                return (shot.FullName, PictureFrom.Steam);
            string cache = Path.Combine(steam, "appcache", "librarycache");
            if (File.Exists(Path.Combine(cache, id + "_library_hero.jpg")))
                return (Path.Combine(cache, id + "_library_hero.jpg"), PictureFrom.Art);
            if (Directory.Exists(Path.Combine(cache, id))
                && Directory.EnumerateFiles(Path.Combine(cache, id), "library_hero.jpg", SearchOption.AllDirectories).FirstOrDefault() is { } hero)
                return (hero, PictureFrom.Art);
        }
        return art != null && File.Exists(art) ? (art, PictureFrom.Art) : (null, PictureFrom.None);
    }

    /// <summary>The folders Kairos saves a game's clips in: named as the game is listed, or as its program names it.</summary>
    static IEnumerable<string> ClipFolders(string exe, string label, string clipsFolder)
    {
        string? product = null;
        try
        {
            product = System.Diagnostics.FileVersionInfo.GetVersionInfo(exe).ProductName;
        }
        catch (Exception e) when (e is IOException or ArgumentException)
        {
        }
        return new[] { ClipOrganizer.Sanitize(label), ClipOrganizer.AppFolderName(Path.GetFileNameWithoutExtension(exe), product, null) }
            .Where(name => name.Length > 0 && name != ClipOrganizer.Desktop).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(name => Path.Combine(clipsFolder, name)).Where(Directory.Exists);
    }

    static IEnumerable<FileInfo> Files(string folder, int depth)
    {
        try
        {
            return [.. new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = depth > 0, MaxRecursionDepth = depth, IgnoreInaccessible = true })];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>The Steam app id of a game installed in a Steam library (its manifest names the game's folder), or null.</summary>
    internal static string? SteamId(string exe)
    {
        string full = Path.GetFullPath(exe);
        int at = full.IndexOf(@"\steamapps\common\", StringComparison.OrdinalIgnoreCase);
        if (at < 0)
            return null;
        string apps = full[..(at + @"\steamapps".Length)];
        string dir = full[(at + @"\steamapps\common\".Length)..].Split('\\')[0];
        try
        {
            foreach (string manifest in Directory.EnumerateFiles(apps, "appmanifest_*.acf"))
                if (GameLibrary.Acf(File.ReadAllText(manifest)) is { Id: { } id, Dir: { } d } && d.Equals(dir, StringComparison.OrdinalIgnoreCase))
                    return id;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        return null;
    }
}
