using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Kairos.App;
using Kairos.Engine.Audio;
using Kairos.Engine.Share;

namespace Kairos.Ui.Edit;

/// <summary>
/// A clip in Kairos's own player (it opened the Windows player before): play/pause, seek, mute, and Edit at the top.
/// The player and the frame reader run only while it is open; closing frees both, so the clip can be deleted next.
/// </summary>
public partial class VideoViewer : UserControl, IFullScreenStage
{
    readonly PlayerSession _session = new();

    /// <summary>Pictures the player has shown (the measuring harness).</summary>
    internal int FramesShown => _session.FramesShown;
    ClipItem? _item;
    FrameGrabber? _grabber;
    ViewerPlayback? _playback;
    int _clipWidth, _clipHeight;
    bool _settingSeek, _muted;
    readonly Reveal _bar, _top;
    /// <summary>The top strip's place in a window, beside the window's buttons (as the page has it).</summary>
    readonly Thickness _topMargin;
    readonly Spring _opening;
    readonly TranslateTransform _frameMove = new();
    readonly ScaleTransform _frameScale = new();
    FrameworkElement? _fromCard;
    bool _closing;
    static readonly TimeSpan StillAfter = TimeSpan.FromSeconds(2.5);
    readonly DispatcherTimer _idle = new() { Interval = StillAfter };
    long _lastWake;
    Point _lastMouse;
    bool _menuOpen, _positionBehind;
    TrackLayout? _tracks;
    /// <summary>Opens the clip on another thread, one at a time: one opened after Next, Previous or a close is let go, unseen.</summary>
    readonly LatestOpen<OpenResult> _opener;
    /// <summary>A delete waits this long at most for a clip still opening to let go of the file.</summary>
    internal static readonly TimeSpan LetGoWithin = TimeSpan.FromSeconds(2);
    /// <summary>Play pressed while the clip opened: it plays once it is open, so a Space or a click is never lost.</summary>
    bool _playWhenReady;
    /// <summary>The card's picture over the clip's own while it opens: it fades once the clip's first picture is there.</summary>
    readonly Spring _veilFade;

    /// <summary>The clip is open: its player, its reader and its first picture are there (the harness waits for it).</summary>
    internal bool Ready => _playback != null;

    public VideoViewer()
    {
        InitializeComponent();
        _bar = new Reveal(Bar);
        _top = new Reveal(TopBar, rise: -10, shown: true);
        // The picture grows and shrinks as a picture of itself; the bar over it stays live (it fades in and out meanwhile).
        _opening = new Spring(ApplyOpening, 540, 45) { Tolerance = 0.002, Cached = FramePicture };
        _veilFade = new Spring(v => Veil.Opacity = v, 900, 60);
        _opener = new LatestOpen<OpenResult>(Opened, open => Dispatcher.BeginInvoke(open));
        Frame.RenderTransformOrigin = new Point(0, 0);
        Frame.RenderTransform = new TransformGroup { Children = [_frameScale, _frameMove] };
        _idle.Tick += (_, _) => OnStill();
        ShowPlaying(false);
        ShowMuted(false);
        // Each button's tooltip names its key too, read from the keys themselves (KeyFor): the two never disagree.
        SetTip(CloseButton, Text.Get("editor.back"), "Close");
        SetTip(ShareButton, Text.Get("clips.share"), "Share");
        SetTip(EditButton, Text.Get("viewer.edit"), "Edit");
        SetTip(KeepButton, Text.Get("clips.keepTip"), "Keep");
        SetTip(DeleteButton, Text.Get("clips.recycle"), "Delete");
        SetTip(PrevButton, Text.Get("viewer.previous"), "Previous");
        SetTip(NextButton, Text.Get("viewer.next"), "Next");
        SetTip(FullButton, Text.Get("viewer.fullScreen"), "Full");
        _topMargin = TopBar.Margin;
    }

    public event Action<ClipItem>? ShareRequested, ShowRequested, DeleteRequested, EditRequested;

    /// <summary>The loudness Kairos's players share (the share panel's preview too), read as a clip opens.</summary>
    public Func<(double Volume, bool Muted)>? StartVolume { get; set; }

    /// <summary>A clip was let go with another loudness than it opened with: kept for the next one.</summary>
    public event Action<double, bool>? VolumeChosen;

    (double Volume, bool Muted) _openedVolume = (1, false);

    /// <summary>Clips play again from the start at their end (for this run of Kairos, every clip).</summary>
    bool _loop;

    /// <summary>The window fills the whole screen (true), or goes back as it was (false).</summary>
    public event Action<bool>? FullScreenChanged;

    /// <summary>The clip a step (+1 next, -1 before) away in the Library, or null; set by the window.</summary>
    public Func<ClipItem, int, ClipItem?>? Neighbor { get; set; }

    bool _full;
    readonly FullScreenMotion _fullMotion = new();
    double _fps;

    public bool IsOpen => _item != null;

    /// <summary>The picture on the card, while the viewer is open; null: the processor's way.</summary>
    GpuVideo? _video;

    /// <summary>Opens the picture on the card for this clip's shape (once a clip is known, the viewer laid out); a card that cannot do it leaves the processor's way.</summary>
    void FitVideo()
    {
        if (_clipWidth <= 0 || _clipHeight <= 0)
            return;
        double aspect = _clipWidth / (double)_clipHeight;
        if (_video != null)
            _video.Aspect = aspect;
        else
        {
            _video = GpuVideo.Create(Video, VideoArea, aspect);
            if (_video != null)
                _video.Lost += OnVideoLost;
            _session.Video = _video;
        }
    }

    /// <summary>The card reset: the clip carries on the processor's way.</summary>
    void OnVideoLost()
    {
        bool playing = _playback?.Playing == true;
        _playback?.Pause();
        DropVideo();
        if (_item != null)
            _grabber = new FrameGrabber(_item.Path);
        if (_playback != null)
        {
            Video.Source = Still(_playback.Position);
            if (playing)
                _playback.Play();
        }
    }

    void DropVideo()
    {
        _session.Stop();
        _session.Video = null;
        _grabber?.Dispose();
        _grabber = null;
        _video?.Dispose();
        _video = null;
    }

