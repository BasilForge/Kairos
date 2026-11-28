using System.Collections.Concurrent;
using System.Net.Http;
using System.Text.Json;

namespace Kairos.Engine.Filters;

/// <summary>
/// A shot from inside a Steam game, from its store page (Steam's own servers, no account), for a game Kairos has no
/// picture of yet: fetched once and kept in Kairos's local folder. Only the game's Steam id is sent.
/// </summary>
public static class SteamStore
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    /// <summary>The ids that could not be fetched this run (offline): not asked again until Kairos starts again.</summary>
    static readonly ConcurrentDictionary<string, bool> Failed = new();

    /// <summary>The kept shot of game <paramref name="appId"/> in <paramref name="folder"/>, fetched first when there is none; null: none to be had.</summary>
    /// <param name="get">Tests: what an address gives (null: nothing).</param>
    public static string? Shot(string appId, string folder, Func<string, byte[]?>? get = null)
    {
        if (appId.Length == 0 || !appId.All(char.IsAsciiDigit))
            return null;
        string path = Path.Combine(folder, appId + ".jpg");
        if (File.Exists(path))
            return path;
        if (get == null && Failed.ContainsKey(appId))
            return null;
        get ??= Download;
        string? picture = null;
        try
        {
            if (get($"https://store.steampowered.com/api/appdetails?appids={appId}&filters=screenshots") is { } details
                && ScreenshotUrl(System.Text.Encoding.UTF8.GetString(details), appId) is { } url
                && get(url) is { Length: > 3 } bytes && IsPicture(bytes))
            {
                Directory.CreateDirectory(folder);
                string part = path + ".part";
                File.WriteAllBytes(part, bytes);
                File.Move(part, path, overwrite: true);
                picture = path;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        if (picture == null)
            Failed[appId] = true;
        return picture;
    }

    /// <summary>The store's first shot of the game (its full size), from its details; only one on Steam's own servers over https.</summary>
    public static string? ScreenshotUrl(string json, string appId)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty(appId, out var app) || !app.TryGetProperty("success", out var ok) || ok.ValueKind != JsonValueKind.True
                || !app.TryGetProperty("data", out var data) || !data.TryGetProperty("screenshots", out var shots) || shots.ValueKind != JsonValueKind.Array)
                return null;
            foreach (var shot in shots.EnumerateArray())
                if (shot.TryGetProperty("path_full", out var full) && full.GetString() is { } url
                    && Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
                    && (uri.Host.EndsWith(".steamstatic.com", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith(".steampowered.com", StringComparison.OrdinalIgnoreCase)))
                    return url;
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>A JPEG or PNG (a page Steam sends while busy is not kept as a picture).</summary>
    static bool IsPicture(byte[] bytes) =>
        (bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF) || (bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47);

    static byte[]? Download(string url)
    {
        try
        {
            using var response = Http.GetAsync(url).GetAwaiter().GetResult();
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > 10_000_000)
                return null;
            return response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException)
        {
            return null;
        }
    }
}
