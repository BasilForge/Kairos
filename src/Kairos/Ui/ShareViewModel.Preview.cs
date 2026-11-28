using System.Windows.Media.Imaging;
using Kairos.App;
using Kairos.Engine.Share;

namespace Kairos.Ui;

public sealed partial class ShareViewModel
{
    public double PreviewVolume
    {
        get => _volume;
        set
        {
            _volume = Math.Clamp(value, 0, 1);
            if (_volume > 0)
                _muted = false;
            ApplyVolume();
            RaiseVolume();
        }
    }

    public bool IsMuted => _muted || _volume <= 0;

    void ToggleMute()
    {
        if (IsMuted)
        {
            _muted = false;
            if (_volume <= 0)
                _volume = 0.5; // all the way down: unmuting gives some sound back
        }
        else
            _muted = true;
        ApplyVolume();
        RaiseVolume();
    }

    void ApplyVolume() => _host.SetPlaybackVolume(IsMuted ? 0 : _volume);

    void RaiseVolume()
    {
        Raise(nameof(PreviewVolume));
        Raise(nameof(IsMuted));
    }

    /// <summary>The panel closes: the loudness is kept for next time (when it changed).</summary>
    void RememberVolume()
    {
        var prefs = _prefs();
        if (prefs.PreviewVolume == _volume && prefs.PreviewMuted == _muted)
            return;
        var copy = prefs.Copy();
        copy.PreviewVolume = _volume;
        copy.PreviewMuted = _muted;
        _host.Remember(copy);
    }

    // Copy: one press, a check for a moment, nothing else
    public bool IsCopying => _clipCopying;
    public bool IsCopied => _clipCopied;
    bool WholeClip => _info != null && _trimStart <= 0.05 && _trimEnd >= _info.Duration - 0.05;

    /// <summary>Copy's size in MB (0: the clip's own); kept for next time.</summary>
    public int CopyMb
    {
        get => _copyMb;
        set
        {
            if (value == _copyMb || !SharePlanner.CopySizes.Contains(value))
                return;
            _copyMb = value;
            var prefs = _prefs().Copy();
            prefs.CopyMb = value;
            _host.Remember(prefs);
            RaiseCopy();
        }
    }

    static string SizeLabel(int mb) => mb == 0 ? Text.Get("share.copyOriginal") : Text.Ltr(Text.Format("share.copyMb", mb));
    /// <summary>A size in Copy's list: its name and what it is for (Discord's limits).</summary>
    public sealed record CopySize(string Label, string For, int Mb);

    public IReadOnlyList<CopySize> CopySizeChoices => [.. SharePlanner.CopyTiers.Select(t => new CopySize(SizeLabel(t.Mb), t.For, t.Mb))];

    /// <summary>A size was picked in this panel: only then does a cut too long for it say so.</summary>
    bool _copySizePicked;

    bool CanCopy => HasClip && !IsWorking && !IsPublishing;

    void PressCopy()
    {
        if (_picture != null)
        {
            ShowCopied(_host.CopyPicture(_clip)); // a screenshot: as it is
        }
        else if (_copyCts != null)
            _copyCts.Cancel(); // pressed again: stop making it
        else
            CopySizeAsked?.Invoke();
    }

    // ---------------------------------------------------------------- to the phone

    Engine.Share.PhoneServer? _phone;

    /// <summary>Where the phone's card is: the clip made for it, its code (and what the phone did with it), or a link instead.</summary>
    enum PhoneView { Preparing, Code, Opened, Saving, Saved, Expired, Linking, LinkReady, LinkFailed }

    PhoneView _phoneView;
    double _phoneProgress;
    /// <summary>What the code hands over (the clip, or its copy made for phones): a new code hands it again.</summary>
    string _phoneFile = "";
    /// <summary>The link being made instead of the code; closing the card stops it.</summary>
    CancellationTokenSource? _phoneCts;
    /// <summary>While the link uploads: the site's step (a share.pub key); null while its file is made.</summary>
    string? _phoneLinkStatus;
    bool _toPhone;

    /// <summary>How long a code works (the server stops then; a save under way finishes).</summary>
    static readonly TimeSpan PhoneLife = TimeSpan.FromMinutes(10);

    /// <summary>The phone's code shows.</summary>
    public bool ShowingPhone { get; private set; }

    /// <summary>The card's title; under it no summary (that is for several files, <see cref="PhoneBatchViewModel"/>).</summary>
    public string PhoneTitle => Text.Get("share.phone");

