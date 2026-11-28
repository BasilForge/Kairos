using Kairos.Engine.Share;

namespace Kairos.Tests;

/// <summary>Which saved cookies mean "signed in" to X, TikTok or Instagram, and which belong to each site.</summary>
public static class SiteAccountsTests
{
    [Test]
    public static void A_site_counts_as_signed_in_only_with_its_own_session_cookie()
    {
        var cookies = new[]
        {
            new SiteCookie("auth_token", ".x.com", "abc"),
            new SiteCookie("guest_id", ".x.com", "v1"),
            new SiteCookie("sessionid", ".instagram.com", "123"),
            new SiteCookie("sessionid", ".example.com", "zzz"),
        };
        Assert.True(SiteAccounts.IsSignedIn(SharePlatform.X, cookies), "X");
        Assert.True(SiteAccounts.IsSignedIn(SharePlatform.Instagram, cookies), "Instagram");
        Assert.True(!SiteAccounts.IsSignedIn(SharePlatform.TikTok, cookies), "TikTok: another site's sessionid does not count");
        Assert.True(SiteAccounts.IsSignedIn(SharePlatform.TikTok, [new SiteCookie("sessionid", ".tiktok.com", "s")]), "TikTok");
        Assert.True(!SiteAccounts.IsSignedIn(SharePlatform.X, [new SiteCookie("auth_token", ".x.com", "")]), "an emptied cookie is signed out");
    }

    [Test]
    public static void Sign_in_services_include_googles_country_sites_and_not_the_sites_themselves()
    {
        foreach (string domain in new[] { ".google.com", "accounts.google.com.au", ".google.co.uk", ".google.de", ".youtube.com", "appleid.apple.com", ".facebook.com" })
            Assert.True(SiteAccounts.IsSignInService(domain), domain + " is a sign-in service");
        foreach (string domain in new[] { ".x.com", "google.example.com", "notgoogle.com", ".instagram.com", ".tiktok.com", "google.com.evil.net" })
            Assert.True(!SiteAccounts.IsSignInService(domain), domain + " is not one");
        Assert.True(SiteAccounts.SignOutRemoves(SharePlatform.X, ".google.co.uk"), "signing out of a site forgets Google's country site too");
        Assert.True(SiteAccounts.SignInOrigins.All(o => new Uri(o).Scheme == "https" && SiteAccounts.IsSignInService(new Uri(o).Host)),
            "the stored data cleared is the services' own");
    }

    /// <summary>Signing in again is seen as a new session value: a kept one the site no longer takes is not a sign-in.</summary>
    [Test]
    public static void A_sign_in_is_a_new_session_value()
    {
        SiteCookie[] stale = [new("auth_token", ".x.com", "old"), new("auth_token", ".example.com", "other")];
        Assert.Equal("old", SiteAccounts.Session(SharePlatform.X, stale), "X's own session");
        Assert.Equal(null, SiteAccounts.Session(SharePlatform.TikTok, stale), "none for TikTok");
        Assert.Equal(null, SiteAccounts.Session(SharePlatform.X, [new SiteCookie("auth_token", ".x.com", "")]), "an emptied one is none");
        Assert.True(SiteAccounts.Session(SharePlatform.X, [new SiteCookie("auth_token", ".x.com", "new")]) != SiteAccounts.Session(SharePlatform.X, stale),
            "a new sign-in has a new value");
    }

    [Test]
    public static void Cookies_of_a_site_and_its_subdomains_are_its_own_and_lookalikes_are_not()
    {
        Assert.True(SiteAccounts.Owns(SharePlatform.X, ".x.com") && SiteAccounts.Owns(SharePlatform.X, "api.x.com"), "x.com");
        Assert.True(SiteAccounts.Owns(SharePlatform.X, ".twitter.com"), "the old twitter.com");
        Assert.True(!SiteAccounts.Owns(SharePlatform.X, "max.com") && !SiteAccounts.Owns(SharePlatform.X, "x.com.evil.net"), "lookalikes");
        Assert.True(SiteAccounts.Owns(SharePlatform.TikTok, "www.tiktok.com") && !SiteAccounts.Owns(SharePlatform.TikTok, ".instagram.com"), "TikTok");
    }

    [Test]
    public static void The_last_sign_ins_are_kept_one_line_per_site_and_read_back()
    {
        var state = new Dictionary<SharePlatform, bool> { [SharePlatform.X] = true, [SharePlatform.TikTok] = false, [SharePlatform.Instagram] = true };
        string text = SiteAccounts.FormatKnown(state);
        Assert.Equal("X=1\nTikTok=0\nInstagram=1\nYouTube=0", text.Replace("\r", ""), "the file");
        var back = SiteAccounts.ParseKnown(text);
        Assert.True(back is { Count: 4 } && back[SharePlatform.X] && !back[SharePlatform.TikTok] && back[SharePlatform.Instagram], "read back");
        Assert.True(SiteAccounts.ParseKnown("") == null && SiteAccounts.ParseKnown("garbage\nCopy=1") == null, "nothing usable: not known");
        var partial = SiteAccounts.ParseKnown("X=1");
        Assert.True(partial is { Count: 4 } && partial[SharePlatform.X] && !partial[SharePlatform.TikTok], "a site not listed: not signed in");
    }

    [Test]
    public static void The_sign_in_window_is_done_on_a_new_session_or_a_kept_one_back_on_the_site()
    {
        var fresh = new SignInWatch(null);
        Assert.True(!fresh.SignedIn(null, false) && !fresh.SignedIn(null, false), "signed out on the sign-in page: it waits");
        Assert.True(fresh.SignedIn("new", false), "a new session closes it at once, wherever the page is");

        var kept = new SignInWatch("old");
        Assert.True(!kept.SignedIn("old", false), "a security check (or the sign-in page) with the kept session: it waits");
        Assert.True(!kept.SignedIn("old", true), "the site's page once: maybe only a step between pages");
        Assert.True(!kept.SignedIn("old", false) && !kept.SignedIn("old", true), "not two looks in a row");
        Assert.True(kept.SignedIn("old", true), "the site's page two looks in a row: the check was passed");
        Assert.True(new SignInWatch("old").SignedIn("other", false), "a changed value stays the main signal");

        var gone = new SignInWatch("old");
        Assert.True(!gone.SignedIn("old", true) && !gone.SignedIn(null, true) && !gone.SignedIn(null, true), "no session: never done");
    }

    [Test]
    public static void Each_site_has_its_sign_in_page()
    {
        foreach (var p in SiteAccounts.Sites)
        {
            var url = new Uri(SiteAccounts.SignInUrl(p));
            // YouTube's sign-in is Google's own page, back on YouTube once done.
            Assert.True(url.Scheme == "https" && (SiteAccounts.Owns(p, url.Host) || (p == SharePlatform.YouTube && url.Host == "accounts.google.com")), $"{p}: {url}");
        }
        Assert.Equal("X TikTok Instagram YouTube", string.Join(" ", SiteAccounts.Sites), "the sites, in the panel's order");
        Assert.Equal("X TikTok Instagram", string.Join(" ", SiteAccounts.Everywhere), "a post everywhere leaves YouTube out");
        Assert.Equal("https://www.tiktok.com/login/qrcode", SiteAccounts.SignInUrl(SharePlatform.TikTok), "TikTok opens on its QR code");
    }
}
