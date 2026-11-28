using System.Globalization;
using System.Text;

namespace Kairos.Engine.Trophies;

/// <summary>A stat in a game's schema: integer or float, its starting value, and whether Steam lets it go down.</summary>
public sealed record SchemaStat(string Name, bool IsFloat, double Default, bool IncrementOnly, bool Protected);

/// <summary>
/// An achievement in a game's schema: hidden, protected (Steam keeps it on its servers), and the stat that unlocks it
/// at <see cref="Unlocks"/> (null when no stat does).
/// </summary>
public sealed record SchemaAchievement(string Api, bool Hidden, bool Protected, string? Stat, double Unlocks);

/// <summary>
/// A game's achievements and stats as Steam keeps them for it in <c>appcache\stats\UserGameStatsSchema_&lt;appid&gt;.bin</c>
/// (binary KeyValues, read as Steam Achievement Manager reads them): what the API does not say, read without connecting.
/// </summary>
public sealed record AchievementSchema(uint AppId, string Name, IReadOnlyList<SchemaAchievement> Achievements, IReadOnlyDictionary<string, SchemaStat> Stats)
{
    public static string File(string steam, uint appId) => Path.Combine(steam, "appcache", "stats", $"UserGameStatsSchema_{appId}.bin");

    /// <summary>The schema in <paramref name="file"/>; null when it is missing, cut short or not a schema.</summary>
    public static AchievementSchema? Read(string file)
    {
        byte[] bytes;
        try
        {
            bytes = System.IO.File.ReadAllBytes(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        int at = 0;
        if (Parse(bytes, ref at, 0) is not [(var id, Node app), ..] || !uint.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out uint appId))
            return null;
        var achievements = new List<SchemaAchievement>();
        var stats = new Dictionary<string, SchemaStat>(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, value) in app.Child("stats") ?? [])
        {
            if (value is not Node stat)
                continue;
            int type = (int)(stat.Number("type_int") ?? TypeOf(stat.Get("type")));
            if (type is 4 or 5)
            {
                foreach (var (_, entry) in stat.Child("bits") ?? [])
                    if (entry is Node bit && bit.Text("name") is { Length: > 0 } api)
                        achievements.Add(Achievement(api, bit));
            }
            else if (type is 1 or 2 or 3 && stat.Text("name") is { Length: > 0 } name)
                // An average rate (3) changes only through its own call: never written, as if protected
                stats[name] = new SchemaStat(name, type != 1, stat.Number("default") ?? 0, stat.Number("incrementonly") > 0, type == 3 || Protects(stat));
        }
        return new AchievementSchema(appId, app.Text("gamename") ?? "", achievements, stats);
    }

    static SchemaAchievement Achievement(string api, Node bit)
    {
        string? stat = null;
        double unlocks = 0;
        if (bit.Child("progress") is { } progress && progress.Child("value") is { } value
            && string.Equals(value.Text("operation"), "statvalue", StringComparison.OrdinalIgnoreCase)
            && value.Text("operand1") is { Length: > 0 } operand && progress.Number("max_val") is > 0 and var max)
            (stat, unlocks) = (operand, max);
        return new SchemaAchievement(api, bit.Child("display")?.Number("hidden") > 0, Protects(bit), stat, unlocks);
    }

    /// <summary>Steam keeps it on its servers (Steam Achievement Manager's reading of permission).</summary>
    static bool Protects(Node node) => ((int)(node.Number("permission") ?? 0) & 3) != 0;

