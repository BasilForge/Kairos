using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

/// <summary>The eyedropper's rules on a made-up 3 x 3 screen: none of these captures the real screen or shows a window.</summary>
public static class ScreenDropperTests
{
    /// <summary>Pixel (x, y) is red = 10 + 40x, green = 10 + 40y, blue = 200.</summary>
    static BitmapSource Grid3()
    {
        var bytes = new byte[3 * 3 * 4];
        for (int y = 0; y < 3; y++)
            for (int x = 0; x < 3; x++)
            {
                int i = (y * 3 + x) * 4;
                bytes[i] = 200; // blue
                bytes[i + 1] = (byte)(10 + 40 * y);
                bytes[i + 2] = (byte)(10 + 40 * x);
                bytes[i + 3] = 255;
            }
        var image = BitmapSource.Create(3, 3, 96, 96, PixelFormats.Bgra32, null, bytes, 12);
        image.Freeze();
        return image;
    }

    /// <summary>One screen whose top-left corner is at (100, 50) on the desktop.</summary>
    static ScreenDropper One() => new([(new Int32Rect(100, 50, 3, 3), Grid3())]);

    [Test]
    public static void PixelAt_reads_the_pixel()
    {
        Assert.Equal(0x0A0AC8u, ScreenDropper.PixelAt(Grid3(), 0, 0), "top left");
        Assert.Equal(0x32 << 16 | 0x32 << 8 | 0xC8u, ScreenDropper.PixelAt(Grid3(), 1, 1), "the middle");
        Assert.Equal(0x5A << 16 | 0x5A << 8 | 0xC8u, ScreenDropper.PixelAt(Grid3(), 2, 2), "bottom right");
        Assert.Equal(0x5A0AC8u, ScreenDropper.PixelAt(Grid3(), 2, 0), "top right");
    }

    [Test]
    public static void The_loupe_names_the_pixel_under_the_pointer()
    {
        var drop = One();
        Assert.Equal("#320AC8", drop.HexUnder(new Point(101, 50)), "a point is a desktop pixel: the screen's own offset is taken off");
        Assert.Equal("#5A5AC8", drop.HexUnder(new Point(102, 52)), "bottom right");
        Assert.Equal("#0A0AC8", drop.HexUnder(new Point(0, 0)), "off the screen: the nearest edge pixel");
    }

    [Test]
    public static void A_click_picks_and_closes()
    {
        var drop = One();
        drop.Choose(new Point(101, 51));
        Assert.True(drop.Result.IsCompletedSuccessfully, "the task is done");
        Assert.Equal(0x32 << 16 | 0x32 << 8 | 0xC8u, drop.Result.Result, "the RGB clicked");
        drop.Cancel(); // late: the first answer stands
        Assert.Equal(0x32 << 16 | 0x32 << 8 | 0xC8u, drop.Result.Result, "a later cancel changes nothing");
    }

    [Test]
    public static void Escape_and_right_click_cancel()
    {
        var drop = One();
        drop.Cancel(); // Esc and a right click both end here
        Assert.True(drop.Result.IsCompletedSuccessfully, "the task is done");
        Assert.Equal(null, drop.Result.Result, "no colour");
    }

    [Test]
    public static void Each_screen_is_read_at_its_own_place_even_left_of_the_main_one()
    {
        BitmapSource Flat(int w, int h, byte r)
        {
            var bytes = new byte[w * h * 4];
            for (int i = 0; i < bytes.Length; i += 4)
            {
                bytes[i + 2] = r;
                bytes[i + 3] = 255;
            }
            var image = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, bytes, w * 4);
            image.Freeze();
            return image;
        }
        var drop = new ScreenDropper([(new Int32Rect(-1920, 0, 1920, 1080), Flat(1920, 1080, 0x11)), (new Int32Rect(0, 0, 2560, 1440), Flat(2560, 1440, 0x22))]);
        Assert.Equal("#110000", drop.HexUnder(new Point(-1920, 0)), "the left screen's first pixel");
        Assert.Equal("#110000", drop.HexUnder(new Point(-1, 1079)), "the left screen's last pixel");
        Assert.Equal("#220000", drop.HexUnder(new Point(0, 0)), "the main screen's first pixel");
        Assert.Equal("#220000", drop.HexUnder(new Point(2559, 1439)), "the main screen's last pixel");
        drop.Choose(new Point(-500, 600));
        Assert.Equal(0x110000u, drop.Result.Result, "a click on the left screen");
    }

    [Test]
    public static void A_failure_opening_leaves_no_window_and_no_colour() => OnSta(() =>
    {
        int made = 0;
        var drop = new ScreenDropper([(new Int32Rect(0, 0, 3, 3), Grid3()), (new Int32Rect(3, 0, 3, 3), Grid3())])
        {
            MakeWindow = (_, _) => ++made == 2 ? throw new InvalidOperationException("no second window") : new Window(),
            Present = _ => { }, // never shown: no window on the desktop
        };
        drop.Open();
        Assert.Equal(0, drop.OpenWindows, "the first window is closed too");
        Assert.True(drop.Result.IsCompletedSuccessfully && drop.Result.Result == null, "cancelled");
    });

    [Test]
    public static void Losing_the_keyboard_to_another_app_cancels_but_not_to_another_dropper_window() => OnSta(() =>
    {
        var other = new ScreenDropper([(new Int32Rect(0, 0, 3, 3), Grid3())]) { AnyActive = () => true };
        other.CheckActivation();
        Assert.True(!other.Result.IsCompleted, "another of its own windows is active: it goes on");
        var away = new ScreenDropper([(new Int32Rect(0, 0, 3, 3), Grid3())]) { AnyActive = () => false };
        away.CheckActivation();
        Assert.True(away.Result.IsCompletedSuccessfully && away.Result.Result == null, "no dropper window is active: cancelled");
    });

    [Test]
    public static void The_hosting_popup_stays_open_while_the_dropper_runs() => OnSta(() =>
    {
        ThemeCardTests.WithApp();
        var was = ColourPicker.DropperPick;
        try
        {
            var picker = new ColourPicker();
            var popup = new System.Windows.Controls.Primitives.Popup { StaysOpen = false, Child = new System.Windows.Controls.Border { Child = picker } }; // never opened: no window
            bool during = false;
            foreach (uint? answer in new uint?[] { 0x336699, null })
            {
                ColourPicker.DropperPick = () =>
                {
                    during = popup.StaysOpen;
                    return Task.FromResult(answer);
                };
                during = false;
                picker.TakeDrop().GetAwaiter().GetResult();
                Assert.True(during, "kept open while it runs");
                Assert.True(!popup.StaysOpen, "as it was after it ended");
            }
        }
        finally
        {
            ColourPicker.DropperPick = was;
        }
    });

    [Test]
    public static void The_picker_takes_the_drop() => OnSta(() =>
    {
        ThemeCardTests.WithApp(); // the button's style
        var was = ColourPicker.DropperPick;
        try
        {
            var picker = new ColourPicker { Colour = "#123456" };
            ColourPicker.DropperPick = () => Task.FromResult<uint?>(0x336699);
            picker.TakeDrop().GetAwaiter().GetResult();
            Assert.Equal("#336699", picker.Colour, "the dropped colour");
            ColourPicker.DropperPick = () => Task.FromResult<uint?>(null);
            picker.TakeDrop().GetAwaiter().GetResult();
            Assert.Equal("#336699", picker.Colour, "cancelled: as it was");
        }
        finally
        {
            ColourPicker.DropperPick = was;
        }
    });
}
