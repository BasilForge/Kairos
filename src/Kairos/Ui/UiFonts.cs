using System.Windows;
using System.Windows.Media;

namespace Kairos.Ui;

/// <summary>
/// The window's font as one family (fonts\ui\KairosUi*.CompositeFont beside the program): every letter a step larger
/// than its size says (<see cref="TextScale"/>), Arabic letters in IBM Plex Sans Arabic a tenth larger again (at one size
/// its letters stand smaller than Inter's), the rest in Inter, then Windows' own. Lines keep Inter's spacing at that
/// scale, a little more in an Arabic window. The engine's save card and tray menu use the same Arabic scale.
/// WPF reads a composite font only from a folder (from the program's resources it finds nothing), and a family map built
/// in code cannot point at the resources either (a pack URI's commas split it into a list).
/// </summary>
internal static class UiFonts
{
    /// <summary>IBM Plex Sans Arabic's letters stand about a tenth smaller than Inter's at one size: Arabic is drawn this much larger.</summary>
    internal const double ArabicScale = 1.1;

    /// <summary>The window's text a step larger than the sizes it is set in (13 shows as 14): the owner found it small (2026-11-11).</summary>
    internal const double TextScale = 1.077;

    internal static string Folder => Path.Combine(AppContext.BaseDirectory, "fonts", "ui") + Path.DirectorySeparatorChar;

    /// <summary>The family, or null when its files are not beside the program (Theme.xaml's plain list stays).</summary>
    internal static FontFamily? Build(bool arabicWindow)
    {
        string file = arabicWindow ? "KairosUiArabic.CompositeFont" : "KairosUi.CompositeFont";
        return File.Exists(Path.Combine(Folder, file)) ? new FontFamily(new Uri(Folder), $"./{file}#{(arabicWindow ? "Kairos UI Arabic" : "Kairos UI")}") : null;
    }

    /// <summary>Into the theme itself, before a window or a tooltip style reads it (they read it once).</summary>
    internal static void Apply(ResourceDictionary theme)
    {
        if (Build(App.Text.IsArabic) is { } font)
            theme["UiFont"] = font;
    }
}
