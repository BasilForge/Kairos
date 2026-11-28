using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Kairos.Ui.Edit;

/// <summary>
/// The inspector's sections one under another, never scrolling. When they do not all fit, each first gets the least it
/// needs (its <see cref="FitPanel"/> with every optional line left out; anything else, all of it), so none is cut while
/// another could still give way. Then lines come back as one page brings them back: the one that matters most first
/// (the speed tiles, then the blocks' full forms, then headings, then hints), the top section's first among equals,
/// while any fits. With too little room even for the least, the top ones stay whole and the last are cut, as one page was.
/// </summary>
public sealed class SectionStack : Panel
{
    public SectionStack() => ClipToBounds = true;

    /// <summary>The room a <see cref="SheetScroll"/> around it gives: it fits that, and goes past it only with every section at its least.</summary>
    internal double Room { get; set; } = double.PositiveInfinity;

    protected override Size MeasureOverride(Size available)
    {
        var children = InternalChildren.Cast<UIElement>().ToList();
        int n = children.Count;
        bool scrolls = double.IsInfinity(available.Height) && !double.IsInfinity(Room);
        double width = available.Width, room = scrolls ? Room : available.Height;
        var whole = new double[n];
        for (int i = 0; i < n; i++)
        {
            children[i].Measure(new Size(width, double.PositiveInfinity));
            whole[i] = children[i].DesiredSize.Height;
        }
        double Got(int i) => children[i].DesiredSize.Height;
        double Used() => Enumerable.Range(0, n).Sum(Got);
        void Offer(int i, double height) => children[i].Measure(new Size(width, Math.Max(0, height)));
        if (whole.Sum() > room)
        {
            var fits = children.Select(Fitted).ToArray();
            var least = Enumerable.Range(0, n).Select(i => fits[i]?.Least ?? whole[i]).ToArray();
            if (least.Sum() >= room)
            {
                // In a scroller every section keeps its least and the rest scrolls into reach; else the last ones are cut.
                for (int i = 0; i < n; i++)
                    Offer(i, scrolls ? least[i] : Math.Min(least[i], room - Enumerable.Range(0, i).Sum(Got)));
            }
            else
            {
                for (int i = 0; i < n; i++)
                    Offer(i, least[i]);
                var done = new bool[n]; // a section whose next line rounding kept out: not asked again
                while (true)
                {
                    double left = room - Used();
                    int pick = -1;
                    for (int i = 0; i < n; i++)
                        if (!done[i] && fits[i]?.Next is { } next && next.Need <= left + 0.01 && (pick < 0 || next.Priority > fits[pick]!.Next!.Value.Priority))
                            pick = i;
                    if (pick < 0)
                        break;
                    double before = Got(pick);
                    Offer(pick, before + Math.Min(fits[pick]!.Next!.Value.Need + 0.5, left));
                    if (Got(pick) <= before)
                        done[pick] = true;
                }
            }
        }
        return new Size(children.Select(c => c.DesiredSize.Width).DefaultIfEmpty().Max(), Used());
    }

    /// <summary>A section's FitPanel: the child itself, or the root of its template (a host of the section templates).</summary>
    static FitPanel? Fitted(UIElement child)
    {
        DependencyObject? at = child;
        while (at is not null and not FitPanel)
            at = VisualTreeHelper.GetChildrenCount(at) == 1 ? VisualTreeHelper.GetChild(at, 0) : null;
        return at as FitPanel;
    }

    protected override Size ArrangeOverride(Size final)
    {
        double y = 0;
        foreach (UIElement child in InternalChildren)
        {
            child.Arrange(new Rect(0, y, final.Width, child.DesiredSize.Height));
            y += child.DesiredSize.Height;
        }
        return final;
    }
}

/// <summary>
/// Simple's sheet around its <see cref="SectionStack"/>: the sections fit the sheet's room as the inspector's do (optional
/// lines left out first), and it scrolls only when even their least forms do not fit, so no control is ever out of reach.
/// </summary>
public sealed class SheetScroll : ScrollViewer
{
    protected override Size MeasureOverride(Size constraint)
    {
        // A scroller gives its content endless height: the stack is told the real room first.
        if (Content is SectionStack stack && stack.Room != constraint.Height)
        {
            stack.Room = constraint.Height;
            stack.InvalidateMeasure();
        }
        return base.MeasureOverride(constraint);
    }
}
