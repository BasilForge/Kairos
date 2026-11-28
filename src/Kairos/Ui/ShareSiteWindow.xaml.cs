using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Kairos.App;
using Kairos.Engine.Share;
using Microsoft.Web.WebView2.Core;

namespace Kairos.Ui;

/// <summary>
/// The site (X, TikTok or Instagram) in Kairos's own browser. It works off screen: it only comes up to sign in
/// (once), for X's Post (the user presses it), or when a step did not happen and the user finishes the post here.
/// </summary>
public partial class ShareSiteWindow : Window
{
    readonly SharePlatform _platform;
    readonly CancellationTokenSource _closed = new();
    string _file = "";
    bool _onScreen;

    public ShareSiteWindow(SharePlatform platform)
    {
        _platform = platform;
        InitializeComponent();
        Icon = MainWindow.NewAppIcon();
        Title = $"{Text.Get("app")} – {ShareViewModel.PlatformName(platform)}";
        FlowDirection = Text.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        Web.FlowDirection = FlowDirection.LeftToRight; // the site lays itself out
        DragText.Text = Text.Get("share.site.drag");
        // The file by hand, for finishing a post here when a site changed.
        FileDrag.Attach(FileTile, () => _file);
        ShowButton.ToolTip = Text.Get("share.showFile");
        WindowStartupLocation = WindowStartupLocation.Manual;
        MoveOffScreen();
        ShowActivated = false;
        Closed += (_, _) => _closed.Cancel();
        Web.CoreWebView2InitializationCompleted += (_, e) =>
        {
            if (!e.IsSuccess)
                return;
            ShareSites.Lock(Web.CoreWebView2, () => _onScreen, this);
            // YouTube has no other way in than Google: posting there from the user's own browser, with the file dragged in.
            SiteHints.WatchGoogle(Web.CoreWebView2, () => ShowStatus(_platform == SharePlatform.YouTube ? "share.site.googleBlockedYouTube" : "share.site.googleBlocked"));
        };
    }

    /// <summary>Clears the sites' caches in the shared profile (sign-ins stay).</summary>
    public Task ClearCaches() => Web.CoreWebView2 is { } core ? SiteCaches.Clear(core.Profile) : Task.CompletedTask;

