using Kairos.App;
using Kairos.Engine.Share;
using Kairos.Settings;

namespace Kairos.Ui;

public sealed partial class ShareViewModel
{
    void Prepare()
    {
        if (!HasClip || _phase != Phase.Choosing || _platform is not { } platform)
            return;
        StopPlayback();
        // What the panel shows now; the rest (the copy size) as it was.
        var prefs = _prefs().Copy();
        prefs.XPremium = _xPremium;
        prefs.VerticalFor = [.. _verticalFor];
        prefs.CropPosition = _crop;
        prefs.VerticalBackground = _background;
        prefs.Tags = SharePlanner.RememberTags(_caption, Game);
        prefs.PreviewVolume = _volume;
        prefs.PreviewMuted = _muted;
        _host.Remember(prefs);
        _resultPlatform = platform;
        _resultCaption = platform == SharePlatform.YouTube ? SharePlanner.YouTubeTitle(_caption, Vertical) : _caption;
        _outcome = null;
        _linkPending = false;
        Jobs.Clear();
        if (platform == SharePlatform.All)
        {
            PostEverywhere(_cts = new CancellationTokenSource());
            return;
        }
        if (_picture != null)
        {
            PreparePicture(platform, _cts = new CancellationTokenSource());
            return;
        }

        var spec = CurrentSpec;
        var plan = CurrentPlan();
        _resultCut = (plan.Start, plan.Start + plan.Duration);
        string target = ShareFiles.Target(_host.Folder, platform, _clip);
        var cts = _cts = new CancellationTokenSource();
        _progress = 0;
        _phase = Phase.Working;
        RaiseAll();
        ConvertAndPublish(target, plan, spec.MaxBytes, cts);
    }

    async void ConvertAndPublish(string target, SharePlan plan, long maxBytes, CancellationTokenSource cts)
    {
        ShareResult result;
        try
        {
            result = await ConvertAsync(target, plan, maxBytes, p =>
            {
                _progress = p;
                Raise(nameof(ProgressPercent));
                Raise(nameof(ProgressText));
                Raise(nameof(LineText));
            }, cts.Token);
        }
        catch (OperationCanceledException)
        {
            if (_cts == cts)
            {
                _phase = Phase.Choosing;
                RaiseAll();
            }
            return;
        }
        catch (Exception e)
        {
            if (_cts == cts)
                Fail(e);
            return;
        }
        Finish(result, cts);
    }

    void Finish(ShareResult result, CancellationTokenSource cts)
    {
        if (_cts != cts || cts.IsCancellationRequested)
        {
            _phase = Phase.Choosing;
            RaiseAll();
            return;
        }
        _result = result;
        Publish(result, cts); // every platform that gets here is a site: Copy is its own button
    }

    /// <summary>A screenshot: posted as it is (a JPEG copy only when it is over the site's limit).</summary>
    async void PreparePicture(SharePlatform platform, CancellationTokenSource cts)
    {
        _progress = 0;
        _phase = Phase.Working;
        RaiseAll();
        ShareResult file;
        try
        {
            file = await PictureFor(platform);
        }
        catch (Exception e)
        {
            if (_cts == cts)
                Fail(e);
            return;
        }
        Finish(file, cts);
    }

    /// <summary>The screenshot as <paramref name="site"/> takes it: the file itself, or a JPEG copy under its limit.</summary>
    Task<ShareResult> PictureFor(SharePlatform site)
    {
        long bytes = _picture!.Bytes;
        if (!SharePlanner.PictureNeedsJpeg(site, bytes))
            return Task.FromResult(new ShareResult(_clip, bytes, "picture"));
        var done = new TaskCompletionSource<ShareResult>();
        string source = _clip;
        string target = ShareFiles.Target(_host.Folder, site, _clip, ".jpg");
        long limit = SharePlanner.PictureLimit(site);
        _host.Run(() =>
        {
            try
            {
                var result = _host.MakeJpeg(source, target, limit);
                _host.Post(() => done.TrySetResult(result));
            }
            catch (Exception e)
            {
                _host.Post(() => done.TrySetException(e));
            }
        });
        return done.Task;
    }

