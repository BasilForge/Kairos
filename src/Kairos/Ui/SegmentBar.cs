using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Kairos.Ui;

/// <summary>
/// Choices in one row (or column): a panel of radio buttons as its content, with one piece behind the chosen button that
/// slides to the next choice, stretching as it goes. The theme's style gives it its track.
/// </summary>
public sealed class SegmentBar : ContentControl
{
    public static readonly DependencyProperty VerticalProperty =
        DependencyProperty.Register(nameof(Vertical), typeof(bool), typeof(SegmentBar), new PropertyMetadata(false));

    /// <summary>The choices run downwards (the side bar).</summary>
    public bool Vertical
    {
        get => (bool)GetValue(VerticalProperty);
        set => SetValue(VerticalProperty, value);
    }

    FrameworkElement? _piece;
    readonly SpringEdges _edges;

    public SegmentBar()
    {
        _edges = new SpringEdges(ApplyEdges);
        AddHandler(ToggleButton.CheckedEvent, (RoutedEventHandler)((_, e) =>
        {
            if (e.OriginalSource is RadioButton choice && Choices().Contains(choice))
                Place(choice, animate: IsLoaded && IsVisible);
        }));
        Loaded += (_, _) => PlaceNow();
        IsVisibleChanged += (_, _) => PlaceNow();
        SizeChanged += (_, _) => PlaceNow();
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _piece = GetTemplateChild("PART_Piece") as FrameworkElement;
        PlaceNow();
    }

    IEnumerable<RadioButton> Choices() =>
        Content is Panel panel ? panel.Children.OfType<RadioButton>().Where(c => c.Visibility == Visibility.Visible) : [];

    void PlaceNow()
    {
        if (Choices().FirstOrDefault(c => c.IsChecked == true) is { } chosen)
            Place(chosen, animate: false);
        else if (_piece != null)
            _piece.Visibility = Visibility.Hidden;
    }

    void Place(RadioButton choice, bool animate)
    {
        if (_piece == null || VisualTreeHelper.GetParent(_piece) is not UIElement host || choice.ActualWidth <= 0)
            return;
        _piece.Visibility = Visibility.Visible;
        // As a box: a choice reading the other way from the bar starts at its far side.
        var box = choice.TransformToVisual(host).TransformBounds(new Rect(choice.RenderSize));
        double low = Vertical ? box.Top : box.Left, length = Vertical ? box.Height : box.Width;
        if (animate)
            _edges.To(low, low + length);
        else
            _edges.Jump(low, low + length);
    }

    void ApplyEdges(double low, double high) => (_piece as SlidingPiece)?.Place(low, high, Vertical);
}

/// <summary>
/// A round-ended bar between two edges, drawn once. Moving it changes one rectangle the window's drawing already holds: no layout and
/// no drawing for each step of a motion, so what it costs does not depend on the page around it.
/// </summary>
public class SlidingPiece : FrameworkElement
{
    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(nameof(Fill), typeof(Brush), typeof(SlidingPiece),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty RadiusProperty = DependencyProperty.Register(nameof(Radius), typeof(double), typeof(SlidingPiece),
        new PropertyMetadata(0.0, (d, e) => ((SlidingPiece)d)._shape.RadiusX = ((SlidingPiece)d)._shape.RadiusY = (double)e.NewValue));

    readonly RectangleGeometry _shape = new();
    double _low, _high;
    bool _vertical;

    public SlidingPiece() => IsHitTestVisible = false;

    public Brush? Fill
    {
        get => (Brush?)GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    public double Radius
    {
        get => (double)GetValue(RadiusProperty);
        set => SetValue(RadiusProperty, value);
    }

    /// <summary>Its edges along the bar, in this element's own space; across the bar it takes all there is.</summary>
    public void Place(double low, double high, bool vertical = false)
    {
        (_low, _high, _vertical) = (low, Math.Max(low, high), vertical);
        Shape();
    }

    void Shape() => _shape.Rect = _vertical
        ? new Rect(0, _low, ActualWidth, _high - _low)
        : new Rect(_low, 0, _high - _low, ActualHeight);

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        Shape();
    }

    protected override void OnRender(DrawingContext dc) => dc.DrawGeometry(Fill, null, _shape);
}

/// <summary>A switch's knob: slides between its ends with its two edges on different springs, so it stretches on the way.</summary>
public sealed class SpringKnob : SlidingPiece
{
    public static readonly DependencyProperty IsOnProperty = DependencyProperty.Register(nameof(IsOn), typeof(bool?), typeof(SpringKnob),
        new PropertyMetadata(false, (d, _) => ((SpringKnob)d).Place(animate: ((SpringKnob)d).IsLoaded)));

    /// <summary>The space it moves in, and its own size at rest.</summary>
    const double Room = 40, Size = 21;

    readonly SpringEdges _edges;

    public SpringKnob()
    {
        _edges = new SpringEdges((low, high) => Place(low, high));
        Place(animate: false); // at rest from the start: a page that is never loaded (a render's) still shows its knob
        Loaded += (_, _) => Place(animate: false);
    }

    public bool? IsOn
    {
        get => (bool?)GetValue(IsOnProperty);
        set => SetValue(IsOnProperty, value);
    }

    void Place(bool animate)
    {
        double low = IsOn == true ? Room - Size : 0;
        if (animate)
            _edges.To(low, low + Size);
        else
            _edges.Jump(low, low + Size);
    }
}
