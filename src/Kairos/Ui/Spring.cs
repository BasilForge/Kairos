using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace Kairos.Ui;

/// <summary>
/// A value that follows its target on a spring, a hair under critical so it overshoots a little at most. Nothing runs
/// unless one is moving: the frame tick is taken while any moves and given back when the last one settles, so an idle
/// window costs nothing. Everything here is on the window's thread.
/// </summary>
internal sealed class Spring(Action<double> apply, double stiffness = 240, double damping = 29)
{
    /// <summary>Picture renders: every move lands at once (a desktop nobody sees draws a few times a second).</summary>
    internal static bool Immediate;

    [ThreadStatic] static List<Spring>? _moving;
    internal static int MovingNow => _moving?.Count ?? 0;
    /// <summary>Whose springs move now, by the code that applies them (the FEEL harness names one that never settles).</summary>
    internal static string MovingWho => string.Join(", ", (_moving ?? []).Select(s => s.Who));
    string Who => $"{apply.Method.DeclaringType?.FullName}.{apply.Method.Name} at {Value:F3} to {Target:F3}";
    /// <summary>When the last frame moved them, by the clock (0: none yet; -1: the first, until it is drawn).</summary>
    [ThreadStatic] static long _lastFrame;

    public double Stiffness { get; set; } = stiffness;
    public double Damping { get; set; } = damping;

    /// <summary>For a value in pixels: a third of one cannot be seen.</summary>
    internal const double InPixels = 0.33;

    /// <summary>How near is there: what is left can no longer be seen.</summary>
    public double Tolerance { get; init; } = 0.02;
    public double Value { get; private set; }
    public double Target { get; private set; }
    double _velocity;

    /// <summary>
    /// Drawn from a picture of itself while this moves, the live element again once it rests: drawn anew every frame, about a
    /// third of a motion's frames came late on a 279 Hz screen (measured 2026-11-08). Only for one that does not change while
    /// it moves (a change draws the picture again) and is not much bigger than the window (the picture holds all of it).
    /// </summary>
    public UIElement? Cached { get; set; }
    BitmapCache? _picture;

    void Picture(bool on)
    {
        if (Cached != null)
            Cached.CacheMode = on ? (_picture ??= new BitmapCache { EnableClearType = true, SnapsToDevicePixels = true }) : null;
    }

    /// <summary>There at once, with no motion left.</summary>
    public void Jump(double value)
    {
        _moving?.Remove(this);
        Picture(false);
        Value = Target = value;
        _velocity = 0;
        apply(value);
    }

    public void To(double target)
    {
        if (Immediate)
        {
            Jump(target);
            return;
        }
        Target = target;
        _moving ??= [];
        if (_moving.Contains(this))
            return;
        _moving.Add(this);
        Picture(true);
        if (_moving.Count == 1)
        {
            _lastFrame = 0;
            CompositionTarget.Rendering += OnFrame;
            RefreshDriver.Hold(); // a variable-refresh screen at its full rate while anything moves
        }
    }

    static void OnFrame(object? sender, EventArgs e)
    {
        // The real time gone by: a slow frame moves it further instead of slowing the motion down. WPF's own frame time stands still
        // where nothing is drawn, and a motion waiting on it would never end.
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        // Time counts from when the first frame has been drawn, as Core Animation's does: a first frame slow to draw (a page shown
        // for the first time) no longer jumps the motion ahead on the next one.
        double seconds = _lastFrame <= 0 ? 0 : Math.Min(System.Diagnostics.Stopwatch.GetElapsedTime(_lastFrame, now).TotalSeconds, 0.1);
        if (_lastFrame == 0)
        {
            _lastFrame = -1;
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Render, () =>
            {
                if (_lastFrame == -1)
                    _lastFrame = System.Diagnostics.Stopwatch.GetTimestamp();
            });
        }
        else
            _lastFrame = now;
        var moving = _moving!;
        for (int i = moving.Count - 1; i >= 0; i--)
        {
            var spring = moving[i];
            if (spring.Step(seconds))
                moving.Remove(spring); // not by index: apply() may have stopped or started others
        }
        if (moving.Count == 0)
        {
            CompositionTarget.Rendering -= OnFrame;
            RefreshDriver.Release();
        }
    }

    /// <summary>Moves on by <paramref name="seconds"/>; true when it has settled on its target.</summary>
    internal bool Step(double seconds)
    {
        // Small steps stay stable at a slow frame: at most 5 ms each (four 25 ms steps of a 0.1 s frame threw the page's rise and
        // the side bar's piece off to infinity, so they never settled; on 60 Hz and faster screens it is four steps, as before).
        int steps = Math.Max(4, (int)Math.Ceiling(seconds / 0.005));
        double dt = seconds / steps;
        for (int i = 0; i < steps; i++)
        {
            _velocity += (-Stiffness * (Value - Target) - Damping * _velocity) * dt;
            Value += _velocity * dt;
        }
        bool settled = Math.Abs(Value - Target) < Tolerance && Math.Abs(_velocity) < Tolerance * 10;
        if (settled)
        {
            Value = Target;
            _velocity = 0;
            Picture(false);
        }
        apply(Value);
        return settled;
    }
}