    public string PhoneSummary => "";

    public System.Windows.Media.ImageSource? PhoneCode { get; private set; }

    public bool HasPhoneCode => PhoneCode != null;

    /// <summary>This PC is on no network the phone could reach.</summary>
    public bool PhoneNoNetwork { get; private set; }

    /// <summary>The line under the code: how to use it, then what the phone did (or how the link is coming along).</summary>
    public string PhoneStatus => _phoneView switch
    {
        PhoneView.Preparing => Text.Format("share.phone.preparing", (int)(_phoneProgress * 100)),
        PhoneView.Code => PhoneNoNetwork ? "" : Text.Get("share.phone.help"),
        PhoneView.Opened => Text.Get("share.phone.opened"),
        PhoneView.Saving => Text.Format("share.phone.saving", (int)(_phoneProgress * 100)),
        PhoneView.Saved => Text.Get("share.phone.saved"),
        PhoneView.Expired => Text.Get("share.phone.expired"),
        PhoneView.Linking => _phoneLinkStatus is { } key ? Text.Get(key) : Text.Format("share.phone.linkPreparing", (int)(_phoneProgress * 100)),
        PhoneView.LinkReady => Text.Get("share.phone.linkReady"),
        _ => Text.Get("share.phone.linkFailed"),
    };

    /// <summary>"Didn't open? Open it with a link": while the code waits or after it, for a cut a link takes (10 minutes).</summary>
    public bool ShowPhoneLink => _picture == null && _phoneView is PhoneView.Code or PhoneView.Opened or PhoneView.Expired or PhoneView.LinkFailed
        && _trimEnd - _trimStart <= SharePlanner.Spec(SharePlatform.Streamable).MaxSeconds;

    /// <summary>A code that expired or was used: another one for the same file.</summary>
    public bool ShowPhoneRenew => _phoneView is PhoneView.Expired or PhoneView.Saved;

    public System.Windows.Input.ICommand ClosePhoneCommand => _closePhone ??= new RelayCommand(_ => ClosePhone());
    System.Windows.Input.ICommand? _closePhone;

    public System.Windows.Input.ICommand SendToPhoneCommand => _sendToPhone ??= new RelayCommand(_ => SendToPhone(), _ => CanCopy && !_clipCopying);
    System.Windows.Input.ICommand? _sendToPhone;

    public System.Windows.Input.ICommand PhoneLinkCommand => _phoneLink ??= new RelayCommand(_ => PhoneByLink());
    System.Windows.Input.ICommand? _phoneLink;

    public System.Windows.Input.ICommand PhoneRenewCommand => _phoneRenew ??= new RelayCommand(_ => ShowPhone(_phoneFile));
    System.Windows.Input.ICommand? _phoneRenew;

    /// <summary>
    /// The card shows at once: a picture or the whole clip when it is H.264, else a cut or another codec made for phones
    /// first (at the clip's own size; Copy's size stays as it was).
    /// </summary>
    void SendToPhone()
    {
        if (_picture != null || _trimStart <= 0.01 && _trimEnd >= ClipSeconds - 0.01 && !NeedsH264ForPhones)
        {
            ShowPhone(_clip);
            return;
        }
        StopPhone();
        PhoneCode = null;
        PhoneNoNetwork = false;
        _phoneView = PhoneView.Preparing;
        _phoneProgress = 0;
        ShowingPhone = true;
        RaisePhone();
        _toPhone = true;
        CopyAtSize(0);
    }

    internal void ShowPhone(string file)
    {
        StopPhone();
        _phoneFile = file;
        string name = System.IO.Path.GetFileNameWithoutExtension(_clip);
        var server = _phone = _host.StartPhone([new PhoneFile(file, name)], name, Text.Get("share.phone.save"), "", PhoneLife);
        PhoneNoNetwork = server == null;
        PhoneCode = server == null ? null : PhoneQr.Make(server.Url);
        _phoneView = PhoneView.Code;
        ShowingPhone = true;
        if (server != null)
        {
            server.Seen += (step, share) => _host.Post(() => PhoneSeen(server, step, share));
            _host.After(PhoneLife, () =>
            {
                // Saving too: a save that broke off after the server's life can never end, so its card must offer a new code
                if (_phone != server || _phoneView is not (PhoneView.Code or PhoneView.Opened or PhoneView.Saving))
                    return;
                _phoneView = PhoneView.Expired;
                PhoneCode = null;
                RaisePhone();
            });
        }
        RaisePhone();
    }