    /// <summary>Publishes the clip; the window stays off screen unless the user is needed.</summary>
    public async Task<PublishOutcome> Publish(string file, string caption, Action<string> status, CancellationToken ct)
    {
        _file = file;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _closed.Token);
        try
        {
            await Web.EnsureCoreWebView2Async(await ShareSites.GetEnvironment());
            var core = Web.CoreWebView2;
            // A page that asks "leave site?" must not stop the work; other dialogs are dismissed.
            core.Settings.AreDefaultScriptDialogsEnabled = false;
            core.ScriptDialogOpening += (_, e) =>
            {
                if (e.Kind is CoreWebView2ScriptDialogKind.Beforeunload or CoreWebView2ScriptDialogKind.Alert)
                    e.Accept();
            };
            var recipe = PublishRecipe.For(_platform, caption, Kairos.Engine.ClipOrganizer.IsPicture(file));
            var runner = new PublishRunner(core, recipe, file, () => Load(core, recipe.StartUrl, linked.Token));
            bool signingIn = false;
            runner.StatusChanged += key =>
            {
                ShowStatus(key);
                status(key);
                bool wasSigningIn = signingIn;
                signingIn = key == "share.pub.login";
                // Marked while the site asks to sign in; any other state (signed in, posted) clears it.
                if (signingIn)
                    ShareSites.AskedToSignIn.Add(_platform);
                else
                    ShareSites.AskedToSignIn.Remove(_platform);
                if (wasSigningIn && !signingIn)
                    _ = SiteSessions.ForgetSignInServices(core); // signed in: the sign-in service used for it is forgotten
            };
            // Up for a sign-in or a check, then back off screen, unless the window was up already (shown by hand, or X
            // waiting for its Post) or X's Post comes next anyway.
            bool userPosts = recipe.Steps.Any(s => s.Reveal), upForIt = false;
            runner.WindowNeeded += needed =>
            {
                if (needed)
                {
                    upForIt = !_onScreen && !userPosts;
                    Reveal();
                }
                else if (upForIt)
                {
                    upForIt = false;
                    MoveOffScreen();
                }
            };
            runner.ShowRequested += Reveal;
            var outcome = await runner.Run(caption, linked.Token);
            if (outcome.Result == PublishResult.NeedsUser)
                Reveal();
            return outcome;
        }
        catch (OperationCanceledException)
        {
            return new PublishOutcome(PublishResult.Cancelled);
        }
    }

    /// <summary>
    /// The site's sign-in page, on screen. Closes by itself once the site's session cookie appears or changes, or once the
    /// site shows its own page with a kept one (a security check passed) (true): a kept one the site no longer takes stays
    /// on its sign-in page until the user signs in. False when the user closes it first.
    /// </summary>
    public async Task<bool> SignIn()
    {
        FileTile.Visibility = Visibility.Collapsed;
        ShowButton.Visibility = Visibility.Collapsed;
        ShowStatus("accounts.signInHint");
        Reveal();
        try
        {
            await Web.EnsureCoreWebView2Async(await ShareSites.GetEnvironment());
            var core = Web.CoreWebView2;
            async Task<string?> Session() => SiteAccounts.Session(_platform,
                (await core.CookieManager.GetCookiesAsync(null)).Select(c => new SiteCookie(c.Name, c.Domain, c.Value)));
            var watch = new SignInWatch(await Session());
            core.Navigate(SiteAccounts.SignInUrl(_platform));
            while (true)
            {
                await Task.Delay(1500, _closed.Token);
                string? now = await Session();
                if (watch.SignedIn(now, now != null && await OnSitePage(core)))
                {
                    ShowStatus("accounts.signedIn");
                    ShareSites.AskedToSignIn.Remove(_platform);
                    // A moment for the site to finish its own redirects before the window goes.
                    await Task.Delay(1200, _closed.Token);
                    await SiteSessions.ForgetSignInServices(core);
                    Close();
                    return true;
                }
            }
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>The site's own page shows, not a sign-in page or a security check (false between loads).</summary>
    async Task<bool> OnSitePage(CoreWebView2 core)
    {
        if (PublishRecipe.PostAddress(_platform, core.Source) == null)
            return false;
        try
        {
            return await core.ExecuteScriptAsync(PublishRecipe.SitePageJs) == "true";
        }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            return false;
        }
    }

    static async Task Load(CoreWebView2 core, string url, CancellationToken ct)
    {
        var loaded = new TaskCompletionSource();
        void Done(object? s, CoreWebView2NavigationCompletedEventArgs e) => loaded.TrySetResult();
        core.NavigationCompleted += Done;
        try
        {
            core.Navigate(url);
            await Task.WhenAny(loaded.Task, Task.Delay(TimeSpan.FromSeconds(30), ct));
            ct.ThrowIfCancellationRequested();
        }
        finally
        {
            core.NavigationCompleted -= Done;
        }
    }

    /// <summary>
    /// Brings the window on screen (sign in, press Post, or finish the post by hand). It takes the focus only from Kairos
    /// itself: over a game being played it waits behind the game (or minimized), on the taskbar.
    /// </summary>
    public void Reveal()
    {
        bool kairosInFront = ForegroundApp.IsKairos();
        if (!_onScreen)
        {
            ShowInTaskbar = true;
            // Shown unactivated it sits above the other windows: under the one in front before it comes on screen.
            if (!kairosInFront)
                Behind(new System.Windows.Interop.WindowInteropHelper(this).Handle, GetForegroundWindow());
            var area = SystemParameters.WorkArea;
            Left = area.Left + Math.Max(0, (area.Width - Width) / 2);
            Top = area.Top + Math.Max(0, (area.Height - Height) / 2);
            _onScreen = true;
        }
        if (!kairosInFront)
            return; // restoring a minimized window would activate it
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
    }

    /// <summary>
    /// <paramref name="own"/> just under <paramref name="front"/> and the windows that own it (a game being played and its
    /// popup), never activated. Under a window kept on top (topmost) or with none in front it stays where it is.
    /// </summary>
    internal static void Behind(IntPtr own, IntPtr front)
    {
        // A hidden owner (WPF's, for a window without a taskbar button) is not on screen to be under.
        for (IntPtr owner; front != IntPtr.Zero && (owner = GetWindow(front, 4 /* GW_OWNER */)) != IntPtr.Zero && IsWindowVisible(owner);)
            front = owner;
        if (front != IntPtr.Zero && front != own && (GetWindowLong(front, -20 /* GWL_EXSTYLE */) & 0x8 /* WS_EX_TOPMOST */) == 0)
            SetWindowPos(own, front, 0, 0, 0, 0, 0x13 /* SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE */);
    }

    void MoveOffScreen()
    {
        Left = -32000;
        Top = -32000;
        ShowInTaskbar = false;
        _onScreen = false;
    }

    internal void ShowStatus(string key)
    {
        Status.Text = Text.Get(key);
        // By reference: the dot follows a theme chosen while the window is open.
        Dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, key switch
        {
            "share.pub.posted" or "accounts.signedIn" => "Success",
            "share.pub.manual" or "share.pub.login" or "share.pub.check" or "share.site.googleBlocked" or "share.site.googleBlockedYouTube" => "Warning",
            _ => "AccentText",
        });
    }

    void OnShowFile(object sender, RoutedEventArgs e) => App.ShellPaths.ShowInExplorer(_file);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        DarkAndPrivate(this);
    }

    /// <summary>
    /// A site window's frame (this one and a page's popups): the theme's title bar from its first frame, and kept out of screen
    /// captures, since it shows sign-ins, codes and posts (seen by the user, black in clips, recordings and streams).
    /// </summary>
    internal static void DarkAndPrivate(Window window)
    {
        IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        WindowFrame.UseDark(hwnd, !Settings.ThemeColors.Current.IsLight);
        ScreenCapture.Exclude(hwnd, true);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr window, uint command);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int GetWindowLong(IntPtr window, int index);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}
