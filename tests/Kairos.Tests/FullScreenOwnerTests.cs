using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Kairos.Ui;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

/// <summary>The window's full screen, held by the player; Edit takes the window from it straight to the editor's size.</summary>
public static class FullScreenOwnerTests
{
    [Test]
    public static void The_first_taker_makes_the_window_full()
    {
        var full = new FullScreenOwner();
        Assert.True(full.Take(FullHolder.Player), "nobody held it: the window goes full now");
        Assert.Equal(FullHolder.Player, full.Holder, "the player holds it");
    }

    [Test]
    public static void Only_the_holder_leaves_full_screen()
    {
        var full = new FullScreenOwner();
        Assert.True(!full.Release(FullHolder.Player), "nobody held it");
        full.Take(FullHolder.Player);
        Assert.True(full.Release(FullHolder.Player), "the holder lets go: the window leaves full now");
        Assert.Equal(FullHolder.None, full.Holder, "nobody holds it");
    }

    [Test]
    public static void A_display_change_lets_the_player_go()
    {
        var full = new FullScreenOwner();
        Assert.Equal(ScreensChanged.Nothing, full.OnScreensChanged(), "not full: nothing to do");
        full.Take(FullHolder.Player);
        Assert.Equal(ScreensChanged.Leave, full.OnScreensChanged(), "the player leaves full screen, as before");
    }

    [Test]
    public static void Leaving_full_screen_never_shows_a_window_put_away()
    {
        const int Normal = 1, Maximized = 3, Hide = 0, NoActivate = 4, MinimizedQuiet = 7;
        // In use: back as it was, maximized at once if it was.
        Assert.Equal((Normal, false), FullScreenOwner.ShowOnLeave(Normal, visible: true, minimized: false, active: true), "in use, normal");
        Assert.Equal((Maximized, false), FullScreenOwner.ShowOnLeave(Maximized, visible: true, minimized: false, active: true), "in use, maximized");
        foreach (bool active in new[] { true, false })
        {
            // Put away: never shown or activated; maximized again only once it is next activated.
            Assert.Equal((MinimizedQuiet, false), FullScreenOwner.ShowOnLeave(Normal, visible: true, minimized: true, active), $"minimized, normal (active {active})");
            Assert.Equal((MinimizedQuiet, true), FullScreenOwner.ShowOnLeave(Maximized, visible: true, minimized: true, active), $"minimized, maximized (active {active})");
            Assert.Equal((Hide, false), FullScreenOwner.ShowOnLeave(Normal, visible: false, minimized: false, active), $"hidden, normal (active {active})");
            Assert.Equal((Hide, true), FullScreenOwner.ShowOnLeave(Maximized, visible: false, minimized: false, active), $"hidden, maximized (active {active})");
        }
        // Behind another window (a game in front): its own place, not brought forward.
        Assert.Equal((NoActivate, false), FullScreenOwner.ShowOnLeave(Normal, visible: true, minimized: false, active: false), "behind, normal");
        Assert.Equal((NoActivate, true), FullScreenOwner.ShowOnLeave(Maximized, visible: true, minimized: false, active: false), "behind, maximized (SW_SHOWMAXIMIZED would activate it)");
    }

    [Test]
    public static void The_player_handing_over_raises_no_leave() =>
        HandsOver(viewer => viewer.EditButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));

    [Test]
    public static void The_player_handing_over_by_its_key_raises_no_leave() => HandsOver(viewer =>
    {
        using var source = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("keys") { WindowStyle = 0 }); // never shown
        viewer.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.E) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
    });

    /// <summary>
    /// Edit pressed in the full-screen player: the clip goes to the editor and the player raises no leave, so the window goes
    /// from full screen straight to the editor's size in one step (MainWindow.GrowForEditor).
    /// </summary>
    static void HandsOver(Action<VideoViewer> press) => TestKit.OnSta(() =>
    {
        var viewer = ViewerFullBarTests.Opened();
        // ViewerFullBarTests' Full: the motion's two steps, as FullScreenMotion runs them.
        ((IFullScreenStage)viewer).Jump(true);
        ((IFullScreenStage)viewer).Done();
        int left = 0, edits = 0;
        viewer.FullScreenChanged += full => left += full ? 0 : 1;
        viewer.EditRequested += _ => edits++;
        press(viewer);
        Assert.Equal(0, left, "no leave on the way: the window goes straight to the editor's size");
        Assert.Equal(1, edits, "the clip goes to the editor");
        Assert.True(!viewer.IsOpen && !viewer.IsFull, "the player hid");
        // Its own full-screen pieces back as the page has them.
        var page = new VideoViewer();
        Assert.Equal(0, Grid.GetRow(viewer.TopBar), "the top strip above the picture again");
        Assert.Equal(page.TopBar.Margin, viewer.TopBar.Margin, "the top strip's place");
        Assert.Equal(page.Frame.Margin, viewer.Frame.Margin, "the picture's margin");
        Assert.Equal(page.FullIcon.Kind, viewer.FullIcon.Kind, "the full-screen button's icon");
    });
}
