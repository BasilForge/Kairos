using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Web.WebView2.Core;

namespace Kairos.Ui;

/// <summary>A site page that stops the user where Kairos can say what to do instead (Google refusing the sign-in window).</summary>
public static partial class SiteHints
{
    /// <summary>
    /// Google's "This browser or app may not be secure" page: Google refuses sign-ins from an app's own browser. Read in
    /// English, the browser's language (<see cref="ShareSites.GetEnvironment"/>).
    /// </summary>
    public static bool GoogleRefused(string url, string pageText) =>
        IsGoogleSignIn(url) && (Refusal().IsMatch(url) || NotSecure().IsMatch(pageText));

    static bool IsGoogleSignIn(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Host.Equals("accounts.google.com", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex("disallowed_useragent|/signin/rejected")]
    private static partial Regex Refusal();

    [GeneratedRegex("may not be secure|isn.t secure|not secure", RegexOptions.IgnoreCase)]
    private static partial Regex NotSecure();

    /// <summary>Calls <paramref name="show"/> each time a page of Google's sign-in in <paramref name="core"/> refuses it.</summary>
    public static void WatchGoogle(CoreWebView2 core, Action show)
    {
        bool logged = false;
        core.NavigationCompleted += async (_, _) =>
        {
            string url = core.Source;
            if (!IsGoogleSignIn(url))
                return;
            string text;
            try
            {
                text = JsonSerializer.Deserialize<string>(await core.ExecuteScriptAsync("document.body ? document.body.innerText.slice(0, 4000) : ''")) ?? "";
            }
            catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException or JsonException)
            {
                return; // the window closed meanwhile
            }
            if (!GoogleRefused(url, text))
                return;
            show();
            if (!logged)
                Engine.ObsLog.Info("publish: Google refused to sign in from the site window, the hint shows");
            logged = true;
        };
    }
}
