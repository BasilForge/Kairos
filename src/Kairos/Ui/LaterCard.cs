using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Kairos.Ui;

/// <summary>
/// A Library card made a moment after its line while the Library glides. Its line comes in off screen, ahead of the
/// scrolling; made with it, a new line's four cards cost 5-7 ms at once, two frames of a 280 Hz screen dropped at each new
/// line (the owner felt the scrolling catch, 2026-11-11). Made one card at a time between frames, none is dropped. Until it
/// is made it keeps a card's height, so the lines around it never move; while nothing glides it is made at once.
/// </summary>
public sealed class LaterCard : ContentControl
{
    public static readonly DependencyProperty CardProperty = DependencyProperty.Register(nameof(Card), typeof(DataTemplate), typeof(LaterCard),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>The card's own template.</summary>
    public DataTemplate? Card
    {
        get => (DataTemplate?)GetValue(CardProperty);
        set => SetValue(CardProperty, value);
    }

    /// <summary>A made card's height at a width (whole pixels): what one still to be made keeps.</summary>
    static readonly Dictionary<int, double> Heights = [];

    bool _made, _asked;

    public LaterCard()
    {
        Focusable = false;
        IsTabStop = false;
    }

    /// <summary>Lines made now come in ahead of a glide (the Library's own scroller says so).</summary>
    internal static int Gliding;

    /// <summary>The last glide ended (the Library's list is described to Windows again: <see cref="LibraryList"/>).</summary>
    internal static event Action? Rested;

    internal static void GlideEnded()
    {
        if (--Gliding == 0)
            Rested?.Invoke();
    }

    protected override Size MeasureOverride(Size constraint)
    {
        if (!_made)
        {
            int width = double.IsInfinity(constraint.Width) ? -1 : (int)Math.Round(constraint.Width);
            if (Gliding > 0 && width > 0 && Heights.TryGetValue(width, out double height))
            {
                if (!_asked)
                {
                    _asked = true;
                    Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                    {
                        Make();
                        // Made and laid out in its own turn: left to the next layout, the line's four were made together again.
                        UpdateLayout();
                    });
                }
                return new Size(constraint.Width, height);
            }
            Make();
        }
        var size = base.MeasureOverride(constraint);
        if (!double.IsInfinity(constraint.Width) && Content != null)
            Heights[(int)Math.Round(constraint.Width)] = size.Height;
        return size;
    }

    void Make()
    {
        if (_made)
            return;
        _made = true;
        ContentTemplate = Card;
    }
}
