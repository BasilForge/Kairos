using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Kairos.Engine.Share;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Kairos.Ui;

public enum PublishResult { Posted, NeedsUser, Cancelled }

/// <param name="PostUrl">The new post's address when the site shows it (X), else null.</param>
/// <param name="Detail">For <see cref="PublishResult.NeedsUser"/>: the step that did not happen.</param>
/// <param name="XPremium">X: whether the account has Premium, as its page showed (null when not seen).</param>
public sealed record PublishOutcome(PublishResult Result, string? PostUrl = null, string? Detail = null, bool? XPremium = null);

/// <summary>Runs a <see cref="PublishRecipe"/> on a page: sign-in and check pauses, tips dismissed, each step tried four times a second.</summary>
public sealed class PublishRunner(CoreWebView2 core, PublishRecipe recipe, string file, Func<Task> load)
{
    /// <summary>Instagram's Create menu opens in well under a second; one retry gap covers a slow one.</summary>
    static readonly TimeSpan RepeatEvery = TimeSpan.FromSeconds(1.5);

    /// <summary>Status text key, whenever it changes.</summary>
    public event Action<string>? StatusChanged;
    /// <summary>True: a sign-in page or a check that the user is a person is showing (show the window). False: done.</summary>
    public event Action<bool>? WindowNeeded;
    /// <summary>The user does the next step in the site's window (X's Post): show it. Once per post.</summary>
    public event Action? ShowRequested;

    public TimeSpan Interval { get; init; } = TimeSpan.FromMilliseconds(250);

    public async Task<PublishOutcome> Run(string caption, CancellationToken ct)
    {
        var flow = new PublishFlow(recipe, caption);
        var clock = Stopwatch.StartNew();
        string? status = null;
        string? repeatStep = null;
        bool? premium = null;
        bool accountRead = recipe.AccountJs == null;
        bool shown = false;
        TimeSpan lastRepeat = TimeSpan.Zero;
        await load();
        while (true)
        {
            await Task.Delay(Interval, ct);
            var now = clock.Elapsed;
            bool needed = NeedsWindow(flow.State);
            flow.LoginSeen(await Bool(PublishRecipe.LoginJs));
            flow.CheckSeen(await Bool(PublishRecipe.CheckJs));
            if (NeedsWindow(flow.State) != needed)
                WindowNeeded?.Invoke(!needed);
            if (flow.TakeRestart())
            {
                await load();
                continue;
            }
            if (flow.StatusKey != status)
                StatusChanged?.Invoke(status = flow.StatusKey);
            if (flow.State != PublishState.Running || flow.Current is not { } step)
                continue;
            if (step.Reveal && !shown)
            {
                shown = true;
                ShowRequested?.Invoke();
            }

            foreach (string interrupt in recipe.Interrupts)
                await Click($"(() => {{ const el = {interrupt}; return el && K.visible(el) ? el : null; }})()");

            bool done;
            if (step.Kind == StepKind.Repeat)
            {
                if (repeatStep != step.Name || now - lastRepeat >= RepeatEvery)
                {
                    repeatStep = step.Name;
                    lastRepeat = now;
                    await Click(step.Js);
                }
                done = await Bool(step.Until!);
            }
            else
                done = await Perform(step, flow.Caption);
            flow.StepResult(done, now);
            if (!accountRead && done)
            {
                // Read once the page is past its first step (signed in, the side menu is there).
                accountRead = true;
                string seen = await Eval(recipe.AccountJs!);
                premium = seen == "true" ? true : seen == "false" ? false : null;
            }

            if (flow.State == PublishState.Posted)
            {
                StatusChanged?.Invoke(flow.StatusKey);
                string? url = PublishRecipe.PostAddress(recipe.Platform, JsonSerializer.Deserialize<string?>(await Eval(recipe.PostUrlJs)));
                return new PublishOutcome(PublishResult.Posted, url, XPremium: premium);
            }
            if (flow.State == PublishState.NeedsUser)
            {
                StatusChanged?.Invoke(flow.StatusKey);
                return new PublishOutcome(PublishResult.NeedsUser, Detail: flow.FailedStep, XPremium: premium);
            }
        }
    }

