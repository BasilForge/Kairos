using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace Kairos.Ui;

public enum PhWeight { Regular, Duotone }

/// <summary>
/// A Phosphor icon (<see cref="Phosphor"/>) filled in <see cref="Foreground"/>, <see cref="Size"/> square: Regular, or
/// Duotone with its 20 % layer under the regular one. It reads the same in right-to-left unless it points (<see cref="Mirrors"/>).
/// </summary>
public sealed class PhIcon : FrameworkElement
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(nameof(Kind), typeof(string), typeof(PhIcon),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty WeightProperty = DependencyProperty.Register(nameof(Weight), typeof(PhWeight), typeof(PhIcon),
        new FrameworkPropertyMetadata(PhWeight.Regular, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SizeProperty = DependencyProperty.Register(nameof(Size), typeof(double), typeof(PhIcon),
        new FrameworkPropertyMetadata(18.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(typeof(PhIcon),
        new FrameworkPropertyMetadata(SystemColors.ControlTextBrush, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MirrorsProperty = DependencyProperty.Register(nameof(Mirrors), typeof(bool), typeof(PhIcon),
        new FrameworkPropertyMetadata(false, (d, _) => ((PhIcon)d).Orient()));

    public string? Kind { get => (string?)GetValue(KindProperty); set => SetValue(KindProperty, value); }
    public PhWeight Weight { get => (PhWeight)GetValue(WeightProperty); set => SetValue(WeightProperty, value); }
    public double Size { get => (double)GetValue(SizeProperty); set => SetValue(SizeProperty, value); }
    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    /// <summary>True for an icon that points (an arrow): it turns round in right-to-left like the layout.</summary>
    public bool Mirrors { get => (bool)GetValue(MirrorsProperty); set => SetValue(MirrorsProperty, value); }

    public PhIcon() => Orient();

    void Orient()
    {
        if (Mirrors)
            ClearValue(FlowDirectionProperty);
        else
            FlowDirection = FlowDirection.LeftToRight;
    }

    protected override Size MeasureOverride(Size availableSize) => new(Size, Size);

    // Only the glyph's square, so alignment places it in a bigger slot: centred under Stretch, on the correct side in right-to-left.
    protected override Size ArrangeOverride(Size finalSize) => new(Size, Size);

    protected override void OnRender(DrawingContext dc)
    {
        if (string.IsNullOrEmpty(Kind))
            return;
        dc.PushTransform(new ScaleTransform(Size / 256, Size / 256));
        if (Weight == PhWeight.Duotone && Phosphor.Back(Kind) is { } back)
        {
            dc.PushOpacity(0.2);
            dc.DrawGeometry(Foreground, null, back);
            dc.Pop();
        }
        dc.DrawGeometry(Foreground, null, Phosphor.Regular(Kind));
        dc.Pop();
    }
}