    /// <param name="from">The picture of the card it was opened from (by mouse or keys): it grows out of it. None: no motion.</param>
    public void Show(ClipItem item, FrameworkElement? from = null)
    {
        var card = from;
        Release(); // not Hide: the next clip stays in full screen
        _item = item;
        if (StartVolume != null)
        {
            _openedVolume = StartVolume();
            VolumeBar.Value = _openedVolume.Volume;
            ShowMuted(_openedVolume.Muted);
        }
        Heading.Text = item.TitleText;
        Meta.Text = item.Meta;
        item.PropertyChanged += OnItemChanged;
        ShowKept();
        _tracks = null;
        _clipWidth = _clipHeight = 0;
        // The card's picture at once, and over it until the clip's own first picture is there: the clip opens on another
        // thread (reading it, its first picture and the card's device held this thread about 75 ms before the motion's first frame).
        Video.Source = item.Thumbnail;
        Veil.Source = item.Thumbnail;
        _veilFade.Jump(item.Thumbnail != null ? 1 : 0);
        Seek.IsEnabled = PlayButton.IsEnabled = SpeedButton.IsEnabled = false;
        SoundButton.Visibility = Visibility.Collapsed;
        SpeedText.Text = SpeedLabel(1);
        Visibility = Visibility.Visible;
        FullScreenMotion.Warm();
        UpdateLayout(); // once: the frame's size for the motion's first step, and the room the picture has
        ShowPosition();
        PrevButton.IsEnabled = Neighbor?.Invoke(item, -1) != null;
        NextButton.IsEnabled = Neighbor?.Invoke(item, +1) != null;
        Dispatcher.BeginInvoke(() => Frame.Focus(), DispatcherPriority.Input);
        _fromCard = item.Thumbnail != null ? card : null; // no picture to grow from it: it opens in place
        _closing = false;
        if (_fromCard != null)
        {
            _opening.Jump(0);
            _opening.To(1);
        }
        else
            _opening.Jump(1);
        Wake(); // Next or Previous under a still mouse: the bar stays under it
        // Read on this thread: how WPF draws, and the room the picture has in screen pixels.
        bool onCard = GpuVideo.CardCanShow;
        var dpi = VisualTreeHelper.GetDpi(this);
        double areaWidth = VideoArea.ActualWidth * dpi.DpiScaleX, areaHeight = VideoArea.ActualHeight * dpi.DpiScaleY;
        string path = item.Path;
        _opener.Want(path, () => OpenClip(path, onCard, areaWidth, areaHeight)); // Next held: the one running, then the latest
    }

    /// <summary>A clip opened off the window's thread: what it is, its reader, and its first picture (on the card, or in memory).</summary>
    internal sealed record OpenResult(MediaInfo? Info, FrameGrabber? Grabber, Engine.Gpu.FrameTexture? OnCard, BitmapSource? Still, bool Card,
        IReadOnlyList<double>? Marks = null) : IDisposable
    {
        public void Dispose()
        {
            OnCard?.Dispose();
            Grabber?.Dispose(); // last: the picture above is on its device
        }
    }

    /// <summary>
    /// Opens the clip on any thread: it is probed, its reader made (on the card's device when <paramref name="card"/> and the
    /// device is there) and its first picture read, on the card or at the size the room gives it. What fails leaves the rest
    /// out: FFmpeg or the file missing still opens the viewer, with its buttons and the card's picture.
    /// </summary>
    internal static OpenResult OpenClip(string path, bool card, double areaWidth, double areaHeight)
    {
        MediaInfo? info = null;
        FrameGrabber? grabber = null;
        Engine.Gpu.FrameTexture? onCard = null;
        BitmapSource? still = null;
        bool onDevice = false;
        try
        {
            info = ClipTranscoder.Probe(path);
            using var gpu = card ? Engine.Gpu.GpuDevice.Acquire() : null; // the one device the card's picture takes next
            grabber = new FrameGrabber(path, gpu);
            onDevice = gpu != null;
            if (onDevice)
                onCard = grabber.GrabOnCard(0, exact: true, null);
            else
                still = grabber.Grab(0, ViewerPlayback.PictureSize(info.Width, info.Height, areaWidth, areaHeight).Width, exact: true)?.ToBitmap();
        }
        catch (Exception e) when (e is ShareException or IOException or InvalidOperationException
                                       or System.Runtime.InteropServices.COMException or SharpGen.Runtime.SharpGenException)
        {
            // What was read so far is used.
        }
        return new OpenResult(info, grabber, onCard, still, onDevice, new Kairos.App.ClipMarks(Kairos.App.ClipMarks.DefaultPath).For(path));
    }

    /// <summary>
    /// The clip is open (on the window's thread): its reader and its first picture take over from the card's picture. Only
    /// the clip still wanted comes here: Next, Previous, a close or its motion let go of the others.
    /// </summary>
    void Opened(OpenResult opened)
    {
        if (_item is not { } item || _closing)
        {
            opened.Dispose(); // closed, or closing into its card: nothing opens behind it
            return;
        }
        double duration = 0;
        if (opened.Info is { } info)
        {
            duration = info.Duration;
            (_clipWidth, _clipHeight) = (info.Width, info.Height);
            _fps = info.Fps;
            _tracks = TrackLayout.Of(info);
            if (opened.Card)
                FitVideo();
        }
        _grabber = opened.Grabber;
        if (_video != null && opened.OnCard != null)
            _video.Swap(opened.OnCard)?.Dispose();
        else
        {
            opened.OnCard?.Dispose();
            // A reader on the card whose picture the card could not show after all (rare) gives one the processor's way.
            var still = opened.Still ?? (opened.Card ? Still(0) : null);
            if (still != null)
                Video.Source = still;
        }
        _veilFade.To(0);
        // What the clip really is: the picture is judged against it
        Meta.Text = _clipHeight > 0 ? $"{item.Meta}  •  {_clipHeight}p  •  {Math.Round(_fps)} fps" : item.Meta;
        _playback = new ViewerPlayback(_session, item.Path, duration, PictureSize, Still) { Loop = _loop };
        _playback.Moved += ShowPosition;
        _playback.Picture += picture =>
        {
            if (_video == null) // on the card the picture is always there
                Video.Source = picture;
        };
        _playback.PlayingChanged += ShowPlaying;
        _settingSeek = true;
        Seek.Maximum = Math.Max(0.01, duration);
        _settingSeek = false;
        _marks = duration > 0 ? opened.Marks ?? [] : [];
        PlaceTicks();
        Seek.IsEnabled = PlayButton.IsEnabled = SpeedButton.IsEnabled = duration > 0;
        SoundButton.Visibility = _tracks?.PartitionTracks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowPosition();
        if (_playWhenReady)
        {
            _playWhenReady = false;
            _playback.Play(); // asked for while it opened
        }
    }

