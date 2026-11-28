using Kairos.App;
using Kairos.Engine;
using Microsoft.Win32;

namespace Kairos.Tests;

/// <summary>A line for each PC event that can explain a problem: sleep, screens, session, the default sound device, a lost device's reason.</summary>
public static class PcEventLinesTests
{
    [Test]
    public static void A_lost_devices_reason_is_named()
    {
        Assert.Equal("DXGI_ERROR_DEVICE_HUNG", LogLines.RemovedReason(unchecked((int)0x887A0006)), "hung");
        Assert.Equal("DXGI_ERROR_DEVICE_REMOVED", LogLines.RemovedReason(unchecked((int)0x887A0005)), "removed");
        Assert.Equal("DXGI_ERROR_DEVICE_RESET", LogLines.RemovedReason(unchecked((int)0x887A0007)), "reset");
        Assert.Equal("DXGI_ERROR_DRIVER_INTERNAL_ERROR", LogLines.RemovedReason(unchecked((int)0x887A0020)), "the driver's own error");
        Assert.Equal("DXGI_ERROR_INVALID_CALL", LogLines.RemovedReason(unchecked((int)0x887A0001)), "an invalid call");
        Assert.Equal("0x00012345", LogLines.RemovedReason(0x12345), "any other by its number");
        Assert.Equal("not removed", LogLines.RemovedReason(0), "a working device");
    }

    [Test]
    public static void Sleep_and_wake_have_a_line()
    {
        Assert.Equal("pc: going to sleep", LogLines.Power(PowerModes.Suspend), "sleep");
        Assert.Equal("pc: woke from sleep", LogLines.Power(PowerModes.Resume), "wake");
        Assert.Equal("pc: power status changed", LogLines.Power(PowerModes.StatusChange), "a battery or the plan");
    }

    [Test]
    public static void The_screens_power_has_a_line()
    {
        Assert.Equal("screens: off", LogLines.ScreensPower(0), "off");
        Assert.Equal("screens: on", LogLines.ScreensPower(1), "on");
        Assert.Equal("screens: dimmed", LogLines.ScreensPower(2), "dimmed");
        Assert.Equal("screens: state 7", LogLines.ScreensPower(7), "a state Windows may add");
    }

    [Test]
    public static void Changed_screens_are_listed_without_names() =>
        Assert.Equal("screens changed: 3 · 1920x1080@144 (primary) · 3840x2160@60 · 1280x1024@75",
            LogLines.Screens([(1920, 1080, 144, true), (3840, 2160, 60, false), (1280, 1024, 75, false)]), "sizes and rates only");

    [Test]
    public static void The_session_has_a_line()
    {
        Assert.Equal("session: locked", LogLines.Session(SessionSwitchReason.SessionLock), "locked");
        Assert.Equal("session: unlocked", LogLines.Session(SessionSwitchReason.SessionUnlock), "unlocked");
        Assert.Equal("session: ConsoleDisconnect", LogLines.Session(SessionSwitchReason.ConsoleDisconnect), "another by its name");
    }

    [Test]
    public static void A_default_sound_device_change_has_a_line()
    {
        const string id = "{0.0.1.00000000}.{11111111-2222-3333-4444-555555555555}";
        Assert.Equal("audio: the default recording device changed (communications): " + ObsLog.Hidden(id), LogLines.DefaultDevice(true, 2, id), "by its tag");
        Assert.Equal("audio: the default playback device changed (console): none", LogLines.DefaultDevice(false, 0, null), "none left");
        Assert.Equal("audio: the default playback device changed (multimedia): none", LogLines.DefaultDevice(false, 1, null), "multimedia");
    }
}
