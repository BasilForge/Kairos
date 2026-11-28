using System.Runtime.InteropServices;

namespace Kairos.App;

/// <summary>
/// Windows kept out of screen captures: seen on the screen, black in Kairos's own clips and recordings, OBS, Discord
/// streams and screenshots (the save card, sign-ins, the phone code). Windows 10 2004 and later; before that the call
/// fails and nothing changes.
/// </summary>
public static class ScreenCapture
{
    const uint ExcludeFromCapture = 0x11; // WDA_EXCLUDEFROMCAPTURE

    /// <summary>Keeps the window out of captures (<paramref name="on"/>) or lets it back in; false when Windows refused.</summary>
    public static bool Exclude(IntPtr hwnd, bool on) => SetWindowDisplayAffinity(hwnd, on ? ExcludeFromCapture : 0);

    /// <summary>The window's display affinity now (0x11 while kept out of captures), for tests.</summary>
    internal static uint Affinity(IntPtr hwnd) => GetWindowDisplayAffinity(hwnd, out uint affinity) ? affinity : 0;

    [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
    [DllImport("user32.dll")] static extern bool GetWindowDisplayAffinity(IntPtr hwnd, out uint affinity);
}
