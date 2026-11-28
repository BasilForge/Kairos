using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Kairos.Ui;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

/// <summary>Full screen keeps the player's top bar (Share, Edit, the star, Delete): over the picture, with the controls (2026-11-14).</summary>
public static class ViewerFullBarTests
{
    internal static VideoViewer Opened()
    {
        if (Application.Current == null)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add((ResourceDictionary)Application.LoadComponent(new Uri("/Kairos;component/Ui/Theme.xaml", UriKind.Relative)));
        }
        var viewer = new VideoViewer();
        viewer.Show(new ClipItem
        {
            Path = @"C:\kairos-test\Valorant\Valorant 2026-10-01 12-00-00.mp4", Name = "Valorant 2026-10-01 12-00-00", App = "Valorant",
            Time = new DateTime(2026, 10, 1, 12, 0, 0), Size = 80_000_000,
        });
        return viewer;
    }

    static void Pump(TimeSpan time)
    {
        var frame = new DispatcherFrame();
        var stop = new DispatcherTimer { Interval = time };
        stop.Tick += (_, _) =>
        {
            stop.Stop();
            frame.Continue = false;
        };
        stop.Start();
        Dispatcher.PushFrame(frame);
    }

    /// <summary>The motion's two steps, as FullScreenMotion runs them: the size changes under its cover, then it ends.</summary>
    static void Full(VideoViewer viewer, bool full)
    {
        ((IFullScreenStage)viewer).Jump(full);
        ((IFullScreenStage)viewer).Done();
    }

    /// <summary>Springs at their end at once (and back as they were after).</summary>
    static void Instant(Action test)
    {
        bool was = Spring.Immediate;
        Spring.Immediate = true;
        try
        {
            test();
        }
        finally
        {
            Spring.Immediate = was;
        }
    }

    [Test]
    public static void In_full_screen_the_top_bar_comes_and_goes_with_the_controls() => TestKit.OnSta(() => Instant(() =>
    {
        var viewer = Opened();
        Full(viewer, true);
        Assert.True(viewer.TopBarShown, "shown over the picture with the controls");
        Pump(TimeSpan.FromSeconds(3.2)); // the mouse still: the controls go
        Assert.True(!viewer.TopBarShown, "gone with the controls");
    }));

    [Test]
    public static void The_top_bar_waits_for_the_full_screen_motion_to_end() => TestKit.OnSta(() => Instant(() =>
    {
        var viewer = Opened();
        ((IFullScreenStage)viewer).Jump(true);
        Assert.True(viewer.TopBar.Visibility != Visibility.Visible, "not at the top of the screen while the picture still grows (review 2026-11-14)");
        ((IFullScreenStage)viewer).Done();
        Assert.True(viewer.TopBarShown, "there once it has grown");
    }));

    [Test]
    public static void Leaving_full_screen_brings_the_top_bar_back() => TestKit.OnSta(() => Instant(() =>
    {
        var viewer = Opened();
        Full(viewer, true);
        Pump(TimeSpan.FromSeconds(3.2)); // gone with the controls
        Full(viewer, false);
        Assert.True(viewer.TopBarShown && viewer.TopBar.Opacity >= 1, "back in its strip above the picture, whole and clickable (review 2026-11-14: its fade checked)");
        Assert.Equal(new VideoViewer().TopBar.Margin, viewer.TopBar.Margin, "its place beside the window's buttons, as the page has it");
    }));

    [Test]
    public static void Back_in_full_screen_leaves_full_screen() => TestKit.OnSta(() =>
    {
        var viewer = Opened();
        Full(viewer, true);
        viewer.CloseButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(viewer.IsOpen && !viewer.IsFull, "full screen left, the clip still open");
    });
}
