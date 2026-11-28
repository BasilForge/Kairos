using System.ComponentModel;
using System.IO;
using System.Windows.Input;
using System.Windows.Media;
using Kairos.App;
using Kairos.Engine;
using Kairos.Engine.Share;

namespace Kairos.Ui;

/// <summary>
/// The Library's chosen clips and pictures sent to the phone in one go: a video a phone cannot play (AV1, HEVC, HDR) is made
/// H.264 first, into Shared, as Share does for one clip; then one code hands them all over (<see cref="PhoneServer"/>). Its
/// card is <see cref="PhoneCard"/>, bound by the same names as the Share panel's.
/// </summary>
public sealed class PhoneBatchViewModel(IShareHost host) : INotifyPropertyChanged
{
    enum View { Preparing, Code, Opened, Saving, Saved, Expired, Failed }

    /// <summary>How long a code works, as for one clip.</summary>
    static readonly TimeSpan Life = TimeSpan.FromMinutes(10);

    View _view;
    double _progress;
    /// <summary>While preparing: the video being made for phones (from 1) and how many are; once shown: how many the phone saved.</summary>
    int _making, _toMake, _saved;
    List<PhoneFile> _files = [];
    PhoneServer? _phone;
    CancellationTokenSource? _cts;
    ICommand? _renew, _close;

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool ShowingPhone { get; private set; }

    /// <summary>"Send 5 files to the phone".</summary>
    public string PhoneTitle { get; private set; } = "";

    /// <summary>"3 clips · 2 screenshots · 412 MB".</summary>
    public string PhoneSummary { get; private set; } = "";

    public ImageSource? PhoneCode { get; private set; }

    public bool HasPhoneCode => PhoneCode != null;

    public bool PhoneNoNetwork { get; private set; }

    /// <summary>A link (Streamable) takes one video: never for several.</summary>
    public bool ShowPhoneLink => false;

    public ICommand? PhoneLinkCommand => null;

    public bool ShowPhoneRenew => _view is View.Expired or View.Saved;

    public ICommand PhoneRenewCommand => _renew ??= new RelayCommand(_ => ShowCode());

    public ICommand ClosePhoneCommand => _close ??= new RelayCommand(_ => Close());

    public string PhoneStatus => _view switch
    {
        View.Preparing => _toMake == 0 ? "" : Text.Format("share.phone.preparingMany", _making, _toMake, (int)(_progress * 100)),
        View.Code => PhoneNoNetwork ? "" : Text.Get("share.phone.help"),
        View.Opened => Text.Get("share.phone.opened"),
        View.Saving => Text.Format("share.phone.savingMany", _saved, _files.Count, (int)(_progress * 100)),
        View.Saved => Text.Get("share.phone.saved"),
        View.Expired => Text.Get("share.phone.expired"),
        _ => Text.Get("share.err.failed"),
    };

    /// <summary>The card shows at once for <paramref name="paths"/> (in the Library's order), preparing, then with its code.</summary>
    public async void Open(IReadOnlyList<string> paths)
    {
        Close();
        var cts = _cts = new CancellationTokenSource();
        Describe(paths.Count(p => ClipLibrary.KindOf(p) == ClipKind.Video), paths.Count(p => ClipLibrary.KindOf(p) == ClipKind.Picture), paths.Sum(SizeOf));
        (_view, _progress, _making, _toMake, _saved) = (View.Preparing, 0, 0, 0, 0);
        ShowingPhone = true;
        Raise();
        try
        {
            var files = await Background(() => Prepare(paths, cts));
            if (_cts != cts)
                return;
            _files = files;
            if (files.Count == 0)
            {
                _view = View.Failed;
                Raise();
                return;
            }
            // What the phone gets: a file left out is not counted, a made copy by its own size
            Describe(files.Count(f => ClipLibrary.KindOf(f.Path) == ClipKind.Video), files.Count(f => ClipLibrary.KindOf(f.Path) == ClipKind.Picture), files.Sum(f => SizeOf(f.Path)));
            ShowCode();
        }
        catch (OperationCanceledException)
        {
            // Closed while preparing.
        }
        catch (Exception e)
        {
            if (_cts != cts)
                return;
            ObsLog.Warn("phone: the chosen files could not be prepared: " + e.Message);
            _view = View.Failed;
            Raise();
        }
    }

    void Describe(int clips, int shots, long bytes)
    {
        PhoneTitle = Text.Format("share.phone.many", Text.Count("count.files", clips + shots));
        PhoneSummary = string.Join(" · ", new[] { clips > 0 ? Text.Count("count.clips", clips) : null, shots > 0 ? Text.Count("count.shots", shots) : null,
            Text.Ltr(SettingsViewModel.FormatSize(bytes)) }.OfType<string>());
    }

