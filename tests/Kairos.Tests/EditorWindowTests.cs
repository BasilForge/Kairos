using Kairos.Ui;

namespace Kairos.Tests;

/// <summary>The editor opens in a window bigger than the normal one, not full screen (owner, 2026-11-15).</summary>
public static class EditorWindowTests
{
    static readonly MainWindow.PlaceRect Work = new(0, 0, 2560, 1392); // a 2560x1440 screen less its taskbar

    [Test]
    public static void The_normal_window_grows_around_its_middle()
    {
        var grown = EditorWindow.Grow(new(730, 346, 1830, 1046), Work, 1600, 900);
        Assert.Equal(new MainWindow.PlaceRect(480, 246, 2080, 1146), grown, "1100x700 in the middle: 1600x900, same middle");
    }

    [Test]
    public static void A_side_already_as_big_stays()
    {
        Assert.Equal(new MainWindow.PlaceRect(100, 200, 1900, 1100), EditorWindow.Grow(new(100, 200, 1900, 1100), Work, 1600, 900), "wider and as high: unchanged");
        var tall = EditorWindow.Grow(new(500, 50, 1500, 1250), Work, 1600, 900);
        Assert.Equal(new MainWindow.PlaceRect(200, 50, 1800, 1250), tall, "taller: only its width grows");
    }

    [Test]
    public static void The_grown_window_stays_on_its_screen()
    {
        var corner = EditorWindow.Grow(new(2000, 1000, 2500, 1350), Work, 1600, 900);
        Assert.Equal(new MainWindow.PlaceRect(960, 492, 2560, 1392), corner, "near the corner: moved in, not off the screen");
        var small = new MainWindow.PlaceRect(0, 0, 1366, 728);
        Assert.Equal(small, EditorWindow.Grow(new(100, 50, 1000, 650), small, 1600, 900), "a small screen: as big as it has room for");
    }

    [Test]
    public static void A_scaled_screen_asks_for_more_pixels() =>
        Assert.Equal((2640, 1485), EditorWindow.Pixels(1.5), "1760x990 at 150 %");

    [Test]
    public static void The_editors_code_compiles_ahead_without_an_error()
    {
        // The Library's warm-up: one method that cannot be compiled ahead would stop it and leave the rest to the first open.
        int methods = Kairos.Ui.Edit.EditorView.CompileAhead();
        Assert.True(methods > 1000, $"the editor's own methods ({methods})");
    }
}
