using System.Windows;
using System.Windows.Controls;

namespace Kairos.Ui;

/// <summary>Cards in as many equal columns as fit: they share the whole width, with no gap left at the end of a row.</summary>
public sealed class CardGrid : Panel
{
    const double MinCard = 240, Gap = 12;

    /// <summary>How many columns, when the list decides it for all its rows alike (0: as many as fit this panel).</summary>
    public static readonly DependencyProperty ColumnsProperty = DependencyProperty.Register(nameof(Columns), typeof(int), typeof(CardGrid),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange));

    public int Columns
    {
        get => (int)GetValue(ColumnsProperty);
        set => SetValue(ColumnsProperty, value);
    }

    /// <summary>How many cards fit across <paramref name="width"/>.</summary>
    internal static int ColumnsFor(double width) => double.IsInfinity(width) ? 3 : Math.Max(1, (int)((width + Gap) / (MinCard + Gap)));

    int ColumnsIn(double width) => Columns > 0 ? Columns : ColumnsFor(width);

    static double CardWidth(double width, int columns) =>
        double.IsInfinity(width) ? MinCard : Math.Max(0, (width - Gap * (columns - 1)) / columns);

    protected override Size MeasureOverride(Size available)
    {
        int columns = ColumnsIn(available.Width);
        double card = CardWidth(available.Width, columns), height = 0, row = 0;
        int at = 0;
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(new Size(card, double.PositiveInfinity));
            row = Math.Max(row, child.DesiredSize.Height);
            if (++at % columns == 0)
            {
                height += row + Gap;
                row = 0;
            }
        }
        height += row;
        return new Size(double.IsInfinity(available.Width) ? card * columns + Gap * (columns - 1) : available.Width, height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        int columns = ColumnsIn(final.Width);
        double card = CardWidth(final.Width, columns), y = 0, row = 0;
        int at = 0;
        foreach (UIElement child in InternalChildren)
        {
            child.Arrange(new Rect((at % columns) * (card + Gap), y, card, child.DesiredSize.Height));
            row = Math.Max(row, child.DesiredSize.Height);
            if (++at % columns == 0)
            {
                y += row + Gap;
                row = 0;
            }
        }
        return final;
    }
}

/// <summary>Holds its content to one shape, as big as the room allows: a picture keeps its shape whatever the window does.</summary>
public sealed class Fitted : Decorator
{
    public static readonly DependencyProperty AspectProperty = DependencyProperty.Register(nameof(Aspect), typeof(double), typeof(Fitted),
        new FrameworkPropertyMetadata(16.0 / 9, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double Aspect
    {
        get => (double)GetValue(AspectProperty);
        set => SetValue(AspectProperty, value);
    }

    protected override Size MeasureOverride(Size available)
    {
        double width = Math.Min(double.IsInfinity(available.Width) ? 640 : available.Width, double.IsInfinity(available.Height) ? double.MaxValue : available.Height * Aspect);
        var size = new Size(width, width / Aspect);
        Child?.Measure(size);
        return size;
    }

    protected override Size ArrangeOverride(Size final)
    {
        Child?.Arrange(new Rect(final));
        return final;
    }
}
