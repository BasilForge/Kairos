using Kairos.Settings;

namespace Kairos.Engine;

/// <summary>What the canvas is built from: a capture with nothing to show records the screen instead of black.</summary>
public static class SceneRules
{
    /// <summary>
    /// The mode the scene is built in: One app with no app chosen records games and the screen, and so does a Games
    /// choice from before 1.2 (<see cref="AppSettings.Normalize"/> turns it into Screen).
    /// </summary>
    public static CaptureMode BuildMode(CaptureSettings c) =>
        c.Mode == CaptureMode.Game || (c.Mode == CaptureMode.Window && !c.Apps.Any(a => !string.IsNullOrWhiteSpace(a))) ? CaptureMode.Screen : c.Mode;

    /// <summary>
    /// The screen the canvas takes its size from, and the one Apps records while its app is closed (libobs's id; empty:
    /// the primary). Apps shows no screen picker, so it never reads the one Full screen keeps: a VALORANT player who once
    /// picked his portrait second screen there got tall Apps clips, mostly black (a report, 2026-12-03).
    /// </summary>
    public static string CanvasScreen(CaptureSettings c) => c.Mode == CaptureMode.Window ? "" : c.MonitorId;

    /// <summary>
    /// The replay waits for a game (what counts: <see cref="App.GameWatcher"/>, never a browser or a video player): "Only
    /// record while gaming", a Games and screen choice (the switch shows there only), so with no game nothing is kept,
    /// picture or sound. Apps records its apps.
    /// </summary>
    public static bool PausesWithoutGame(AppSettings s) => s.Capture.Mode == CaptureMode.Screen && s.General.OnlyWhenGaming;

    /// <summary>
    /// "Game sound only" is what is recorded as the system sound: all the PC's sound together with the switch on, in Games
    /// and screen (the targeted game's whole process tree, nothing while no game is targeted). Apps has its apps' own sound instead.
    /// </summary>
    public static bool GameSoundOnly(AppSettings s) =>
        s.Audio.Layout == AudioLayout.Together && s.Audio.SourceAudioOnly && s.Capture.Mode == CaptureMode.Screen;

    /// <summary>
    /// The chosen app's window is what is recorded (One app, and nothing says otherwise): clips go under that app.
    /// Otherwise they go under what is in front, like a full-screen clip.
    /// </summary>
    public static bool RecordsChosenWindow(CaptureSettings c, string? captureNotice) =>
        BuildMode(c) == CaptureMode.Window && captureNotice == null;

    /// <summary>
    /// Games and screen: whether the screen under the game capture is captured. Never while the game gives its picture,
    /// which covers it: copying the screen too (Desktop Duplication) copies every picture the game shows a second time,
    /// on the graphics card the game already fills (a user's RTX 3060 Ti in ARC Raiders skipped 76-99 % of the frames
    /// with both running, a frozen picture with sound; OBS records games with a game capture alone). Without the game's
    /// picture, always: never black.
    /// </summary>
    public static bool ScreenUnderGame(bool gamePicture) => !gamePicture;

