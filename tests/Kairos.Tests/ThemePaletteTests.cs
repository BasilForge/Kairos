using System.Windows.Media;
using Kairos.Settings;

namespace Kairos.Tests;

public static class ThemePaletteTests
{
    [Test]
    public static void The_kairos_palette_is_todays_theme_to_the_shade() => OnSta(() =>
    {
        var theme = (System.Windows.ResourceDictionary)System.Windows.Application.LoadComponent(
            new Uri("/Kairos;component/Ui/Theme.xaml", UriKind.Relative));
        var palette = ThemePalette.From(ThemePalette.KairosSeed);
        int checkedKeys = 0;
        foreach (System.Collections.DictionaryEntry e in theme)
        {
            if (e.Key is not string key || e.Value is not SolidColorBrush brush) continue;
            var c = brush.Color;
            uint argb = ((uint)c.A << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
            Assert.Equal(argb, palette[key], $"Theme.xaml's {key}");
            checkedKeys++;
        }
        Assert.True(checkedKeys >= 48, $"read Theme.xaml's brushes ({checkedKeys})");
        Assert.True(palette.Keys.Count >= checkedKeys, "the palette has every key");
        Assert.Equal(0xF48BA4u, ThemeColors.Accent, "Accent");
        Assert.Equal(0x2E2726u, ThemeColors.Background, "Background");
        Assert.Equal(ThemeColors.Mix(0xF48BA4, 0x2E2726, 0.12), ThemeColors.Pressed, "Pressed");
        Assert.Equal(0xF48BA4u, ThemeColors.Brand, "Brand");
    });
}
