using System.Windows;
using System.Windows.Media;
using Kairos.Settings;

namespace Kairos.Ui;

/// <summary>Puts the chosen theme's colours into the resources that Theme.xaml and the pages reference dynamically.</summary>
public static class ThemeAccent
{
    /// <summary>Kairos's own look (the render harness and old callers).</summary>
    public static void Apply(ResourceDictionary resources) => Apply(resources, ThemePalette.From(ThemePalette.KairosSeed));

    /// <summary>
    /// Every colour of the palette, and the accent for the built-in Fluent controls (else they take Windows' accent), then the
    /// code's own colours. On the UI thread. Written over Theme.xaml's, which every window reads with DynamicResource.
    /// </summary>
    public static void Apply(ResourceDictionary resources, ThemePalette palette)
    {
        WindowFrame.Follow();
        FluentMode(resources, palette);
        // Each write walks every window for the key's users: a colour this dictionary already holds itself (a drag in the picker
        // keeps most) is left alone. A merged dictionary's does not count: Fluent's can be swapped in over Theme.xaml's.
        var here = resources.Keys.Cast<object>().ToHashSet();
        bool Holds(string key, System.Windows.Media.Color colour) => here.Contains(key)
            && resources[key] switch { SolidColorBrush b => b.Color == colour, System.Windows.Media.Color c => c == colour, _ => false };
        foreach (string key in palette.Keys)
            if (!(key == "Bg" && palette.BgEnd != null) && !Holds(key, ArgbColor(palette[key]))) // two colours: Bg is the gradient below
                resources[key] = Argb(palette[key]);
        foreach (string key in StopKeys)
            if (!Holds(key + "Color", ArgbColor(palette[key])))
                resources[key + "Color"] = ArgbColor(palette[key]);
        if (palette.BgEnd is uint end)
            resources["Bg"] = Gradient(palette, end);
        uint rgb = palette["Accent"] & 0xFFFFFF;
        foreach (string key in FluentAccentColors)
            if (!Holds(key, Color(rgb)))
                resources[key] = Color(rgb);
        foreach (string key in FluentAccentBrushes)
            if (!Holds(key, Color(rgb)))
                resources[key] = Brush(rgb);
        ThemeColors.Use(palette);
    }

    /// <summary>
    /// Fluent's own brushes (fields' words, scroll bars, check marks) light for a light palette, dark otherwise: only for the
    /// app's own resources, on its thread, once it uses Fluent (SettingsApp sets its mode before Theme.xaml goes over it).
    /// Fluent's dictionary is swapped in its place under Theme.xaml; the keys written here are the app's own, so they stay.
    /// </summary>
    static void FluentMode(ResourceDictionary resources, ThemePalette palette)
    {
#pragma warning disable WPF0001
        if (Application.Current is not { } app || !ReferenceEquals(resources, app.Resources) || !app.CheckAccess() || app.ThemeMode == ThemeMode.None)
            return;
        var mode = palette.IsLight ? ThemeMode.Light : ThemeMode.Dark;
        if (app.ThemeMode != mode)
            app.ThemeMode = mode;
#pragma warning restore WPF0001
    }

    /// <summary>The window's two colours, top to bottom, the first held down to <see cref="ThemePalette.BgHold"/> of the height.</summary>
    internal static LinearGradientBrush Gradient(ThemePalette palette, uint end) => Gradient(palette["Bg"], end, palette.BgHold);

    /// <summary>Two colours (opaque), top to bottom, the first held down to <paramref name="hold"/> of the height.</summary>
    internal static LinearGradientBrush Gradient(uint top, uint end, double hold)
    {
        var first = ArgbColor(top | 0xFF000000u);
        var b = new LinearGradientBrush
        {
            StartPoint = new Point(0.5, 0), EndPoint = new Point(0.5, 1),
            GradientStops = [new GradientStop(first, 0), new GradientStop(first, hold), new GradientStop(ArgbColor(end | 0xFF000000u), 1)],
        };
        b.Freeze();
        return b;
    }

    static System.Windows.Media.Color ArgbColor(uint argb) =>
        System.Windows.Media.Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);

    internal static SolidColorBrush Argb(uint argb)
    {
        var b = new SolidColorBrush(ArgbColor(argb));
        b.Freeze();
        return b;
    }

    /// <summary>Colours that sit in a gradient's stops (a stop takes a Color, not a brush).</summary>
    static readonly string[] StopKeys = ["HeroFade", "HeroClear"];

    static readonly string[] FluentAccentColors =
    [
        "SystemAccentColor", "SystemAccentColorLight1", "SystemAccentColorLight2", "SystemAccentColorLight3",
        "SystemAccentColorDark1", "SystemAccentColorDark2", "SystemAccentColorDark3",
    ];

    static readonly string[] FluentAccentBrushes =
    [
        "AccentFillColorDefaultBrush", "AccentFillColorSecondaryBrush", "AccentFillColorTertiaryBrush",
        "SliderThumbBackground", "SliderThumbBackgroundPointerOver",
        "ComboBoxItemPillFillBrush", // the bar beside the chosen entry of a drop-down list
    ];

    static System.Windows.Media.Color Color(uint rgb) => System.Windows.Media.Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    public static SolidColorBrush Brush(uint rgb)
    {
        var b = new SolidColorBrush(Color(rgb));
        b.Freeze();
        return b;
    }
}
