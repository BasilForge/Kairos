namespace Kairos.Settings;

/// <summary>
/// The colours code draws with (tray menu, notice card, loading window) and the shades derived from them, read from the
/// current theme (Kairos's own at start: a warm brown-grey window with a rose accent). The window colors live in Ui/Theme.xaml.
/// </summary>
public static class ThemeColors
{
    /// <summary>The app icon's rose, whatever the theme: the icon and the tray icon never change.</summary>
    public const uint Brand = 0xF48BA4;
    /// <summary>The app icon's plate, Kairos's window brown, whatever the theme.</summary>
    public const uint BrandPlate = 0x2E2726;

    public static ThemePalette Current { get; private set; } = ThemePalette.From(ThemePalette.KairosSeed);

    public static event Action? Changed;

    public static void Use(ThemePalette p)
    {
        Current = p;
        Changed?.Invoke();
    }

    /// <summary>
    /// Any Theme.xaml key of the current theme as a solid colour. Code draws where no window background lies under it, so a
    /// see-through key (the custom theme's cards) is the colour it shows over Bg.
    /// </summary>
    public static uint Rgb(string key)
    {
        uint argb = Current[key];
        return Mix(Current["Bg"] & 0xFFFFFF, argb & 0xFFFFFF, (argb >> 24) / 255.0);
    }

    public static uint Accent => Rgb("Accent");
    public static uint Background => Rgb("Bg");
    /// <summary>The accent as text or a thin mark on a card: its lightness moved until it reads 4.5:1.</summary>
    public static uint AccentText => Rgb("AccentText");
    /// <summary>Text and marks over a clip, judged on the player's near black.</summary>
    public static uint OnVideoText => Rgb("OnVideoText");
    public static uint OnVideoAccent => Rgb("OnVideoAccent");
    /// <summary>Text and icons on the accent: the window's brown, darker (white on rose would be 2.3:1).</summary>
    public static uint OnAccent => Rgb("OnAccent");
    /// <summary>Theme.xaml's Warning and Success: something to look at, and saved.</summary>
    public static uint Warning => Rgb("Warning");
    public static uint Saved => Rgb("Success");

    /// <summary>Theme.xaml's Surface: the cards and the side bar.</summary>
    public static uint Surface => Rgb("Surface");

    /// <summary>A held rose button: 12% toward the window's brown (#DC7F95; dark text on it 6.0:1).</summary>
    public static uint Pressed => Rgb("AccentPressed");

    /// <summary>The chosen page, choice or tool: 18% of the rose over the cards (#5B4145; Soft vanishes on Surface).</summary>
    public static uint Chosen => Rgb("AccentChosen");

    /// <summary>Mouse-over shade: 15% toward white.</summary>
    public static uint Hover => Rgb("AccentHover");

    /// <summary>Selected-row tint: 13% of the accent over the window background.</summary>
    public static uint Soft => Rgb("AccentSoft");

    public static uint Mix(uint from, uint to, double amount)
    {
        uint Channel(int shift)
        {
            double a = (from >> shift) & 0xFF, b = (to >> shift) & 0xFF;
            return (uint)Math.Round(a + (b - a) * amount) << shift;
        }
        return Channel(16) | Channel(8) | Channel(0);
    }

    /// <summary>WCAG relative luminance.</summary>
    public static double Luminance(uint rgb)
    {
        double Linear(int shift)
        {
            double c = ((rgb >> shift) & 0xFF) / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Linear(16) + 0.7152 * Linear(8) + 0.0722 * Linear(0);
    }

    public static double Contrast(uint a, uint b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }
}
