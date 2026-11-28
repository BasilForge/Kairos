using System.Drawing;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Kairos.App;

/// <summary>
/// The window's fonts for what the engine draws itself (the save card, the tray menu): IBM Plex Sans Arabic in Arabic,
/// Segoe UI in Chinese (its CJK links), Inter in every other language. Read from the program's fonts\ui (the window's own
/// copies, <see cref="Ui.UiFonts.Folder"/>) the first time a language needs them, for GDI+ (the card) and for GDI (the
/// menu, drawn by TextRenderer).
/// </summary>
public static class AppFonts
{
    const string Fallback = "Segoe UI", FallbackStrong = "Segoe UI Semibold";

    static readonly PrivateFontCollection Fonts = new();
    static readonly Dictionary<string, FontFamily?> Loaded = [];
    static readonly Dictionary<(string, bool), Font> Menus = [];
    static readonly object Gate = new();

    /// <summary>
    /// A card's text in the window's font at <paramref name="points"/> (Arabic a tenth larger: Plex's letters stand
    /// smaller), or Segoe UI when that font cannot write it (a game named in Greek or Chinese). The caller disposes it.
    /// </summary>
    public static Font Card(string text, float points, bool strong)
    {
        bool arabic = Text.IsArabic;
        if (Text.Language != "zh-Hans" && Writes(arabic, text) && Family(arabic, strong) is { } family)
            return new Font(family, points * (arabic ? (float)Ui.UiFonts.ArabicScale : 1), FontStyle.Regular, GraphicsUnit.Point);
        return new Font(strong ? FallbackStrong : Fallback, points, FontStyle.Regular, GraphicsUnit.Point);
    }

    /// <summary>The tray menu's font in <paramref name="language"/> (9.75 pt), <paramref name="strong"/> for the offered update; kept, never disposed.</summary>
    public static Font Menu(string language, bool strong)
    {
        lock (Gate)
        {
            if (Menus.TryGetValue((language, strong), out var font))
                return font;
            bool arabic = language == "ar";
            float points = 9.75f * (arabic ? (float)Ui.UiFonts.ArabicScale : 1);
            font = language != "zh-Hans" && Family(arabic, strong, menu: true) is { } family
                ? new Font(family, points, FontStyle.Regular, GraphicsUnit.Point)
                : new Font(Fallback, 9.75f, strong ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Point);
            return Menus[(language, strong)] = font;
        }
    }

    /// <summary>
    /// The font can write every letter of <paramref name="text"/>: both carry Latin to Latin Extended-A, dashes, quotes,
    /// the bullet, the ellipsis and ™; Plex adds Arabic and its presentation forms, Inter adds Cyrillic.
    /// </summary>
    public static bool Writes(bool arabic, string text) => text.All(c =>
        char.GetUnicodeCategory(c) is UnicodeCategory.Format or UnicodeCategory.Control or UnicodeCategory.SpaceSeparator
        || c < 'ƀ' || c is >= '‐' and <= '‧' or '™'
        || (arabic ? c is >= '؀' and <= 'ۿ' or >= 'ﹰ' and <= '﻿' : c is >= 'Ѐ' and <= 'ӿ'));

    /// <summary>The family a card or menu text is drawn in (its GDI name), for tests.</summary>
    internal static string CardFamily(string text, bool strong)
    {
        using var font = Card(text, 10, strong);
        return font.FontFamily.Name;
    }

    /// <summary>
    /// The family (SemiBold is a family of its own in these files, never a synthetic bold); null when it could not be read.
    /// The menu's plain text is Inter Medium: GDI draws Inter Regular at the menu's size too thin to read on the brown.
    /// </summary>
    static FontFamily? Family(bool arabic, bool strong, bool menu = false) => Load(arabic
        ? (strong ? "ibmplexsansarabic-semibold.ttf" : "ibmplexsansarabic-regular.ttf", strong ? "IBM Plex Sans Arabic SemiBold" : "IBM Plex Sans Arabic")
        : strong ? ("inter-semibold.ttf", "Inter SemiBold") : menu ? ("inter-medium.ttf", "Inter Medium") : ("inter-regular.ttf", "Inter"));

    static FontFamily? Load((string File, string Name) font)
    {
        lock (Gate)
        {
            if (Loaded.TryGetValue(font.File, out var known))
                return known;
            FontFamily? family = null;
            try
            {
                string path = Path.Combine(Ui.UiFonts.Folder, font.File);
                if (File.Exists(path))
                {
                    byte[] bytes = File.ReadAllBytes(path);
                    // shortcut: font memory is never freed; it lives as long as the engine (about 0.5 MB, loaded once per file).
                    IntPtr memory = Marshal.AllocCoTaskMem(bytes.Length);
                    Marshal.Copy(bytes, 0, memory, bytes.Length);
                    Fonts.AddMemoryFont(memory, bytes.Length); // for GDI+ (the card)
                    AddFontMemResourceEx(memory, (uint)bytes.Length, IntPtr.Zero, out _); // for GDI (the menu)
                    family = Fonts.Families.FirstOrDefault(f => f.Name == font.Name);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ExternalException or ArgumentException)
            {
                Engine.ObsLog.Warn($"font {font.File} not loaded: {e.Message}");
            }
            return Loaded[font.File] = family;
        }
    }

    [DllImport("gdi32.dll")] static extern IntPtr AddFontMemResourceEx(IntPtr font, uint size, IntPtr reserved, out uint fonts);
}
