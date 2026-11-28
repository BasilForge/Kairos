using System.Windows;
using System.Windows.Media;

namespace Kairos.Ui.Edit;

/// <param name="Key">What a text item keeps (<see cref="Engine.Edit.TextItem.Font"/>).</param>
public sealed record TextFont(string Key, string Label, FontFamily Family, FontWeight Weight)
{
    public Typeface Typeface { get; } = new(Family, FontStyles.Normal, Weight, FontStretches.Normal);
}

/// <summary>
/// The text tool's fonts: Windows' Segoe UI, nine free fonts that write Arabic and English and three for Latin and Cyrillic (SIL Open Font License,
/// from Google Fonts) shipped in fonts\ beside Kairos.exe.
/// </summary>
public static class TextFonts
{
    public const string Default = "segoe";

    static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "fonts") + Path.DirectorySeparatorChar;

    public static IReadOnlyList<TextFont> All { get; } =
    [
        new(Default, "Segoe UI", new FontFamily("Segoe UI Variable Display, Segoe UI, Tahoma"), FontWeights.SemiBold),
        Shipped("almarai", "Almarai", FontWeights.ExtraBold),
        Shipped("lalezar", "Lalezar", FontWeights.Normal),
        Shipped("rakkas", "Rakkas", FontWeights.Normal),
        Shipped("ruqaa", "Aref Ruqaa", FontWeights.Bold),
        Shipped("cairo", "Cairo", FontWeights.Bold),
        Shipped("tajawal", "Tajawal", FontWeights.Bold),
        Shipped("changa", "Changa", FontWeights.SemiBold),
        Shipped("reemkufi", "Reem Kufi", FontWeights.Normal),
        Shipped("lemonada", "Lemonada", FontWeights.SemiBold),
        // Latin with accents and Cyrillic, for the other languages (shown first to them, last in Arabic).
        Shipped("montserrat", "Montserrat", FontWeights.ExtraBold),
        Shipped("oswald", "Oswald", FontWeights.Bold),
        Shipped("russo", "Russo One", FontWeights.Normal),
    ];

    static readonly string[] Latin = ["montserrat", "oswald", "russo"];

    /// <summary>The list as a language sees it: Arabic as it was; the others Segoe UI, the Latin fonts, then the Arabic ones.</summary>
    public static IReadOnlyList<TextFont> ForLanguage(string language) => language == "ar" ? All
        : [All[0], .. All.Where(f => Latin.Contains(f.Key)), .. All.Skip(1).Where(f => !Latin.Contains(f.Key))];

    /// <summary>A new text's font: Segoe UI in Arabic and Chinese (the Latin fonts have neither), Montserrat in the rest.</summary>
    public static string DefaultFor(string language) => language is "ar" or "zh-Hans" ? Default : "montserrat";

    /// <summary>The font for <paramref name="key"/>; an unknown one is the default font.</summary>
    public static TextFont For(string? key) => All.FirstOrDefault(f => f.Key == key) ?? All[0];

    static TextFont Shipped(string key, string family, FontWeight weight) =>
        new(key, family, new FontFamily(new Uri(Folder), "./#" + family), weight);
}
