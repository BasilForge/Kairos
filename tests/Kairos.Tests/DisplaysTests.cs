using System.Runtime.InteropServices;
using Kairos.App;

namespace Kairos.Tests;

/// <summary>The screens Windows has, as Kairos reads them (read only: no handle opened, no window).</summary>
public static class DisplaysTests
{
    /// <summary>
    /// An HDR game's 16-bit picture was turned into the clip's SDR with OBS's fixed 300 nits: with a lower "SDR content
    /// brightness" in Windows the clip came out darker than what the player saw. Windows's own level, as nits.
    /// </summary>
    [Test]
    public static void Sdr_white_levels_read_as_nits()
    {
        Assert.Equal(80f, Displays.Nits(1000), "1000 is 80 nits, the slider's lowest");
        Assert.Equal(300f, Displays.Nits(3750), "OBS's 300");
        Assert.Equal(480f, Displays.Nits(6000), "the slider's highest");
        Assert.Equal(480f, Displays.Nits(20000), "never above it");
        Assert.Equal(80f, Displays.Nits(500), "nor below it");
        Assert.Equal(null, Displays.Nits(0), "0: unknown");
    }

    [Test]
    public static void Display_config_records_have_the_sizes_windows_uses()
    {
        Assert.Equal(72, Marshal.SizeOf<Displays.DISPLAYCONFIG_PATH_INFO>(), "DISPLAYCONFIG_PATH_INFO");
        Assert.Equal(64, Marshal.SizeOf<Displays.DISPLAYCONFIG_MODE_INFO>(), "DISPLAYCONFIG_MODE_INFO");
        Assert.Equal(20, Marshal.SizeOf<Displays.DISPLAYCONFIG_DEVICE_INFO_HEADER>(), "DISPLAYCONFIG_DEVICE_INFO_HEADER");
        Assert.Equal(84, Marshal.SizeOf<Displays.DISPLAYCONFIG_SOURCE_DEVICE_NAME>(), "DISPLAYCONFIG_SOURCE_DEVICE_NAME");
        Assert.Equal(24, Marshal.SizeOf<Displays.DISPLAYCONFIG_SDR_WHITE_LEVEL>(), "DISPLAYCONFIG_SDR_WHITE_LEVEL");
        Assert.Equal(80, Marshal.SizeOf<Displays.DISPLAYCONFIG_TARGET_PREFERRED_MODE>(), "DISPLAYCONFIG_TARGET_PREFERRED_MODE");
    }

    const uint Hdmi = 5, IndirectWired = 16, IndirectVirtual = 17;

    [Test]
    public static void A_panel_is_read_turned_and_with_its_scaling()
    {
        Assert.True(Displays.PanelOf(1920, 1080, rotation: 1, scaling: 3, Hdmi) == (1920, 1080, false), "stretched by the card");
        Assert.True(Displays.PanelOf(1920, 1080, rotation: 1, scaling: 1, Hdmi) == (1920, 1080, false), "left to the screen, which stretches");
        Assert.True(Displays.PanelOf(1920, 1080, rotation: 2, scaling: 1, Hdmi) == (1080, 1920, false), "turned 90 degrees: portrait");
        Assert.True(Displays.PanelOf(1920, 1080, rotation: 4, scaling: 1, Hdmi) == (1080, 1920, false), "turned 270 degrees: portrait");
        Assert.True(Displays.PanelOf(1920, 1080, rotation: 1, scaling: 4, Hdmi) == (1920, 1080, true), "aspect ratio: bars");
        Assert.True(Displays.PanelOf(1920, 1080, rotation: 1, scaling: 2, Hdmi) == (1920, 1080, true), "no scaling: centred");
        Assert.True(Displays.PanelOf(1920, 1080, rotation: 1, scaling: 5, Hdmi) == (1920, 1080, true), "the card's own (integer scaling): centred");
        Assert.True(Displays.PanelOf(0, 0, rotation: 1, scaling: 1, Hdmi) == null, "unknown");
    }

