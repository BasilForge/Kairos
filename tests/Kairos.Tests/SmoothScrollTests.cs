using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Kairos.Ui;

namespace Kairos.Tests;

/// <summary>The wheel glides one notch at a time, notches add up, and the scroll bar or code stop the glide where they put it.</summary>
public static class SmoothScrollTests
{
    static SmoothScroller Make(double content)
    {
        var scroller = new SmoothScroller { Content = new Border { Height = content }, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        scroller.Measure(new Size(200, 200));
        scroller.Arrange(new Rect(0, 0, 200, 200));
        scroller.UpdateLayout();
        return scroller;
    }

    static void Wheel(SmoothScroller scroller, int delta) =>
        scroller.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, delta) { RoutedEvent = UIElement.MouseWheelEvent });

    /// <summary>How far one notch goes on this PC (Windows' wheel lines, 16 px each).</summary>
    static double Notch => SystemParameters.WheelScrollLines < 0 ? 200 : SystemParameters.WheelScrollLines * 16.0;

    static void With(bool immediate, Action test) => TestKit.OnSta(() =>
    {
        bool was = Spring.Immediate;
        Spring.Immediate = immediate;
        try
        {
            test();
        }
        finally
        {
            Spring.Immediate = was;
        }
    });

    [Test]
    public static void A_wheel_notch_goes_one_notch_down() => With(true, () =>
    {
        var scroller = Make(2000);
        Wheel(scroller, -120);
        scroller.UpdateLayout();
        Assert.Near(Notch, scroller.VerticalOffset, 0.5, "one notch");
    });

    [Test]
    public static void Notches_add_up_while_it_glides() => With(false, () =>
    {
        var scroller = Make(2000);
        Wheel(scroller, -120);
        Wheel(scroller, -120);
        Assert.Near(2 * Notch, scroller.GlideTarget, 0.5, "two notches before the first has landed");
    });

    [Test]
    public static void A_scroll_bar_move_stops_the_glide() => With(false, () =>
    {
        var scroller = Make(2000);
        Wheel(scroller, -120);
        scroller.ScrollToVerticalOffset(10); // as the scroll bar or the keyboard do
        scroller.UpdateLayout();
        Assert.Near(10, scroller.GlideTarget, 0.5, "the glide stops where it was put");
        Wheel(scroller, -120);
        Assert.Near(10 + Notch, scroller.GlideTarget, 0.5, "and the next notch goes on from there");
    });

    [Test]
    public static void Nothing_to_scroll_leaves_the_wheel_alone() => With(true, () =>
    {
        var scroller = Make(100);
        Wheel(scroller, -120);
        scroller.UpdateLayout();
        Assert.Equal(0.0, scroller.GlideTarget, "no glide");
        Assert.Equal(0.0, scroller.VerticalOffset, "no scroll");
    });
}
