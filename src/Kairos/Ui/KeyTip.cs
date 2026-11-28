using System.Windows;
using System.Windows.Controls;

namespace Kairos.Ui;

/// <summary>A tooltip that names its button's key beside what it does ("Share  S"): learnt by resting the mouse on it.</summary>
internal static class KeyTip
{
    /// <summary>The label alone without a key; else the label, then the key in a small cap (never mirrored: "Ctrl+D").</summary>
    public static object Make(string label, string? key)
    {
        if (key == null)
            return label;
        var cap = new TextBlock { Text = key, FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
        cap.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        var box = new Border
        {
            Child = cap,
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(5, 0, 5, 1),
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            FlowDirection = FlowDirection.LeftToRight,
        };
        box.SetResourceReference(Border.BorderBrushProperty, "StrokeStrong");
        var tip = new StackPanel { Orientation = Orientation.Horizontal };
        tip.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        tip.Children.Add(box);
        return tip;
    }
}
