namespace Kairos.Engine.Audio;

/// <summary>
/// "Game sound only": whose sound is the game's. It followed the game capture's target alone, so a game whose picture
/// Kairos cannot hook (one run as administrator or behind an anti-cheat, one whose hook tries ran out, a 10-bit game left
/// to the screen under Windows HDR) had its clips saved with no game sound at all. A process's sound needs no way into
/// the process, so the game in front gives its sound either way: one filling its screen, or a sure game in a window.
/// </summary>
public static class GameSound
{
    /// <summary>The process whose sound is recorded: the hooked game's, else the game followed since it was in front; 0 for none.</summary>
    public static uint Pid(uint hookTarget, uint followed) => hookTarget != 0 ? hookTarget : followed;

    /// <summary>
    /// The game followed, and whether it was taken in a window: the one filling its screen in front now; else a sure game
    /// in front in a window (<paramref name="windowed"/>), taken only when no followed game runs or the followed one was
    /// taken in a window too (alt-tab from a full-screen game to a window from a game library's folder never moves the
    /// sound); else the one followed for as long as it runs (left for the desktop, it still plays).
    /// </summary>
    /// <param name="filling">The game in front that fills its screen; 0 for none.</param>
    /// <param name="windowed">A sure game in front in a window; 0 for none.</param>
    public static (uint Pid, bool Windowed) Follow((uint Pid, bool Windowed) followed, uint filling, uint windowed, Func<uint, bool> running)
    {
        if (filling != 0)
            return (filling, false);
        bool kept = followed.Pid != 0 && running(followed.Pid);
        if (windowed != 0 && (!kept || followed.Windowed))
            return (windowed, true);
        return kept ? followed : default;
    }
}
