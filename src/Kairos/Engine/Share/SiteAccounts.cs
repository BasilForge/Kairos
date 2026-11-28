namespace Kairos.Engine.Share;

/// <summary>A cookie saved in Kairos's site browser (only what deciding sign-ins needs).</summary>
public sealed record SiteCookie(string Name, string Domain, string Value);

/// <summary>
/// The sites Kairos posts to as accounts: which cookie a signed-in session keeps, which addresses are the site's own
/// (to sign out of one site and leave the others), and where to sign in.
/// </summary>
public static partial class SiteAccounts
{
    public static readonly IReadOnlyList<SharePlatform> Sites = [SharePlatform.X, SharePlatform.TikTok, SharePlatform.Instagram, SharePlatform.YouTube];

    /// <summary>The sites a post everywhere goes to (YouTube is posted on its own).</summary>
    public static readonly IReadOnlyList<SharePlatform> Everywhere = [SharePlatform.X, SharePlatform.TikTok, SharePlatform.Instagram];

    /// <summary>The last sign-in check, one "Site=1|0" line per site (kept so the next look shows it at once).</summary>
    public static string FormatKnown(IReadOnlyDictionary<SharePlatform, bool> state) =>
        string.Join("\n", Sites.Select(p => $"{p}={(state.TryGetValue(p, out bool on) && on ? 1 : 0)}"));

    /// <summary>Reads <see cref="FormatKnown"/>; null when no site is in it (a site missing from it is signed out).</summary>
    public static IReadOnlyDictionary<SharePlatform, bool>? ParseKnown(string text)
    {
        var found = new Dictionary<SharePlatform, bool>();
        foreach (string line in text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = line.IndexOf('=');
            if (eq > 0 && Enum.TryParse(line[..eq], out SharePlatform site) && Sites.Contains(site))
                found[site] = line[(eq + 1)..] == "1";
        }
        return found.Count == 0 ? null : Sites.ToDictionary(p => p, p => found.TryGetValue(p, out bool on) && on);
    }

    /// <summary>The site's domains: its cookies are on these or their subdomains.</summary>
    public static IReadOnlyList<string> Domains(SharePlatform platform) => platform switch
    {
        SharePlatform.X => ["x.com", "twitter.com"],
        SharePlatform.TikTok => ["tiktok.com"],
        SharePlatform.Instagram => ["instagram.com"],
        SharePlatform.Streamable => ["streamable.com"],
        // A YouTube account is a Google account: its sign-in lives on youtube.com (Google's own cookies go after it, as for
        // every site); youtu.be is where a new video's link points.
        SharePlatform.YouTube => ["youtube.com", "youtu.be"],
        _ => [],
    };

    /// <summary>Pages whose stored data (beyond cookies) goes with the sign-in.</summary>
    public static IReadOnlyList<string> Origins(SharePlatform platform) => platform switch
    {
        SharePlatform.X => ["https://x.com", "https://twitter.com"],
        SharePlatform.TikTok => ["https://www.tiktok.com", "https://tiktok.com"],
        SharePlatform.Instagram => ["https://www.instagram.com", "https://instagram.com"],
        SharePlatform.YouTube => ["https://www.youtube.com", "https://studio.youtube.com", "https://m.youtube.com"],
        _ => [],
    };

    /// <summary>TikTok's opens on its QR code, scanned with its app: no password typed here and no list of ways to pick from first.</summary>
    public static string SignInUrl(SharePlatform platform) => platform switch
    {
        SharePlatform.X => "https://x.com/i/flow/login",
        SharePlatform.TikTok => "https://www.tiktok.com/login/qrcode",
        SharePlatform.Instagram => "https://www.instagram.com/accounts/login/",
        // Google's sign-in for YouTube, back on YouTube once done (the user signs in; Kairos never sees the password).
        SharePlatform.YouTube => "https://accounts.google.com/ServiceLogin?service=youtube&continue=" +
                                 Uri.EscapeDataString("https://www.youtube.com/signin?action_handle_signin=true&next=/"),
        _ => throw new ArgumentOutOfRangeException(nameof(platform)),
    };

