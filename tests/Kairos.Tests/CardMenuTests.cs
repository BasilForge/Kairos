using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Kairos.App;
using Kairos.Engine;
using Kairos.Ui;

namespace Kairos.Tests;

/// <summary>A Library card's right-click menu: every action of a card in one place, in reading order (2026-11-14).</summary>
public static class CardMenuTests
{
    static string[] Headers(ContextMenu menu) =>
        [.. menu.Items.Cast<object>().Select(i => i is MenuItem item ? (string)item.Header : "-")];

    static void WithPage(Action<Kairos.Ui.Pages.ClipsPage> test) => TestKit.OnSta(() =>
    {
        if (Application.Current == null)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add((ResourceDictionary)Application.LoadComponent(new Uri("/Kairos;component/Ui/Theme.xaml", UriKind.Relative)));
        }
        string root = Path.Combine(Path.GetTempPath(), "kairos-cardmenu-tests", Guid.NewGuid().ToString("N"));
        var page = new Kairos.Ui.Pages.ClipsPage { DataContext = new ClipsViewModel(() => root, () => "Alt+F10", () => "Alt+F12") };
        test(page);
    });

    static ClipItem Clip(string name, ClipKind kind = ClipKind.Video, string? camera = null) => new()
    {
        Path = @"C:\kairos-test\Valorant\" + name, Name = Path.GetFileNameWithoutExtension(name), App = "Valorant",
        Time = new DateTime(2026, 10, 1, 12, 0, 0), Size = 80_000_000, Kind = kind, Camera = camera,
    };

    [Test]
    public static void A_videos_menu_has_every_action_in_order() => WithPage(page =>
    {
        var clip = Clip("Valorant 2026-10-01 12-00-00.mp4", camera: @"C:\kairos-test\Valorant\Valorant 2026-10-01 12-00-00.camera.mp4");
        Assert.Equal(string.Join(" | ", new[] { "clips.play", "clips.share", "viewer.edit", "-", "clips.rename", "clips.keep", "clips.openCamera", "clips.show", "-", "clips.recycle" }
            .Select(k => k == "-" ? "-" : Text.Get(k))), string.Join(" | ", Headers(page.CardMenu(clip, page))), "a video with a camera file");
    });

    [Test]
    public static void A_picture_menu_opens_rather_than_plays_and_has_no_camera() => WithPage(page =>
    {
        var picture = Clip("Valorant 2026-10-01 12-00-00.png", ClipKind.Picture);
        var headers = Headers(page.CardMenu(picture, page));
        Assert.Equal(Text.Get("clips.open"), headers[0], "a picture opens");
        Assert.True(!headers.Contains(Text.Get("clips.openCamera")), "no camera file: no camera item");
    });

    [Test]
    public static void From_the_keyboard_the_menu_opens_under_its_card() => WithPage(page =>
    {
        var clip = Clip("Valorant 2026-10-01 12-00-00.mp4");
        Assert.Equal(PlacementMode.Bottom, page.CardMenu(clip, page, fromKeyboard: true).Placement, "the Menu key or Shift+F10: under the card (2026-11-14)");
        Assert.Equal(PlacementMode.MousePoint, page.CardMenu(clip, page).Placement, "a right click: at the mouse");
    });

    [Test]
    public static void The_press_that_closes_the_menu_opens_nothing_under_it() => WithPage(page =>
    {
        var menu = page.CardMenu(Clip("Valorant 2026-10-01 12-00-00.mp4"), page);
        MouseButtonEventArgs Press(RoutedEvent routed) => new(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = routed };
        menu.RaiseEvent(Press(Mouse.PreviewMouseDownOutsideCapturedElementEvent)); // a press outside the open menu
        var closing = Press(UIElement.PreviewMouseDownEvent);
        page.RaiseEvent(closing);
        Assert.True(closing.Handled, "that press only closes the menu: another card under it does not open (2026-11-14)");
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background); // that press is over
        var next = Press(UIElement.PreviewMouseDownEvent);
        page.RaiseEvent(next);
        Assert.True(!next.Handled, "the next press is the page's again");
    });

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    /// <summary>
    /// What the card's menu stands on: WPF asks an element with no menu of its own too, for a right click and for the Menu
    /// key, with no mouse place for the key (real window messages: the test desktop is its own, never the user's screen).
    /// </summary>
    [Test]
    public static void A_right_click_and_the_menu_key_both_ask_for_a_menu() => TestKit.OnSta(() =>
    {
        var asked = new List<(double X, double Y)>();
        var inside = new Button { Content = "card" };
        var card = new Border { Child = inside, Background = System.Windows.Media.Brushes.Gray };
        card.ContextMenuOpening += (_, e) =>
        {
            asked.Add((e.CursorLeft, e.CursorTop));
            e.Handled = true;
        };
        var window = new Window { Left = 0, Top = 0, Width = 300, Height = 200, Content = card, ShowActivated = true, WindowStyle = WindowStyle.None };
        window.Show();
        try
        {
            window.Activate();
            inside.Focus();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            var at = (IntPtr)((60 << 16) | 60);
            SendMessage(hwnd, 0x0204 /* WM_RBUTTONDOWN */, (IntPtr)2, at);
            SendMessage(hwnd, 0x0205 /* WM_RBUTTONUP */, IntPtr.Zero, at);
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.True(asked.Count == 1 && asked[0].X >= 0, $"a right click asks, at the mouse ({asked.Count})");
            SendMessage(hwnd, 0x0100 /* WM_KEYDOWN */, (IntPtr)0x5D /* VK_APPS */, (IntPtr)1);
            SendMessage(hwnd, 0x0101 /* WM_KEYUP */, (IntPtr)0x5D, unchecked((IntPtr)0xC0000001));
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.True(asked.Count == 2 && asked[1].X < 0, $"the Menu key asks too, with no mouse place ({asked.Count})");
        }
        finally
        {
            window.Close();
        }
    });

    [Test]
    public static void Keep_in_the_menu_is_checked_for_a_kept_clip() => WithPage(page =>
    {
        var clip = Clip("Valorant 2026-10-01 12-00-00.mp4");
        bool Checked() => page.CardMenu(clip, page).Items.OfType<MenuItem>().Single(i => (string)i.Header == Text.Get("clips.keep")).IsChecked;
        Assert.True(!Checked(), "not kept: not checked");
        clip.IsKept = true;
        Assert.True(Checked(), "kept: checked");
    });
}