    /// <summary>What the phone did with the code on show (an older code's news is dropped).</summary>
    void PhoneSeen(Engine.Share.PhoneServer server, PhoneStep step, double share)
    {
        if (_phone != server || _phoneView is not (PhoneView.Code or PhoneView.Opened or PhoneView.Saving))
            return;
        if (step == PhoneStep.Opened && _phoneView == PhoneView.Code)
        {
            _phoneView = PhoneView.Opened;
            Engine.ObsLog.Info("phone: opened");
        }
        else if (step == PhoneStep.Saving)
        {
            _phoneView = PhoneView.Saving;
            _phoneProgress = share;
        }
        else if (step == PhoneStep.Saved)
        {
            _phoneView = PhoneView.Saved;
            PhoneCode = null; // the server took its last device
            Engine.ObsLog.Info(FormattableString.Invariant($"phone: saved, {FileBytes(_phoneFile) / 1e6:F1} MB"));
        }
        RaisePhone();
    }

    static long FileBytes(string path)
    {
        try
        {
            return new System.IO.FileInfo(path).Length;
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or ArgumentException)
        {
            return 0;
        }
    }

    /// <summary>
    /// The code did not open on the phone (another network, a guest Wi-Fi): the cut goes to Streamable like the link row,
    /// and the card shows the link's code instead. The local server goes; the card stays.
    /// </summary>
    async void PhoneByLink()
    {
        if (_info == null)
            return;
        StopPhone();
        var cts = _phoneCts = new CancellationTokenSource();
        PhoneCode = null;
        PhoneNoNetwork = false;
        _phoneView = PhoneView.Linking;
        _phoneProgress = 0;
        _phoneLinkStatus = null;
        RaisePhone();
        var spec = SharePlanner.Spec(SharePlatform.Streamable);
        var plan = PlanFor(spec, false, _crop);
        try
        {
            var file = await ConvertAsync(ShareFiles.Target(_host.Folder, SharePlatform.Streamable, _clip), plan, spec.MaxBytes, p =>
            {
                if (_phoneCts != cts)
                    return;
                _phoneProgress = p;
                Raise(nameof(PhoneStatus));
            }, cts.Token);
            if (_phoneCts != cts)
                return;
            _phoneLinkStatus = "share.pub.opening";
            Raise(nameof(PhoneStatus));
            var outcome = await _host.Publish(SharePlatform.Streamable, file.Path, "", key =>
            {
                if (_phoneCts != cts)
                    return;
                _phoneLinkStatus = key;
                Raise(nameof(PhoneStatus));
            }, cts.Token);
            if (_phoneCts != cts)
                return;
            if (outcome is { Result: PublishResult.Posted, PostUrl: { } link })
            {
                PhoneCode = PhoneQr.Make(link);
                _phoneView = PhoneView.LinkReady;
                RememberLink(plan.Start, plan.Start + plan.Duration, link);
            }
            else if (outcome.Result == PublishResult.NeedsUser)
                _phoneLinkStatus = "share.pub.manual"; // the site's window is up with the clip in it
            else if (outcome.Result == PublishResult.Cancelled)
            {
                ShowPhone(_phoneFile);
                return;
            }
            else
                _phoneView = PhoneView.LinkFailed;
        }
        catch (OperationCanceledException)
        {
            if (_phoneCts == cts)
                ShowPhone(_phoneFile);
            return;
        }
        catch (Exception)
        {
            if (_phoneCts != cts)
                return;
            _phoneView = PhoneView.LinkFailed;
        }
        RaisePhone();
    }

    /// <summary>
    /// The card as it looks in each state, with no server started (Windows would ask about its firewall): phone (the code),
    /// phone-opened, phone-saving, phone-saved, phone-expired, phone-preparing, phone-link (the link's code).
    /// </summary>
    internal void ShowPhoneForRender(string state)
    {
        _phoneView = state switch
        {
            "phone-opened" => PhoneView.Opened,
            "phone-saving" => PhoneView.Saving,
            "phone-saved" => PhoneView.Saved,
            "phone-expired" => PhoneView.Expired,
            "phone-preparing" => PhoneView.Preparing,
            "phone-link" => PhoneView.LinkReady,
            _ => PhoneView.Code,
        };
        _phoneProgress = 0.42;
        PhoneCode = _phoneView is PhoneView.Code or PhoneView.Opened or PhoneView.Saving or PhoneView.LinkReady
            ? PhoneQr.Make(_phoneView == PhoneView.LinkReady ? "https://streamable.com/abc123" : "http://192.168.1.2:50000/00000000000000000000000000000000")
            : null;
        ShowingPhone = true;
        RaisePhone();
    }

