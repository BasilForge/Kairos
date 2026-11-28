using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Kairos.Ui;

/// <summary>
/// Round corners for a video surface, drawn over it in the colour behind it. Clipping the picture itself would put a layer
/// the size of the picture under every frame; this draws only when the size changes. Only over one solid colour (the
/// editor's frame, a card): on the page, whose colour may be a gradient, clip instead (<see cref="RoundClip"/>).
/// </summary>
public sealed class RoundCorners : FrameworkElement
{
    public static readonly DependencyProperty RadiusProperty = DependencyProperty.Register(nameof(Radius), typeof(double), typeof(RoundCorners),
        new FrameworkPropertyMetadata(16.0, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(nameof(Fill), typeof(Brush), typeof(RoundCorners),
        new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Radius
    {
        get => (double)GetValue(RadiusProperty);
        set => SetValue(RadiusProperty, value);
    }

    public Brush Fill
    {
        get => (Brush)GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight, r = Radius;
        if (w <= 0 || h <= 0 || r <= 0)
            return;
        var corners = new StreamGeometry();
        using (var g = corners.Open())
        {
            void Corner(double cx, double cy, double fromX, double fromY, double toX, double toY)
            {
                g.BeginFigure(new Point(cx, cy), true, true);
                g.LineTo(new Point(fromX, fromY), false, false);
                g.ArcTo(new Point(toX, toY), new Size(r, r), 0, false, SweepDirection.Clockwise, false, false);
            }
            Corner(0, 0, 0, r, r, 0);
            Corner(w, 0, w - r, 0, w, r);
            Corner(w, h, w, h - r, w - r, h);
            Corner(0, h, r, h, 0, h - r);
        }
        corners.Freeze();
        dc.DrawGeometry(Fill, null, corners);
    }
}

/// <summary>
/// An element clipped to its own rounded shape, following its size: for one on the page, whose colour may be two (a gradient
/// over each element's own box), so corners drawn in it would show. 0 takes the clip away.
/// </summary>
public static class RoundClip
{
    public static readonly DependencyProperty RadiusProperty = DependencyProperty.RegisterAttached("Radius", typeof(double), typeof(RoundClip),
        new PropertyMetadata(0.0, (d, e) =>
        {
            if (d is not FrameworkElement element)
                return;
            element.SizeChanged -= Fit;
            if ((double)e.NewValue > 0)
            {
                element.SizeChanged += Fit;
                Clip(element);
            }
            else
                element.Clip = null;
        }));

    public static double GetRadius(DependencyObject d) => (double)d.GetValue(RadiusProperty);
    public static void SetRadius(DependencyObject d, double value) => d.SetValue(RadiusProperty, value);

    static void Fit(object sender, SizeChangedEventArgs e) => Clip((FrameworkElement)sender);

    static void Clip(FrameworkElement element)
    {
        double r = GetRadius(element);
        var shape = new RectangleGeometry(new Rect(element.RenderSize), r, r);
        shape.Freeze();
        element.Clip = shape;
    }
}

/// <summary>Holds what floats over an element without giving it any size of its own to hug: it takes the room it is arranged in.</summary>
public sealed class Floating : Decorator
{
    protected override Size MeasureOverride(Size available)
    {
        // Its natural width, whatever the room: arranging then gives it the room, or more than a narrow picture has.
        Child?.Measure(new Size(double.PositiveInfinity, available.Height));
        return new Size(0, 0);
    }

    protected override Size ArrangeOverride(Size final)
    {
        // Never measured again here: a size asked for during arrange tells this element its child changed, and layout would go
        // round for ever on the window's thread, input waiting behind it. A child wider than a narrow picture stands past its sides.
        double width = Math.Max(final.Width, Child?.DesiredSize.Width ?? 0);
        Child?.Arrange(new Rect((final.Width - width) / 2, 0, width, final.Height));
        return final;
    }
}
