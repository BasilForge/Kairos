namespace Kairos.Engine;

/// <summary>What <see cref="GameWatch"/> works with, so its steps can be run without libobs.</summary>
/// <param name="Gone">The pipeline it watches was replaced, or Kairos is leaving.</param>
/// <param name="Hooked">The game whose hook gives the recorded picture now, while it is in front; null for none.</param>
/// <param name="LitGame">The share of lit pixels in the hook's picture; null when no look could be taken.</param>
/// <param name="LitScreen">The same for the copy of the screen the game fills; null when it cannot be looked at (another screen).</param>
/// <param name="LetGo">The game's hook is left for this run: its screen records it.</param>
public sealed record GameWatchHooks(Func<bool> Gone, Func<(uint Pid, string Exe)?> Hooked, Func<Task<double?>> LitGame, Func<Task<double?>> LitScreen,
    Action<uint, string> LetGo, Func<TimeSpan, Task> Delay, Action<string> Info, Action<string> Warn);

/// <summary>
/// A hooked game's picture is looked at every ten seconds, as the screen's is (<see cref="ScreenWatch"/>): a hook that
/// hands over black frames (some games under a shader mod or an overlay, a renderer OBS's hook reads wrongly) recorded
/// black for the whole session, and nothing noticed. Black for three looks while the copy of the same screen shows a
/// picture: the hook is let go and the screen records the game. A game that is simply dark (a loading screen, a night
/// scene) is black on its screen too, and stays hooked.
/// </summary>
public static class GameWatch
{
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(10), Again = TimeSpan.FromSeconds(3), Later = TimeSpan.FromSeconds(60);

    /// <summary>The black looks in a row (half a minute) before the screen is asked.</summary>
    public const int BlackLooks = 3;

    /// <summary>
    /// The screen's copy shows a picture from this share of lit pixels, in two looks: more than a notification, a pointer
    /// or an overlay's corner over a black game (for the game's own picture black is <see cref="ScreenCheck.IsBlack(double)"/>).
    /// </summary>
    public const double ScreenShows = 0.05;

    public static async Task Run(GameWatchHooks h)
    {
        uint pid = 0;
        int black = 0;
        var told = new HashSet<uint>();
        var wait = Every;
        while (true)
        {
            await h.Delay(wait);
            if (h.Gone())
                return;
            wait = Every;
            if (h.Hooked() is not { } game)
            {
                (pid, black) = (0, 0);
                continue;
            }
            if (game.Pid != pid)
                (pid, black) = (game.Pid, 0);
            // A look that could not be taken is no black one.
            if (await h.LitGame() is not { } lit || !ScreenCheck.IsBlack(lit))
            {
                black = 0;
                continue;
            }
            if (++black < BlackLooks)
                continue;
            black = 0;
            bool screenShows = await Shows(h) && await After(h, Again) && await Shows(h);
            if (h.Gone())
                return;
            if (h.Hooked()?.Pid != game.Pid)
                continue; // left meanwhile: the screen's picture was not the game's
            if (!screenShows)
            {
                if (told.Add(game.Pid))
                    h.Info($"capture: {game.Exe}'s picture is black, and its screen shows none either (a loading screen, a dark scene): left hooked");
                wait = Later;
                continue;
            }
            // Once more, now that the screen showed a picture twice: a fade that just ended is no black hook.
            if (await h.LitGame() is { } still && ScreenCheck.IsBlack(still))
            {
                h.Warn($"capture: {game.Exe}'s hook gives a black picture while its screen shows one: the screen records it");
                h.LetGo(game.Pid, game.Exe);
                pid = 0;
            }
        }
    }

    static async Task<bool> Shows(GameWatchHooks h) => !h.Gone() && await h.LitScreen() is { } lit && lit >= ScreenShows;

    static async Task<bool> After(GameWatchHooks h, TimeSpan wait)
    {
        await h.Delay(wait);
        return !h.Gone();
    }
}
