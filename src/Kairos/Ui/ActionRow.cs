using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace Kairos.Ui;

/// <summary>
/// The picture's height: 430, less when the window is so short that the page under it (the row of actions, the meters and
/// the latest clip) would not show whole: the page then fits the window, with no scrolling and no space left under it.
/// </summary>
public sealed class StageHeightConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        double viewport = values[0] is double v ? v : 0, row = values[1] is double r ? r : 0, below = values.Length > 2 && values[2] is double b ? b : 0;
        // Never below what its head and its foot need; no scroller around it (viewport 0): the design height.
        // 12 under the picture, 12 under the row, 12 under the page (PageColumn's foot).
        return viewport <= 0 ? 430.0 : Math.Clamp(viewport - 12 - row - 12 - below - 12, 220, 430);
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>
/// The Status page's actions: the buttons showing in equal columns, each filling its column. When the widest name does not
/// fit one line, the hotkey caps go (the key moves to the tooltip); if equal columns still do not fit but the buttons do,
/// one line where each is as wide as it needs plus an equal share of the rest; else half as many columns on two lines,
/// then one under another. A button is never made narrower than its name.
/// </summary>
public sealed class ActionRow : Panel
{
    public double Gap { get; set; } = 10;

    List<UIElement> _shown = [];
    int _columns = 1;
    double[]? _fit; // one line of unequal columns: each button's own width, before its share of the rest

    protected override Size MeasureOverride(Size available)
    {
        _shown = InternalChildren.Cast<UIElement>().Where(c => c.Visibility != Visibility.Collapsed).ToList();
        foreach (var child in InternalChildren.Cast<UIElement>())
            child.Measure(_shown.Contains(child) ? new Size(double.PositiveInfinity, double.PositiveInfinity) : new Size());
        int n = _shown.Count;
        if (n == 0)
            return new Size();
        // The widths with and without the caps are worked out, never tried by switching them (that would lay the page out again and again).
        bool hiddenNow = KeyCaps.GetHidden(this);
        double WidestWith(bool keys) => _shown.Max(c => Natural(c) + (keys == !hiddenNow ? 0 : keys ? Caps(c) : -Caps(c)));
        // Four columns whatever the number of buttons (fewer sit at the reading start); five buttons, five columns.
        int full = Math.Max(n, 4);
        (int Columns, bool Keys)[] tiers = [(full, true), (full, false), ((full + 1) / 2, false), (1, false)];
        var pick = tiers[^1];
        double widest = 0;
        foreach (var tier in tiers)
        {
            widest = WidestWith(tier.Keys);
            // Caps hidden come back only with a DIP to spare: at the exact width the two widths can round either way, and the row would flip every layout.
            double spare = tier.Keys && hiddenNow ? 1 : 0;
            if (tier.Columns == 1 || widest * tier.Columns + Gap * (tier.Columns - 1) + spare <= available.Width)
            {
                pick = tier;
                break;
            }
        }
        // Recording's Stop with its time and size is the widest: one line of unequal columns beats a second line.
        double[] bare = [.. _shown.Select(c => Natural(c) - (hiddenNow ? 0 : Caps(c)))];
        _fit = pick.Columns < full && n > 1 && bare.Sum() + Gap * (n - 1) <= available.Width ? bare : null;
        if (_fit != null)
            pick = (n, false);
        _columns = pick.Columns;
        if (hiddenNow == pick.Keys)
            KeyCaps.SetHidden(this, !pick.Keys);
        foreach (var child in _shown.OfType<FrameworkElement>())
            if (!pick.Keys && Describe(child) is { } tip)
                child.ToolTip = tip;
            else
                child.ClearValue(FrameworkElement.ToolTipProperty);
        int lines = (n + _columns - 1) / _columns;
        return new Size(double.IsInfinity(available.Width) ? widest * _columns + Gap * (_columns - 1) : available.Width,
            lines * _shown.Max(c => c.DesiredSize.Height) + Gap * (lines - 1));
    }

    /// <summary>What a button needs: Save clip's pill is as wide as its column, so its own width says nothing.</summary>
    static double Natural(UIElement child) => child is SaveMorph save ? save.NaturalWidth : child.DesiredSize.Width;

    protected override Size ArrangeOverride(Size final)
    {
        double line = _shown.Count == 0 ? 0 : _shown.Max(c => c.DesiredSize.Height);
        double cell = (final.Width - Gap * (_columns - 1)) / _columns;
        double share = _fit is { } fit ? (final.Width - Gap * (_shown.Count - 1) - fit.Sum()) / _shown.Count : 0, x = 0;
        for (int i = 0; i < _shown.Count; i++)
        {
            double width = _fit is { } own ? own[i] + share : cell;
            double left = _fit != null ? x : i % _columns * (cell + Gap);
            _shown[i].Arrange(new Rect(left, i / _columns * (line + Gap), width, line));
            x += width + Gap;
            if (_shown[i] is SaveMorph save)
                save.FillWidth = width;
        }
        foreach (var child in InternalChildren.Cast<UIElement>().Except(_shown))
            child.Arrange(new Rect());
        return final;
    }

    static IEnumerable<T> Within<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T found)
                yield return found;
            foreach (var deeper in Within<T>(child))
                yield return deeper;
        }
    }

    /// <summary>The width a button's caps take (with their margin), shown or not.</summary>
    static double Caps(DependencyObject button) => Within<KeyCaps>(button).Sum(k => k.ShownWidth);

    /// <summary>"Name (Key)" of a button whose caps are hidden; null without a key.</summary>
    static string? Describe(DependencyObject button)
    {
        string? keys = Within<KeyCaps>(button).Select(k => k.Keys).FirstOrDefault(k => !string.IsNullOrEmpty(k));
        string? name = Within<TextBlock>(button).Select(t => t.Text).FirstOrDefault(t => t.Length > 0);
        return keys == null || name == null ? null : $"{name} ({keys})";
    }
}
