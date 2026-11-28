namespace Kairos.Engine;

/// <summary>
/// Whether Windows draws its yellow frame around what its own capture (Windows Graphics Capture) records, on screen
/// only, not in the clip: an app may turn it off only from build 20348 on (GraphicsCaptureSession.IsBorderRequired,
/// which libobs turns off), so every Windows 10 shows it. Apps mode uses that capture; the screen does where libobs's
/// Automatic takes it.
/// </summary>
public static class WindowsCaptureFrame
{
    const int TurnedOffFrom = 20348;

    /// <summary>This Windows (the tests and renders set it to try another).</summary>
    public static bool Shown { get; internal set; } = Environment.OSVersion.Version.Build < TurnedOffFrom;

    /// <summary>
    /// libobs's screen capture method: 2 Windows Graphics Capture once the screen check found the other black; 1 DXGI
    /// where the frame would show and DXGI copies the screen (libobs's Automatic takes WGC on any laptop with a battery
    /// and two graphics cards: two Windows 10 users saw the frame, 2026-10-26); else 0 Automatic.
    /// </summary>
    public static long ScreenMethod(bool wgc, bool frameShown, bool dxgiCopies) => wgc ? 2 : frameShown && dxgiCopies ? 1 : 0;
}
