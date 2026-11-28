using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Kairos.Settings;
using Kairos.Ui;

namespace Kairos.Tests;

/// <summary>The side bar's drawn name: Kairos's look as drawn; otherwise its light letters in the text, its rose ones in the accent.</summary>
public static class WordmarkArtTests
{
    static byte[] Pixels(BitmapSource s)
    {
        var f = new FormatConvertedBitmap(s, PixelFormats.Bgra32, null, 0);
        var bytes = new byte[f.PixelWidth * 4 * f.PixelHeight];
        f.CopyPixels(bytes, f.PixelWidth * 4, 0);
        return bytes;
    }

    [Test]
    public static void The_name_keeps_its_picture_for_Kairos_and_takes_the_text_and_accent_otherwise()
    {
        OnSta(() =>
        {
            if (Application.Current == null)
                _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            uint kairosText = ThemePalette.KairosSeed.Text;
            foreach (bool arabic in new[] { false, true })
            {
                var a = Pixels(WordmarkArt.Load(arabic, kairosText, ThemeColors.Brand));
                Assert.True(WordmarkArt.AsDrawn(kairosText, ThemeColors.Brand), "Kairos's text and rose: the picture as drawn");
                // A light theme: dark letters, a deep pink
                var b = Pixels(WordmarkArt.Load(arabic, 0x2E3338, 0xB3246E));
                Assert.Equal(a.Length, b.Length, "same size");
                int rose = 0, light = 0;
                for (int i = 0; i < a.Length; i += 4)
                {
                    if (a[i + 3] < 250)
                        continue;
                    Assert.Equal(a[i + 3], b[i + 3], "the edges keep their softness");
                    if (a[i + 1] < 0xC0)
                    {
                        rose++;
                        Assert.True(b[i + 2] == 0xB3 && b[i + 1] == 0x24 && b[i] == 0x6E, "a rose pixel takes the accent");
                    }
                    else
                    {
                        light++;
                        Assert.True(b[i + 2] == 0x2E && b[i + 1] == 0x33 && b[i] == 0x38, "a light pixel takes the text");
                    }
                }
                Assert.True(rose > 100 && light > 100, "both colours are in the picture");
            }
        });
    }
}