    /// <summary>The cookie each site keeps while signed in (gone or emptied once signed out).</summary>
    static string SessionCookie(SharePlatform platform) => platform switch
    {
        SharePlatform.X => "auth_token",
        SharePlatform.YouTube => "LOGIN_INFO",
        _ => "sessionid",
    };

    /// <summary>The cookie domain is the site's (".x.com", "api.x.com"), not a lookalike ("max.com").</summary>
    public static bool Owns(SharePlatform platform, string cookieDomain) => OnAny(cookieDomain, Domains(platform));

    /// <summary>
    /// The sign-in services the sites offer ("Continue with Google", Apple, Facebook, LINE, Kakao; Google's sign-in also
    /// sets youtube.com). Left signed in, anyone at this PC could sign in to a site again with one click.
    /// </summary>
    static readonly string[] SignInServices = ["google.com", "youtube.com", "apple.com", "facebook.com", "line.me", "kakao.com"];

    /// <summary>The sign-in services' pages whose stored data goes with their cookies.</summary>
    public static readonly IReadOnlyList<string> SignInOrigins = ["https://accounts.google.com", "https://www.google.com", "https://accounts.youtube.com",
        "https://appleid.apple.com", "https://www.facebook.com", "https://m.facebook.com", "https://access.line.me", "https://accounts.kakao.com"];

    /// <summary>A sign-in service's cookie, Google's country sites too (google.com.au, google.co.uk); never a lookalike.</summary>
    public static bool IsSignInService(string cookieDomain) =>
        OnAny(cookieDomain, SignInServices) || GoogleCountry().IsMatch(cookieDomain.TrimStart('.').ToLowerInvariant());

    [System.Text.RegularExpressions.GeneratedRegex(@"^(.+\.)?google\.(com?\.)?[a-z]{2}$")]
    private static partial System.Text.RegularExpressions.Regex GoogleCountry();

    /// <summary>
    /// Signing out of <paramref name="platform"/> deletes this cookie: the site's own, or a sign-in service's (the other
    /// sites keep theirs: youtube.com is YouTube's own sign-in, not only a sign-in service).
    /// </summary>
    public static bool SignOutRemoves(SharePlatform platform, string cookieDomain) =>
        Owns(platform, cookieDomain) || (IsSignInService(cookieDomain) && !Sites.Any(p => p != platform && Owns(p, cookieDomain)));

    /// <summary>
    /// After a sign-in, a sign-in service's cookie is forgotten unless it is a signed-in site's own (YouTube's youtube.com):
    /// one left by "Continue with Google" on another site goes, so YouTube is never signed in by the way.
    /// </summary>
    public static bool Forgets(string cookieDomain, IEnumerable<SharePlatform> signedIn) =>
        IsSignInService(cookieDomain) && !signedIn.Any(p => Owns(p, cookieDomain));

    static bool OnAny(string cookieDomain, IEnumerable<string> domains)
    {
        string host = cookieDomain.TrimStart('.').ToLowerInvariant();
        return domains.Any(d => host == d || host.EndsWith("." + d, StringComparison.Ordinal));
    }

    public static bool IsSignedIn(SharePlatform platform, IEnumerable<SiteCookie> cookies) => Session(platform, cookies) != null;

    /// <summary>The site's session cookie's value, null when signed out. A new value is a new sign-in.</summary>
    public static string? Session(SharePlatform platform, IEnumerable<SiteCookie> cookies) =>
        cookies.FirstOrDefault(c => c.Name == SessionCookie(platform) && c.Value.Length > 0 && Owns(platform, c.Domain))?.Value;
}

/// <summary>
/// When the sign-in window is done, asked at each look: the session cookie appeared or changed, or a kept one stayed while
/// the site's own page (no sign-in page, no security check) showed two looks in a row. A check passed with the session
/// still valid (challenge, checkpoint, two_step) leaves its value as it was.
/// </summary>
public sealed class SignInWatch(string? before)
{
    int _onSite;

    /// <param name="session">The session cookie's value now (<see cref="SiteAccounts.Session"/>).</param>
    /// <param name="sitePage">The site's own address shows, and no sign-in page or security check.</param>
    public bool SignedIn(string? session, bool sitePage)
    {
        _onSite = session != null && sitePage ? _onSite + 1 : 0;
        return session != null && (session != before || _onSite >= 2);
    }
}
