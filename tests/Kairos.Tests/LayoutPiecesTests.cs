using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Kairos.Ui;

namespace Kairos.Tests;

/// <summary>The pieces the new look stands on: layout that settles, a picture that keeps its shape, motion that costs no layout.</summary>
public static class LayoutPiecesTests
{
    static void OnSta(Action test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                test();
            }
            catch (Exception e)
            {
                failure = e;
            }
            Dispatcher.CurrentDispatcher.InvokeShutdown();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure != null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    /// <summary>
    /// A size asked for during arrange told the element its child had changed, and layout went round for ever: the window's thread
    /// stayed nine tenths busy from the first clip opened on, even after it closed, and presses waited behind it.
    /// </summary>
    [Test]
    public static void What_floats_settles_when_the_picture_is_narrower_than_it()
    {
        OnSta(() =>
        {
            var child = new Border { Child = new Grid { Width = 550, Height = 56 }, VerticalAlignment = VerticalAlignment.Bottom };
            var floating = new Floating { Child = child };
            floating.Measure(new Size(1000, 600));
            floating.Arrange(new Rect(0, 0, 360, 600));
            Assert.True(floating.IsMeasureValid, "arranging it asks for no second measure");
            Assert.True(floating.IsArrangeValid, "and leaves it arranged");
            Assert.Equal(0.0, floating.DesiredSize.Width, "it takes no room from the picture");
            Assert.Equal(550.0, child.RenderSize.Width, "what floats keeps its own width over a narrow picture");
            Assert.Equal(-95.0, child.TransformToAncestor(floating).Transform(new Point()).X, "centred on it");
        });
    }

    [Test]
    public static void What_floats_takes_the_room_of_a_wide_picture()
    {
        OnSta(() =>
        {
            var child = new Border { Child = new Grid { Height = 56 } };
            var floating = new Floating { Child = child };
            floating.Measure(new Size(1000, 600));
            floating.Arrange(new Rect(0, 0, 900, 600));
            Assert.Equal(900.0, child.RenderSize.Width, "all of it");
            Assert.True(floating.IsMeasureValid, "settled");
        });
    }

    [Test]
    public static void The_picture_keeps_its_shape_in_any_room()
    {
        OnSta(() =>
        {
            foreach (var (room, aspect, width, height) in new[]
                     {
                         (new Size(1600, 900), 16.0 / 9, 1600.0, 900.0),
                         (new Size(2070, 979), 16.0 / 9, 1740.4, 979.0), // the window widened: page beside it, no frame around it
                         (new Size(370, 340), 16.0 / 9, 370.0, 208.1), // narrowed: page above and below
                         (new Size(1000, 600), 9.0 / 16, 337.5, 600.0), // an upright clip
                         (new Size(1000, 600), 1, 600.0, 600.0),
                     })
            {
                var box = new Fitted { Aspect = aspect, Child = new Grid() };
                box.Measure(room);
                Assert.True(Math.Abs(box.DesiredSize.Width - width) < 0.1, $"width in {room}: {box.DesiredSize.Width}");
                Assert.True(Math.Abs(box.DesiredSize.Height - height) < 0.1, $"height in {room}: {box.DesiredSize.Height}");
                box.Arrange(new Rect(box.DesiredSize));
                Assert.True(Math.Abs(box.Child!.RenderSize.Width / box.Child.RenderSize.Height - aspect) < 0.01, "what it holds has that shape too");
            }
        });
    }

    [Test]
    public static void Moving_the_piece_needs_no_layout()
    {
        OnSta(() =>
        {
            var piece = new SlidingPiece { Radius = 18 };
            piece.Measure(new Size(200, 400));
            piece.Arrange(new Rect(0, 0, 200, 400));
            for (int i = 0; i < 20; i++)
                piece.Place(i * 3, i * 3 + 36, vertical: true);
            Assert.True(piece.IsMeasureValid, "no measure");
            Assert.True(piece.IsArrangeValid, "no arrange");
        });
    }

    /// <summary>A switch's knob shows where it rests before it is ever loaded (a render's page never is: its switches had no knob).</summary>
    [Test]
    public static void A_switch_knob_shows_before_it_is_loaded()
    {
        OnSta(() =>
        {
            var knob = new SpringKnob { Radius = 10.5, Fill = System.Windows.Media.Brushes.White };
            var pixels = EditorUiTests.Pixels(EditorUiTests.Shot(knob, 40, 21));
            byte Alpha(int x, int y) => pixels[(y * 40 + x) * 4 + 3];
            Assert.True(!knob.IsLoaded && Alpha(10, 10) > 200, $"off: the knob at the start (alpha {Alpha(10, 10)})");
            Assert.Equal(0, Alpha(35, 10), "and nothing at the other end");
        });
    }

    [Test]
    public static void A_motion_in_pixels_ends_when_it_cannot_be_seen_any_more()
    {
        double last = 0;
        var spring = new Spring(v => last = v, 800, 54) { Tolerance = 0.33 };
        spring.Jump(0);
        spring.To(400);
        double seconds = 0;
        while (!spring.Step(1 / 280.0) && seconds < 2)
            seconds += 1 / 280.0;
        Assert.Equal(400.0, last, "it lands on its target");
        Assert.True(seconds < 0.35, $"quick: {seconds:F2} s");
    }
}