    /// <summary>The picture's round corners at rest (none in full screen, nor while it flies from its card).</summary>
    void Round(bool on)
    {
        double r = on ? 18 : 0;
        RoundClip.SetRadius(FramePicture, r);
        RoundClip.SetRadius(Veil, r);
    }

    /// <summary>0: the picture sits on its card, the page shows behind it. 1: the player.</summary>
    void ApplyOpening(double value)
    {
        if (value >= 1)
        {
            _frameScale.ScaleX = _frameScale.ScaleY = 1;
            _frameMove.X = _frameMove.Y = 0;
            if (_full)
                Scrim.Background = Brushes.Black;
            else
                Scrim.SetResourceReference(Panel.BackgroundProperty, "Bg");
            Round(!_full);
            TopBar.Child.Opacity = 1; // its box's own fade is the strip's (Reveal): the two never write the same value
            return;
        }
        if (_fromCard is { IsVisible: true } card && Frame.ActualWidth > 0)
        {
            var from = card.TransformToVisual(this).TransformBounds(new Rect(card.RenderSize));
            var to = (Point)VisualTreeHelper.GetOffset(Frame); // where it rests: its motion is not in this
            double start = from.Width / Frame.ActualWidth, scale = start + (1 - start) * value;
            _frameScale.ScaleX = _frameScale.ScaleY = scale;
            // In the viewer's own space, which a mirrored page reads from the right: from.X is already the card's left in that space.
            _frameMove.X = (from.X - to.X) * (1 - value);
            _frameMove.Y = (from.Y - to.Y) * (1 - value);
        }
        // The page's own brush fading in: both its colours, so two colours do not flash the first over the lower part
        if (TryFindResource("Bg") is Brush page)
        {
            var veil = page.Clone();
            veil.Opacity = Math.Clamp(value, 0, 1);
            Scrim.Background = veil;
        }
        Round(false);
        TopBar.Child.Opacity = Math.Clamp(value * 2 - 1, 0, 1);
        if (_closing && value <= 0.02)
            Hide();
    }

    /// <summary>Esc, Back or a click outside: back into its card when it came from one.</summary>
    void Close()
    {
        if (_closing)
            return;
        if (_fromCard is { IsVisible: true } && !_full && !Spring.Immediate)
        {
            _closing = true;
            _opener.Cancel(); // a clip still opening is let go: it never plays behind the closing motion
            _playWhenReady = false;
            _playback?.Pause();
            _idle.Stop();
            _bar.Show(false);
            IsHitTestVisible = false;
            _opening.To(0);
        }
        else
            Hide();
    }

    void Step(int step)
    {
        if (_item != null && Neighbor?.Invoke(_item, step) is { } next)
            Show(next);
    }

    void OnPrev(object sender, RoutedEventArgs e) => Step(-1);

    void OnNext(object sender, RoutedEventArgs e) => Step(+1);

    void OnFull(object sender, RoutedEventArgs e) => MoveFull(!_full);

    // The pointer on its way to the button: the picture the motion needs is taken now, so a press starts it at once.
    void OnFullHover(object sender, MouseEventArgs e) => _fullMotion.Prepare(this, leaving: _full);

    /// <summary>Into or out of full screen with its motion, the clip playing on (the button, its keys, a double click on the picture).</summary>
    void MoveFull(bool full)
    {
        if (full == _full || _fullMotion.Running)
            return;
        if (Window.GetWindow(this) == null)
        {
            SetFull(full);
            return;
        }
        Bar.Visibility = TopBar.Visibility = Visibility.Hidden; // out of the still: it would show twice, once at each size
        _fullMotion.Run(this, full);
    }

    Window IFullScreenStage.Window => Window.GetWindow(this);

    Image IFullScreenStage.Picture => Video;

    bool IFullScreenStage.PictureReady => _video?.AtSize ?? true;

    string IFullScreenStage.Note =>
        $"{(_playback?.Playing == true ? "playing" : "paused")}, {(_video != null ? "card" : "processor")}, {_clipWidth}x{_clipHeight} {Math.Round(_fps)} fps";

    Rect IFullScreenStage.FramePixels() => FullScreenMotion.PixelsOf(Frame);

    void IFullScreenStage.Backdrop(BitmapSource? desktop, Rect desktopPixels, BitmapSource? window, Rect windowPixels)
    {
        Backdrop.Visibility = desktop != null ? Visibility.Visible : Visibility.Collapsed;
        BackdropDesktop.Source = desktop;
        BackdropWindow.Source = window;
        if (desktop == null)
            return;
        PlaceIn(BackdropDesktop, FullScreenMotion.Inside(Backdrop, desktopPixels));
        PlaceIn(BackdropDim, FullScreenMotion.Inside(Backdrop, desktopPixels));
        if (window != null)
            PlaceIn(BackdropWindow, FullScreenMotion.Inside(Backdrop, windowPixels));
    }

    static void PlaceIn(FrameworkElement element, Rect at)
    {
        Canvas.SetLeft(element, at.X);
        Canvas.SetTop(element, at.Y);
        (element.Width, element.Height) = (at.Width, at.Height);
    }