    /// <summary>The local server and a link being made stop (the card itself stays).</summary>
    void StopPhone()
    {
        _phone?.Dispose();
        _phone = null;
        _phoneCts?.Cancel();
        _phoneCts = null;
    }

    void ClosePhone()
    {
        StopPhone();
        if (_toPhone)
        {
            _toPhone = false;
            _copyCts?.Cancel(); // the copy being made for the phone
        }
        ShowingPhone = false;
        PhoneCode = null;
        RaisePhone();
    }

    void RaisePhone()
    {
        Raise(nameof(ShowingPhone));
        Raise(nameof(PhoneCode));
        Raise(nameof(HasPhoneCode));
        Raise(nameof(PhoneNoNetwork));
        Raise(nameof(PhoneStatus));
        Raise(nameof(ShowPhoneLink));
        Raise(nameof(ShowPhoneRenew));
    }

    void CopyAt(int mb)
    {
        _copySizePicked = true;
        CopyMb = mb;
        RaiseCopy(); // the note, also when the size stayed the same
        CopyClip();
    }
    /// <summary>
    /// What dragging Copy gives: the copy made to fit the size while the size and cut still match it, else the clip
    /// itself (a screenshot: itself).
    /// </summary>
    public string? DragFile => !HasClip ? null
        : _prepared is { } p && p.Mb == _copyMb && Math.Abs(p.Start - _trimStart) < 0.001 && Math.Abs(p.End - _trimEnd) < 0.001 ? p.Path
        : NeedsH264 ? null
        : _clip;

    /// <summary>The clip is HEVC: dragged as H.264 (<see cref="SharePlanner.PlaysEverywhere"/>), never as it is.</summary>
    bool NeedsH264 => _info != null && _picture == null && !SharePlanner.PlaysEverywhere(_info.VideoCodec, _info.Hdr);

    /// <summary>
    /// The clip is not H.264 (AV1, HEVC): copied and sent to the phone as H.264 (<see cref="SharePlanner.PlaysOnPhones"/>);
    /// an AV1 drag stays the clip itself, for editors.
    /// </summary>
    bool NeedsH264ForPhones => _info != null && _picture == null && !SharePlanner.PlaysOnPhones(_info.VideoCodec, _info.Hdr);

    /// <summary>A drag with nothing to drag yet (an HEVC clip): its H.264 copy is made, with the tile's ring, for the next drag.</summary>
    public void PrepareDrag()
    {
        if (NeedsH264 && _copyCts == null && !_clipCopying && DragFile == null)
            CopyClip();
    }

    public bool IsCopyConverting => _copyCts != null;
    public double CopyProgress => _copyProgress;
    public string CopyPercent => $"{(int)(_copyProgress * 100)}%";

    ShareSpec CopySpec => SharePlanner.CopySpec(_copyMb);

    /// <summary>The longest cut any picture fits in the size (kept until the size or the clip changes: read on every drag move).</summary>
    double CopyFits
    {
        get
        {
            if (_fits.Mb != _copyMb || !ReferenceEquals(_fits.Info, _info))
                _fits = (_copyMb, _info, _info == null ? double.PositiveInfinity : SharePlanner.SecondsThatFit(CopySpec, _info.Width, _info.Height, false));
            return _fits.Seconds;
        }
    }
    (int Mb, MediaInfo? Info, double Seconds) _fits = (-1, null, 0);

    /// <summary>The cut's share of the file: about what it takes as it is.</summary>
    bool FitsAsItIs => _info != null
        && (_trimEnd - _trimStart) / Math.Max(0.001, _info.Duration) * _info.Bytes <= CopySpec.MaxBytes * SharePlanner.SizeMargin;

    /// <summary>The cut is longer than any picture fits in the size.</summary>
    bool TooLongForSize => HasVideo && !FitsAsItIs && _trimEnd - _trimStart > CopyFits;

    /// <summary>"Only the last N s fit", once that size was picked (null when it fits).</summary>
    public string? CopyTooLong => _copySizePicked && TooLongForSize
        ? Text.Format("share.copyTooLong", (int)CopyFits, SizeLabel(_copyMb))
        : null;

