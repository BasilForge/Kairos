using System.Windows;
using System.Windows.Media;
using Kairos.App;
using Kairos.Engine;

namespace Kairos.Ui;

/// <summary>
/// Live audio meter: redrawn with OBS-style ballistics from the engine's level stream, at most every 12 ms (60-80 times a
/// second on any screen, not every frame of a fast one). The stream runs only while a meter is on screen, and the frame
/// callback only while its level moves: once the bar and its peak mark have settled (silence, or a steady sound) it rests,
/// and the next new level wakes it.
/// </summary>
public sealed class LevelBar : FrameworkElement
{
    public static readonly DependencyProperty ChannelProperty =
        DependencyProperty.Register(nameof(Channel), typeof(string), typeof(LevelBar),
            new PropertyMetadata("system", (d, e) => ((LevelBar)d)._channel = (string)e.NewValue));

    /// <summary>The channel, as a plain field: the stream's thread reads it (a dependency property is the window's thread's only).</summary>
    volatile string _channel = "system";

    static readonly Brush Fill = Frozen(new LinearGradientBrush(
        [
            new GradientStop(Color.FromRgb(0x2E, 0xD4, 0x7A), 0.0),
            new GradientStop(Color.FromRgb(0x2E, 0xD4, 0x7A), 0.70),
            new GradientStop(Color.FromRgb(0xFF, 0xC9, 0x3C), 0.85),
            new GradientStop(Color.FromRgb(0xFF, 0x4A, 0x5E), 1.0),
        ], 0));
    // The bar's own colours follow the theme; they are made again when the palette in use is another one.
    Brush _track = Brushes.Gray, _marker = Brushes.White;
    Kairos.Settings.ThemePalette? _themed;

    void ReadTheme()
    {
        if (ReferenceEquals(_themed, Kairos.Settings.ThemeColors.Current))
            return;
        _themed = Kairos.Settings.ThemeColors.Current;
        _track = ThemeAccent.Brush(Kairos.Settings.ThemeColors.Rgb("Stroke"));
        _marker = ThemeAccent.Brush(Kairos.Settings.ThemeColors.Rgb("TextPrimary"));
    }

    void OnTheme()
    {
        if (CheckAccess()) // a bar of a thread that has gone is skipped
            InvalidateVisual();
    }

    static LevelStream? _stream;
    static int _users;

    /// <summary>Where meters read the levels (tests give one that is fed by hand).</summary>
    internal static Func<LevelStream> StreamFactory = () => new LevelStream();

    int _rendering; // 1 while the frame callback is on
    bool _attached;

    readonly MeterBallistics _ballistics = new();
    TimeSpan _lastFrame;

    public string Channel
    {
        get => (string)GetValue(ChannelProperty);
        set => SetValue(ChannelProperty, value);
    }

    public LevelBar()
    {
        Height = 6;
        Loaded += (_, _) =>
        {
            Attach();
            Kairos.Settings.ThemeColors.Changed += OnTheme;
        };
        Unloaded += (_, _) =>
        {
            Kairos.Settings.ThemeColors.Changed -= OnTheme;
            Detach();
        };
    }

    internal bool Rendering => Volatile.Read(ref _rendering) == 1;
    internal double BarDb => _ballistics.BarDb;
    internal double HoldDb => _ballistics.HoldDb;

    /// <summary>The least time between two drawings: a 279 Hz screen drew it 279 times a second, which the eye cannot tell from 70.</summary>
    const double MinFrameMs = 12;

    /// <summary>Times it was drawn again (tests: how often).</summary>
    internal int Drawn { get; private set; }

    internal void Attach()
    {
        if (_attached)
            return;
        _attached = true;
        if (_users++ == 0)
            _stream = StreamFactory();
        _stream!.Changed += OnLevels;
        Resume();
    }

    internal void Detach()
    {
        if (!_attached)
            return;
        _attached = false;
        Rest();
        if (_stream != null)
            _stream.Changed -= OnLevels;
        if (--_users == 0)
        {
            _stream?.Dispose();
            _stream = null;
        }
    }

    /// <summary>A new level (on the stream's thread): a resting meter starts drawing again when its own level moved.</summary>
    void OnLevels()
    {
        if (!Rendering && Target != _ballistics.BarDb)
            Dispatcher.BeginInvoke(Resume);
    }

    void Resume()
    {
        if (!_attached || Interlocked.Exchange(ref _rendering, 1) == 1)
            return;
        _lastFrame = TimeSpan.Zero;
        CompositionTarget.Rendering += OnFrame;
    }

    void Rest()
    {
        if (Interlocked.Exchange(ref _rendering, 0) == 1)
            CompositionTarget.Rendering -= OnFrame;
    }

    double Target => _stream is { } stream ? stream.Level(_channel) : LevelMeter.Silent;

    void OnFrame(object? sender, EventArgs e) => Frame(((RenderingEventArgs)e).RenderingTime);

    internal void Frame(TimeSpan time)
    {
        // Frames closer than MinFrameMs are skipped: the ballistics go by the time between frames, so it falls just as fast.
        if (time == _lastFrame || (_lastFrame != TimeSpan.Zero && (time - _lastFrame).TotalMilliseconds < MinFrameMs))
            return;
        double dt = _lastFrame == TimeSpan.Zero ? 0.016 : (time - _lastFrame).TotalSeconds;
        _lastFrame = time;
        double target = Target;
        double before = _ballistics.BarDb, holdBefore = _ballistics.HoldDb;
        _ballistics.Update(target, dt);
        if (_ballistics.BarDb != before || _ballistics.HoldDb != holdBefore)
        {
            Drawn++;
            InvalidateVisual();
        }
        // Settled: the bar is on its level and the peak mark on the bar, so the next frames would change nothing.
        if (_ballistics.BarDb == target && _ballistics.HoldDb == _ballistics.BarDb)
        {
            Rest();
            if (Target != target)
                Resume(); // a level that came in just now (its wake-up saw this meter still drawing)
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight, r = h / 2;
        if (w <= 0 || h <= 0)
            return;
        ReadTheme();
        var full = new Rect(0, 0, w, h);
        dc.DrawRoundedRectangle(_track, null, full, r, r);

        double fill = LevelMeter.ToBar(_ballistics.BarDb) * w;
        if (fill > 0.5)
        {
            dc.PushClip(new RectangleGeometry(new Rect(0, 0, fill, h), r, r));
            dc.DrawRoundedRectangle(Fill, null, full, r, r);
            dc.Pop();
        }

        double hold = LevelMeter.ToBar(_ballistics.HoldDb) * w;
        if (hold > 2)
            dc.DrawRectangle(_marker, null, new Rect(Math.Min(hold, w) - 2, 0, 2, h));
    }

    static Brush Frozen(Brush b)
    {
        b.Freeze();
        return b;
    }
}