    void IFullScreenStage.Pose(Rect? pixels, double dim)
    {
        _frameScale.ScaleX = _frameScale.ScaleY = 1;
        _frameMove.X = _frameMove.Y = 0;
        BackdropDim.Opacity = dim;
        if (pixels is not { } r || Frame.ActualWidth <= 0)
            return;
        // In the viewer's own space (a mirrored one reads from the right), from where the frame rests.
        Rect want = FullScreenMotion.Inside(this, r);
        Point rests = Frame.TranslatePoint(new Point(0, 0), this);
        _frameScale.ScaleX = _frameScale.ScaleY = want.Width / Frame.ActualWidth;
        _frameMove.X = want.X - rests.X;
        _frameMove.Y = want.Y - rests.Y;
    }

    void IFullScreenStage.Jump(bool full)
    {
        SetFull(full);
        // Under the motion's cover: the strips come back once the picture has its size (Done), never at the screen's top meanwhile.
        Bar.Visibility = TopBar.Visibility = Visibility.Hidden;
    }

    void IFullScreenStage.Done()
    {
        Bar.Visibility = Visibility.Visible;
        TopBar.Visibility = _top.Shown ? Visibility.Visible : Visibility.Hidden;
    }

    /// <summary>
    /// The top strip above the picture, or (full screen) floating over its top like the controls at its foot, and shown with
    /// them: Share, Edit, the star and Delete never go away with full screen (owner, 2026-11-14).
    /// </summary>
    void PlaceTopBar(bool full)
    {
        Grid.SetRow(TopBar, full ? 1 : 0);
        Panel.SetZIndex(TopBar, full ? 5 : 0);
        TopBar.Margin = full ? new Thickness(16) : _topMargin;
        TopBar.Padding = full ? new Thickness(6, 0, 6, 0) : new Thickness(0);
        TopBar.MaxWidth = full ? Bar.MaxWidth : double.PositiveInfinity;
        TopBar.VerticalAlignment = full ? VerticalAlignment.Top : VerticalAlignment.Stretch;
        TopBar.CornerRadius = full ? Bar.CornerRadius : default;
        if (full)
            TopBar.SetResourceReference(Border.BackgroundProperty, "FloatingBar");
        else
            TopBar.ClearValue(Border.BackgroundProperty);
        OnVideo.SetArea(TopBar, full); // over the picture: Kairos's dark colours, as the bar at its foot
        _top.Show(!full || _bar.Shown);
    }