    /// <summary>A virtual screen (Parsec's, a streaming host's) has no panel of its own: its preferred mode is a list entry, nothing stretches.</summary>
    [Test]
    public static void A_virtual_screen_keeps_its_picture()
    {
        Assert.True(Displays.PanelOf(1920, 1080, rotation: 1, scaling: 1, IndirectVirtual) == (1920, 1080, true), "indirect virtual");
        Assert.True(Displays.PanelOf(1920, 1080, rotation: 1, scaling: 1, IndirectWired) == (1920, 1080, true), "indirect wired");
    }

    /// <summary>
    /// libobs names a screen by its GDI device when Windows does not give its interface ("EnumDisplayDevices failed for
    /// monitor, falling back to szDevice", a stretched-resolution reporter's PC): two screens, no MonitorId read.
    /// </summary>
    [Test]
    public static void A_screen_libobs_names_by_its_device_is_found()
    {
        var one = One with { MonitorId = "" };
        var two = Two with { MonitorId = "" };
        Assert.Equal(one, Displays.Pick([one, two], @"\\.\DISPLAY1"), "DISPLAY1");
        Assert.Equal(two, Displays.Pick([one, two], @"\\.\display2"), "DISPLAY2, any case");
        Assert.Equal(null, Displays.Pick([one, two], @"\\.\DISPLAY3"), "a screen gone: none, as before");
    }

    [Test]
    public static void This_pcs_panel_is_read_or_unknown()
    {
        var panel = Displays.Panel(Displays.For(null)?.Device);
        Assert.True(panel is null or { W: > 0, H: > 0 }, $"the primary screen: {panel}");
        Assert.True(Displays.Panel(null) == null && Displays.Panel(@"\\.\DISPLAY99") == null, "no screen: unknown");
    }

    [Test]
    public static void This_pcs_sdr_white_is_read_or_unknown()
    {
        float? white = Displays.SdrWhiteNits(Displays.For(null)?.Device);
        Assert.True(white is null or (>= 80f and <= 480f), $"the primary screen: {white}");
        Assert.True(Displays.SdrWhiteNits(null) == null && Displays.SdrWhiteNits(@"\\.\DISPLAY99") == null, "no screen: unknown");
    }

    // The screens a pipeline is built for (T6): a change of them builds it again.
    static readonly Displays.Screen One = new(@"\\.\DISPLAY1", "GPU", "mon-1", Primary: true);
    static readonly Displays.Screen Two = new(@"\\.\DISPLAY2", "GPU", "mon-2", Primary: false);

    static (int W, int H, int Hz) At144(string device) => (2560, 1440, 144);

    [Test]
    public static void A_game_mode_change_keeps_the_key()
    {
        // The key reads Windows's own mode (Mode reads the registry's first), never the one an exclusive full-screen game holds.
        Assert.Equal(Displays.Key([One, Two], At144, null), Displays.Key([One, Two], At144, null), "same screens, same own mode");
        Assert.Equal(Displays.Key([One, Two], At144, "mon-2"), Displays.Key([Two, One], At144, "MON-2"), "the order and case do not count");
    }

    [Test]
    public static void A_new_primary_changes_the_key_when_no_screen_is_chosen()
    {
        var twoFirst = new[] { One with { Primary = false }, Two with { Primary = true } };
        Assert.True(Displays.Key([One, Two], At144, null) != Displays.Key(twoFirst, At144, null), "the primary moved to screen 2");
        Assert.Equal(Displays.Key([One, Two], At144, "mon-1"), Displays.Key([One with { Primary = false }, Two with { Primary = true }], At144, "mon-1"),
            "a chosen screen stays the one captured");
    }

    [Test]
    public static void The_chosen_screen_unplugged_changes_the_key()
    {
        var third = new Displays.Screen(@"\\.\DISPLAY3", "GPU", "mon-3", false);
        Assert.Equal("none", Displays.Key([One, third], At144, "mon-2"), "gone, with two others left");
        Assert.True(Displays.Key([One, Two], At144, "mon-2") != Displays.Key([One], At144, "mon-2"), "gone, the primary captured instead");
    }

    [Test]
    public static void A_refresh_change_changes_the_key()
    {
        Assert.True(Displays.Key([One], At144, null) != Displays.Key([One], _ => (2560, 1440, 60), null), "144 Hz to 60 Hz");
        Assert.True(Displays.Key([One], At144, null) != Displays.Key([One], _ => (1920, 1080, 144), null), "a new size");
    }
}
