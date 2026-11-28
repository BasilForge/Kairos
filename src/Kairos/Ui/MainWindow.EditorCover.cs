using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace Kairos.Ui;

public partial class MainWindow
{
    /// <summary>
    /// A still of the window, where it stands on the screen, inside the background of the window as it will be at
    /// <paramref name="to"/>: it stands over the window for the few frames in which it grows around its middle. Windows shows
    /// a resized window's last picture at its NEW corner until the window has drawn again, so the page under the editor
    /// jumped for those frames (owner, 2026-11-21: "small flickers"; grown from its corner instead nothing jumps, but it was wanted
    /// "in the middle as before"). Asking Windows to keep the picture in place (WM_NCCALCSIZE's valid rectangles) does
    /// nothing for a window drawn as this one is. Null when the still could not be made: the window then grows bare.
    /// </summary>
    Window? CoverForGrowing(IntPtr hwnd, PlaceRect to)
    {
        GetWindowRect(hwnd, out var was);
        int width = was.Right - was.Left, height = was.Bottom - was.Top;
        if (width <= 0 || height <= 0)
            return null;
        System.Windows.Media.Imaging.BitmapSource picture;
        using (var still = new System.Drawing.Bitmap(width, height))
        {
            using (var g = System.Drawing.Graphics.FromImage(still))
            {
                IntPtr dc = g.GetHdc();
                bool drawn = PrintWindow(hwnd, dc, 2 /* PW_RENDERFULLCONTENT: as the screen has it */);
                g.ReleaseHdc(dc);
                if (!drawn)
                    return null;
            }
            IntPtr handle = still.GetHbitmap();
            try
            {
                picture = Imaging.CreateBitmapSourceFromHBitmap(handle, IntPtr.Zero, Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
            }
            finally
            {
                App.ShellImage.Delete(handle);
            }
        }
        picture.Freeze();
        var dpi = VisualTreeHelper.GetDpi(this);
        var image = new Image { Source = picture, Width = width / dpi.DpiScaleX, Height = height / dpi.DpiScaleY, Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor); // pixel for pixel
        Canvas.SetLeft(image, (was.Left - to.Left) / dpi.DpiScaleX);
        Canvas.SetTop(image, (was.Top - to.Top) / dpi.DpiScaleY);
        var cover = new Window
        {
            Owner = this, WindowStyle = WindowStyle.None, AllowsTransparency = true, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
            ShowActivated = false, Focusable = false, IsHitTestVisible = false, WindowStartupLocation = WindowStartupLocation.Manual,
            Background = Background, FlowDirection = FlowDirection.LeftToRight, UseLayoutRounding = true, Content = new Canvas { Children = { image } },
        };
        IntPtr over = new WindowInteropHelper(cover).EnsureHandle();
        // Never the window in use, never under the mouse, never in Alt+Tab; round corners as the window's own.
        SetWindowLongPtr(over, -20 /* GWL_EXSTYLE */, GetWindowLongPtr(over, -20) | 0x08000000 /* NOACTIVATE */ | 0x20 /* TRANSPARENT */ | 0x80 /* TOOLWINDOW */);
        int round = 2 /* DWMWCP_ROUND */;
        DwmSetWindowAttribute(over, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref round, sizeof(int));
        SetWindowPos(over, IntPtr.Zero, to.Left, to.Top, to.Right - to.Left, to.Bottom - to.Top, 0x14 /* NOZORDER | NOACTIVATE */);
        return cover;
    }

    /// <summary><paramref name="then"/> once the window has drawn <paramref name="frames"/> more frames.</summary>
    static void AfterFrames(int frames, Action then)
    {
        void Frame(object? sender, EventArgs e)
        {
            if (--frames > 0)
                return;
            CompositionTarget.Rendering -= Frame;
            then();
        }
        CompositionTarget.Rendering += Frame;
    }

    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out PlaceRect place);
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);
}
