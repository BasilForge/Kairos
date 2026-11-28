using System.Collections.Specialized;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;
using Kairos.Engine.Share;
using Kairos.Settings;

namespace Kairos.Ui;

/// <summary>The share panel's link to the real world: OBS's FFmpeg next to Kairos, the clipboard, the browser.</summary>
public sealed class WpfShareHost(Action<ShareSettings> remember, Func<string> clipsFolder) : IShareHost
{
    public string Folder => ShareFiles.DefaultFolder;

    /// <summary>The clips folder's Shared (the default clips folder before the engine has said which one it uses).</summary>
    public string SharedFolder => ShareFiles.SharedIn(clipsFolder() is { Length: > 0 } clips ? clips : OutputSettings.DefaultFolder);

    public MediaInfo Probe(string clip) => ClipTranscoder.Probe(clip);

    readonly PreparedFiles _prepared = new();

    public ShareResult Transcode(string source, string target, SharePlan plan, long maxBytes, IProgress<double> progress, CancellationToken ct)
    {
        ShareFiles.Clean(Folder, DateTime.Now);
        if (_prepared.Find(source, plan, maxBytes) is { } kept)
        {
            Engine.ObsLog.Info(App.LogLines.ShareKept(kept.Bytes));
            progress.Report(1);
            return kept;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var took = Stopwatch.StartNew();
        try
        {
            var result = ClipTranscoder.Transcode(source, target, plan, maxBytes, progress, ct);
            Engine.ObsLog.Info(App.LogLines.ShareConverted(plan.Width, plan.Height, plan.Fps, plan.VideoBitrate, result.Bytes, result.Encoder, took.Elapsed, result.Passes));
            _prepared.Remember(source, plan, result);
            return result;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Engine.ObsLog.Warn(App.LogLines.ShareFailed("conversion", e, took.Elapsed));
            throw;
        }
    }

    public ShareResult Cut(string source, string target, double start, double end, IProgress<double> progress, CancellationToken ct)
    {
        ShareFiles.Clean(Folder, DateTime.Now);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var took = Stopwatch.StartNew();
        try
        {
            var result = ClipCutter.Cut(source, target, start, end, progress, ct);
            Engine.ObsLog.Info(App.LogLines.ShareCut(end - start, result.Bytes));
            return result;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Engine.ObsLog.Warn(App.LogLines.ShareFailed("cut", e, took.Elapsed));
            throw;
        }
    }

    public void After(TimeSpan delay, Action action)
    {
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = delay };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            action();
        };
        timer.Start();
    }

    public SharePicture? ReadPicture(string path) =>
        PictureClipboard.TryLoad(path) is { } image && File.Exists(path)
            ? new SharePicture(image, image.PixelWidth, image.PixelHeight, new FileInfo(path).Length)
            : null;

    public ShareResult MakeJpeg(string source, string target, long maxBytes) => PictureJpeg.Make(source, target, maxBytes);

    public bool CopyPicture(string path) => PictureClipboard.Copy(path);

    public bool CopyToClipboard(string? file, string? text)
    {
        var data = new DataObject();
        if (file != null)
            data.SetFileDropList(new StringCollection { file });
        if (!string.IsNullOrEmpty(text))
            data.SetText(text, TextDataFormat.UnicodeText);
        // Another app can hold the clipboard for a moment; a few short retries cover it.
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                Clipboard.SetDataObject(data, copy: true);
                return true;
            }
            catch (COMException)
            {
                Thread.Sleep(60);
            }
        }
        Engine.ObsLog.Warn("share: the clipboard stayed held by another app, nothing copied");
        return false;
    }

    public void Launch(string target) => App.ShellPaths.Open(target);

    /// <summary>Each post's end goes in the log (how, after how long), and a sign-in asked for once: never a link or an account.</summary>
    public async Task<PublishOutcome> Publish(SharePlatform platform, string file, string caption, Action<string> status, CancellationToken ct)
    {
        var took = Stopwatch.StartNew();
        bool askedSignIn = false;
        void Status(string key)
        {
            if (key == "share.pub.login" && !askedSignIn)
            {
                askedSignIn = true;
                Engine.ObsLog.Info($"publish: {platform} asked to sign in");
            }
            status(key);
        }
        try
        {
            var outcome = ShareSites.Available ? await ShareSites.Publish(platform, file, caption, Status, ct) : InBrowser(platform, file, caption);
            Engine.ObsLog.Info(App.LogLines.Published(platform.ToString(), outcome.Result.ToString(), outcome.Detail, took.Elapsed));
            return outcome;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Engine.ObsLog.Warn(App.LogLines.PublishFailed(platform.ToString(), e, took.Elapsed));
            throw;
        }
    }

    /// <summary>No WebView2 runtime: the site in the normal browser with the file on the clipboard, finished by hand.</summary>
    PublishOutcome InBrowser(SharePlatform platform, string file, string caption)
    {
        CopyToClipboard(file, null);
        Launch(SharePlanner.OpenTarget(platform, caption));
        return new PublishOutcome(PublishResult.NeedsUser, Detail: "browser");
    }

    public void RevealSite(SharePlatform platform) => ShareSites.Reveal(platform);

    public void ShowInFolder(string path) => App.ShellPaths.ShowInExplorer(path);

    public void Remember(ShareSettings prefs) => remember(prefs);

    // Frames for the trim bar and preview: one background reader, the newest preview first, the strip in between.
    sealed class FrameWork(string clip, double[] times, int width, bool exact, Action<int, BitmapSource?> done)
    {
        public readonly string Clip = clip;
        public readonly double[] Times = times;
        public readonly int Width = width;
        public readonly bool Exact = exact;
        public readonly Action<int, BitmapSource?> Done = done;
        public int Next;
    }

    readonly object _frameLock = new();
    readonly AutoResetEvent _frameSignal = new(false);
    FrameWork? _preview, _strip;
    bool _release;
    Thread? _frameThread;
    FrameGrabber? _grabber;
    string? _grabberClip;

    public void GrabFrames(string clip, double[] times, int width, bool exact, Action<int, BitmapSource?> done)
    {
        lock (_frameLock)
        {
            var work = new FrameWork(clip, times, width, exact, done);
            if (times.Length == 1)
                _preview = work;
            else
                _strip = work;
            _release = false;
            _frameThread ??= new Thread(FrameLoop) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Kairos frames" };
            if (!_frameThread.IsAlive)
                _frameThread.Start();
        }
        _frameSignal.Set();
    }

    // Watching the cut: one player at a time, its pictures shown on each screen refresh.
    PreviewPlayer? _player;
    GpuVideo? _video;
    ScreenPace? _pace;

    /// <summary>Makes the picture on the card (set by the panel when it opens).</summary>
    internal Func<double, GpuVideo?>? CardFor { get; set; }

    public BitmapSource? Play(string clip, double from, double to, int width, int height, Action<double> position, Action<string?> ended)
    {
        StopPlaying();
        try
        {
            ClipTranscoder.RequireLoaded();
        }
        catch (ShareException e)
        {
            ended(e.Message);
            return null;
        }
        _video?.Dispose();
        _video = CardFor?.Invoke(width / (double)Math.Max(1, height));
        if (_video != null)
            _video.Lost += () =>
            {
                StopPlaying();
                ended(null); // the panel knows it stopped; the next press plays the processor's way only if the card is still gone
            };
        PreviewPlayer? player = null;
        player = new PreviewPlayer(clip, from, to, width, height, mute: false, position, failure =>
        {
            if (_player == player)
                StopPlaying();
            ended(failure);
        }, video: _video);
        player.Volume = _volume;
        _player = player;
        _pace ??= new ScreenPace(() => _player?.Tick(), () => _player?.Due() ?? false);
        return player.Picture;
    }

    double _volume = 1;

    public void SetPlaybackVolume(double volume)
    {
        _volume = volume;
        if (_player != null)
            _player.Volume = volume;
    }

    public void StopPlaying()
    {
        _pace?.Dispose();
        _pace = null;
        var player = _player;
        _player = null;
        player?.Dispose();
        _video?.Dispose();
        _video = null;
    }

    public void ReleaseFrames()
    {
        lock (_frameLock)
        {
            _preview = _strip = null;
            _release = true;
        }
        _frameSignal.Set();
    }

    void FrameLoop()
    {
        while (true)
        {
            _frameSignal.WaitOne();
            while (true)
            {
                FrameWork? work;
                int index;
                lock (_frameLock)
                {
                    if (_release)
                    {
                        _grabber?.Dispose();
                        _grabber = null;
                        _grabberClip = null;
                        _release = false;
                    }
                    if (_preview != null)
                    {
                        work = _preview;
                        index = 0;
                        _preview = null;
                    }
                    else if (_strip != null && _strip.Next < _strip.Times.Length)
                    {
                        work = _strip;
                        index = _strip.Next++;
                    }
                    else
                        break;
                }
                BitmapSource? image = null;
                try
                {
                    if (_grabberClip != work.Clip)
                    {
                        _grabber?.Dispose();
                        _grabber = null;
                        _grabber = new FrameGrabber(work.Clip);
                        _grabberClip = work.Clip;
                    }
                    if (_grabber!.Grab(work.Times[index], work.Width, work.Exact) is { } frame)
                    {
                        var bitmap = frame.ToBitmap();
                        image = bitmap;
                    }
                }
                catch (Exception e) when (e is ShareException or InvalidOperationException or IOException)
                {
                    Engine.ObsLog.Warn("share frames: " + e.Message);
                }
                Post(() => work.Done(index, image));
            }
        }
    }

    public void Post(Action action) => System.Windows.Application.Current?.Dispatcher.BeginInvoke(action);

    /// <summary>Below-normal priority so a game running at the same time keeps the CPU.</summary>
    public void Run(Action work) =>
        new Thread(() => work()) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Kairos share" }.Start();

    public PhoneServer? StartPhone(IReadOnlyList<PhoneFile> files, string title, string saveWord, string saveAllWord, TimeSpan life) =>
        PhoneServer.Start(files, title, saveWord, saveAllWord, life);

    public bool IsLocal(string path) => App.CloudFiles.IsLocal(path);

    public bool StartsOnKeyFrame(string clip, double start, double fps) => ClipCutter.StartsOnKeyFrame(clip, start, fps);

    public IReadOnlyList<SharedLink> ReadLinks()
    {
        try
        {
            return File.Exists(ShareLinks.DefaultPath) ? ShareLinks.Parse(File.ReadAllText(ShareLinks.DefaultPath), DateTime.UtcNow) : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public void SaveLinks(IReadOnlyList<SharedLink> links)
    {
        string path = ShareLinks.DefaultPath, temp = path + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(temp, ShareLinks.Format(links));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Only the offer to copy a link again is lost.
        }
    }
}