    /// <summary>X, TikTok, Instagram: Kairos posts it through the site's page; the panel follows along.</summary>
    async void Publish(ShareResult result, CancellationTokenSource cts)
    {
        _publishStatus = "share.pub.opening";
        _phase = Phase.Publishing;
        RaiseAll();
        PublishOutcome outcome;
        try
        {
            outcome = await _host.Publish(_resultPlatform, result.Path, _resultCaption, key =>
            {
                _publishStatus = key;
                Raise(nameof(PublishText));
                Raise(nameof(LineText));
            }, cts.Token);
        }
        catch (Exception e)
        {
            if (_cts == cts)
                Fail(e, PostFailed, posting: true);
            return;
        }
        if (_cts != cts)
            return;
        NoteXPremium(outcome);
        if (outcome.Result == PublishResult.Cancelled)
            _phase = Phase.Choosing;
        else
        {
            _outcome = outcome;
            _phase = Phase.Done;
            if (_resultPlatform == SharePlatform.Streamable && outcome is { Result: PublishResult.Posted, PostUrl: { } link })
            {
                // It is what they came for: on the clipboard at once, but never behind their back while the panel is closed
                // (the slim line offers it, and reopening the panel copies it).
                if (_isOpen)
                    _host.CopyToClipboard(null, link);
                else
                    _linkPending = true;
                RememberLink(_resultCut.Start, _resultCut.End, link);
            }
        }
        RaiseAll();
    }

    /// <summary>X's page tells whether the account has Premium (longer videos); remembered for next time.</summary>
    void NoteXPremium(PublishOutcome outcome)
    {
        if (outcome.XPremium is not { } premium || premium == _xPremium)
            return;
        _xPremium = premium;
        var prefs = _prefs().Copy();
        prefs.XPremium = premium;
        _host.Remember(prefs);
    }

    /// <summary>
    /// X, TikTok and Instagram with one caption. Each picture size is made once (X's 1080p, and the clip's own size
    /// that TikTok and Instagram share), and each site starts posting as soon as its file is ready, the others
    /// alongside. A site that fails or needs the user does not stop the rest.
    /// </summary>
    async void PostEverywhere(CancellationTokenSource cts)
    {
        foreach (var site in SiteAccounts.Everywhere)
            Jobs.Add(new SiteJob(site, OpenJob));
        _phase = Phase.Publishing;
        RaiseAll();
        var posts = new List<Task>();
        if (_picture != null)
        {
            foreach (var job in Jobs)
            {
                ShareResult picture;
                try
                {
                    picture = await PictureFor(job.Platform);
                }
                catch (Exception e)
                {
                    job.Failed(UserErrors.Line(e, ShareException.Failed, "share"));
                    continue;
                }
                posts.Add(PostOne(job, picture, cts.Token));
            }
            await Task.WhenAll(posts);
            if (_cts == cts)
            {
                _phase = Phase.Done;
                RaiseAll();
            }
            return;
        }
        foreach (var group in SiteAccounts.Everywhere.GroupBy(PlanFor))
        {
            var jobs = group.Select(s => Jobs.Single(j => j.Platform == s)).ToList();
            if (cts.IsCancellationRequested)
            {
                jobs.ForEach(j => j.Cancelled());
                continue;
            }
            jobs.ForEach(j => j.Preparing(0));
            ShareResult file;
            try
            {
                long maxBytes = group.Min(s => SharePlanner.Spec(s, _xPremium == true).MaxBytes);
                file = await ConvertAsync(ShareFiles.Target(_host.Folder, group.First(), _clip), group.Key, maxBytes,
                    p => jobs.ForEach(j => j.Preparing(p)), cts.Token);
            }
            catch (OperationCanceledException)
            {
                jobs.ForEach(j => j.Cancelled());
                continue;
            }
            catch (Exception e)
            {
                string line = UserErrors.Line(e, ShareException.Failed, "share");
                jobs.ForEach(j => j.Failed(line));
                continue;
            }
            posts.AddRange(jobs.Select(j => PostOne(j, file, cts.Token)));
        }
        await Task.WhenAll(posts);
        if (_cts != cts)
            return;
        _phase = Phase.Done;
        RaiseAll();
    }

