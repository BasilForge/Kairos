using Kairos.Ui;

namespace Kairos.Tests;

/// <summary>Site pages that stop the user, where Kairos's window says what to do instead.</summary>
public static class SiteHintsTests
{
    [Test]
    public static void Googles_refusal_page_is_recognised()
    {
        Assert.True(SiteHints.GoogleRefused("https://accounts.google.com/signin/rejected?x", ""), "the refusal's address");
        Assert.True(SiteHints.GoogleRefused("https://accounts.google.com/o/oauth2/auth?error=disallowed_useragent", ""), "the embedded-browser error");
        Assert.True(SiteHints.GoogleRefused("https://accounts.google.com/v3/signin/identifier", "Couldn't sign you in\nThis browser or app may not be secure."),
            "the refusal's words");
        Assert.True(!SiteHints.GoogleRefused("https://accounts.google.com/v3/signin/identifier", "Sign in\nto continue to X"), "Google's normal sign-in");
        Assert.True(!SiteHints.GoogleRefused("https://x.com/login", "may not be secure"), "only on Google's own page");
        Assert.True(!SiteHints.GoogleRefused("https://accounts.google.com.evil.example/signin/rejected", "may not be secure"), "not a lookalike");
        Assert.True(!SiteHints.GoogleRefused("not an address", "may not be secure"), "no address");
    }
}