    /// <param name="quiet">Only the player's own pieces: the window leaves full screen itself, straight into the editor's size.</param>
    void SetFull(bool full, bool quiet = false)
    {
        if (full == _full)
            return;
        _full = full;
        PlaceTopBar(full);
        // Pure black and every pixel of the screen for the picture; the window's own pieces go in the window (SetFullScreen).
        ApplyOpening(1);
        Frame.Margin = VideoArea.Margin = full ? new Thickness(0) : new Thickness(12, 0, 12, 12);
        FullIcon.Kind = full ? "corners-in" : "corners-out";
        if (!quiet)
            FullScreenChanged?.Invoke(full);
        // The keys stay with the player whatever just went out of sight (they come to it through what has the focus).
        Frame.Focus();
        Wake();
        if (_video == null && _playback is { } playback)
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                if (ReferenceEquals(_playback, playback))
                    playback.SeekTo(playback.Position);
            });
    }

    // ---- The floating bar: there while the mouse is on the picture; moved away, or still while it plays, it goes.

    void OnScrimMouseMove(object sender, MouseEventArgs e)
    {
        var at = e.GetPosition(this);
        if (at == _lastMouse)
            return; // layout changes bring moves of their own: only a real one wakes it
        _lastMouse = at;
        Wake();
    }

    void OnScrimMouseLeave(object sender, MouseEventArgs e) => Wake();

    void Wake()
    {
        Frame.Cursor = Cursors.Hand;
        Scrim.Cursor = null;
        bool show = _item != null && (_full || Frame.IsMouseOver);
        ShowBar(show);
        _lastWake = Environment.TickCount64;
        if (!show || !(_full || _playback?.Playing == true))
            _idle.Stop();
        else if (!_idle.IsEnabled)
            _idle.Start();
    }

    /// <summary>The mouse has stayed still for a while.</summary>
    void OnStill()
    {
        long rest = (long)StillAfter.TotalMilliseconds - (Environment.TickCount64 - _lastWake);
        if (rest > 20)
        {
            _idle.Interval = TimeSpan.FromMilliseconds(rest); // it moved since: the rest of the time, counted from then
            return;
        }
        _idle.Interval = StillAfter;
        if (_menuOpen || Bar.IsMouseOver || _full && TopBar.IsMouseOver || _playback?.Held == true)
            return; // it asks again after that time
        _idle.Stop();
        ShowBar(false);
        if (_full)
            Frame.Cursor = Scrim.Cursor = Cursors.None;
    }

    void ShowBar(bool show)
    {
        if (_menuOpen)
            show = true;
        _bar.Show(show);
        _top.Show(show || !_full); // above the picture it stays; over it (full screen) it comes and goes with the controls
        if (show && _positionBehind)
            ShowPosition();
        if (!show)
            SeekTip.Visibility = Visibility.Collapsed;
    }

    /// <summary>The bar in view whatever the mouse does (a render of the page).</summary>
    internal void ShowControlsForPicture()
    {
        _bar.Show(true);
        ShowPosition();
    }

    void OnBarClick(object sender, MouseButtonEventArgs e) => e.Handled = true; // a click beside a button does nothing to the clip

    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        base.OnPreviewMouseWheel(e);
        if (!IsOpen || !Frame.IsMouseOver)
            return;
        NudgeVolume(e.Delta > 0);
        e.Handled = true;
    }

    public void Hide()
    {
        SetFull(false);
        Release();
    }

    /// <summary>Full screen is a matter for the window (Esc, the button, or the display changing).</summary>
    internal void LeaveFull() => SetFull(false);

    /// <summary>Lets go of the clip (it may be deleted next), staying as it is on screen.</summary>
    void Release()
    {
        _opener.Cancel(); // a clip still opening is let go when it comes
        _playWhenReady = false;
        if (_item != null && (VolumeBar.Value, _muted) != _openedVolume)
        {
            _openedVolume = (VolumeBar.Value, _muted);
            VolumeChosen?.Invoke(VolumeBar.Value, _muted);
        }
        _closing = false;
        _clickedPicture = false;
        _fromCard = null;
        _opening.Jump(1);
        IsHitTestVisible = true;
        _idle.Stop();
        ForgetSeekTip();
        _playback?.Pause();
        _playback = null;
        _bar.Show(false);
        _grabber?.Dispose();
        _grabber = null;
        if (_item != null)
            _item.PropertyChanged -= OnItemChanged;
        _item = null;
        _marks = [];
        MarkTicks.Children.Clear();
        _session.Stop();
        _session.Video = null;
        _video?.Dispose();
        _video = null;
        Video.Source = null; // lets go of the clip (it may be deleted next)
        Veil.Source = null;
        Visibility = Visibility.Collapsed;
    }

    /// <summary>The open clip's marked moments, seconds into it (<see cref="Kairos.App.ClipMarks"/>).</summary>
    IReadOnlyList<double> _marks = [];

    void OnSeekSized(object sender, SizeChangedEventArgs e) => PlaceTicks();

    /// <summary>A small light tick across the bar at each mark, where the thumb's middle stands at that time.</summary>
    void PlaceTicks()
    {
        MarkTicks.Children.Clear();
        double length = Seek.Maximum, width = Seek.ActualWidth;
        if (width <= 0)
            return;
        foreach (double x in TickPlaces(_marks, length, width))
        {
            var tick = new System.Windows.Shapes.Rectangle { Width = 2, Height = 10, RadiusX = 1, RadiusY = 1 };
            tick.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "TextPrimary"); // follows the theme
            Canvas.SetLeft(tick, x - 1);
            Canvas.SetTop(tick, (MarkTicks.ActualHeight - 10) / 2); // the canvas fills the bar's height, the slider sits in its middle
            MarkTicks.Children.Add(tick);
        }
    }

    /// <summary>Half the seek thumb's width: its middle runs from this far in to this far from the end.</summary>
    const double ThumbHalf = 9;

    /// <summary>Each mark's place on a bar <paramref name="width"/> wide for a clip of <paramref name="length"/> seconds.</summary>
    internal static IEnumerable<double> TickPlaces(IReadOnlyList<double> marks, double length, double width) =>
        length <= 0 ? [] : marks.Where(m => m >= 0 && m <= length).Select(m => ThumbHalf + m / length * Math.Max(0, width - 2 * ThumbHalf));

    /// <summary>The picture's size on screen in pixels (the viewer's middle row, inside the frame's margins).</summary>
    (int Width, int Height) PictureSize()
    {
        if (_clipWidth <= 0 || _clipHeight <= 0)
            return (1280, 720); // not probed: nothing plays
        var dpi = VisualTreeHelper.GetDpi(this);
        return ViewerPlayback.PictureSize(_clipWidth, _clipHeight, VideoArea.ActualWidth * dpi.DpiScaleX, VideoArea.ActualHeight * dpi.DpiScaleY);
    }

    /// <summary>The widest still while the bar or an arrow is held: one is read at every step, on this thread.</summary>
    const int HeldStillWidth = 1280;

    BitmapSource? Still(double seconds)
    {
        bool held = _playback?.Held == true;
        if (_video != null)
        {
            // Moving by hand: the key frame, quick. Stopped: the very picture.
            var shown = _grabber?.GrabOnCard(seconds, exact: !held, null);
            if (shown != null)
                _video.Swap(shown)?.Dispose();
            return null;
        }
        int width = PictureSize().Width;
        if (held)
            width = Math.Min(width, HeldStillWidth);
        if (_grabber?.Grab(seconds, width, exact: !held) is not { } frame)
            return null;
        return frame.ToBitmap();
    }

    /// <summary>The picture's size on screen (the measuring harness).</summary>
    internal string PictureOnScreen => $"{Video.ActualWidth:F0}x{Video.ActualHeight:F0} in {VideoArea.ActualWidth:F0}x{VideoArea.ActualHeight:F0} card={_video != null} source={Video.Source?.GetType().Name}";

    /// <summary>A click on the bar (the measuring harness).</summary>
    internal void SeekForPerf(double seconds) => _playback?.SeekTo(seconds);

    void TogglePlay()
    {
        if (_playback != null)
            _playback.Toggle();
        else if (_item != null)
            _playWhenReady = !_playWhenReady; // still opening: it plays (or not) once it is open
    }

    /// <summary>The play button's action (the measuring harness).</summary>
    internal void TogglePlayNow() => TogglePlay();

    /// <summary>Closes as Esc does: back into its card when it came from one (the measuring harness).</summary>
    internal void CloseForPerf() => Close();

    internal bool IsFull => _full;

    /// <summary>Full screen at once, its controls and top strip shown (the render harness: no motion, no window change).</summary>
    internal void ShowFullForRender()
    {
        SetFull(true);
        ShowBar(true);
    }

    /// <summary>The top strip (Share, Edit, the star, Delete) can be seen and clicked where it belongs now: above the picture, or over it in full screen.</summary>
    internal bool TopBarShown => TopBar.Visibility == Visibility.Visible && TopBar.IsHitTestVisible && Grid.GetRow(TopBar) == (_full ? 1 : 0);

    /// <summary>It grew out of a card's picture, or goes back into it now (the measuring harness: the motion is the card's).</summary>
    internal bool WithCard => _fromCard != null;

    void ShowPlaying(bool playing)
    {
        PlayIcon.Kind = playing ? "pause" : "play";
        string label = Text.Get(playing ? "viewer.pause" : "viewer.play");
        SetTip(PlayButton, label, "PlayPause");
        AutomationProperties.SetName(PlayButton, label);
        PlayMark.Visibility = playing ? Visibility.Collapsed : Visibility.Visible;
        Wake();
    }

    void ShowMuted(bool muted)
    {
        _muted = muted;
        ApplyVolume();
        MuteIcon.Kind = muted || VolumeBar.Value <= 0 ? "speaker-slash" : "speaker-high";
        string label = Text.Get(muted || VolumeBar.Value <= 0 ? "viewer.unmute" : "viewer.mute");
        if (label != AutomationProperties.GetName(MuteButton)) // each step of the volume comes here: a new tooltip only for new words
            SetTip(MuteButton, label, "Mute");
        AutomationProperties.SetName(MuteButton, label);
    }

    void ApplyVolume() => _session.Volume = _muted ? 0 : VolumeBar.Value;

    void NudgeVolume(bool up)
    {
        VolumeBar.Value = Math.Clamp(VolumeBar.Value + (up ? VolumeBar.SmallChange : -VolumeBar.SmallChange), 0, 1);
        Wake();
    }

    void OnVolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsInitialized)
            return;
        if (e.NewValue > 0 && _muted)
            _muted = false;
        ShowMuted(_muted);
    }

    void ShowTime() => Time.Text = $"{TimeText.Clock(_playback?.Position ?? 0)} / {TimeText.Clock(_playback?.Duration ?? 0)}";

    /// <summary>The bar and the clock show where the player is.</summary>
    void ShowPosition()
    {
        // Hidden, the bar costs nothing: it catches up when it shows.
        _positionBehind = !_bar.Shown && _playback?.Playing == true;
        if (_positionBehind)
            return;
        _settingSeek = true;
        Seek.Value = Math.Min(_playback?.Position ?? 0, Seek.Maximum);
        _settingSeek = false;
        ShowTime();
    }

    // The bar's handle held: playing waits; let go, it plays on from there.
    void OnSeekDragStarted(object sender, DragStartedEventArgs e) => _playback?.Hold();

    void OnSeekDragCompleted(object sender, DragCompletedEventArgs e) => _playback?.Release();

    /// <summary>The bar moved by the user: a click (anywhere on it), a drag, or its own keys.</summary>
    void OnSeekChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_settingSeek)
            _playback?.SeekTo(e.NewValue);
    }

    /// <summary>
    /// What a key does in the player (null: nothing). As on YouTube: J, K and L go ten seconds back, play or pause, and ten
    /// seconds on; a digit goes to that tenth of the clip (its name, "0" to "9"); Home and End to its two ends. The editor
    /// keeps its own J, K and L (an editor's), on its own page.
    /// </summary>
    internal static string? KeyFor(Key key, ModifierKeys modifiers) => (modifiers, key) switch
    {
        (ModifierKeys.None, Key.Escape) => "Close",
        (ModifierKeys.None, Key.Space or Key.K) => "PlayPause",
        (ModifierKeys.None, Key.F) => "Full",
        (ModifierKeys.None, Key.M) => "Mute",
        (ModifierKeys.None, Key.Up) => "Louder",
        (ModifierKeys.None, Key.Down) => "Quieter",
        (ModifierKeys.None, Key.PageUp) => "Previous",
        (ModifierKeys.None, Key.PageDown) => "Next",
        (ModifierKeys.None, Key.OemComma) => "FrameBack",
        (ModifierKeys.None, Key.OemPeriod) => "FrameNext",
        (ModifierKeys.None, Key.Left) => "Back",
        (ModifierKeys.None, Key.Right) => "Forward",
        (ModifierKeys.None, Key.J) => "Back10",
        (ModifierKeys.None, Key.L) => "Forward10",
        (ModifierKeys.None, Key.Home) => "Start",
        (ModifierKeys.None, Key.End) => "End",
        (ModifierKeys.None, >= Key.D0 and <= Key.D9) => (key - Key.D0).ToString(System.Globalization.CultureInfo.InvariantCulture),
        (ModifierKeys.None, >= Key.NumPad0 and <= Key.NumPad9) => (key - Key.NumPad0).ToString(System.Globalization.CultureInfo.InvariantCulture),
        (ModifierKeys.None, Key.E) => "Edit",
        (ModifierKeys.None, Key.S) => "Share",
        (ModifierKeys.None, Key.Delete) => "Delete",
        (ModifierKeys.Control, Key.D) => "Keep",
        (ModifierKeys.None or ModifierKeys.Shift, Key.Tab) => "Tab",
        _ => null,
    };

    /// <summary>
    /// The key that does <paramref name="action"/> (<see cref="KeyFor"/>), named as on the keyboard ("S", "Space", "Ctrl+D"),
    /// for the buttons' tooltips: the first that does it, plain keys before Ctrl and Shift; null when none does.
    /// </summary>
    internal static string? KeyHint(string action)
    {
        foreach (var modifiers in new[] { ModifierKeys.None, ModifierKeys.Control, ModifierKeys.Shift })
            foreach (var key in Enum.GetValues<Key>().Distinct().Order())
                if (KeyFor(key, modifiers) == action)
                    return (modifiers == ModifierKeys.Control ? "Ctrl+" : modifiers == ModifierKeys.Shift ? "Shift+" : "") + KeyName(key);
        return null;
    }

    static string KeyName(Key key) => key switch
    {
        Key.Space => "Space",
        Key.PageUp => "PgUp",
        Key.PageDown => "PgDn",
        Key.Delete => "Del",
        Key.Escape => "Esc",
        >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
        _ => key.ToString(),
    };

    /// <summary>A button's tooltip: what it does and its key; a screen reader still reads what it does (a panel tooltip gives it no words).</summary>
    static void SetTip(Button button, string label, string action)
    {
        button.ToolTip = KeyTip.Make(label, KeyHint(action));
        AutomationProperties.SetHelpText(button, label);
    }

    /// <summary>Held down, these act once; the rest go on while held (the loudness, the steps, the seeks).</summary>
    static bool Once(string action) =>
        action is "Close" or "PlayPause" or "Full" or "Mute" or "Start" or "End" or "Edit" or "Share" or "Delete" or "Keep" || action.Length == 1;

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (!IsOpen || _closing || KeyFor(e.Key, Keyboard.Modifiers) is not { } action)
            return;
        if (e.IsRepeat && Once(action))
        {
            e.Handled = true; // held down: once
            return;
        }
        switch (action)
        {
            case "Close":
                if (_full)
                    MoveFull(false);
                else
                    Close();
                break;
            case "PlayPause":
                TogglePlay();
                break;
            case "Full":
                MoveFull(!_full);
                break;
            case "Mute":
                ToggleMute();
                break;
            case "Louder" or "Quieter":
                NudgeVolume(action == "Louder");
                break;
            case "Previous" or "Next":
                Step(action == "Next" ? +1 : -1);
                break;
            case "FrameBack" or "FrameNext":
                _playback?.Pause();
                _playback?.SeekBy((action == "FrameNext" ? 1 : -1) * EditorViewModel.FrameStep(_fps));
                break;
            // The arrow that points right goes later, in either reading direction (the timeline is never mirrored), and so
            // does L. Held down, their repeats only move the picture; it plays on when let go.
            case "Back" or "Forward" or "Back10" or "Forward10":
                if (e.IsRepeat)
                    _playback?.Hold();
                _playback?.SeekBy(action switch { "Back" => -5, "Forward" => 5, "Back10" => -10, _ => 10 });
                break;
            case "Start":
                _playback?.SeekTo(0);
                break;
            case "End":
                if (_playback is { } playback)
                    playback.SeekTo(Math.Max(0, playback.Duration - EditorViewModel.FrameStep(_fps))); // its last picture
                break;
            case "Edit":
                Act(EditRequested, keepFull: true);
                break;
            case "Share":
                Act(ShareRequested);
                break;
            case "Delete":
                Act(DeleteRequested, letGo: true); // to the Recycle Bin, as the button
                break;
            case "Keep":
                if (_item is { } item)
                    KeepRequested?.Invoke(item);
                break;
            case "Tab":
                ShowBar(true); // the keyboard can reach its buttons
                _idle.Stop();
                return;
            default: // a digit: that tenth of the clip
                _playback?.SeekToFraction((action[0] - '0') / 10.0);
                break;
        }
        e.Handled = true;
    }

    protected override void OnPreviewKeyUp(KeyEventArgs e)
    {
        base.OnPreviewKeyUp(e);
        if (IsOpen && e.Key is Key.Right or Key.Left or Key.J or Key.L)
            _playback?.Release();
    }

    /// <summary>An arrow held while the window went to the back never comes up here: let go then, so playing goes on.</summary>
    protected override void OnIsKeyboardFocusWithinChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnIsKeyboardFocusWithinChanged(e);
        if (e.NewValue is false)
            _playback?.Release();
    }

    void OnScrimClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource == Scrim && !_full && e.ClickCount == 1)
            Close();
    }

    /// <summary>The last click was on the picture (a card's double click opens the clip with its first, and brings its second here).</summary>
    bool _clickedPicture;

    void OnVideoClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true; // a click on the clip plays or pauses it, it does not close the viewer
        if (e.ClickCount == 2)
        {
            if (!_clickedPicture)
                return;
            TogglePlay(); // the first click of the two played or paused it: as it was
            MoveFull(!_full);
            return;
        }
        _clickedPicture = true;
        TogglePlay();
    }

    /// <summary>This press only closes an open menu: nothing in the player acts on it.</summary>
    bool _menuDismissing;

    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseDown(e);
        e.Handled |= _menuDismissing;
    }

    // ---- Speed and sound

    static readonly double[] Speeds = [2, 1.5, 1, 0.75, 0.5, 0.25];

    static string SpeedLabel(double speed) => FormattableString.Invariant($"{speed}×");

    /// <summary>A menu over <paramref name="button"/> (an empty label: a line between groups).</summary>
    ContextMenu Menu(Button button, IEnumerable<(string Label, bool Chosen, Action Pick)> items)
    {
        var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Top, FlowDirection = FlowDirection };
        foreach (var (label, chosen, pick) in items)
        {
            if (label.Length == 0)
            {
                menu.Items.Add(new Separator());
                continue;
            }
            var item = new MenuItem { Header = label, IsCheckable = true, IsChecked = chosen };
            item.Click += (_, _) => pick();
            menu.Items.Add(item);
        }
        return menu;
    }

    void ShowMenu(Button button, IEnumerable<(string Label, bool Chosen, Action Pick)> items)
    {
        var menu = Menu(button, items);
        menu.Closed += (_, _) =>
        {
            _menuOpen = false;
            Wake();
        };
        menu.AddHandler(Mouse.PreviewMouseDownOutsideCapturedElementEvent, (MouseButtonEventHandler)((_, _) =>
        {
            _menuDismissing = true;
            // For this very press only, wherever it lands: the window's own buttons are no part of the player.
            Dispatcher.BeginInvoke(() => _menuDismissing = false, DispatcherPriority.Input);
        }), true);
        _menuOpen = true;
        menu.IsOpen = true;
    }

    void OnSpeedMenu(object sender, RoutedEventArgs e) => ShowMenu(SpeedButton, SpeedItems());

    /// <summary>The speeds, then Loop (checked while on).</summary>
    IEnumerable<(string Label, bool Chosen, Action Pick)> SpeedItems() =>
        Speeds.Select(speed => (Text.Ltr(SpeedLabel(speed)), speed == (_playback?.Rate ?? 1), (Action)(() =>
        {
            SpeedText.Text = SpeedLabel(speed);
            _playback?.SetRate(speed);
        }))).Append(("", false, () => { })).Append((Text.Get("viewer.loop"), _loop, () =>
        {
            _loop = !_loop;
            if (_playback != null)
                _playback.Loop = _loop;
        }));

    /// <summary>The speed menu, not opened (the render harness draws it).</summary>
    internal ContextMenu SpeedMenu() => Menu(SpeedButton, SpeedItems());

    void OnSoundMenu(object sender, RoutedEventArgs e)
    {
        if (_tracks is not { } tracks)
            return;
        // The first track is the mix; the rest add up to it.
        var entries = new List<(string, bool, Action)> { (Text.Get("viewer.soundAll"), _playback?.Track == null, () => _playback?.SetTrack(null)) };
        foreach (int track in tracks.PartitionTracks)
            entries.Add((SoundNames.Name(tracks.Roles[track], tracks.Labels[track]), _playback?.Track == track, () => _playback?.SetTrack(track)));
        ShowMenu(SoundButton, entries);
    }

    // ---- The picture at the place the mouse is on the bar: key frames, on a thread of its own, the latest asked for wins

    readonly object _tipGate = new(), _tipGrabberGate = new();
    double? _tipWanted;
    bool _tipRunning;
    int _tipRun;
    FrameGrabber? _tipGrabber;

    void OnSeekHover(object sender, MouseEventArgs e)
    {
        if (_item == null || _playback is not { Duration: > 0 } playback || Seek.ActualWidth <= 0)
            return;
        var at = e.GetPosition(Seek);
        double seconds = Math.Clamp(at.X / Seek.ActualWidth, 0, 1) * playback.Duration;
        SeekTipTime.Text = TimeText.Clock(seconds);
        var holder = (FrameworkElement)SeekTip.Parent;
        double left = Math.Clamp(Seek.TranslatePoint(at, holder).X - SeekTip.Width / 2, 8, Math.Max(8, holder.ActualWidth - SeekTip.Width - 8));
        SeekTip.Margin = new Thickness(left, 0, 0, Bar.ActualHeight + 24); // read in the holder's own direction, as the point above is
        SeekTip.Visibility = Visibility.Visible;
        WantTip(_item.Path, seconds);
    }

    void OnSeekHoverEnd(object sender, MouseEventArgs e) => SeekTip.Visibility = Visibility.Collapsed;

    void WantTip(string path, double seconds)
    {
        int run = _tipRun;
        lock (_tipGate)
        {
            _tipWanted = seconds;
            if (_tipRunning)
                return;
            _tipRunning = true;
        }
        Task.Run(() =>
        {
            while (true)
            {
                double at;
                lock (_tipGate)
                {
                    if (_tipWanted is not { } wanted)
                    {
                        _tipRunning = false;
                        return;
                    }
                    at = wanted;
                    _tipWanted = null;
                }
                GrabbedFrame? frame = null;
                lock (_tipGrabberGate)
                {
                    if (run != Volatile.Read(ref _tipRun))
                        continue;
                    try
                    {
                        _tipGrabber ??= new FrameGrabber(path);
                        frame = _tipGrabber.Grab(at, 222, exact: false);
                    }
                    catch (Exception e) when (e is ShareException or IOException or InvalidOperationException)
                    {
                        // No picture for the tip: its time still shows.
                    }
                }
                if (frame == null)
                    continue;
                var bitmap = frame.ToBitmap();
                Dispatcher.BeginInvoke(() =>
                {
                    if (run == _tipRun)
                        SeekTipPicture.Source = bitmap;
                });
            }
        });
    }

    /// <summary>Lets go of the file (it may be deleted next).</summary>
    void ForgetSeekTip()
    {
        Interlocked.Increment(ref _tipRun);
        lock (_tipGate)
            _tipWanted = null;
        lock (_tipGrabberGate)
        {
            _tipGrabber?.Dispose();
            _tipGrabber = null;
        }
        SeekTipPicture.Source = null;
        SeekTip.Visibility = Visibility.Collapsed;
    }

    void OnPlay(object sender, RoutedEventArgs e) => TogglePlay();

    void OnMute(object sender, RoutedEventArgs e) => ToggleMute();

    void ToggleMute()
    {
        if (VolumeBar.Value <= 0)
            VolumeBar.Value = 0.5; // nothing to unmute to: the slider itself stands at nothing
        else
            ShowMuted(!_muted);
    }

    /// <summary>Back: out of full screen first (as Esc), then out of the player.</summary>
    void OnClose(object sender, RoutedEventArgs e)
    {
        if (_full)
            MoveFull(false);
        else
            Close();
    }

    void OnEdit(object sender, RoutedEventArgs e) => Act(EditRequested, keepFull: true);

    void OnShare(object sender, RoutedEventArgs e) => Act(ShareRequested);

    void OnShow(object sender, RoutedEventArgs e)
    {
        if (_item is { } item)
            ShowRequested?.Invoke(item);
    }

    void OnDelete(object sender, RoutedEventArgs e) => Act(DeleteRequested, letGo: true);

    /// <summary>The star: keep the clip from the folder size limit, or let it go (the player stays open).</summary>
    public event Action<ClipItem>? KeepRequested;

    void OnKeep(object sender, RoutedEventArgs e)
    {
        if (_item is { } item)
            KeepRequested?.Invoke(item);
    }

    void OnItemChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ClipItem.IsKept))
            ShowKept();
    }

    /// <summary>A filled star in the accent colour while the clip is kept, an outline otherwise.</summary>
    void ShowKept()
    {
        bool kept = _item?.IsKept == true;
        KeepIcon.Weight = kept ? PhWeight.Duotone : PhWeight.Regular;
        if (kept)
            KeepIcon.SetResourceReference(PhIcon.ForegroundProperty, "AccentText");
        else
            KeepIcon.ClearValue(PhIcon.ForegroundProperty);
    }

    /// <summary>
    /// Closes first (the player and the reader let go of the file), then hands the clip on. <paramref name="letGo"/> (a
    /// delete): a clip still opening on its thread lets go of the file first, waited for a moment at most.
    /// <paramref name="keepFull"/> (Edit): the window goes from full screen straight to the editor's size, never its own size on the way.
    /// </summary>
    void Act(Action<ClipItem>? handler, bool letGo = false, bool keepFull = false)
    {
        if (_item is not { } item)
            return;
        if (keepFull)
            SetFull(false, quiet: true);
        Hide();
        if (letGo)
            _opener.LetGo(LetGoWithin);
        handler?.Invoke(item);
    }

    /// <summary>Saves the picture at a second of a clip as a screenshot (the window does it); false when it could not.</summary>
    public Func<string, double, Task<bool>>? SavePicture;

    void OnPicture(object sender, RoutedEventArgs e)
    {
        if (_item is { } item && _playback is { } playback && SavePicture != null)
            ShowSaving(PictureButton, icon => PictureIcon.Kind = icon, SavePicture(item.Path, playback.Position));
    }

    /// <summary>
    /// A picture button (the player's, the editor's) while its picture is saved: taking no second press, then a check for a
    /// moment once it is there. <paramref name="showIcon"/> puts an icon on the button.
    /// </summary>
    internal static async void ShowSaving(Button button, Action<string> showIcon, Task<bool> saving)
    {
        button.IsEnabled = false;
        if (await saving)
        {
            showIcon("check");
            await Task.Delay(1200);
            showIcon("camera");
        }
        button.IsEnabled = true;
    }
}
