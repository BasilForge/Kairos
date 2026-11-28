using Kairos.Engine.Share;
using Microsoft.Web.WebView2.Core;

namespace Kairos.Ui;

/// <summary>
/// Kairos's own browser windows for X, TikTok and Instagram. One sign-in profile on this PC
/// (%LOCALAPPDATA%\Kairos\WebView), so each site asks to sign in once; "sign out" deletes it.
/// </summary>
public static class ShareSites
{
    public static string ProfileFolder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppInfo.Name, "WebView");

    /// <summary>What the last sign-in check found (see <see cref="SiteAccounts.FormatKnown"/>).</summary>
    public static string KnownFile { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppInfo.Name, "signed-in.txt");

    public static IReadOnlyDictionary<SharePlatform, bool>? LastKnown()
    {
        try
        {
            return File.Exists(KnownFile) ? SiteAccounts.ParseKnown(File.ReadAllText(KnownFile)) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static void Remember(IReadOnlyDictionary<SharePlatform, bool> state)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(KnownFile)!);
            File.WriteAllText(KnownFile, SiteAccounts.FormatKnown(state));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Only a head start for the next look; the page checks again anyway.
        }
    }

    /// <summary>
    /// The sites whose page asked to sign in again during a post and were not signed in since (this session only, never
    /// saved): their kept sign-in no longer works, which the Connections page says.
    /// </summary>
    public static readonly HashSet<SharePlatform> AskedToSignIn = [];

    static readonly Dictionary<SharePlatform, ShareSiteWindow> Windows = [];
    static Task<CoreWebView2Environment>? _environment;
    static Task? _signingOut;

    /// <summary>The Edge WebView2 runtime is installed (always on Windows 11; without it the normal browser opens).</summary>
    public static bool Available
    {
        get
        {
            try
            {
                return !string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString());
            }
            catch (WebView2RuntimeNotFoundException)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// The limits of Kairos's site browser: no developer tools and nothing a page can reach in Kairos, no downloads, no
    /// camera, microphone, location or notifications, no other app opened from a page (an ms-settings: or other app
    /// link), and nothing typed kept for autofill or saved as a password. Signing in and posting need none of them. A
    /// page's popup (a "Continue with Google" window) opens in a <see cref="SitePopup"/> with the same limits.
    /// </summary>
    /// <param name="onScreen">Whether the window is on screen now: a popup opens on screen too, or off screen with it.</param>
    /// <param name="owner">The window the popups belong to (they close with it).</param>
    public static void Lock(CoreWebView2 core, Func<bool>? onScreen = null, System.Windows.Window? owner = null)
    {
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsWebMessageEnabled = false;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.DownloadStarting += (_, e) => e.Cancel = true;
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        core.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
        core.NewWindowRequested += async (sender, e) =>
        {
            var deferral = e.GetDeferral();
            var size = e.WindowFeatures.HasSize ? new System.Windows.Size(e.WindowFeatures.Width, e.WindowFeatures.Height) : (System.Windows.Size?)null;
            var popup = new SitePopup(onScreen?.Invoke() == true, size, owner);
            try
            {
                popup.Show();
                // The opener's own browser (never a new one): same profile, and a test's throwaway one stays throwaway.
                await popup.Web.EnsureCoreWebView2Async(((CoreWebView2)sender!).Environment);
                var child = popup.Web.CoreWebView2;
                Lock(child, () => popup.OnScreen, popup);
                popup.Opened(child);
                PopupOpened?.Invoke(popup);
                e.NewWindow = child;
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or ArgumentException)
            {
                popup.Close(); // the opener went meanwhile: no popup at all rather than an unlocked one
            }
            finally
            {
                e.Handled = true;
                deferral.Complete();
            }
        };
    }

    /// <summary>A page's popup opened in Kairos's window (for the self-test).</summary>
    internal static event Action<SitePopup>? PopupOpened;

    /// <summary>
    /// The pages are asked for in English: the publishing steps read a few button labels, and a site that
    /// follows the browser's language then shows the labels they expect.
    /// </summary>
    public static async Task<CoreWebView2Environment> GetEnvironment()
    {
        if (_signingOut != null)
            await _signingOut;
        var environment = _environment ??= CoreWebView2Environment.CreateAsync(null, ProfileFolder,
            new CoreWebView2EnvironmentOptions { Language = "en-US", AdditionalBrowserArguments = SiteCaches.BrowserArguments });
        try
        {
            return await environment;
        }
        catch
        {
            if (_environment == environment)
                _environment = null; // a browser that failed to start (its profile held a moment) is started again next time
            throw;
        }
    }

    /// <summary>
    /// Posts the clip through the site's own page in an off-screen window. The window comes up only to sign in,
    /// or stays up (<see cref="PublishResult.NeedsUser"/>) when the user has to finish the post.
    /// </summary>
    public static async Task<PublishOutcome> Publish(SharePlatform platform, string file, string caption, Action<string> status,
        CancellationToken ct)
    {
        var window = Open(platform);
        window.Show();
        PublishOutcome outcome;
        try
        {
            outcome = await window.Publish(file, caption, status, ct);
        }
        catch
        {
            window.Close(); // a post that failed leaves no hidden window behind (the settings window waits for each one)
            throw;
        }
        if (outcome.Result != PublishResult.NeedsUser)
        {
            // The sites' caches go (sign-ins stay), once no other post is still running in the same profile.
            if (Windows.Values.All(w => w == window))
                await window.ClearCaches();
            window.Close();
        }
        return outcome;
    }

    /// <summary>
    /// Each site's sign-in, read from the profile's cookies with an invisible browser hosted in
    /// <paramref name="host"/> (a window of Kairos's). Without a profile nobody is signed in.
    /// </summary>
    public static async Task<IReadOnlyDictionary<SharePlatform, bool>> SignedIn(IntPtr host)
    {
        if (_signingOut is { IsCompleted: false } || !Directory.Exists(ProfileFolder))
            return SiteAccounts.Sites.ToDictionary(p => p, _ => false);
        return await WithBrowser(host, async core =>
        {
            var state = await SiteSessions.SignedIn(core);
            // Each look also clears the sites' caches (sign-ins stay) and forgets the sign-in services used for them,
            // unless a post or a sign-in is running in the profile.
            if (Windows.Count == 0)
            {
                await SiteCaches.Clear(core.Profile);
                await SiteSessions.ForgetSignInServices(core);
            }
            return state;
        });
    }

    /// <summary>Shows the site's sign-in page in Kairos's window; true once signed in, false when closed first.</summary>
    public static async Task<bool> SignIn(SharePlatform platform)
    {
        if (Windows.TryGetValue(platform, out var open))
        {
            open.Reveal(); // a post still running there (or left for the user) is shown, never closed for a sign-in
            return false;
        }
        var window = Open(platform);
        window.Show();
        return await window.SignIn();
    }

    /// <summary>Signs out of one site; the others stay signed in.</summary>
    public static async Task SignOut(SharePlatform platform, IntPtr host)
    {
        if (Windows.Remove(platform, out var window))
            window.Close();
        if (!Directory.Exists(ProfileFolder))
            return;
        await WithBrowser(host, async core =>
        {
            await SiteSessions.SignOut(core, platform);
            return true;
        });
    }

    static async Task<T> WithBrowser<T>(IntPtr host, Func<CoreWebView2, Task<T>> work)
    {
        var environment = await GetEnvironment();
        var controller = await environment.CreateCoreWebView2ControllerAsync(host);
        try
        {
            controller.IsVisible = false;
            return await work(controller.CoreWebView2);
        }
        finally
        {
            controller.Close();
        }
    }

    /// <summary>A fresh window for the site (an older one is closed).</summary>
    static ShareSiteWindow Open(SharePlatform platform)
    {
        if (Windows.Remove(platform, out var old))
            old.Close();
        var window = new ShareSiteWindow(platform);
        Windows[platform] = window;
        window.Closed += (_, _) =>
        {
            if (Windows.TryGetValue(platform, out var w) && w == window)
                Windows.Remove(platform);
            WindowsChanged?.Invoke();
        };
        WindowsChanged?.Invoke();
        return window;
    }

    /// <summary>A site window is open (a post, one left for the user to finish, a sign-in): the settings window waits for it.</summary>
    public static bool HasWindows => Windows.Count > 0;

    /// <summary>A site window opened or closed.</summary>
    public static event Action? WindowsChanged;

    /// <summary>Shows the site window left open for the user (after a hand-over).</summary>
    public static void Reveal(SharePlatform platform)
    {
        if (Windows.TryGetValue(platform, out var window))
            window.Reveal();
    }

    /// <summary>Closes the site windows and deletes the sign-in profile (retrying while the browser lets go of it).</summary>
    public static Task SignOut() => _signingOut = SignOutCore();

    static async Task SignOutCore()
    {
        foreach (var window in Windows.Values.ToList())
            window.Close();
        _environment = null;
        for (int attempt = 0; attempt < 40 && Directory.Exists(ProfileFolder); attempt++)
        {
            try
            {
                Directory.Delete(ProfileFolder, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(250);
            }
        }
    }
}
