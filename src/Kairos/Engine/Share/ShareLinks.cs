using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Kairos.Settings;

namespace Kairos.Engine.Share;

/// <summary>
/// A link made for a cut of a clip: the clip by <see cref="ShareLinks.KeyOf"/> (its path is never kept: a folder can carry a
/// name), the cut in seconds, the link, and when it stops working (UTC).
/// </summary>
public sealed record SharedLink(string ClipKey, double Start, double End, string Url, DateTime Expires);

/// <summary>
/// The links made from this PC, so a clip's live link is offered again when it opens: share-links.json in the local data
/// folder, never logged and never in a report. Only Streamable's guest links are kept (other sites' post addresses carry
/// the account).
/// </summary>
public static class ShareLinks
{
    /// <summary>Streamable keeps a guest's clip two days.</summary>
    public static readonly TimeSpan GuestLife = TimeSpan.FromDays(2);

    /// <summary>The newest this many are kept.</summary>
    public const int Kept = 200;

    public static string DefaultPath => Path.Combine(SettingsStore.LocalDataDir, "share-links.json");

    static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    /// <summary>A clip's key: the SHA-256 of its full path, any case (Windows paths are).</summary>
    public static string KeyOf(string clipPath) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(clipPath).ToUpperInvariant())));

    /// <summary>The live links in <paramref name="json"/>; an expired one, a link that is not Streamable's, or a broken file gives nothing.</summary>
    public static IReadOnlyList<SharedLink> Parse(string json, DateTime nowUtc)
    {
        List<SharedLink?>? links;
        try
        {
            links = JsonSerializer.Deserialize<List<SharedLink?>>(json, Options);
        }
        catch (JsonException)
        {
            return [];
        }
        return [.. (links ?? []).OfType<SharedLink>().Where(l => l.ClipKey is { Length: 64 } && l.Expires > nowUtc
            && PublishRecipe.PostAddress(SharePlatform.Streamable, l.Url) != null)];
    }

    public static string Format(IEnumerable<SharedLink> links) => JsonSerializer.Serialize(links, Options);

    /// <summary>The newest live link made for the clip, or null.</summary>
    public static SharedLink? Latest(IReadOnlyList<SharedLink> links, string clipKey, DateTime nowUtc) =>
        links.Where(l => l.ClipKey == clipKey && l.Expires > nowUtc).MaxBy(l => l.Expires);

    /// <summary>The newest first; it replaces a link of the same clip and cut, and the oldest beyond <see cref="Kept"/> go.</summary>
    public static IReadOnlyList<SharedLink> Add(IReadOnlyList<SharedLink> links, SharedLink link) =>
        [link, .. links.Where(l => !(l.ClipKey == link.ClipKey && Math.Abs(l.Start - link.Start) < 0.05 && Math.Abs(l.End - link.End) < 0.05)).Take(Kept - 1)];
}