/// <summary>The two edges of a moving piece, on different springs: the leading edge stretches ahead and the other catches up.</summary>
internal sealed class SpringEdges
{
    const double FastStiffness = 1280, FastDamping = 68, SlowStiffness = 610, SlowDamping = 48;

    readonly Spring _low, _high;

    /// <param name="apply">The low and high edge as they move.</param>
    public SpringEdges(Action<double, double> apply)
    {
        double low = 0, high = 0;
        _low = new Spring(v => apply(low = v, high)) { Tolerance = Spring.InPixels };
        _high = new Spring(v => apply(low, high = v)) { Tolerance = Spring.InPixels };
    }

    public void Jump(double low, double high)
    {
        _low.Jump(low);
        _high.Jump(high);
    }

    public void To(double low, double high)
    {
        bool up = high > _high.Target;
        (_low.Stiffness, _low.Damping) = up ? (SlowStiffness, SlowDamping) : (FastStiffness, FastDamping);
        (_high.Stiffness, _high.Damping) = up ? (FastStiffness, FastDamping) : (SlowStiffness, SlowDamping);
        _low.To(low);
        _high.To(high);
    }
}

/// <summary>
/// Shrinks its content a little while its button is held, on a quick spring, and lets it come back. Bound to the
/// button's IsPressed in its template: nothing runs unless a press moves it.
/// </summary>
public sealed class PressScale : System.Windows.Controls.Decorator
{
    public static readonly DependencyProperty PressedProperty = DependencyProperty.Register(nameof(Pressed), typeof(bool), typeof(PressScale),
        new PropertyMetadata(false, (d, e) => ((PressScale)d).Press((bool)e.NewValue)));

    internal const double Held = 0.97;
    ScaleTransform? _scale;
    Spring? _spring;

    public PressScale() =>
        // Bound to its button by itself: a template only writes <l:PressScale>.
        SetBinding(PressedProperty, new System.Windows.Data.Binding("IsPressed") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });

    public bool Pressed { get => (bool)GetValue(PressedProperty); set => SetValue(PressedProperty, value); }

    internal double Scale => _scale?.ScaleX ?? 1;

    /// <summary>Its transform and spring are made on the first press: a page of cards holds many that are never pressed.</summary>
    void Press(bool held)
    {
        if (_spring == null)
        {
            _scale = new ScaleTransform();
            RenderTransformOrigin = new Point(0.5, 0.5);
            RenderTransform = _scale;
            // Critically damped and about 0.1 s; the default tolerance (0.02) is most of a 0.03 travel.
            _spring = new Spring(v => _scale.ScaleX = _scale.ScaleY = v, 1400, 75) { Tolerance = 0.001 };
            _spring.Jump(1);
        }
        _spring.To(held ? Held : 1);
    }
}

/// <summary>Shows and hides an element with a short rise and fade; it takes no clicks and draws nothing while hidden.</summary>
internal sealed class Reveal
{
    readonly FrameworkElement _element;
    readonly TranslateTransform _rise = new();
    readonly Spring _shown;

    /// <param name="tabbable">Hidden, it stays in the Tab order (its owner shows it when the focus comes in), still taking no clicks.</param>
    public Reveal(FrameworkElement element, double rise = 10, bool shown = false, bool tabbable = false)
    {
        _element = element;
        element.RenderTransform = _rise;
        _shown = new Spring(v =>
        {
            element.Opacity = Math.Clamp(v, 0, 1);
            _rise.Y = (1 - v) * rise;
            if (!tabbable && v <= 0.005 && _shown!.Target == 0)
                element.Visibility = Visibility.Hidden;
        }, 520, 45);
        _shown.Jump(shown ? 1 : 0);
        if (tabbable)
            element.IsHitTestVisible = shown;
    }

    public bool Shown => _shown.Target == 1;

    public void Show(bool show)
    {
        if (show == Shown)
            return;
        if (show)
            _element.Visibility = Visibility.Visible; // at once: the keyboard can reach it on the same press
        _shown.To(show ? 1 : 0);
        _element.IsHitTestVisible = show;
    }
}