    /// <summary>A sign-in or a check: only the user can get past it, in the window.</summary>
    static bool NeedsWindow(PublishState state) => state is PublishState.NeedsLogin or PublishState.NeedsCheck;

    async Task<bool> Perform(RecipeStep step, string caption) => step.Kind switch
    {
        StepKind.WaitFor or StepKind.Done => await Bool(step.Js),
        StepKind.Attach => await Attach(step.Js),
        StepKind.Type or StepKind.ReplaceText => await Type(step.Js, caption, step.Kind == StepKind.ReplaceText),
        StepKind.Click => await Click(step.Js),
        _ => false,
    };

    Task<bool> Click(string element) => Click(core, element);

    /// <summary>
    /// Clicks the element <paramref name="element"/> evaluates to as a person does: the mouse moved onto its middle, pressed
    /// and let go (DevTools' Input.dispatchMouseEvent, the channel Input.insertText types through), so the page gets a
    /// trusted click. An element covered there, or without a size, gets the scripted click instead. False when it is
    /// missing or disabled.
    /// </summary>
    internal static async Task<bool> Click(CoreWebView2 core, string element)
    {
        string at = await Eval(core, $"(() => {{ const el = {element}; if (!el || !K.enabled(el)) return null;" +
            " el.scrollIntoView({ block: 'center', inline: 'center' });" +
            " const r = el.getBoundingClientRect(), x = r.x + r.width / 2, y = r.y + r.height / 2, hit = document.elementFromPoint(x, y);" +
            " if (!hit || (hit !== el && !el.contains(hit))) { K.fire(el); return 'fired'; }" +
            " return { x, y }; })()");
        if (at == "null")
            return false;
        if (at == "\"fired\"")
            return true;
        try
        {
            var point = JsonDocument.Parse(at).RootElement;
            double x = point.GetProperty("x").GetDouble(), y = point.GetProperty("y").GetDouble();
            foreach (var (type, button, buttons) in new[] { ("mouseMoved", "none", 0), ("mousePressed", "left", 1), ("mouseReleased", "left", 0) })
                await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
                    JsonSerializer.Serialize(new { type, x, y, button, buttons, clickCount = type == "mouseMoved" ? 0 : 1 }));
            return true;
        }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException or JsonException or KeyNotFoundException)
        {
            return false; // the page changed under us; tried again next round
        }
    }

    /// <summary>The mocks' local pages (the self-test) take the file too; a real post gives it to the site's own page only.</summary>
    internal bool AnyPage { get; init; }

    /// <summary>
    /// Gives the site's upload box the file, the same way browser test tools do (DOM.setFileInputFiles): only on an https
    /// page of the site itself, never one it went on to (a sign-in service, a link elsewhere) with a box of the same shape.
    /// </summary>
    async Task<bool> Attach(string selector)
    {
        if (!AnyPage && PublishRecipe.PostAddress(recipe.Platform, core.Source) == null)
            return false; // tried again next round: back on the site, it goes
        try
        {
            var doc = JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync("DOM.getDocument", "{\"depth\":0}"));
            int root = doc.RootElement.GetProperty("root").GetProperty("nodeId").GetInt32();
            var found = JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync("DOM.querySelector",
                JsonSerializer.Serialize(new { nodeId = root, selector })));
            int node = found.RootElement.GetProperty("nodeId").GetInt32();
            if (node == 0)
                return false;
            await core.CallDevToolsProtocolMethodAsync("DOM.setFileInputFiles", JsonSerializer.Serialize(new { files = new[] { file }, nodeId = node }));
            return true;
        }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException or JsonException or KeyNotFoundException)
        {
            return false; // the page changed under us; tried again next round
        }
    }

    /// <summary>
    /// Focuses the box, types like a keyboard (the sites' editors ignore text set from script), then takes the focus
    /// away again as a person clicking the Post button would. Instagram only saves the caption when its box loses
    /// focus: without this its post went out with an empty caption although the box showed the text.
    /// </summary>
    async Task<bool> Type(string element, string text, bool replace)
    {
        string focus = $"(() => {{ const e = {element}; if (!e) return false; e.scrollIntoView({{ block: 'center' }}); e.focus(); " +
                       (replace ? "document.execCommand('selectAll'); " : "") + "return true; })()";
        if (!await Bool(focus))
            return false;
        await core.CallDevToolsProtocolMethodAsync("Input.insertText", JsonSerializer.Serialize(new { text }));
        await Eval($"(() => {{ const e = {element}; if (e) e.blur(); return true; }})()");
        return true;
    }

    Task<string> Eval(string expression) => Eval(core, expression);

    static async Task<string> Eval(CoreWebView2 core, string expression)
    {
        try
        {
            return await core.ExecuteScriptAsync(PublishRecipe.Wrap(expression));
        }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            return "null"; // the page is between loads
        }
    }

    async Task<bool> Bool(string expression) => await Eval(expression) == "true";

