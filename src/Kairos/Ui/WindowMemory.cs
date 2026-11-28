using System.IO;
using System.Text.Json;
using System.Windows;
using Kairos.App;
using Kairos.Settings;

namespace Kairos.Ui;

/// <summary>The window opens where it was left: a small file of its own, so it never races the engine over settings.json.</summary>
public static class WindowMemory
{
    /// <summary>Its place only: it always opens at its own size (older files' size and maximized are ignored).</summary>
    public sealed record Saved(double Left, double Top);

    /// <summary>Less than this much of the window on a screen, and it opens at its default place instead.</summary>
    const double MinVisible = 100;

    static string DefaultPath => Path.Combine(SettingsStore.AppDataDir, "window.json");

    /// <summary>Enough of <paramref name="window"/> is on one of <paramref name="screens"/> (a damaged or empty one never is).</summary>
    public static bool OnScreen(Rect window, IReadOnlyList<Rect> screens) =>
        double.IsFinite(window.Left) && double.IsFinite(window.Top) && double.IsFinite(window.Width) && double.IsFinite(window.Height)
        && window.Width > 0 && window.Height > 0
        && screens.Any(s => Rect.Intersect(s, window) is { IsEmpty: false, Width: >= MinVisible, Height: >= MinVisible });

    public static Saved? Load(string? path = null)
    {
        try
        {
            return JsonSerializer.Deserialize<Saved>(File.ReadAllText(path ?? DefaultPath));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null; // missing or damaged: the default place
        }
    }

    public static void Save(Saved saved, string? path = null)
    {
        // A window with no place to give (already gone): nothing to remember, and JSON has no way to write infinity.
        if (!double.IsFinite(saved.Left) || !double.IsFinite(saved.Top))
            return;
        try
        {
            File.WriteAllText(path ?? DefaultPath, JsonSerializer.Serialize(saved));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Only the place is lost: it opens at the default one next time.
        }
    }

    /// <summary>
    /// Puts a window that is about to open where it was left, always at its own size (the pages are laid out for
    /// 1100x744): grown or maximized last time, it opens at that size again.
    /// </summary>
    public static void Apply(Window window)
    {
        if (App.Displays.WorkAreaAtCursor() is { } area)
            (window.Width, window.Height, window.MinWidth, window.MinHeight) = FirstSize(area);
        // shortcut: the whole desktop's bounding box, so a window in an L-shaped layout's empty corner still counts as on screen; use each monitor's rectangle if a user reports it.
        var desktop = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        // Nothing remembered, or that place is off every screen now: WPF centres it.
        if (Load() is not { } saved || !OnScreen(new Rect(saved.Left, saved.Top, window.Width, window.Height), [desktop]))
            return;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        (window.Left, window.Top) = (saved.Left, saved.Top);
    }

    /// <summary>
    /// The window's size on every open in <paramref name="work"/>: 1100x744 whenever it fits (Status whole, its last clip and
    /// screenshot too, without scrolling and with no space left under them: owner, 2026-11-28), else 90 % of the work area;
    /// the minimum (860x520) shrinks with a work area smaller than it (1920x1080 at 200 % leaves 960x492).
    /// </summary>
    public static (double Width, double Height, double MinWidth, double MinHeight) FirstSize(Size work)
    {
        double minWidth = Math.Min(860, work.Width), minHeight = Math.Min(520, work.Height);
        static double Side(double wanted, double min, double room) => wanted <= room ? wanted : Math.Clamp(0.9 * room, min, room);
        return (Side(1100, minWidth, work.Width), Side(744, minHeight, work.Height), minWidth, minHeight);
    }

    /// <summary>
    /// Where the engine draws its loading screen next time (<see cref="LoadingPlace"/>): this window's place in screen
    /// pixels and the size it opens at (<see cref="FirstSize"/>, never one dragged larger), only from its usual state (a
    /// maximized or full-screen one keeps the last).
    /// </summary>
    public static void RememberLoading(Window window)
    {
        if (window.WindowState != WindowState.Normal || !GetWindowRect(new System.Windows.Interop.WindowInteropHelper(window).Handle, out var rect))
            return;
        double scale = System.Windows.Media.VisualTreeHelper.GetDpi(window).DpiScaleX;
        var (width, height, _, _) = App.Displays.WorkAreaAtCursor() is { } area ? FirstSize(area) : (1100, 744, 0, 0);
        new LoadingPlace(rect.Left, rect.Top, (int)Math.Round(width * scale), (int)Math.Round(height * scale), scale,
            window.FlowDirection == FlowDirection.RightToLeft).Save();
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct Rect32 { public int Left, Top, Right, Bottom; }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out Rect32 rect);

    public static void Remember(Window window)
    {
        var (bounds, _) = WindowPlacement.Carried(window.WindowState, new Rect(window.Left, window.Top, window.Width, window.Height), window.RestoreBounds);
        Save(new Saved(bounds.Left, bounds.Top));
    }
}
