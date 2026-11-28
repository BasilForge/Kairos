namespace Kairos.Ui;

/// <summary>
/// The editor's window: bigger than the normal one, not full screen (owner, 2026-11-15), and a little bigger again (2026-11-20):
/// 1760x990, past the 1600x900 its Full level is drawn for, where the screen has room; the window keeps its edge, buttons and taskbar.
/// </summary>
public static class EditorWindow
{
    /// <summary>The editor's window size in pixels at the screen's scale.</summary>
    public const int Width = 1760, Height = 990;

    public static (int Width, int Height) Pixels(double scale) => ((int)Math.Round(Width * scale), (int)Math.Round(Height * scale));

    /// <summary>
    /// <paramref name="window"/> grown to at least <paramref name="width"/>x<paramref name="height"/> around its middle, no bigger than
    /// <paramref name="work"/> (its screen less the taskbar) and moved inside it. A side already as big stays.
    /// </summary>
    internal static MainWindow.PlaceRect Grow(MainWindow.PlaceRect window, MainWindow.PlaceRect work, int width, int height)
    {
        int w = Math.Min(Math.Max(window.Right - window.Left, width), work.Right - work.Left);
        int h = Math.Min(Math.Max(window.Bottom - window.Top, height), work.Bottom - work.Top);
        int left = Math.Clamp((window.Left + window.Right - w) / 2, work.Left, work.Right - w);
        int top = Math.Clamp((window.Top + window.Bottom - h) / 2, work.Top, work.Bottom - h);
        return new(left, top, left + w, top + h);
    }
}
