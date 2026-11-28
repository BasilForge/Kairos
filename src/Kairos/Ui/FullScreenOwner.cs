namespace Kairos.Ui;

/// <summary>Who has the window in full screen. The editor opens in a bigger window instead (<see cref="EditorWindow"/>).</summary>
public enum FullHolder { None, Player }

/// <summary>What the window does when its screens or their scale change under full screen.</summary>
public enum ScreensChanged { Nothing, Leave }

/// <summary>The window's one full-screen switch, held by the player.</summary>
public sealed class FullScreenOwner
{
    public FullHolder Holder { get; private set; }

    /// <summary>True when the window must go full now: nobody held it.</summary>
    public bool Take(FullHolder who)
    {
        bool was = Holder == FullHolder.None;
        Holder = who;
        return was;
    }

    /// <summary>True when the window must leave full now: <paramref name="who"/> held it. Anyone else's release changes nothing.</summary>
    public bool Release(FullHolder who)
    {
        if (who == FullHolder.None || who != Holder)
            return false;
        Holder = FullHolder.None;
        return true;
    }

    /// <summary>The player leaves full screen when the screens or their scale change, as before.</summary>
    public ScreensChanged OnScreensChanged() => Holder == FullHolder.Player ? ScreensChanged.Leave : ScreensChanged.Nothing;

    /// <summary>
    /// The show state (a WINDOWPLACEMENT's) that puts the window back from full screen or the editor's size. In use, as it was
    /// before. Hidden (closed while an edit saved), minimized or behind another window (a game in front), it goes back without
    /// being shown or activated, so it never comes over a game; one that was maximized is maximized again once it is next
    /// activated (<paramref name="saved"/> SW_SHOWMAXIMIZED would activate it now).
    /// </summary>
    public static (int Show, bool MaximizeLater) ShowOnLeave(int saved, bool visible, bool minimized, bool active)
    {
        if (visible && !minimized && active)
            return (saved, false);
        int show = !visible ? 0 /* SW_HIDE */ : minimized ? 7 /* SW_SHOWMINNOACTIVE */ : 4 /* SW_SHOWNOACTIVATE */;
        return (show, saved == 3 /* SW_SHOWMAXIMIZED */);
    }
}
