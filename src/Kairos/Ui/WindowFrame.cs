using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Kairos.Settings;

namespace Kairos.Ui;

/// <summary>The frame Windows draws round a Kairos window (title bar, edge, shadow): dark or light with the theme.</summary>
internal static class WindowFrame
{
    static readonly List<WeakReference<Window>> Open = [];
    static bool _following;

    /// <summary>
    /// From the first theme on: every window at its first size (its handle is there by then, before it shows), and every open
    /// one again when the theme changes. Once; on the UI thread (ThemeAccent.Apply calls it).
    /// </summary>
    internal static void Follow()
    {
        lock (Open)
        {
            if (_following)
                return;
            _following = true;
        }
        // Not Loaded: WPF sends that only to a window with a Loaded handler of its own. Every window sizes as it is made.
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.SizeChangedEvent, new SizeChangedEventHandler((sender, e) =>
        {
            var window = (Window)sender;
            if (new WindowInteropHelper(window).Handle == IntPtr.Zero)
                return; // laid out before it has a handle: its next size
            lock (Open)
            {
                if (Open.Any(w => w.TryGetTarget(out var o) && o == window))
                    return; // already following: a resize changes nothing
                Open.RemoveAll(w => !w.TryGetTarget(out _));
                Open.Add(new WeakReference<Window>(window));
            }
            Dark(window);
        }), handledEventsToo: true);
        ThemeColors.Changed += () =>
        {
            List<Window> windows;
            lock (Open)
                windows = [.. Open.Select(w => w.TryGetTarget(out var o) ? o : null).OfType<Window>()];
            foreach (var window in windows)
                if (window.CheckAccess()) // a window of a thread that has gone, or another thread's, is left
                    Dark(window);
        };
    }

    static void Dark(Window window) => UseDark(new WindowInteropHelper(window).Handle, !ThemeColors.Current.IsLight);

    /// <summary>DWMWA_USE_IMMERSIVE_DARK_MODE (20): Windows 11 draws the window's frame dark or light.</summary>
    internal static void UseDark(IntPtr hwnd, bool dark)
    {
        if (hwnd == IntPtr.Zero)
            return; // not shown yet, or closed
        int on = dark ? 1 : 0;
        DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int));
    }

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
