using System.Windows;
using System.Windows.Threading;
using Kairos.Engine.Share;
using Kairos.Ui;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Kairos.Tests;

/// <summary>Reading and removing site sign-ins in a real WebView2 profile: a throwaway one, in a window off screen.</summary>
public static class SiteSessionsTests
{
    /// <summary>Runs <paramref name="body"/> with a browser on its own profile; returns null or the failure.</summary>
    static string? WithBrowser(Func<CoreWebView2, Task> body)
    {
        string profile = Path.Combine(Path.GetTempPath(), "kairos-tests", "webview-" + Guid.NewGuid().ToString("N"));
        string? result = "timed out";
        var thread = new Thread(() =>
        {
            var window = WindowPlacement.OffScreen(new Window { Width = 400, Height = 300, WindowStyle = WindowStyle.None });
            var web = new WebView2();
            window.Content = web;
            window.Loaded += async (_, _) =>
            {
                try
                {
                    await web.EnsureCoreWebView2Async(await CoreWebView2Environment.CreateAsync(null, profile));
                    await body(web.CoreWebView2);
                    result = null;
                }
                catch (Exception e)
                {
                    result = e.Message;
                }
                window.Close();
            };
            window.Closed += (_, _) => Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
            window.Show();
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        thread.Join(TimeSpan.FromSeconds(60));
        try
        {
            Directory.Delete(profile, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        return result;
    }

    static void Add(CoreWebView2 core, string name, string domain, string value = "v") =>
        core.CookieManager.AddOrUpdateCookie(core.CookieManager.CreateCookie(name, value, domain, "/"));

    [Test]
    public static void The_profiles_sign_ins_are_read_per_site_and_one_site_is_signed_out_alone()
    {
        string? failure = WithBrowser(async core =>
        {
            var before = await SiteSessions.SignedIn(core);
            Assert.Equal("X:False TikTok:False Instagram:False YouTube:False", string.Join(" ", before.Select(p => $"{p.Key}:{p.Value}")), "a new profile");

            Add(core, "auth_token", ".x.com");
            Add(core, "ct0", ".x.com");
            Add(core, "sessionid", ".instagram.com");
            Add(core, "keep", ".example.com");
            var signedIn = await SiteSessions.SignedIn(core);
            Assert.Equal("X:True TikTok:False Instagram:True YouTube:False", string.Join(" ", signedIn.Select(p => $"{p.Key}:{p.Value}")), "signed in to X and Instagram");

            await SiteSessions.SignOut(core, SharePlatform.X);
            var after = await SiteSessions.SignedIn(core);
            Assert.Equal("X:False TikTok:False Instagram:True YouTube:False", string.Join(" ", after.Select(p => $"{p.Key}:{p.Value}")), "only X signed out");
            var left = (await core.CookieManager.GetCookiesAsync(null)).Select(c => c.Name).OrderBy(n => n).ToList();
            Assert.Equal("keep sessionid", string.Join(" ", left), "X's cookies gone, the others kept");
        });
        Assert.True(failure == null, failure ?? "");
    }

    [Test]
    public static void Signing_in_keeps_the_sites_session_and_forgets_the_sign_in_services()
    {
        string? failure = WithBrowser(async core =>
        {
            Add(core, "auth_token", ".x.com");
            Add(core, "LOGIN_INFO", ".youtube.com"); // YouTube signed in: its own session lives on youtube.com
            Add(core, "SID", ".google.com");
            Add(core, "SID", ".google.com.au");
            Add(core, "myacinfo", ".apple.com");
            Add(core, "keep", ".example.com");
            await SiteSessions.ForgetSignInServices(core);
            var left = (await core.CookieManager.GetCookiesAsync(null)).Select(c => c.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
            Assert.Equal("LOGIN_INFO auth_token keep", string.Join(" ", left), "the sites' sessions and other cookies stay");
            var signedIn = await SiteSessions.SignedIn(core);
            Assert.True(signedIn[SharePlatform.X] && signedIn[SharePlatform.YouTube], "X and YouTube still signed in");
        });
        Assert.True(failure == null, failure ?? "");
    }

    [Test]
    public static void The_sign_in_window_counts_the_sites_page_only_without_a_sign_in_form_or_a_security_check()
    {
        string? failure = WithBrowser(async core =>
        {
            async Task<string> SitePage(string body) =>
                await core.ExecuteScriptAsync($"document.body.innerHTML = {System.Text.Json.JsonSerializer.Serialize(body)}; {PublishRecipe.SitePageJs}");
            Assert.Equal("true", await SitePage("<p>Home</p>"), "the site's own page");
            Assert.Equal("false", await SitePage("<input type=password>"), "a sign-in form");
            Assert.Equal("false", await SitePage("<div id=captcha-verify-container-main-page style='height:100px;width:200px'></div>"),
                "a security check drawn in the page, on an address with no sign-in words");
            Assert.Equal("true", await SitePage("<div id=captcha-verify-container-main-page style='height:100px;width:200px;visibility:hidden'></div>"),
                "a hidden check frame does not count");
        });
        Assert.True(failure == null, failure ?? "");
    }
}