    /// <summary>
    /// Games and screen: another app is in front than the game the capture keeps (alt-tabbed out to the desktop, VLC, a
    /// browser). Full screen records the screen then, the game's hook let go until the game is in front again: a user's
    /// clips and screenshots held the game behind (the owner, 2026-12-01). The app in front not known: left as it was.
    /// </summary>
    public static bool LeftGame(string? keptExe, string? frontExe) =>
        keptExe != null && frontExe != null && !frontExe.Equals(keptExe, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The capture a screenshot takes, at its own size (no camera, no 9:16 band): the game's while it shows and gives its
    /// picture, else One app's window while it gives one, else the screen. A game capture the scene does not show (nothing
    /// records) is never taken: a screen or a window is made to show for the shot, but a game's capture would hook the
    /// game outside the looks that count its tries.
    /// </summary>
    public static ShotFrom ShotPick(bool gameShowing, bool gamePicture, bool hasWindow, bool screenShown) =>
        gameShowing && gamePicture ? ShotFrom.Game
        : hasWindow && !screenShown ? ShotFrom.Window
        : ShotFrom.Screen;

    /// <summary>
    /// The scene is on the canvas only while something records: the replay asked to run, or a full recording. Off it
    /// (paused, waiting for a game) libobs copies nothing: no screen, no window, no game hook.
    /// </summary>
    public static bool Attached(bool bufferWanted, bool recording) => bufferWanted || recording;

    /// <summary>
    /// Frames libobs draws, once an attached capture has its size, before its picture counts as there: a screen copy has
    /// its size (the monitor's) from its first tick, a tick or more before Windows hands its first frame, and the canvas
    /// drawn in between is black.
    /// </summary>
    public const int PreRollFrames = 2;

    /// <summary>How long the scene is on the canvas before a black check's look counts (<see cref="LookCounts"/>).</summary>
    public static readonly TimeSpan AttachSettle = TimeSpan.FromSeconds(1);

    /// <summary>
    /// A black check's look counts only once the scene has been on the canvas a while: a capture attached a moment ago may
    /// not have given its first frame yet, and a black look then would switch the screen to Windows Graphics Capture (a
    /// copy at the screen's rate) for nothing.
    /// </summary>
    public static bool LookCounts(bool attached, TimeSpan sinceAttach) => attached && sinceAttach >= AttachSettle;

    /// <summary>
    /// The recorded picture is the screen's copy, so its black check applies: Games and screen with no game's picture, and
    /// One app while the screen is shown instead of the app (<paramref name="showScreen"/>) and its game layer gives none.
    /// </summary>
    public static bool ScreenIsPicture(CaptureMode mode, bool showScreen, bool gamePicture) =>
        !gamePicture && (mode == CaptureMode.Screen || showScreen);
}

/// <summary>
/// The names a pipeline gives its libobs sources: libobs renames a second source of one name itself and warns each time
/// ("Attempted to insert context with duplicate name": 359 lines for "Other sounds" in a user's 78 logs, one source per
/// process). The first of a name keeps it (libobs's own lines are read by it: "(source: Desktop audio)"); each later one
/// gets a number of its own here.
/// </summary>
public sealed class SourceNames
{
    readonly Dictionary<string, int> _given = new(StringComparer.Ordinal);

    public string Next(string name)
    {
        int n = _given[name] = _given.GetValueOrDefault(name) + 1;
        return n == 1 ? name : $"{name} {n}";
    }
}

/// <summary>Where a screenshot comes from (<see cref="SceneRules.ShotPick"/>).</summary>
public enum ShotFrom { Screen, Window, Game }

/// <summary>Window mode with several apps: which one is recorded now.</summary>
public static class AppTargets
{
    /// <summary>
    /// The chosen app in front (<paramref name="frontExe"/>, without ".exe"); else the one recorded now while it is open;
    /// else the first open one; with none open, the one recorded now is kept (the screen shows), the first at the start.
    /// </summary>
    public static string? Pick(IReadOnlyList<string> apps, string? frontExe, Func<string, bool> isOpen, string? current)
    {
        if (apps.Count == 0)
            return null;
        if (frontExe != null && apps.FirstOrDefault(a => string.Equals(App.WindowTarget.ExeName(a), frontExe, StringComparison.OrdinalIgnoreCase)) is { } front)
            return front;
        bool known = current != null && apps.Contains(current);
        if (known && isOpen(current!))
            return current;
        return apps.FirstOrDefault(a => a != current && isOpen(a)) ?? (known ? current : apps[0]);
    }

    /// <summary>
    /// The chosen app's picture comes from the game layer's hook, its window capture let go: a sure game windowed too
    /// (<see cref="GameDetect"/>), any app the hook may take while it fills its screen.
    /// </summary>
    public static bool HookGivesPicture(AppKind kind, bool fullscreen) => kind == AppKind.Game || (fullscreen && GameDetect.MayHook(kind));

    /// <summary>The game layer takes the chosen app: its hook gives the picture, or the window capture gives none.</summary>
    public static bool HookWindow(AppKind kind, bool open, bool fullscreen, bool windowPicture) =>
        open && GameDetect.MayHook(kind) && (HookGivesPicture(kind, fullscreen) || !windowPicture);
}

/// <summary>
/// Whether the chosen app's window gives a picture, checked once a second. The screen shows after two misses in a row
/// (a window that is just starting gets one), and hides on the first check that sees the window again.
/// </summary>
public sealed class WindowPresence
{
    int _misses;

    /// <param name="showScreen">The window is not on screen when recording starts: the screen from the first frame.</param>
    public WindowPresence(bool showScreen = false)
    {
        ShowScreen = showScreen;
        _misses = showScreen ? 2 : 0;
    }

    public bool ShowScreen { get; private set; }

    /// <summary>One check; true when <see cref="ShowScreen"/> changed.</summary>
    public bool Update(bool hasPicture)
    {
        _misses = hasPicture ? 0 : _misses + 1;
        bool show = _misses >= 2;
        if (show == ShowScreen)
            return false;
        ShowScreen = show;
        return true;
    }