    Task<ShareResult> ConvertAsync(string target, SharePlan plan, long maxBytes, Action<double> progress, CancellationToken ct)
    {
        var done = new TaskCompletionSource<ShareResult>();
        string source = _clip;
        var info = _info;
        // A clip that already fits goes as it is (cut, never converted), when its cut starts on a key frame (q16).
        bool asIs = info != null && SharePlanner.CopiesAsItIs(plan, info, maxBytes);
        _host.Run(() =>
        {
            try
            {
                var report = new InlineProgress(p => _host.Post(() => progress(p)));
                var result = asIs && _host.StartsOnKeyFrame(source, plan.Start, info!.Fps)
                    ? _host.Cut(source, target, plan.Start, plan.Start + plan.Duration, report, ct) : null;
                if (result == null || result.Bytes > maxBytes) // a busy part can come out over the size: converted after all
                    result = _host.Transcode(source, target, plan, maxBytes, report, ct);
                _host.Post(() => done.TrySetResult(result));
            }
            catch (OperationCanceledException)
            {
                _host.Post(() => done.TrySetCanceled());
            }
            catch (Exception e)
            {
                _host.Post(() => done.TrySetException(e));
            }
        });
        return done.Task;
    }

    /// <summary>A post that failed for no known reason: the clip was ready, so its line says posting, never preparing.</summary>
    const string PostFailed = "share.err.postFailed";

    async Task PostOne(SiteJob job, ShareResult file, CancellationToken ct)
    {
        job.Status("share.pub.opening");
        try
        {
            var outcome = await _host.Publish(job.Platform, file.Path, _resultCaption, job.Status, ct);
            NoteXPremium(outcome);
            job.Finished(outcome);
        }
        catch (OperationCanceledException)
        {
            job.Cancelled();
        }
        catch (Exception e)
        {
            job.Failed(UserErrors.Line(e, PostFailed, "share post"));
        }
    }

    /// <summary>A posted site's post (or the site); a site that needs the user, or is posting: its window.</summary>
    void OpenJob(SiteJob job)
    {
        if (job.IsFailed)
            RetryJob(job);
        else if (job.NeedsUser || job.IsBusy)
            _host.RevealSite(job.Platform);
        else if (job.IsPosted)
            _host.Launch(job.PostUrl ?? SiteHome(job.Platform));
    }

    static bool IsSite(SharePlatform p) => p is SharePlatform.X or SharePlatform.TikTok or SharePlatform.Instagram or SharePlatform.Streamable or SharePlatform.YouTube;

    /// <summary>The site's own address to look at the result when the post's address is not known.</summary>
    static string SiteHome(SharePlatform p) => p switch
    {
        SharePlatform.X => "https://x.com/home",
        SharePlatform.TikTok => "https://www.tiktok.com/tiktokstudio/content",
        SharePlatform.Streamable => "https://streamable.com/",
        SharePlatform.YouTube => "https://studio.youtube.com/",
        _ => "https://www.instagram.com/",
    };

    /// <summary>Posted: the post (or the site). Handed over: the site window.</summary>
    void OpenDestination()
    {
        if (!IsSite(_resultPlatform))
            return;
        if (_outcome?.Result == PublishResult.NeedsUser)
            _host.RevealSite(_resultPlatform);
        else
            _host.Launch(_outcome?.PostUrl ?? SiteHome(_resultPlatform));
    }

    void Edited()
    {
        if (_phase == Phase.Done)
        {
            _phase = Phase.Choosing;
            Jobs.Clear();
        }
        RaiseAll();
    }

    void Retry()
    {
        if (_info == null)
            Open(_clip, Thumbnail);
        else
        {
            if (_errorKey == "share.err.tooLong")
                TrimTo(Math.Min(SharePlanner.SecondsThatFit(CurrentSpec, _info.Width, _info.Height, Vertical), 0.9 * (_trimEnd - _trimStart)));
            _phase = Phase.Choosing;
            RaiseAll();
        }
    }

