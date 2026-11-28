using System.Windows;
using System.Windows.Controls;

namespace Kairos.Ui;

/// <summary>
/// Its content as wide as there is room, up to the content's own MaxWidth, from the reading start (the left edge, the
/// right one in Arabic): every page then starts the same distance after the side bar, as Windows 11 Settings does. A
/// stretched element with a MaxWidth would be centred; one aligned to the start would shrink to what it holds.
/// </summary>
public sealed class StartColumn : Decorator
{
    static double Room(FrameworkElement child, double width) =>
        Math.Min(width, child.MaxWidth + child.Margin.Left + child.Margin.Right);

    protected override Size MeasureOverride(Size constraint)
    {
        if (Child is not FrameworkElement child)
            return default;
        child.Measure(new Size(Room(child, constraint.Width), constraint.Height));
        return child.DesiredSize;
    }

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        if (Child is FrameworkElement child)
            child.Arrange(new Rect(0, 0, Room(child, arrangeSize.Width), arrangeSize.Height)); // mirrored in Arabic: x 0 is the right edge
        return arrangeSize;
    }
}