#if DEV_TOOLS
    /// <summary>
    /// Publishes on a hidden local page shaped like the site (see <see cref="PublishMocks"/>): nothing on screen,
    /// no network, a throwaway profile. Returns null when the outcome is the expected one.
    /// <paramref name="mode"/>: x (Kairos fills the composer, a stand-in user presses Post), tiktok, instagram, login (X
    /// behind a sign-in), stuck (X never finishes uploading, so the user never can post), check (TikTok asks to check it is
    /// a person after the upload; the post carries on without starting again).
    /// </summary>
    public static string? SelfTest(string mode, string video, string caption, string userDataFolder)
    {
        string? result = "timed out";
        var thread = new Thread(() =>
        {
            var window = WindowPlacement.OffScreen(new Window { Width = 1000, Height = 760, WindowStyle = WindowStyle.None });
            var web = new WebView2();
            window.Content = web;
            window.Loaded += async (_, _) =>
            {
                try
                {
                    result = await RunSelfTest(web, mode, video, caption, userDataFolder);
                }
                catch (Exception e)
                {
                    result = e.GetType().Name + ": " + e.Message;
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
        thread.Join(TimeSpan.FromSeconds(90));
        return result;
    }

    /// <summary>
    /// The site browser's limits on a real page (https, its own origin): no developer tools or bridge to Kairos, no
    /// autofill or saved passwords, a download never starts, and a permission request is refused without asking. The same
    /// in a popup the page opens on a real click (as "Continue with Google" does): it opens in Kairos's own window, kept
    /// out of screen captures.
    /// </summary>
    static async Task<string?> LockedCheck(CoreWebView2 core, string folder)
    {
        string site = Path.Combine(folder, "site"), downloads = Path.Combine(folder, "downloads");
        Directory.CreateDirectory(site);
        Directory.CreateDirectory(downloads);
        File.WriteAllText(Path.Combine(site, "file.txt"), "a file");
        File.WriteAllText(Path.Combine(site, "page.html"), "<html><body><a id=d download href='file.txt'>file</a> <a id=p target=_blank href='popup.html'>popup</a></body></html>");
        File.WriteAllText(Path.Combine(site, "popup.html"), "<html><body><a id=d download href='file.txt'>file</a></body></html>");
        core.Profile.DefaultDownloadFolderPath = downloads; // never the user's Downloads
        core.SetVirtualHostNameToFolderMapping("kairos.test", site, CoreWebView2HostResourceAccessKind.Allow);
        var loaded = new TaskCompletionSource();
        core.NavigationCompleted += (_, _) => loaded.TrySetResult();
        core.Navigate("https://kairos.test/page.html");
        await loaded.Task;
        if (await Refused(core, downloads) is { } problem)
            return problem;

        var opened = new TaskCompletionSource<SitePopup>();
        void Popup(SitePopup popup)
        {
            var child = popup.Web.CoreWebView2;
            child.SetVirtualHostNameToFolderMapping("kairos.test", site, CoreWebView2HostResourceAccessKind.Allow);
            child.NavigationCompleted += (_, _) => opened.TrySetResult(popup);
        }
        ShareSites.PopupOpened += Popup;
        try
        {
            if (!await Click(core, "document.getElementById('p')"))
                return "the popup's link could not be clicked";
            var popup = await opened.Task.WaitAsync(TimeSpan.FromSeconds(20));
            if (popup.Web.CoreWebView2.Source != "https://kairos.test/popup.html")
                return "the popup opened " + popup.Web.CoreWebView2.Source;
            if (App.ScreenCapture.Affinity(new System.Windows.Interop.WindowInteropHelper(popup).Handle) != 0x11)
                return "the popup can be seen in screen captures";
            return await Refused(popup.Web.CoreWebView2, downloads) is { } inPopup ? "popup: " + inPopup : null;
        }
        catch (TimeoutException)
        {
            return "no popup opened in Kairos's window";
        }
        finally
        {
            ShareSites.PopupOpened -= Popup;
        }
    }

    /// <summary>The page in <paramref name="core"/>: the browser locked, no download saved, the location refused.</summary>
    static async Task<string?> Refused(CoreWebView2 core, string downloads)
    {
        if (core.Settings.AreDevToolsEnabled || core.Settings.IsWebMessageEnabled || core.Settings.AreHostObjectsAllowed)
            return "developer tools or a bridge to Kairos left on";
        if (core.Settings.IsGeneralAutofillEnabled || core.Settings.IsPasswordAutosaveEnabled)
            return "autofill or saved passwords left on";
        // The location: WebView2 would otherwise ask the user (a notification is refused by default anyway).
        await core.ExecuteScriptAsync("navigator.geolocation.getCurrentPosition(() => window.__asked = 'allowed', " +
                                      "e => window.__asked = e.code === 1 ? 'denied' : 'error ' + e.code); document.getElementById('d').click()");
        string asked = "null";
        for (int i = 0; i < 30 && asked == "null"; i++)
        {
            await Task.Delay(100);
            asked = await core.ExecuteScriptAsync("window.__asked || null");
        }
        await Task.Delay(1500);
        if (Directory.EnumerateFileSystemEntries(downloads).Any())
            return "a download was saved";
        return asked == "\"denied\"" ? null : "a permission request was not refused: " + asked;
    }

    static async Task<string?> RunSelfTest(WebView2 web, string mode, string video, string caption, string userDataFolder)
    {
        var env = await CoreWebView2Environment.CreateAsync(null, userDataFolder);
        await web.EnsureCoreWebView2Async(env);
        var core = web.CoreWebView2;
        ShareSites.Lock(core, owner: Window.GetWindow(web));
        if (mode == "locked")
            return await LockedCheck(core, userDataFolder);
        var platform = mode switch { "tiktok" or "check" => SharePlatform.TikTok, "instagram" => SharePlatform.Instagram, "streamable" => SharePlatform.Streamable, "youtube" => SharePlatform.YouTube, _ => SharePlatform.X };
        var recipe = PublishRecipe.For(platform, caption, Kairos.Engine.ClipOrganizer.IsPicture(video));
        if (mode == "stuck")
            recipe = recipe with { Steps = recipe.Steps.Select(s => s with { Timeout = TimeSpan.FromSeconds(3) }).ToList() };

        int loads = 0;
        async Task Load()
        {
            string page = mode switch
            {
                "tiktok" => PublishMocks.TikTok,
                "check" => PublishMocks.TikTokCheck,
                "instagram" => PublishMocks.Instagram,
                "streamable" => PublishMocks.Streamable,
                "youtube" => PublishMocks.YouTube,
                "stuck" => PublishMocks.X(caption, stuck: true),
                "xpremium" => PublishMocks.X(caption, stuck: false, premium: true),
                "login" when loads == 0 => PublishMocks.SignIn,
                _ => PublishMocks.X(caption, stuck: false),
            };
            loads++;
            var loaded = new TaskCompletionSource();
            void Done(object? s, CoreWebView2NavigationCompletedEventArgs e) => loaded.TrySetResult();
            core.NavigationCompleted += Done;
            core.NavigateToString(page);
            await loaded.Task;
            core.NavigationCompleted -= Done;
        }

        var runner = new PublishRunner(core, recipe, video, Load) { Interval = TimeSpan.FromMilliseconds(200), AnyPage = true };
        bool askedToSignIn = false;
        runner.WindowNeeded += needed =>
        {
            if (!needed)
                return;
            askedToSignIn = true;
            // The "user" signs in (the sign-in form goes away), or passes the check.
            _ = core.ExecuteScriptAsync(mode == "check" ? "document.getElementById('captcha-verify-container-main-page').remove()"
                : "document.querySelector('input[type=password]').remove()");
        };
        // X's window comes up for the user, who presses Post once X has the whole video (Post stays disabled until then).
        runner.ShowRequested += () => _ = core.ExecuteScriptAsync("(() => { const t = setInterval(() => { const p = document.getElementById('post') || document.getElementById('done-button');" +
            " if (p && p.getAttribute('aria-disabled') !== 'true') { clearInterval(t); window.__byUser = true; p.click(); } }, 300); })()");
        var outcome = await runner.Run(caption, new CancellationTokenSource(TimeSpan.FromSeconds(60)).Token);

        if (core.DocumentTitle.StartsWith("WRONG"))
            return core.DocumentTitle;
        if (mode == "stuck")
            return outcome.Result == PublishResult.NeedsUser && outcome.Detail == "sent" ? null : $"expected a hand-over at 'sent', got {outcome}";
        if (mode == "login" && !askedToSignIn)
            return "the sign-in page was not noticed";
        if (mode == "check" && (!askedToSignIn || loads != 1))
            return askedToSignIn ? $"the post started again after the check ({loads} loads)" : "the check was not noticed";
        if (outcome.Result != PublishResult.Posted)
            return $"not posted: {outcome}";
        if (mode == "streamable")
        {
            if (outcome.PostUrl != "https://streamable.com/new123")
                return "link: " + outcome.PostUrl;
            if (await core.ExecuteScriptAsync("document.body.innerText.includes('Uploading...')") == "true")
                return "the link was given while the clip was still uploading";
            string got = JsonSerializer.Deserialize<string>(await core.ExecuteScriptAsync("window.__posted.file")) ?? "";
            return got == $"{Path.GetFileName(video)}:{new FileInfo(video).Length}" ? null : "file: " + got;
        }
        if (mode == "youtube" && outcome.PostUrl != "https://youtu.be/new123")
            return "YouTube link: " + outcome.PostUrl;
        if (mode is "x" or "login" && outcome.PostUrl != "https://x.com/kairos/status/123")
            return "post address: " + outcome.PostUrl;
        if (mode == "x" && outcome.XPremium != false)
            return "X account read as " + (outcome.XPremium?.ToString() ?? "unknown") + ", expected free";
        if (mode == "xpremium" && outcome.XPremium != true)
            return "X account read as " + (outcome.XPremium?.ToString() ?? "unknown") + ", expected Premium";

        string posted = JsonSerializer.Deserialize<string>(await core.ExecuteScriptAsync("JSON.stringify(window.__posted || null)")) ?? "null";
        if (posted == "null")
            return "the site never received the post";
        var p = JsonDocument.Parse(posted).RootElement;
        string expectedFile = $"{Path.GetFileName(video)}:{new FileInfo(video).Length}";
        if (p.GetProperty("file").GetString() != expectedFile)
            return "file: " + p.GetProperty("file").GetString();
        if (p.GetProperty("text").GetString()?.Trim() != caption)
            return $"caption: '{p.GetProperty("text").GetString()}'";
        if (mode == "instagram" && p.GetProperty("aspect").GetString() != "original")
            return "Instagram crop: " + p.GetProperty("aspect").GetString();
        if (mode is "tiktok" or "check" && await core.ExecuteScriptAsync("!!window.__tipClosed") != "true")
            return "TikTok's tip was left open";
        return null;
    }
#endif
}