    /// <summary>
    /// The panel shows a failure: one line in the user's language with the step that mends it (the exception's own words
    /// go to the log); <paramref name="posting"/>: the clip was ready, the site's post failed.
    /// </summary>
    void Fail(Exception e, string fallbackKey = ShareException.Failed, bool posting = false)
    {
        _errorKey = UserErrors.Key(e, fallbackKey, posting ? "share post" : "share");
        _errorDetail = Text.Get(_errorKey);
        _failedPosting = posting;
        _phase = Phase.Failed;
        RaiseAll();
    }

    /// <summary>"4:29.5": the trim moves in tenths of a second.</summary>
    static string ClockTenths(double seconds)
    {
        double t = Math.Round(Math.Max(0, seconds), 1);
        int whole = (int)t;
        return $"{whole / 60}:{whole % 60:00}.{(int)Math.Round((t - whole) * 10) % 10}";
    }

    static string RoundedSize(long bytes) => bytes >= 1_000_000_000 ? $"{bytes / 1e9:0.0} {App.Text.Get("unit.gb")}"
        : bytes >= 10_000_000 ? $"{Math.Round(bytes / 1e6):0} {App.Text.Get("unit.mb")}" : $"{bytes / 1e6:0.0} {App.Text.Get("unit.mb")}";

    // ---------------------------------------------------------------- a link made before, offered again

    /// <summary>The cut the last post was made from (a link is kept with it).</summary>
    (double Start, double End) _resultCut;
    /// <summary>The clip's newest live link (from the link row or the phone's card), or null.</summary>
    SharedLink? _link;
    bool _linkCopied;
    int _linkCopiedShow;

    /// <summary>"Link to 4:30–5:00, works until Wednesday 21:04": the clip's live link, there to copy again; null without one.</summary>
    public string? LinkLine => _link == null ? null : App.Text.Format("share.link.saved",
        App.Text.Ltr($"{App.Text.Duration((int)_link.Start)}–{App.Text.Duration((int)_link.End)}"),
        _link.Expires.ToLocalTime().ToString("dddd HH:mm", System.Globalization.CultureInfo.GetCultureInfo(App.Text.Language)));

    /// <summary>The link went on the clipboard: a check for a moment.</summary>
    public bool LinkCopied => _linkCopied;

    public System.Windows.Input.ICommand CopyLinkCommand => _copyLink ??= new RelayCommand(_ =>
    {
        if (_link == null || !_host.CopyToClipboard(null, _link.Url))
            return;
        int show = ++_linkCopiedShow;
        _linkCopied = true;
        Raise(nameof(LinkCopied));
        _host.After(TimeSpan.FromSeconds(1.8), () =>
        {
            if (show != _linkCopiedShow)
                return;
            _linkCopied = false;
            Raise(nameof(LinkCopied));
        });
    });
    System.Windows.Input.ICommand? _copyLink;

    /// <summary>A link made for the cut: kept with its clip (by key, never the path) while it works, and offered when the clip opens.</summary>
    void RememberLink(double start, double end, string url)
    {
        _link = new SharedLink(ShareLinks.KeyOf(_clip), start, end, url, DateTime.UtcNow + ShareLinks.GuestLife);
        _host.SaveLinks(ShareLinks.Add(_host.ReadLinks(), _link));
        Raise(nameof(LinkLine));
    }

    RelayCommand? _showSite;

    /// <summary>While Kairos posts: the site's window, one click away (to watch it, sign in or check there).</summary>
    public System.Windows.Input.ICommand ShowSiteCommand => _showSite ??= new RelayCommand(_ => _host.RevealSite(_resultPlatform));

