using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Kairos.App;
using Kairos.Engine;
using Kairos.Engine.Gpu;

namespace Kairos.Ui;

/// <summary>
/// The Status page's live picture on the card, the way OBS Studio shows its own: the engine draws the canvas at each of its
/// frames into a texture shared on the card (<see cref="PreviewShare"/>); this opens it (<see cref="SharedPicture"/>),
/// copies each new picture on the card and shows it through the player's way to the screen (<see cref="GpuVideo"/>),
/// cropped to fill the stage, with the page's words and buttons over it as over any picture. Nothing goes through memory.
/// While it runs <see cref="OnCard"/> is true and the picture through memory stays closed; a card that cannot (a remote
/// session, another card, a reset) sets it false for the rest of the session, and that one takes over.
/// </summary>
public sealed class LiveStage : Grid
{
    public static readonly DependencyProperty ActiveProperty = DependencyProperty.Register(nameof(Active), typeof(bool), typeof(LiveStage),
        new PropertyMetadata(false, (d, _) => ((LiveStage)d).Follow()));
    public static readonly DependencyProperty OnCardProperty = DependencyProperty.Register(nameof(OnCard), typeof(bool), typeof(LiveStage),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    /// <summary>The Status page is looked at: the picture runs.</summary>
    public bool Active
    {
        get => (bool)GetValue(ActiveProperty);
        set => SetValue(ActiveProperty, value);
    }

    /// <summary>The picture comes on the card (false: the picture through memory is wanted instead).</summary>
    public bool OnCard
    {
        get => (bool)GetValue(OnCardProperty);
        set => SetValue(OnCardProperty, value);
    }

    /// <summary>The card could not, once: not asked again this session (each look would blank the stage while it fails again).</summary>
    static bool _refused;

    readonly Image _image = new() { Visibility = Visibility.Hidden };
    CardPreviewStream? _stream;
    GpuVideo? _video;
    (int Width, int Height, uint Handle)? _open;
    SharedPicture? _shared;
    FrameTexture? _frame;

    public LiveStage()
    {
        Children.Add(_image);
        SizeChanged += (_, _) => FitCrop();
        Loaded += (_, _) => Follow();
        Unloaded += (_, _) => Stop();
    }

    void Follow()
    {
        if (Active && IsLoaded)
            Start();
        else
            Stop();
    }

    /// <summary>A picture from the card was shown since the process started (the opening measure).</summary>
    internal static bool Shown { get; private set; }

    void Start()
    {
        if (_stream != null || _refused)
            return;
        SettingsApp.StartupTrace?.Invoke("live: start");
        _video = GpuVideo.Create(_image, this, Aspect);
        SettingsApp.StartupTrace?.Invoke("live: device");
        if (_video == null)
        {
            Refuse(null);
            return;
        }
        _video.WaitForCard = false;
        _video.Lost += OnLost;
        OnCard = true;
        var stream = _stream = new CardPreviewStream();
        stream.Changed += texture => Dispatcher.BeginInvoke(() =>
        {
            if (_stream == stream)
                Open(texture);
        });
        stream.Refused += () => Dispatcher.BeginInvoke(() =>
        {
            if (_stream == stream)
                Refuse("the engine's card would not share it");
        });
    }

    void OnLost() => Refuse("the card was lost");

    void Refuse(string? why)
    {
        if (why != null)
            ObsLog.Warn("live preview on the card: " + why);
        Stop();
        _refused = true;
        OnCard = false;
    }

    void Stop()
    {
        _stream?.Dispose();
        _stream = null;
        CloseTexture();
        if (_video != null)
        {
            _video.Lost -= OnLost;
            _video.Dispose(); // the picture it held goes with it
            _video = null;
        }
    }

    void Open((int Width, int Height, uint Handle)? texture)
    {
        if (texture == _open || _video == null)
            return;
        SettingsApp.StartupTrace?.Invoke("live: line " + (texture is { } line ? $"{line.Width}x{line.Height}" : "none"));
        CloseTexture();
        _open = texture;
        if (texture is not { } t)
            return; // nothing records now
        try
        {
            _shared = SharedPicture.Open(_video.Gpu, t.Width, t.Height, t.Handle);
            _frame = FrameTexture.Bgra(_video.Gpu, t.Width, t.Height);
            FitCrop();
            CompositionTarget.Rendering += OnFrame;
        }
        catch (Exception e) when (e is COMException or SharpGen.Runtime.SharpGenException or InvalidCastException)
        {
            Refuse("could not open it (" + e.GetType().Name + ")");
        }
    }

    void CloseTexture()
    {
        CompositionTarget.Rendering -= OnFrame;
        _shared?.Dispose();
        _shared = null;
        if (_video?.Held != _frame)
            _frame?.Dispose(); // one the player shows goes when the next takes its place, or with the player
        _frame = null;
        _open = null;
        _image.Visibility = Visibility.Hidden;
    }

    /// <summary>Each of the screen's frames: a new picture from the engine is copied on the card and shown.</summary>
    void OnFrame(object? sender, EventArgs e)
    {
        if (_shared == null || _frame == null || _video == null || !_shared.TakeInto(_frame))
            return;
        if (_video.Held == _frame)
            _video.Redraw();
        else
        {
            _video.Swap(_frame)?.Dispose();
            _image.Visibility = Visibility.Visible;
            if (!Shown)
                SettingsApp.StartupTrace?.Invoke("live: first picture copied");
            Shown = true;
        }
    }

    double Aspect => ActualWidth > 0 && ActualHeight > 0 ? ActualWidth / ActualHeight : 16.0 / 9;

    /// <summary>The stage filled: the player's surface takes the stage's shape, and the picture's middle part of that shape shows.</summary>
    void FitCrop()
    {
        if (_video == null || _open is not { } t)
            return;
        var recipe = new PictureRecipe(Area: Crop(t.Width / (double)t.Height, Aspect));
        _video.Recipe = _ => (recipe, null);
        _video.Aspect = Aspect;
        _video.Redraw();
    }

    /// <summary>The middle part (0..1) of a picture shaped <paramref name="picture"/> that fills a place shaped <paramref name="place"/>.</summary>
    internal static Rect Crop(double picture, double place) => picture > place
        ? new Rect((1 - place / picture) / 2, 0, place / picture, 1)
        : new Rect(0, (1 - picture / place) / 2, 1, picture / place);
}
