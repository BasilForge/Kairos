using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Kairos.Ui.Edit;

/// <summary>
/// A column that never scrolls: its children one under another, and when they do not all fit, the ones marked
/// <c>Optional</c> (a hint, a label) are left out until the rest fits, the lowest <c>Priority</c> first and among equal
/// ones the last first; one followed by a child marked <c>StandIn</c> (a smaller form of it) gives way to that instead.
/// The inspector's pages use it so nothing is cut off and nothing scrolls at the window's smallest size.
/// </summary>
public sealed class FitPanel : Panel
{
    public static readonly DependencyProperty OptionalProperty = DependencyProperty.RegisterAttached("Optional", typeof(bool), typeof(FitPanel),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsParentMeasure));

    public static bool GetOptional(UIElement element) => (bool)element.GetValue(OptionalProperty);

    public static void SetOptional(UIElement element, bool value) => element.SetValue(OptionalProperty, value);

    /// <summary>When an optional child goes: the lowest first (default 0).</summary>
    public static readonly DependencyProperty PriorityProperty = DependencyProperty.RegisterAttached("Priority", typeof(int), typeof(FitPanel),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsParentMeasure));

    public static int GetPriority(UIElement element) => (int)element.GetValue(PriorityProperty);

    public static void SetPriority(UIElement element, int value) => element.SetValue(PriorityProperty, value);

    /// <summary>A smaller form of the optional child before it, shown only when that one is left out.</summary>
    public static readonly DependencyProperty StandInProperty = DependencyProperty.RegisterAttached("StandIn", typeof(bool), typeof(FitPanel),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsParentMeasure));

    public static bool GetStandIn(UIElement element) => (bool)element.GetValue(StandInProperty);

    public static void SetStandIn(UIElement element, bool value) => element.SetValue(StandInProperty, value);

    readonly HashSet<UIElement> _left = [];
    double _whole = -1;

    public FitPanel() => ClipToBounds = true;

    /// <summary>The children left out at the last layout (tests read it).</summary>
    public IReadOnlyCollection<UIElement> LeftOut => _left;

    /// <summary>Whether <paramref name="d"/> is in a child some FitPanel left out (laid out of sight, though WPF calls it visible).</summary>
    internal static bool IsLeftOut(DependencyObject d)
    {
        for (DependencyObject? at = d, parent; at != null; at = parent)
        {
            parent = at is Visual ? VisualTreeHelper.GetParent(at) : null;
            if (parent is FitPanel panel && at is UIElement child && panel._left.Contains(child))
                return true;
        }
        return false;
    }

    /// <summary>Its height with every optional line it can leave out left out (a <see cref="SectionStack"/> gives each this first).</summary>
    public double Least { get; private set; }

    /// <summary>The line a little more room brings back first (the last one left out): how much it matters and the room it needs.</summary>
    public (int Priority, double Need)? Next { get; private set; }

    protected override Size MeasureOverride(Size available)
    {
        double width = 0, whole = 0;
        var children = InternalChildren.Cast<UIElement>().ToList();
        foreach (var child in children)
        {
            child.Measure(new Size(available.Width, double.PositiveInfinity));
            width = Math.Max(width, child.DesiredSize.Width);
            if (!GetStandIn(child))
                whole += child.DesiredSize.Height;
        }
        // Its whole height changed (a line shown or hidden): a stack holding it to a share shares the room again, since its
        // size, held to that share, may stay the same and tell the stack nothing.
        if (_whole >= 0 && whole != _whole)
            for (var at = VisualTreeHelper.GetParent(this); at != null; at = VisualTreeHelper.GetParent(at))
                if (at is SectionStack stack)
                {
                    stack.InvalidateMeasure();
                    break;
                }
        _whole = whole;
        var optional = Enumerable.Range(0, children.Count).Where(i => GetOptional(children[i]))
            .OrderBy(i => GetPriority(children[i])).ThenByDescending(i => i).ToList();
        bool HasStandIn(int i) => i + 1 < children.Count && GetStandIn(children[i + 1]);
        double Height(int i) => children[i].DesiredSize.Height;
        // Leaves lines out in their order until the rest fits in room: the height left, and the last line left out (-1: none).
        double Fit(double room, HashSet<UIElement>? left, out int last)
        {
            double total = whole;
            last = -1;
            left?.Clear();
            for (int i = 0; i < children.Count; i++)
                if (GetStandIn(children[i]))
                    left?.Add(children[i]); // until what it stands in for goes
            foreach (int i in optional)
            {
                if (total <= room)
                    break;
                if (Height(i) <= 0)
                    continue;
                if (HasStandIn(i) && Height(i + 1) >= Height(i))
                    continue; // its smaller form is no smaller here (one sound track): it stays whole
                left?.Add(children[i]);
                total -= Height(i);
                if (HasStandIn(i))
                {
                    left?.Remove(children[i + 1]);
                    total += Height(i + 1);
                }
                last = i;
            }
            return total;
        }
        Least = Fit(0, null, out _);
        double total = Fit(available.Height, _left, out int lastOut);
        Next = lastOut < 0 ? null : (GetPriority(children[lastOut]), Height(lastOut) - (HasStandIn(lastOut) ? Height(lastOut + 1) : 0));
        return new Size(width, double.IsInfinity(available.Height) ? total : Math.Min(total, available.Height));
    }

    protected override Size ArrangeOverride(Size final)
    {
        double y = 0;
        foreach (UIElement child in InternalChildren)
        {
            double h = child.DesiredSize.Height;
            if (_left.Contains(child))
            {
                child.Arrange(new Rect(0, -10_000, final.Width, h)); // out of sight (the panel clips)
                continue;
            }
            child.Arrange(new Rect(0, y, final.Width, h));
            y += h;
        }
        return final;
    }
}