    void TrimToFit() => TrimTo(CopyFits);

    /// <summary>Shortens the cut to <paramref name="seconds"/> (whole ones), keeping its end: that is where the moment is.</summary>
    void TrimTo(double seconds)
    {
        double fit = Math.Floor(seconds);
        SetTrim(_trimEnd - fit, _trimEnd, _trimEnd - fit);
    }

    /// <summary>The video's cut on the clipboard at Copy's size (a cut too long for it waits for a shorter one).</summary>
    void CopyClip()
    {
        if (_info == null || _clipCopying)
            return;
        if (!FitsAsItIs || NeedsH264ForPhones)
        {
            if (!TooLongForSize)
                CopyAtSize(_copyMb);
            return;
        }
        string source = _clip;
        if (WholeClip)
        {
            // The whole clip: the file itself goes on the clipboard, like copying it in File Explorer.
            ShowCopied(_host.CopyToClipboard(source, null));
            return;
        }
        double start = _trimStart, end = _trimEnd;
        string target = ShareFiles.CopyTarget(_host.SharedFolder, _clip, start, end);
        _clipCopying = true;
        RaiseCopy();
        // The panel closed or on another clip by the time the cut is made: nothing goes on the clipboard behind the user's
        // back, and no "failed" over another clip (review 2026-11-14).
        string clip = _clip;
        bool Current() => _isOpen && _clip == clip;
        _host.Run(() =>
        {
            try
            {
                var result = _host.Cut(source, target, start, end, new InlineProgress(_ => { }), CancellationToken.None);
                _host.Post(() =>
                {
                    _clipCopying = false;
                    if (!Current())
                        return;
                    ShowCopied(_host.CopyToClipboard(result.Path, null));
                });
            }
            catch (Exception e)
            {
                _host.Post(() =>
                {
                    _clipCopying = false;
                    if (Current())
                        Fail(e);
                });
            }
        });
    }

    /// <summary>
    /// Converts the cut to fit <paramref name="mb"/> (the picture and sound made smaller), then puts it on the clipboard, or
    /// on the phone's card when it is made for the phone.
    /// </summary>
    async void CopyAtSize(int mb)
    {
        double start = _trimStart, end = _trimEnd;
        bool toPhone = _toPhone;
        var spec = SharePlanner.CopySpec(mb);
        var cts = _copyCts = new CancellationTokenSource();
        _copyProgress = 0;
        _clipCopying = true;
        RaiseCopy();
        try
        {
            var result = await ConvertAsync(ShareFiles.CopyTarget(_host.SharedFolder, _clip, start, end, mb), SharePlanner.CopyPlan(mb, _info!, start, end - start),
                spec.MaxBytes, p =>
                {
                    if (_copyCts != cts)
                        return;
                    if (toPhone)
                    {
                        _phoneProgress = p;
                        Raise(nameof(PhoneStatus));
                        return;
                    }
                    _copyProgress = p;
                    Raise(nameof(CopyProgress));
                    Raise(nameof(CopyPercent));
                }, cts.Token);
            if (!EndCopy(cts))
                return;
            _prepared = (mb, start, end, result.Path);
            if (toPhone)
            {
                _toPhone = false;
                ShowPhone(result.Path);
                return;
            }
            ShowCopied(_host.CopyToClipboard(result.Path, null));
        }
        catch (OperationCanceledException)
        {
            _toPhone = false;
            EndCopy(cts);
        }
        catch (Exception e)
        {
            _toPhone = false;
            if (!EndCopy(cts))
                return;
            if (toPhone)
                ClosePhone(); // the panel says what went wrong
            Fail(e);
        }
    }

    /// <summary>A copy to a size ended; true when it still counts (not stopped, the panel not moved on).</summary>
    bool EndCopy(CancellationTokenSource cts)
    {
        if (_copyCts != cts)
            return false;
        _copyCts = null;
        _clipCopying = false;
        RaiseCopy();
        return !cts.IsCancellationRequested;
    }

    /// <summary>"Copied" for a moment, only when it was (another app holding the clipboard: nothing shown, Copy works again).</summary>
    void ShowCopied(bool copied)
    {
        if (!copied)
            return;
        int show = ++_copiedShow;
        _clipCopied = true;
        RaiseCopy();
        _host.After(TimeSpan.FromSeconds(1.8), () =>
        {
            if (show != _copiedShow)
                return;
            _clipCopied = false;
            RaiseCopy();
        });
    }