    /// <summary>
    /// In the background: each file as the phone gets it. A video it cannot play is made H.264 at its own size; one that
    /// cannot be read or made is left out (said in the log), the rest still go.
    /// </summary>
    List<PhoneFile> Prepare(IReadOnlyList<string> paths, CancellationTokenSource cts)
    {
        var infos = paths.Select(p => ClipLibrary.KindOf(p) == ClipKind.Video ? Probe(p) : null).ToList();
        bool Plays(MediaInfo info) => SharePlanner.PlaysOnPhones(info.VideoCodec, info.Hdr);
        // A copy made already (a drag, the share panel, the last batch) and not older than the clip goes as it is
        string? Ready(string path, MediaInfo info)
        {
            string copy = ShareFiles.CopyTarget(host.SharedFolder, path, 0, info.Duration);
            return File.Exists(copy) && File.GetLastWriteTimeUtc(copy) >= File.GetLastWriteTimeUtc(path) && SizeOf(copy) <= SharePlanner.CopySpec(0).MaxBytes
                ? copy : null;
        }
        int toMake = paths.Where((p, i) => infos[i] is { } info && !Plays(info) && Ready(p, info) == null).Count();
        var files = new List<PhoneFile>();
        int made = 0;
        for (int i = 0; i < paths.Count; i++)
        {
            cts.Token.ThrowIfCancellationRequested();
            string path = paths[i], name = Path.GetFileNameWithoutExtension(path);
            if (infos[i] is not { } info)
            {
                if (ClipLibrary.KindOf(path) == ClipKind.Picture)
                    files.Add(new(path, name));
                continue;
            }
            if (Plays(info))
            {
                files.Add(new(path, name));
                continue;
            }
            if (Ready(path, info) is { } ready)
            {
                files.Add(new(ready, name));
                continue;
            }
            int making = ++made;
            void Report(double p) => host.Post(() =>
            {
                if (_cts != cts)
                    return;
                (_making, _toMake, _progress) = (making, toMake, p);
                Raise(nameof(PhoneStatus));
            });
            Report(0);
            try
            {
                var copy = host.Transcode(path, ShareFiles.CopyTarget(host.SharedFolder, path, 0, info.Duration), SharePlanner.CopyPlan(0, info, 0, info.Duration),
                    SharePlanner.CopySpec(0).MaxBytes, new InlineProgress(Report), cts.Token);
                files.Add(new(copy.Path, name));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                ObsLog.Warn("phone: a clip could not be made for phones: " + e.Message);
            }
        }
        return files;
    }

    MediaInfo? Probe(string path)
    {
        try
        {
            return host.Probe(path);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            ObsLog.Warn("phone: a clip could not be read: " + e.Message);
            return null;
        }
    }

    static long SizeOf(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return 0;
        }
    }

    Task<T> Background<T>(Func<T> work)
    {
        var done = new TaskCompletionSource<T>();
        host.Run(() =>
        {
            try
            {
                var result = work();
                host.Post(() => done.TrySetResult(result));
            }
            catch (OperationCanceledException)
            {
                host.Post(() => done.TrySetCanceled());
            }
            catch (Exception e)
            {
                host.Post(() => done.TrySetException(e));
            }
        });
        return done.Task;
    }

    /// <summary>A code for the prepared files (again after it expired or was used).</summary>
    void ShowCode()
    {
        _phone?.Dispose();
        var server = _phone = host.StartPhone(_files, PhoneTitle, Text.Get("share.phone.save"), Text.Format("share.phone.saveAll", _files.Count), Life);
        PhoneNoNetwork = server == null;
        PhoneCode = server == null ? null : PhoneQr.Make(server.Url);
        (_view, _saved, _progress) = (View.Code, 0, 0);
        if (server != null)
        {
            server.Seen += (step, share) => host.Post(() => Seen(server, step, share));
            host.After(Life, () =>
            {
                // Saving too: the server takes no new tap after its life, so a card left "Saved 2 of 5" would offer nothing
                if (_phone != server || _view is not (View.Code or View.Opened or View.Saving))
                    return;
                _view = View.Expired;
                PhoneCode = null;
                Raise();
            });
        }
        Raise();
    }

    /// <summary>What the phone did with the code on show (an older code's news is dropped).</summary>
    void Seen(PhoneServer server, PhoneStep step, double share)
    {
        if (_phone != server || _view is not (View.Code or View.Opened or View.Saving))
            return;
        if (step == PhoneStep.Opened)
        {
            if (_view == View.Code)
                _view = View.Opened;
        }
        else if (step == PhoneStep.Saving)
            (_view, _progress, _saved) = (View.Saving, share, server.SavedCount);
        else
        {
            _view = View.Saved;
            PhoneCode = null; // the server took its last device
            ObsLog.Info(FormattableString.Invariant($"phone: saved {_files.Count} files"));
        }
        Raise();
    }

    /// <summary>The card goes: preparing stops, the server with it.</summary>
    public void Close()
    {
        _cts?.Cancel();
        _cts = null;
        _phone?.Dispose();
        _phone = null;
        ShowingPhone = false;
        PhoneCode = null;
        Raise();
    }

    /// <summary>The card as it looks in each state, with no server started: phone-many, -preparing, -saving, -saved.</summary>
    internal void ShowForRender(string state)
    {
        Describe(3, 2, 412_000_000);
        _files = [.. Enumerable.Range(0, 5).Select(i => new PhoneFile("", ""))];
        (_view, _making, _toMake, _saved, _progress) = state switch
        {
            "phone-many-preparing" => (View.Preparing, 2, 3, 0, 0.42),
            "phone-many-saving" => (View.Saving, 0, 0, 2, 0.42),
            "phone-many-saved" => (View.Saved, 0, 0, 5, 1.0),
            _ => (View.Code, 0, 0, 0, 0.0),
        };
        PhoneCode = _view is View.Code or View.Saving ? PhoneQr.Make("http://192.168.1.2:50000/00000000000000000000000000000000") : null;
        ShowingPhone = true;
        Raise();
    }

    void Raise(string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