/// <summary>
/// Equal cells, <see cref="Most"/> a row (four), one fewer when that many would be narrower than <see cref="Narrowest"/> (the
/// text styles and the transitions: Advanced's narrow properties panel). A tile's name then has room for its longest word in
/// every language, on two lines at most.
/// </summary>
public sealed class FitGrid : System.Windows.Controls.Primitives.UniformGrid
{
    internal const double MinCell = 70;

    /// <summary>The most tiles a row holds.</summary>
    public int Most { get; set; } = 4;

    /// <summary>The narrowest a cell may be (its tile's gap and edge included) before a row holds one fewer.</summary>
    public double Narrowest { get; set; } = MinCell;

    protected override Size MeasureOverride(Size constraint)
    {
        int columns = double.IsInfinity(constraint.Width) || constraint.Width >= Most * Narrowest ? Most : Most - 1;
        if (Columns != columns)
            Columns = columns;
        return base.MeasureOverride(constraint);
    }
}

/// <summary>
/// The colour looks' tiles: as many a row as the width holds with each cell at least <see cref="Narrowest"/> wide, between
/// <see cref="Fewest"/> and <see cref="Most"/> (3 to 5 in Advanced's panel by its size level, 3 or 4 in Simple's sheet).
/// </summary>
public sealed class LookGrid : System.Windows.Controls.Primitives.UniformGrid
{
    public double Narrowest { get; set; } = 96;

    public int Fewest { get; set; } = 3;

    public int Most { get; set; } = 5;

    protected override Size MeasureOverride(Size constraint)
    {
        int columns = double.IsInfinity(constraint.Width) ? Most : Math.Clamp((int)(constraint.Width / Narrowest), Fewest, Most);
        if (Columns != columns)
            Columns = columns;
        return base.MeasureOverride(constraint);
    }
}

/// <summary>
/// The properties panel's tabs in one row across its width: each gets what its icon and word need and an equal share of what
/// is left, so a long word is not cut while a short one leaves room; short of room, each gets its share of the need.
/// </summary>
public sealed class TabRow : Panel
{
    /// <summary>What each child needs, measured without a limit.</summary>
    double[] _needs = [];

    protected override Size MeasureOverride(Size available)
    {
        var children = InternalChildren.Cast<UIElement>().ToList();
        foreach (var child in children)
            child.Measure(new Size(double.PositiveInfinity, available.Height));
        _needs = [.. children.Select(c => c.DesiredSize.Width)];
        var widths = Widths(available.Width);
        for (int i = 0; i < children.Count; i++)
            children[i].Measure(new Size(widths[i], available.Height)); // its share: a word trims there only when the row is short of room
        return new Size(double.IsInfinity(available.Width) ? _needs.Sum() : available.Width, children.Select(c => c.DesiredSize.Height).DefaultIfEmpty().Max());
    }

    protected override Size ArrangeOverride(Size final)
    {
        var widths = Widths(final.Width);
        double x = 0;
        int i = 0;
        foreach (UIElement child in InternalChildren)
        {
            child.Arrange(new Rect(x, 0, widths[i], final.Height));
            x += widths[i++];
        }
        return final;
    }

    /// <summary>Each child's width in a row this wide: its need and an equal share of the rest, or short of room its share of the need.</summary>
    double[] Widths(double width)
    {
        double need = _needs.Sum();
        return double.IsInfinity(width) || need <= 0 ? _needs
            : [.. _needs.Select(n => width >= need ? n + (width - need) / _needs.Length : width * n / need)];
    }
}