    /// <summary>
    /// The Status page's notice while the screen shows: the app closed, or open with no picture (minimized, it blocks
    /// capture, it runs as admin); null while the window is recorded.
    /// </summary>
    public string? Notice(bool open) => !ShowScreen ? null : open ? "status.captureNoPicture" : "status.captureGone";
}

/// <summary>
/// Which window a game capture takes: Screen's and One app's game layer (over a capture that can be black under a
/// stretched or exclusive fullscreen game) and Games's capture. Checked once a second: a game in
/// front is targeted (hooked) once, its picture shows while it is in front, and with no picture for 8 s it is hooked
/// again (a hook that took a GL device first never gives a D3D picture), each wait twice the last up to five minutes (a
/// user's Call of Duty dropped the hook every time: 1,900 tries in four hours); a picture starts them over.
/// </summary>
public sealed class GameOverlay
{
    static readonly TimeSpan Rehook = TimeSpan.FromSeconds(8), MaxRehook = TimeSpan.FromMinutes(5);
    TimeSpan _wait = Rehook;
    DateTime _since;

    /// <summary>The window the game capture takes ("title:class:exe"), "" before any game.</summary>
    string _target = "";

    /// <summary>
    /// The same window whatever its title says ("title:class:exe"): a game that shows its frame rate in its title would
    /// otherwise be hooked again every second, and game_capture keeps its target by class and exe.
    /// </summary>
    static bool SameWindow(string a, string b) =>
        a.IndexOf(':') is var i and >= 0 && b.IndexOf(':') is var j and >= 0 && a.AsSpan(i).SequenceEqual(b.AsSpan(j));

    /// <summary>
    /// A window that comes in front of the one with a picture takes the capture only after this long there: an overlay
    /// over a game (an app clicked on a second screen, one not known as an overlay) does not take its place.
    /// </summary>
    internal static readonly TimeSpan Settle = TimeSpan.FromSeconds(3);

    /// <summary>The other window in front while the target has a picture, and since when.</summary>
    string? _next;
    DateTime _nextSince;

    /// <param name="front">The game window that fills the captured screen now, or null (none, or alt-tabbed out).</param>
    /// <param name="hasPicture">The game capture has a picture.</param>
    /// <returns>The window to (re)target now, or null to leave it; and whether the layer shows.</returns>
    public (string? Retarget, bool Show) Update(string? front, bool hasPicture, DateTime now)
    {
        if (front == null)
        {
            _next = null;
            return (null, false);
        }
        if (!SameWindow(front, _target))
        {
            if (hasPicture && _target.Length > 0)
            {
                if (_next == null || !SameWindow(front, _next))
                    (_next, _nextSince) = (front, now);
                if (now - _nextSince < Settle)
                    return (null, false);
            }
            _next = null;
            _target = front;
            _since = now;
            _wait = Rehook;
            return (front, false);
        }
        _next = null;
        if (hasPicture)
        {
            _since = now;
            _wait = Rehook;
            return (null, true);
        }
        if (now - _since < _wait)
            return (null, false);
        _since = now;
        _wait = TimeSpan.FromTicks(Math.Min(_wait.Ticks * 2, MaxRehook.Ticks));
        return (front, false);
    }
}

/// <summary>
/// Games and screen: the screen that records a game Kairos cannot hook (run as administrator, guarded by its anti-cheat, a
/// 10-bit or HDR picture under Windows HDR: <see cref="HdrVideo.LeftToScreen"/>) while it is in front on another screen
/// than the chosen one. That screen once the game has stayed there for an overlay's wait (<see cref="GameOverlay.Settle"/>),
/// the chosen one again once it has been gone as long: a click on another screen moves nothing.
/// </summary>
public sealed class OtherScreen
{
    string? _next;
    bool _pending;
    DateTime _nextSince;

    /// <summary>The screen recorded instead of the chosen one ("\\.\DISPLAY2"), or null for the chosen one.</summary>
    public string? Device { get; private set; }

    /// <param name="gameDevice">The screen of a game Kairos cannot hook in front now, when it is not the chosen one; else null.</param>
    /// <returns>Whether <see cref="Device"/> changed.</returns>
    public bool Update(string? gameDevice, DateTime now)
    {
        if (string.Equals(gameDevice, Device, StringComparison.OrdinalIgnoreCase))
        {
            _pending = false;
            return false;
        }
        if (!_pending || !string.Equals(gameDevice, _next, StringComparison.OrdinalIgnoreCase))
            (_pending, _next, _nextSince) = (true, gameDevice, now);
        if (now - _nextSince < GameOverlay.Settle)
            return false;
        (Device, _pending) = (_next, false);
        return true;
    }
}
