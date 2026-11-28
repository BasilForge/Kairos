using System.Windows.Media;
using System.Windows.Media.Imaging;
using Kairos.Settings;

namespace Kairos.Ui;

/// <summary>The side bar's drawn name: its light letters in the theme's text, its rose letters in the accent as text.</summary>
public static class WordmarkArt
{
    /// <summary>The name is two flat colours (white-ish and rose) with soft edges, so the rose ones are told apart by their green.</summary>
    const byte RoseGreenBelow = 0xC0;

    /// <summary>Kairos's own text and rose: the picture as drawn.</summary>
    internal static bool AsDrawn(uint text, uint accent) => (text & 0xFFFFFF) == ThemePalette.KairosSeed.Text && (accent & 0xFFFFFF) == ThemeColors.Brand;

    public static BitmapSource Load(bool arabic, uint text, uint accent)
    {
        var source = new BitmapImage(new Uri($"pack://application:,,,/Kairos;component/Ui/Assets/wordmark-{(arabic ? "ar" : "en")}.png"));
        if (AsDrawn(text, accent))
            return source;
        var bitmap = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        int stride = bitmap.PixelWidth * 4;
        var pixels = new byte[stride * bitmap.PixelHeight];
        bitmap.CopyPixels(pixels, stride, 0);
        Recolour(pixels, text, accent);
        var made = BitmapSource.Create(bitmap.PixelWidth, bitmap.PixelHeight, source.DpiX, source.DpiY, PixelFormats.Bgra32, null, pixels, stride);
        made.Freeze();
        return made;
    }

    /// <summary>The name's pixels (BGRA, as WPF's Bgra32 and GDI's 32bppArgb lay them out): light ones in the text, rose ones in the accent.</summary>
    internal static void Recolour(byte[] bgra, uint text, uint accent)
    {
        for (int i = 0; i < bgra.Length; i += 4)
        {
            uint c = bgra[i + 1] < RoseGreenBelow ? accent : text;
            bgra[i] = (byte)c;
            bgra[i + 1] = (byte)(c >> 8);
            bgra[i + 2] = (byte)(c >> 16);
        }
    }
}
