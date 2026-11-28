using System.Globalization;
using System.Text;
using Kairos.Engine.Filters;
using Microsoft.Win32;

namespace Kairos.Engine.Trophies;

/// <summary>A Steam game with achievements: its name, how many it has, its picture (Steam's header) when Steam has one.</summary>
public sealed record AchievementGame(uint AppId, string Name, int Count, string? Picture);

/// <summary>
/// The games the achievement manager lists: every game with achievements the signed-in Steam account played on this PC,
/// installed or not, read from Steam's own files without connecting to it.
/// </summary>
public static class AchievementGames
{
    /// <summary>
    /// The games whose schema Steam keeps (<c>appcache\stats</c>) and that <paramref name="account"/> has stats of, or
    /// played (its <c>localconfig.vdf</c>): the schemas are shared by every account on the PC. Newest played first.
    /// </summary>
    public static List<AchievementGame> Find(string steam, uint account)
    {
        string stats = Path.Combine(steam, "appcache", "stats");
        if (account == 0 || !Directory.Exists(stats))
            return [];
        string config = Path.Combine(steam, "userdata", account.ToString(CultureInfo.InvariantCulture), "config", "localconfig.vdf");
        Dictionary<uint, long> played;
        try
        {
            played = File.Exists(config) ? LastPlayed(File.ReadAllText(config)) : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            played = [];
        }
        const string prefix = "UserGameStatsSchema_";
        var found = new List<(uint App, string Id, AchievementSchema Schema)>();
        foreach (string file in Directory.EnumerateFiles(stats, prefix + "*.bin"))
        {
            string id = Path.GetFileNameWithoutExtension(file)[prefix.Length..];
            if (!uint.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out uint app))
                continue;
            if (!played.ContainsKey(app) && !File.Exists(Path.Combine(stats, $"UserGameStats_{account}_{app}.bin")))
                continue;
            if (AchievementSchema.Read(file) is { Achievements.Count: > 0 } schema)
                found.Add((app, id, schema));
        }
        // Named as Steam names them: a schema's own name is often the studio's code name ("Youka" for DARK SOULS: REMASTERED).
        var names = StoreNames(steam, found.Select(g => g.App).ToHashSet());
        var games = found.Select(g => (Game: new AchievementGame(g.App,
                names.GetValueOrDefault(g.App) ?? GameLibrary.SteamApp(g.App, steam)?.Name ?? (g.Schema.Name.Length > 0 ? g.Schema.Name : $"App {g.App}"),
                g.Schema.Achievements.Count, GameLibrary.SteamPicture(steam, g.Id)), Played: played.GetValueOrDefault(g.App)));
        return [.. games.OrderByDescending(g => g.Played).ThenBy(g => g.Game.Name, StringComparer.CurrentCultureIgnoreCase).Select(g => g.Game)];
    }

    /// <summary>
    /// The names Steam gives <paramref name="apps"/> (their common name in <c>appcache\appinfo.vdf</c>, formats 27 to 29,
    /// installed or not), read without loading the whole file: only the wanted apps' entries. Missing or unreadable: those
    /// read until then.
    /// </summary>
    internal static Dictionary<uint, string> StoreNames(string steam, IReadOnlySet<uint> apps)
    {
        var names = new Dictionary<uint, string>();
        string path = Path.Combine(steam, "appcache", "appinfo.vdf");
        if (apps.Count == 0 || !File.Exists(path))
            return names;
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var read = new BinaryReader(file, Encoding.UTF8);
            uint format = read.ReadUInt32();
            if (format is not (0x07564427 or 0x07564428 or 0x07564429))
                return names;
            read.ReadUInt32(); // the universe
            string[]? keys = null;
            if (format == 0x07564429)
            {
                // Format 29: the keys are numbers into a table at the end.
                long table = read.ReadInt64(), entries = file.Position;
                file.Position = table;
                uint count = read.ReadUInt32();
                if (count > 1_000_000)
                    return names; // not a key table: a damaged file
                keys = new string[count];
                for (int i = 0; i < keys.Length; i++)
                    keys[i] = CString(read);
                file.Position = entries;
            }
            int head = format == 0x07564427 ? 40 : 60; // its state, dates, token and checksum(s) before its values
            while (names.Count < apps.Count)
            {
                uint app = read.ReadUInt32();
                if (app == 0)
                    break;
                uint size = read.ReadUInt32();
                long next = file.Position + size;
                if (apps.Contains(app) && size > head)
                {
                    file.Position += head;
                    if (CommonName(read.ReadBytes((int)size - head), keys) is { Length: > 0 } name)
                        names[app] = name;
                }
                file.Position = next;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            // a file cut short or Steam writing it: the names read so far
        }
        return names;
    }

    static string CString(BinaryReader read)
    {
        var bytes = new List<byte>();
        for (byte b; (b = read.ReadByte()) != 0;)
            bytes.Add(b);
        return Encoding.UTF8.GetString([.. bytes]);
    }

    /// <summary>appinfo/common/name in one app's binary KeyValues (keys by number into <paramref name="keys"/>, or as text).</summary>
    static string? CommonName(byte[] kv, string[]? keys)
    {
        var path = new List<string>();
        int at = 0;
        string Text()
        {
            int end = Array.IndexOf(kv, (byte)0, at);
            string text = Encoding.UTF8.GetString(kv, at, end - at);
            at = end + 1;
            return text;
        }
        while (at < kv.Length)
        {
            byte type = kv[at++];
            if (type == 8)
            {
                if (path.Count == 0)
                    return null;
                path.RemoveAt(path.Count - 1);
                continue;
            }
            string key = keys != null ? keys[BitConverter.ToInt32(kv, (at += 4) - 4)] : Text();
            switch (type)
            {
                case 0:
                    path.Add(key);
                    break;
                case 1:
                    string value = Text();
                    if (key == "name" && path is ["appinfo", "common"])
                        return value;
                    break;
                case 2 or 3 or 4 or 6:
                    at += 4;
                    break;
                case 7 or 10:
                    at += 8;
                    break;
                default:
                    return null; // a kind of value not read here: stop rather than misread
            }
        }
        return null;
    }

    /// <summary>
    /// The account Steam says is signed in (<paramref name="active"/>; null: Steam's own record), else, Steam closed,
    /// the one whose settings Steam wrote last (0: none).
    /// </summary>
    public static uint SignedInAccount(string steam, uint? active = null)
    {
        active ??= Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam\ActiveProcess", "ActiveUser", 0) is int user ? (uint)user : 0;
        if (active != 0)
            return active.Value;
        string users = Path.Combine(steam, "userdata");
        if (!Directory.Exists(users))
            return 0;
        return Directory.EnumerateDirectories(users)
            .Select(folder => (Folder: folder, Config: Path.Combine(folder, "config", "localconfig.vdf")))
            .Where(u => File.Exists(u.Config) && uint.TryParse(Path.GetFileName(u.Folder), NumberStyles.None, CultureInfo.InvariantCulture, out _))
            .OrderByDescending(u => File.GetLastWriteTimeUtc(u.Config))
            .Select(u => uint.Parse(Path.GetFileName(u.Folder), CultureInfo.InvariantCulture))
            .FirstOrDefault();
    }

    /// <summary>
    /// When each app was last played (Unix seconds), from a <c>localconfig.vdf</c>'s text: every "LastPlayed" directly in
    /// an app's block under "apps". Read token by token: the blocks nest.
    /// </summary>
    internal static Dictionary<uint, long> LastPlayed(string vdf)
    {
        var played = new Dictionary<uint, long>();
        var path = new List<string>();
        string? key = null;
        for (int i = 0; i < vdf.Length;)
        {
            char c = vdf[i];
            if (c == '"')
            {
                var token = new StringBuilder();
                for (i++; i < vdf.Length && vdf[i] != '"'; i++)
                {
                    if (vdf[i] == '\\' && i + 1 < vdf.Length)
                        i++; // \" and \\ as they are
                    token.Append(vdf[i]);
                }
                i++;
                if (key == null)
                {
                    key = token.ToString();
                    continue;
                }
                if (key.Equals("LastPlayed", StringComparison.OrdinalIgnoreCase) && path.Count >= 2 && path[^2].Equals("apps", StringComparison.OrdinalIgnoreCase)
                    && uint.TryParse(path[^1], NumberStyles.None, CultureInfo.InvariantCulture, out uint app)
                    && long.TryParse(token.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out long when))
                    played[app] = when;
                key = null;
            }
            else if (c == '{')
            {
                path.Add(key ?? "");
                key = null;
                i++;
            }
            else if (c == '}')
            {
                if (path.Count > 0)
                    path.RemoveAt(path.Count - 1);
                key = null;
                i++;
            }
            else if (c == '/' && i + 1 < vdf.Length && vdf[i + 1] == '/')
                while (i < vdf.Length && vdf[i] != '\n')
                    i++;
            else
                i++;
        }
        return played;
    }
}
