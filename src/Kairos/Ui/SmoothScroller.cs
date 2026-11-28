using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Kairos.Ui;

/// <summary>
/// A scroller whose wheel glides instead of jumping: one notch goes as far as Windows says, on a spring, and notches turned
/// while it glides add up. The scroll bar, the keyboard or code moving it stop the glide where they put it. With Windows'
/// animation effects off, the wheel scrolls at once. Looks like any scroller (Theme.xaml).
/// </summary>
public sealed class SmoothScroller : ScrollViewer
{
    readonly Spring _glide;
    /// <summary>The offset the glide asked for last: a scroll landing elsewhere came from someone else.</summary>
    double _asked;
    /// <summary>A wheel glide is under way (counted for the Library's cards: see <see cref="LaterCard"/>).</summary>
    bool _gliding;

    public SmoothScroller()
    {
        _glide = new Spring(v =>
        {
            _asked = Math.Clamp(v, 0, Math.Max(0, ScrollableHeight));
            ScrollToVerticalOffset(_asked);
            if (_gliding && v == _glide!.Target)
            {
                _gliding = false;
                LaterCard.GlideEnded(); // the Library's list is described to Windows again (LibraryList)
            }
        }, 520, 46) { Tolerance = Spring.InPixels };
        // Only this scroller's own moves (a text box's inner scroller bubbles its own too).
        ScrollChanged += (_, e) =>
        {
            if (ReferenceEquals(e.OriginalSource, this) && e.VerticalChange != 0 && Math.Abs(VerticalOffset - _asked) > 0.5)
                _glide.Jump(VerticalOffset);
        };
    }

    /// <summary>Where the wheel is taking it (tests).</summary>
    internal double GlideTarget => _glide.Target;

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        // A scroller inside took the wheel first (the event bubbles), or there is nothing to scroll.
        if (e.Handled || ScrollableHeight <= 0)
        {
            base.OnMouseWheel(e);
            return;
        }
        // As far per notch as WPF's own wheel goes (Windows' lines, 16 px each), or a page with "one screen at a time".
        double step = SystemParameters.WheelScrollLines < 0 ? ViewportHeight : SystemParameters.WheelScrollLines * 16.0;
        double to = Math.Clamp(_glide.Target - e.Delta / 120.0 * step, 0, ScrollableHeight);
        e.Handled = true;
        if (!_gliding)
        {
            _gliding = true;
            LaterCard.Gliding++;
        }
        _glide.To(to); // gliding always: Windows' "Animation effects" setting is off on many gaming PCs (owner's choice)
    }
}
