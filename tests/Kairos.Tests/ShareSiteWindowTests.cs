using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Kairos.Ui;

namespace Kairos.Tests;

/// <summary>The site window coming up while a game is in front: under the game, never over it.</summary>
public static class ShareSiteWindowTests
{
    [Test]
    public static void The_site_window_goes_just_under_the_window_in_front_and_its_owner()
    {
        string? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                Window Make() => WindowPlacement.OffScreen(new Window { Width = 300, Height = 200 });
                var game = Make();
                game.Show();
                var popup = Make(); // a window the game owns, in front of it
                popup.Owner = game;
                popup.Show();
                var site = Make();
                site.Show();
                site.ShowInTaskbar = true; // as it comes up (a tool window here: still no button)
                IntPtr Handle(Window w) => new WindowInteropHelper(w).Handle;

                ShareSiteWindow.Behind(Handle(site), Handle(game));
                Assert.True(GetWindow(Handle(game), 2 /* GW_HWNDNEXT */) == Handle(site), "right under the game");
                ShareSiteWindow.Behind(Handle(site), Handle(popup));
                Assert.True(GetWindow(Handle(game), 2) == Handle(site), "under the game, not between it and its popup");
                ShareSiteWindow.Behind(Handle(site), IntPtr.Zero);
                Assert.True(GetWindow(Handle(game), 2) == Handle(site), "nothing in front: left where it is");
                game.Topmost = true;
                ShareSiteWindow.Behind(Handle(site), Handle(game));
                Assert.True((GetWindowLong(Handle(site), -20) & 0x8 /* WS_EX_TOPMOST */) == 0, "a game on top: the site window never becomes topmost");
                foreach (var w in new[] { site, popup, game })
                    w.Close();
            }
            catch (Exception e)
            {
                error = e.Message;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.True(error == null, error ?? "");
    }

    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr window, int index);
}
