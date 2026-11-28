using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Kairos.Ui.Edit;

/// <summary>
/// A number beside a slider also drags: left and right along it moves the slider, whatever the language's direction. A
/// slider drawn as a number field (the transform's) drags itself.
/// </summary>
public static class DragValue
{
    /// <summary>Pixels to go the slider's whole way.</summary>
    const double WholeWay = 240;

    public static readonly DependencyProperty IsOnProperty = DependencyProperty.RegisterAttached("IsOn", typeof(bool), typeof(DragValue),
        new PropertyMetadata(false, OnIsOn));

    public static bool GetIsOn(DependencyObject o) => (bool)o.GetValue(IsOnProperty);

    public static void SetIsOn(DependencyObject o, bool value) => o.SetValue(IsOnProperty, value);

    /// <summary>How much a pixel dragged adds (a field of pixels: 1); 0: the slider's whole way in <see cref="WholeWay"/> pixels.</summary>
    public static readonly DependencyProperty StepProperty = DependencyProperty.RegisterAttached("Step", typeof(double), typeof(DragValue),
        new PropertyMetadata(0.0));

    public static double GetStep(DependencyObject o) => (double)o.GetValue(StepProperty);

    public static void SetStep(DependencyObject o, double value) => o.SetValue(StepProperty, value);

    static Point _from;
    static double _start;
    static Slider? _slider;

    static void OnIsOn(DependencyObject o, DependencyPropertyChangedEventArgs e)
    {
        if (o is not FrameworkElement element || !(bool)e.NewValue)
            return;
        element.Cursor = Cursors.SizeWE;
        // A slider takes the keyboard on a press and marks it handled: a field heard only unhandled presses would need two.
        element.AddHandler(UIElement.MouseLeftButtonDownEvent, new MouseButtonEventHandler((_, press) =>
        {
            if (Begin(element, press.GetPosition(null)))
                press.Handled = true;
        }), handledEventsToo: element is Slider);
        element.MouseMove += (_, move) => DragTo(element, move.GetPosition(null), move.LeftButton == MouseButtonState.Pressed);
        element.MouseLeftButtonUp += (_, _) => End(element);
        element.LostMouseCapture += (_, _) => End(element); // taken away (another window): the drag is over
    }

    /// <summary>The element whose press is held (its drag goes on until it is let go).</summary>
    static FrameworkElement? _held;

    /// <summary>A press takes the pointer (tests on a desktop that takes no input stand in for a window that can).</summary>
    internal static Func<UIElement, bool> TakePointer = element => element.CaptureMouse();

    /// <summary>A press at <paramref name="at"/>: the drag starts (false: no slider to move, or it is off).</summary>
    static bool Begin(FrameworkElement element, Point at)
    {
        if (SliderOf(element) is not { IsEnabled: true } slider)
            return false;
        // Without the pointer its release could go unheard, and every hover after would go on dragging.
        if (!TakePointer(element))
            return false;
        (_held, _slider, _from, _start) = (element, slider, at, slider.Value);
        return true;
    }

    /// <summary>The pointer at <paramref name="at"/> while the press holds: the slider goes as far as it went across.</summary>
    /// <param name="held">The left button is still down.</param>
    internal static void DragTo(FrameworkElement element, Point at, bool held)
    {
        if (!held)
        {
            End(element); // let go where the field never heard it: the drag is over
            return;
        }
        if (_slider != null && _held == element)
            _slider.Value = Moved(_start, at.X - _from.X, _slider.Minimum, _slider.Maximum, GetStep(element));
    }

    static void End(FrameworkElement element)
    {
        if (_held == element)
            (_held, _slider) = (null, null);
        element.ReleaseMouseCapture();
    }

    /// <summary>The value after going so many pixels.</summary>
    internal static double Moved(double start, double pixels, double minimum, double maximum, double step = 0) =>
        Math.Clamp(start + pixels * (step > 0 ? step : (maximum - minimum) / WholeWay), minimum, maximum);

    /// <summary>The slider itself, or the one in the same row.</summary>
    static Slider? SliderOf(FrameworkElement element) =>
        element as Slider ?? (element.Parent is Panel panel ? panel.Children.OfType<Slider>().FirstOrDefault() : null);
}
