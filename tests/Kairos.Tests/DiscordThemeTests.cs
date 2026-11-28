using Kairos.Settings;

namespace Kairos.Tests;

public static class DiscordThemeTests
{
    // The expected values are from the research's section 6 (a Python port of Discord's code); chroma drifts by 1 per channel.
    static void Close(uint expected, uint actual, string what)
    {
        for (int shift = 16; shift >= 0; shift -= 8)
        {
            int e = (int)(expected >> shift & 0xFF), a = (int)(actual >> shift & 0xFF);
            Assert.True(Math.Abs(e - a) <= 1, $"{what}: expected #{expected:X6} but was #{actual:X6}");
        }
    }

    [Test]
    public static void Light_or_dark_reads_the_first_colour_only()
    {
        Assert.True(DiscordTheme.IsDark(0x7F7F7F), "7F7F7F is dark");
        Assert.True(!DiscordTheme.IsDark(0x808080), "808080 is light");
        Assert.True(DiscordTheme.IsDark(0x3366FF), "3366FF is dark");
        Assert.True(!DiscordTheme.IsDark(0xFFC0CB), "FFC0CB is light");
    }

    [Test]
    public static void The_overlay_darkens_or_lightens_by_six_tenths()
    {
        Close(0xFFC3E1, DiscordTheme.Overlaid(0xFF69B4, false), "pink, light");
        Close(0xFFE6EA, DiscordTheme.Overlaid(0xFFC0CB, false), "pale pink, light");
        Close(0x0D0E0F, DiscordTheme.Overlaid(0x202225, true), "dark grey, dark");
        Close(0x142966, DiscordTheme.Overlaid(0x3366FF, true), "blue, dark");
        Close(0x662944, DiscordTheme.Overlaid(0xFF66AA, true), "rose, dark");
    }

    [Test]
    public static void The_button_is_discords()
    {
        Close(0x424242, DiscordTheme.Button(0xFFFFFF), "white");
        Close(0x693641, DiscordTheme.Button(0xFFC0CB), "pale pink");
        Close(0x47494D, DiscordTheme.Button(0x202225), "dark grey");
        Close(0x003DCB, DiscordTheme.Button(0x3366FF), "blue");
    }

    [Test]
    public static void Hover_and_press_mix_toward_black_or_white()
    {
        var (h1, p1) = DiscordTheme.ButtonStates(0x424242, false);
        Close(0x555555, h1, "grey hover"); Close(0x686868, p1, "grey pressed");
        var (h2, p2) = DiscordTheme.ButtonStates(0x47494D, true);
        Close(0x404245, h2, "dark hover"); Close(0x393A3E, p2, "dark pressed");
        var (h3, p3) = DiscordTheme.ButtonStates(0x693641, false);
        Close(0x784A54, h3, "pink hover"); Close(0x875E67, p3, "pink pressed");
    }

    [Test]
    public static void The_modal_background_is_discords()
    {
        Close(0xFFB8D9, DiscordTheme.ModalBackground(0xFFFFFF, 0xFF69B4, false), "white and pink");
        Close(0xFFC2CC, DiscordTheme.ModalBackground(0xFFC0CB, 0xFFC0CB, false), "pale pink");
        Close(0x18191B, DiscordTheme.ModalBackground(0x202225, 0x202225, true), "dark grey");
        Close(0x210B28, DiscordTheme.ModalBackground(0x3366FF, 0xFF66AA, true), "blue and rose");
    }
}
