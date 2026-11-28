using System.Text.Json;
using Kairos.Engine.Share;
using Microsoft.Web.WebView2.Core;

namespace Kairos.Ui;

/// <summary>Reads and removes the site sign-ins kept in a WebView2 profile.</summary>
public static class SiteSessions
{
    static async Task<List<CoreWebView2Cookie>> AllCookies(CoreWebView2 core) =>
        // No address: every cookie in the profile.
        await core.CookieManager.GetCookiesAsync(null);

    public static async Task<IReadOnlyDictionary<SharePlatform, bool>> SignedIn(CoreWebView2 core)
    {
        var cookies = (await AllCookies(core)).Select(c => new SiteCookie(c.Name, c.Domain, c.Value)).ToList();
        return SiteAccounts.Sites.ToDictionary(p => p, p => SiteAccounts.IsSignedIn(p, cookies));
    }

    /// <summary>
    /// Signs out of one site: its cookies, the data its pages stored and any sign-in service's cookies go; the other sites
    /// stay signed in.
    /// </summary>
    public static Task SignOut(CoreWebView2 core, SharePlatform platform) =>
        Remove(core, domain => SiteAccounts.SignOutRemoves(platform, domain), SiteAccounts.Origins(platform));

    /// <summary>
    /// Once a site is signed in, the sign-in service used for it ("Continue with Google", Apple, Facebook...) is forgotten:
    /// its cookies and stored data go, the sites' own sign-ins stay. Left signed in, anyone at this PC could sign in to a
    /// site again with one click.
    /// </summary>
    public static async Task ForgetSignInServices(CoreWebView2 core)
    {
        try
        {
            var cookies = (await AllCookies(core)).Select(c => new SiteCookie(c.Name, c.Domain, c.Value)).ToList();
            var signedIn = SiteAccounts.Sites.Where(p => SiteAccounts.IsSignedIn(p, cookies)).ToList();
            await Remove(core, domain => SiteAccounts.Forgets(domain, signedIn), SiteAccounts.SignInOrigins);
        }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // A browser closing under it: the next look at the Accounts page does it.
        }
    }

    /// <summary>Deletes the cookies whose domain <paramref name="goes"/> picks, and the data stored for <paramref name="origins"/>.</summary>
    static async Task Remove(CoreWebView2 core, Func<string, bool> goes, IEnumerable<string> origins)
    {
        foreach (var cookie in await AllCookies(core))
        {
            if (goes(cookie.Domain))
                core.CookieManager.DeleteCookie(cookie);
        }
        foreach (string origin in origins)
            await core.CallDevToolsProtocolMethodAsync("Storage.clearDataForOrigin",
                JsonSerializer.Serialize(new { origin, storageTypes = "all" }));
    }
}
