using System.Text.Json;
using System.Text.Json.Serialization;

namespace Kairos.Engine.Trophies;

/// <summary>A trophy's tier, as a PlayStation names them: by how few players have the achievement, platinum for the last one.</summary>
public enum TrophyTier { Bronze, Silver, Gold, Platinum }

/// <summary>
/// One line the trophy helper writes (JSON, one per line): ready (how many the game has and the user has), an unlock
/// (its name, description, share of players, icon), or what went wrong.
/// </summary>
public sealed record TrophyLine
{
    public string? Error { get; init; }
    public int Total { get; init; }
    public int Have { get; init; }
    /// <summary>An unlock: the game's own key for the achievement.</summary>
    public string? Api { get; init; }
    public string? Name { get; init; }
    public string? Description { get; init; }
    /// <summary>The share of players who have it, 0..100; negative when Steam did not say.</summary>
    public float Percent { get; init; } = -1;
    public int IconWidth { get; init; }
    public int IconHeight { get; init; }
    /// <summary>The icon's RGBA pixels, base 64 (none while Steam had not fetched it).</summary>
    public string? Icon { get; init; }

    public bool IsUnlock => Api != null;

    /// <summary>The helpers' lines: camel case, nulls left out (the achievement helper's too).</summary>
    internal static readonly JsonSerializerOptions Options = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public string ToJson() => JsonSerializer.Serialize(this, Options);

    /// <summary>A line read back; null for anything else the helper's output may hold.</summary>
    public static TrophyLine? Parse(string? line) => ReadJson<TrophyLine>(line);

    /// <summary>One of the helpers' lines as <typeparamref name="T"/>; null for anything else their output may hold.</summary>
    internal static T? ReadJson<T>(string? line) where T : class
    {
        if (string.IsNullOrWhiteSpace(line) || line[0] != '{')
            return null;
        try
        {
            return JsonSerializer.Deserialize<T>(line, Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

public static class TrophyRules
{
    /// <summary>Gold under this share of players (a common "rare" threshold, as in Steam Achievement Notifier).</summary>
    public const float Rare = 10;
    /// <summary>Silver under this share.</summary>
    public const float SemiRare = 25;

    /// <summary>The tier an unlock earns: gold for the rarest, silver for the rare, bronze otherwise (and when Steam gave no share).</summary>
    public static TrophyTier Tier(float percent) =>
        percent < 0 ? TrophyTier.Bronze : percent < Rare ? TrophyTier.Gold : percent < SemiRare ? TrophyTier.Silver : TrophyTier.Bronze;

    /// <summary>The unlock was the game's last one: a platinum follows it.</summary>
    public static bool Platinum(TrophyLine unlock) => unlock.IsUnlock && unlock.Total > 1 && unlock.Have >= unlock.Total;

    /// <summary>
    /// A trophy's clip: the quick clip when it is on (seconds 0: its own length), else the replay's last quick-clip seconds
    /// (off, no quick clip runs: asked for, it said "instant replay is off" over the game).
    /// </summary>
    public static (bool Quick, int Seconds) ClipOf(Settings.ReplaySettings replay) =>
        replay.QuickEnabled ? (true, 0) : (false, replay.QuickSeconds);
}