    static double TypeOf(object? type) => type switch
    {
        double number => number,
        string text => text.ToUpperInvariant() switch
        {
            "INT" => 1, "FLOAT" => 2, "AVGRATE" => 3, "ACHIEVEMENTS" => 4, "GROUPACHIEVEMENTS" => 5,
            _ => double.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out double n) ? n : 0,
        },
        _ => 0,
    };

    /// <summary>
    /// The achievement has a stat Steam will not set back (it only goes up, or Steam keeps it): locked, the game may
    /// give it back.
    /// </summary>
    public bool Keeps(string api) => Achievements.FirstOrDefault(a => a.Api == api) is { Stat: { } stat } && !Writable(stat);

    bool Writable(string stat) => Stats.TryGetValue(stat, out var s) && !s.IncrementOnly && !s.Protected;

    /// <summary>
    /// The stats to set back when <paramref name="locking"/> are locked, or Steam would unlock them again from their
    /// stat: each just below the lowest locked one's value, at the highest value of an achievement on it that stays
    /// unlocked, else at the stat's start. A stat already below is left, and so is one Steam will not set back.
    /// </summary>
    /// <param name="unlockedAfter">An achievement is still unlocked after this change.</param>
    /// <param name="current">A stat's value now (null: Steam does not know it).</param>
    public IReadOnlyList<(string Stat, double Value)> Resets(IReadOnlyCollection<string> locking, Func<string, bool> unlockedAfter, Func<string, double?> current)
    {
        var resets = new List<(string, double)>();
        foreach (var group in Achievements.Where(a => a.Stat != null && locking.Contains(a.Api)).GroupBy(a => a.Stat!, StringComparer.OrdinalIgnoreCase))
        {
            if (!Writable(group.Key) || current(Stats[group.Key].Name) is not double now)
                continue;
            double lowest = group.Min(a => a.Unlocks);
            if (now < lowest)
                continue;
            var kept = Achievements.Where(a => string.Equals(a.Stat, group.Key, StringComparison.OrdinalIgnoreCase) && a.Unlocks < lowest
                && !locking.Contains(a.Api) && unlockedAfter(a.Api)).Select(a => a.Unlocks).ToList();
            resets.Add((Stats[group.Key].Name, kept.Count > 0 ? kept.Max() : Stats[group.Key].Default));
        }
        return resets;
    }

    /// <summary>A node's entries: a string, a number (every kind read as double) or a child node.</summary>
    sealed class Node : List<(string Key, object Value)>
    {
        public object? Get(string key)
        {
            foreach (var (k, v) in this)
                if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase))
                    return v;
            return null;
        }

        public Node? Child(string key) => Get(key) as Node;

        public string? Text(string key) => Get(key) switch
        {
            string text => text,
            double number => number.ToString(CultureInfo.InvariantCulture),
            _ => null,
        };

        public double? Number(string key) => Get(key) switch
        {
            double number => number,
            string text when double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) => n,
            _ => null,
        };
    }

    /// <summary>
    /// The entries from <paramref name="at"/> to their end mark (the file's last ones may end with the file); null when
    /// cut short or of a type Steam's files never hold.
    /// </summary>
    static Node? Parse(byte[] b, ref int at, int depth)
    {
        var node = new Node();
        while (true)
        {
            if (at >= b.Length)
                return depth == 0 && node.Count > 0 ? node : null;
            byte type = b[at++];
            if (type is 8 or 11)
                return node;
            if (Zero(b, ref at) is not { } key)
                return null;
            object? value = type switch
            {
                0 => depth < 32 ? Parse(b, ref at, depth + 1) : null,
                1 => Zero(b, ref at),
                2 => Fixed(b, ref at, 4) is int i ? BitConverter.ToInt32(b, i) : null,
                3 => Fixed(b, ref at, 4) is int f ? BitConverter.ToSingle(b, f) : null,
                7 => Fixed(b, ref at, 8) is int u ? BitConverter.ToUInt64(b, u) : null,
                10 => Fixed(b, ref at, 8) is int l ? BitConverter.ToInt64(b, l) : null,
                _ => null,
            };
            if (value == null)
                return null;
            node.Add((key, value is string or Node ? value : Convert.ToDouble(value, CultureInfo.InvariantCulture)));
        }
    }

    /// <summary>A zero-ended UTF-8 string; null when the data ends first.</summary>
    static string? Zero(byte[] b, ref int at)
    {
        int end = Array.IndexOf(b, (byte)0, at);
        if (end < 0)
            return null;
        string text = Encoding.UTF8.GetString(b, at, end - at);
        at = end + 1;
        return text;
    }

    /// <summary>Where <paramref name="size"/> bytes start, moving past them; null when the data ends first.</summary>
    static int? Fixed(byte[] b, ref int at, int size)
    {
        if (at + size > b.Length)
            return null;
        at += size;
        return at - size;
    }
}
