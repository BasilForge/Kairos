using System.Windows;
using System.Windows.Interop;
using Kairos.App;
using Kairos.Ui;

namespace Kairos.Tests;

/// <summary>Windows kept out of screen captures (the save card, sign-ins, the phone code): a real window, off screen.</summary>
public static class ScreenCaptureTests
{
    [Test]
    public static void A_window_is_kept_out_of_captures_and_let_back_in()
    {
        string? error = null;
        (uint Out, uint In) seen = default;
        var thread = new Thread(() =>
        {
            try
            {
                var window = WindowPlacement.OffScreen(new Window { Width = 300, Height = 200 });
                window.Show();
                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                bool excluded = ScreenCapture.Exclude(hwnd, true);
                uint kept = ScreenCapture.Affinity(hwnd);
                bool back = ScreenCapture.Exclude(hwnd, false);
                seen = (kept, ScreenCapture.Affinity(hwnd));
                window.Close();
                Assert.True(excluded && back, "Windows took both");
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
        Assert.Equal((0x11u, 0u), seen, "kept out (WDA_EXCLUDEFROMCAPTURE), then shown again");
    }
}
