using System.Security.Cryptography;
using System.Text;
using Kairos.App;
using Kairos.Engine;

namespace Kairos.Tests;

/// <summary>Window titles and device names Kairos knows are masked in every line before it reaches a file.</summary>
public static class LogPrivacyTests
{
    [Test]
    public static void A_listed_windows_title_is_masked()
    {
        string window = WindowTarget.Encode("Sam's bank statement - Chrome", "Chrome_WidgetWin_1", "chrome.exe");
        ObsLog.HideWindow(window);
        Assert.Equal("x <window> y", ObsLog.Private("x Sam's bank statement - Chrome y"), "the title in free text");
        Assert.Equal("capture: :Chrome_WidgetWin_1:chrome.exe", ObsLog.Private("capture: " + window), "libobs's window string keeps its class and exe");
    }

    [Test]
    public static void Window_captures_title_line_is_masked() =>
        Assert.Equal("\ttitle: <window>", ObsLog.Private("\ttitle: Anything at all, never listed"), "win-capture's settings line");

    [Test]
    public static void An_enumerated_device_is_tagged()
    {
        ObsLog.HideDevice("Lina's Galaxy Buds Pro");
        string line = ObsLog.Private("WASAPI: a new shape for Lina's Galaxy Buds Pro here");
        Assert.True(line.Contains(ObsLog.Hidden("Lina's Galaxy Buds Pro"), StringComparison.Ordinal) && !line.Contains("Lina", StringComparison.Ordinal),
            "a device in a form the report does not know: " + line);
    }

    [Test]
    public static void Short_and_generic_values_are_not_masked()
    {
        ObsLog.HideDevice("PC");
        ObsLog.HideDevice("Default");
        ObsLog.HideWindow(WindowTarget.Encode("Notepad", "Notepad", "notepad.exe"));
        Assert.Equal("PC speakers on Default", ObsLog.Private("PC speakers on Default"), "too short, and libobs's Default");
        Assert.Equal("Notepad opened", ObsLog.Private("Notepad opened"), "a title that is only its app's name");
    }

    [Test]
    public static void A_title_inside_a_name_stays()
    {
        ObsLog.HideWindow(WindowTarget.Encode("Roblox", "WINDOWSCLIENT", "RobloxPlayerBeta.exe"));
        ObsLog.HideWindow(WindowTarget.Encode("Settings", "ApplicationFrameWindow", "ApplicationFrameHost.exe"));
        ObsLog.HideWindow(WindowTarget.Encode("Media Player Classic", "MPC-HC", "mpc-hc64.exe"));
        Assert.Equal("hooking RobloxPlayerBeta.exe", ObsLog.Private("hooking RobloxPlayerBeta.exe"), "a game's title is part of its exe's name");
        Assert.Equal("settings.json saved", ObsLog.Private("settings.json saved"), "a one-word title names no one, and is everywhere");
        Assert.Equal("the classic Media Player Classicish", ObsLog.Private("the classic Media Player Classicish"), "only whole words");
        Assert.Equal("x <window> y", ObsLog.Private("x Media Player Classic y"), "the title itself still masked");
    }

    [Test]
    public static void A_title_starting_with_a_bracket_is_masked()
    {
        ObsLog.HideWindow(WindowTarget.Encode("(3) Lina and Omar - Chat", "Chrome_WidgetWin_1", "chrome.exe"));
        Assert.Equal("x <window> y", ObsLog.Private("x (3) Lina and Omar - Chat y"), "a count in brackets first");
    }

    [Test]
    public static void A_near_match_is_never_let_through()
    {
        ObsLog.HideWindow(WindowTarget.Encode("Kate Smith notes", "Notepad", "notepad.exe"));
        string line = ObsLog.Private("x Kate Smith notes y"); // the Kelvin sign: the search matches it, a dictionary of the same values may not
        Assert.True(!line.Contains("ate Smith", StringComparison.Ordinal), "masked all the same: " + line);
    }

    [Test]
    public static void The_report_tag_is_unchanged() =>
        Assert.Equal("device#" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("x")))[..6], ObsLog.Hidden("x"),
            "the tag reports gave before, so a device reads the same in old and new reports");
}