    void RaiseCopy()
    {
        Raise(nameof(IsCopying));
        Raise(nameof(IsCopied));
        Raise(nameof(IsCopyConverting));
        Raise(nameof(CopyProgress));
        Raise(nameof(CopyPercent));
        Raise(nameof(CopyTooLong));
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>Puts <paramref name="emoji"/> in the caption over the selection (or at the caret); returns the caret after it.</summary>
    public int InsertEmoji(string emoji, int selectionStart, int selectionLength)
    {
        int start = Math.Clamp(selectionStart, 0, _caption.Length);
        int length = Math.Clamp(selectionLength, 0, _caption.Length - start);
        Caption = _caption[..start] + emoji + _caption[(start + length)..];
        // The box shows it now (typing in the box needs no such call: the box is where the text came from).
        Raise(nameof(Caption));
        return start + emoji.Length;
    }

    // Watching the cut
    public bool IsPlaying => _playing;
    public string PlayLabel => Text.Get(_playing ? "share.pause" : "share.play");
    /// <summary>The playhead line: while playing, or once it has moved off the start of the cut.</summary>
    public bool ShowPlayhead => _info != null && (_playing || _playhead > _trimStart + 0.05);
    /// <summary>The round play mark in the middle of the paused picture (a click on the picture plays).</summary>
    public bool ShowPlayMark => _info != null && CanEdit && !_playing;

    /// <summary>Where the playback is (or starts): seconds into the clip, always inside the cut. Setting it seeks.</summary>
    public double Playhead
    {
        get => _playhead;
        set
        {
            if (_info == null)
                return;
            _playhead = Math.Clamp(value, _trimStart, _trimEnd);
            if (_playing)
            {
                StopPlayback();
                StartPlayback();
            }
            else
            {
                _previewTime = _playhead;
                RequestPreview();
            }
            RaisePlayhead();
        }
    }

    void RaisePlayhead()
    {
        Raise(nameof(Playhead));
        Raise(nameof(ShowPlayhead));
    }

    /// <summary>From the playhead to the end of the cut; from the start when the playhead is at the end.</summary>
    void StartPlayback()
    {
        if (_info == null || _playing)
            return;
        double from = _playhead >= _trimStart && _playhead < _trimEnd - 0.05 ? _playhead : _trimStart;
        int session = ++_playSession;
        _playing = true;
        _playhead = from;
        int height = (int)Math.Round(PreviewPixels / PreviewAspect) & ~1;
        BitmapSource? picture = null;
        _playedOnCard = false;
        picture = _host.Play(_clip, from, _trimEnd, PreviewPixels, height, t =>
        {
            if (session != _playSession)
                return;
            _playedOnCard = picture == null;
            // The player's picture replaces the still once its first frame is in (no black flash).
            if (picture != null && _previewFrame != picture)
            {
                _previewFrame = picture;
                Raise(nameof(PreviewFrame));
            }
            _playhead = Math.Clamp(t, _trimStart, _trimEnd);
            RaisePlayhead();
        }, _ =>
        {
            if (session != _playSession)
                return;
            _playing = false;
            ShowWhereItStopped(picture);
            RaisePlayback();
        });
        RaisePlayback();
    }

    void StopPlayback()
    {
        if (!_playing)
            return;
        _playSession++;
        _playing = false;
        _host.StopPlaying();
        if (_previewFrame == null || _playedOnCard)
            ShowWhereItStopped(null);
        RaisePlayback();
    }

    bool _playedOnCard;

    /// <summary>Played on the card there is no picture to keep when it stops: the still at that moment takes over.</summary>
    void ShowWhereItStopped(BitmapSource? picture)
    {
        if (picture != null)
            return;
        _previewTime = _playhead;
        RequestPreview();
    }

    void RaisePlayback()
    {
        Raise(nameof(IsPlaying));
        Raise(nameof(PlayLabel));
        Raise(nameof(ShowPlayMark));
        RaisePlayhead();
    }

    /// <summary>Small frames along the whole clip under the trim bar (filled in as they are read).</summary>
    public System.Collections.ObjectModel.ObservableCollection<BitmapSource?> Filmstrip { get; } = [];
    public const int FilmstripFrames = 10;

    /// <summary>The frame at the handle being moved (or the start), shown in the big preview.</summary>
    public BitmapSource? PreviewFrame => _picture?.Image ?? _previewFrame ?? _thumbnail;
}