    /// <summary>
    /// A failed site of a post everywhere, tried again from its row: its file again (the one made before, kept by the
    /// host, so at once), then its post. The others stay as they are.
    /// </summary>
    async void RetryJob(SiteJob job)
    {
        if (_cts == null || _cts.IsCancellationRequested)
            _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        job.Preparing(0);
        RaiseAll();
        ShareResult file;
        try
        {
            file = _picture != null ? await PictureFor(job.Platform)
                : await ConvertAsync(ShareFiles.Target(_host.Folder, job.Platform, _clip), PlanFor(job.Platform),
                    SharePlanner.Spec(job.Platform, _xPremium == true).MaxBytes, p => job.Preparing(p), ct);
        }
        catch (OperationCanceledException)
        {
            job.Cancelled();
            RaiseAll();
            return;
        }
        catch (Exception e)
        {
            job.Failed(UserErrors.Line(e, ShareException.Failed, "share"));
            RaiseAll();
            return;
        }
        await PostOne(job, file, ct);
        RaiseAll();
    }

    // ---------------------------------------------------------------- the window's slim line, while a post goes on behind it

    /// <summary>The panel was closed during a post: the window's slim line follows it (and then says how it ended).</summary>
    bool _lineShown;
    /// <summary>A link made while the panel was closed: not on the clipboard yet (the line offers it; reopening copies it).</summary>
    bool _linkPending;

    /// <summary>A post being prepared or posted, the panel open or not: the window waits for it before it closes.</summary>
    public bool IsBusy => _phase is Phase.Working or Phase.Publishing || Jobs.Any(j => j.IsBusy);

    public bool ShowLine => !_isOpen && _lineShown && (IsBusy || IsDone || IsFailed);

    public string LineText =>
        IsFailed ? FailedTitle
        : IsMulti ? (Jobs.Any(j => j.IsBusy) ? Text.Get("share.line.postingAll")
            : Text.Format("share.line.allDone", Jobs.Count(j => j.IsPosted), Jobs.Count))
        : IsWorking ? ProgressText
        : IsPublishing ? PublishText
        : _linkPending ? Text.Format("share.posted", PlatformName(_resultPlatform))
        : ResultTitle;

    /// <summary>The site's own logo beside the line (X, TikTok, Instagram); null: a plain share glyph.</summary>
    public string? LineLogo => _resultPlatform is SharePlatform.X or SharePlatform.TikTok or SharePlatform.Instagram or SharePlatform.YouTube
        ? $"pack://application:,,,/Kairos;component/Ui/Assets/{_resultPlatform.ToString().ToLowerInvariant()}.png" : null;
    public bool HasLineLogo => LineLogo != null;

    /// <summary>What the line's one button does: copy the link made while away, open the post, or show the site's window.</summary>
    (string Label, Action Run)? LineAction =>
        !IsDone || IsMulti ? null
        : _linkPending ? (Text.Get("share.copyLink"), CopyPendingLink)
        : _outcome?.Result is PublishResult.Posted or PublishResult.NeedsUser && _resultPlatform != SharePlatform.Streamable
            ? (OpenAgainLabel, OpenDestination) : null;
    public bool HasLineAction => LineAction != null;
    public string LineActionText => LineAction?.Label ?? "";
    public System.Windows.Input.ICommand LineActionCommand => _lineActionCommand ??= new RelayCommand(_ => LineAction?.Run());
    System.Windows.Input.ICommand? _lineActionCommand;

    /// <summary>The line pressed: the panel again, as the post left it (nothing reset).</summary>
    public System.Windows.Input.ICommand ReopenCommand => _reopen ??= new RelayCommand(_ =>
    {
        if (_linkPending)
            CopyPendingLink();
        _isOpen = true;
        _lineShown = false;
        RaiseAll();
    });
    System.Windows.Input.ICommand? _reopen;

    public System.Windows.Input.ICommand DismissLineCommand => _dismissLine ??= new RelayCommand(_ =>
    {
        _lineShown = false;
        RaiseAll();
    });
    System.Windows.Input.ICommand? _dismissLine;

    void CopyPendingLink()
    {
        if (_outcome?.PostUrl is { } link)
            _host.CopyToClipboard(null, link);
        _linkPending = false;
        RaiseAll();
    }
}
