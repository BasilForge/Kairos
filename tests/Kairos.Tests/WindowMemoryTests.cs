using System.Windows;
using Kairos.Ui;

namespace Kairos.Tests;

public static class WindowMemoryTests
{
    static readonly Rect Screen = new(0, 0, 1920, 1080);

    static string Temp() => Path.Combine(Path.GetTempPath(), "kairos-window-" + Guid.NewGuid().ToString("N") + ".json");

    [Test]
    public static void A_window_on_a_monitor_that_is_gone_opens_on_screen()
    {
        var window = new Rect(3000, 100, 1200, 800);
        Assert.True(!WindowMemory.OnScreen(window, [Screen]), "the second monitor was unplugged");
        Assert.True(WindowMemory.OnScreen(window, [Screen, new Rect(1920, 0, 2560, 1440)]), "it is still there");
    }

    [Test]
    public static void A_window_barely_on_screen_does_not_count()
    {
        Assert.True(!WindowMemory.OnScreen(new Rect(1900, 100, 1200, 800), [Screen]), "20 px showing");
        Assert.True(WindowMemory.OnScreen(new Rect(1700, 100, 1200, 800), [Screen]), "220 px showing");
        Assert.True(!WindowMemory.OnScreen(new Rect(double.NaN, 0, 800, 600), [Screen]), "a damaged number");
        Assert.True(!WindowMemory.OnScreen(new Rect(0, 0, 0, 600), [Screen]), "no width");
    }

    [Test]
    public static void A_missing_or_damaged_file_is_nothing_saved()
    {
        string path = Temp();
        Assert.True(WindowMemory.Load(path) == null, "missing");
        File.WriteAllText(path, "{ this is not json");
        Assert.True(WindowMemory.Load(path) == null, "damaged");
        File.Delete(path);
    }

    [Test]
    public static void The_place_survives_a_round_trip()
    {
        string path = Temp();
        var saved = new WindowMemory.Saved(10, 20);
        WindowMemory.Save(saved, path);
        Assert.Equal(saved, WindowMemory.Load(path), "the same");
        File.WriteAllText(path, """{"Left":30,"Top":40,"Width":1300,"Height":900,"Maximized":true}""");
        Assert.Equal(new WindowMemory.Saved(30, 40), WindowMemory.Load(path), "an older file: its place, its size ignored");
        File.Delete(path);
    }

    [Test]
    public static void The_first_window_is_1100x744_when_it_fits()
    {
        Assert.Equal((1100.0, 744.0, 860.0, 520.0), WindowMemory.FirstSize(new Size(1536, 816)), "1920x1080 at 125 %");
        Assert.Equal((1100.0, 744.0, 860.0, 520.0), WindowMemory.FirstSize(new Size(1120, 760)), "just room for it: still the default");
        Assert.Near(648, WindowMemory.FirstSize(new Size(1120, 720)).Height, 0.1, "a little short: 90 % of its height");
    }

    [Test]
    public static void A_laptop_screen_gets_a_window_inside_it()
    {
        var (width, height, minWidth, minHeight) = WindowMemory.FirstSize(new Size(1097, 569)); // 1366x768 at 125 %
        Assert.Near(987.3, width, 0.1, "90 % of the width");
        Assert.Equal((520.0, 860.0, 520.0), (height, minWidth, minHeight), "the height at its minimum, inside the work area");
    }

    [Test]
    public static void A_tiny_work_area_lowers_the_minimum_too()
    {
        var (width, height, minWidth, minHeight) = WindowMemory.FirstSize(new Size(960, 492)); // 1920x1080 at 200 %
        Assert.Near(864, width, 0.1, "90 % of the width");
        Assert.Equal((492.0, 860.0, 492.0), (height, minWidth, minHeight), "the whole height, and a minimum that fits");
    }

    [Test]
    public static void A_language_change_keeps_the_lowered_minimum()
    {
        string? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                var from = new Window { Left = 48, Top = 0, Width = 864, Height = 492, MinWidth = 860, MinHeight = 492 };
                var to = new Window { MinWidth = 860, MinHeight = 520 };
                WindowPlacement.Carry(from, to);
                Assert.Equal((860.0, 492.0, 492.0), (to.MinWidth, to.MinHeight, to.Height), "the minimum came along with the size");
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
}
