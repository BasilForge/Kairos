using Kairos.Engine;

namespace Kairos.Tests;

/// <summary>The game watch: a hook that gives black while its screen shows a picture is let go; a dark game stays hooked.</summary>
public static class GameWatchTests
{
    /// <summary>A hooked game whose looks say what <see cref="Game"/> and <see cref="Screen"/> say now; it ends after <see cref="Stop"/> waits.</summary>
    sealed class Fake
    {
        public (uint Pid, string Exe)? Hooked = (42, "game");
        public Func<Fake, double?> Game = _ => 0.4, Screen = _ => 0.4;
        public int Waited, GameLooks, ScreenLooks, Stop = 12;
        public readonly List<(uint Pid, string Exe)> LetGo = [];
        public readonly List<string> Log = [];
        public readonly List<TimeSpan> Waits = [];

        public void Run() => GameWatch.Run(new GameWatchHooks(
            Gone: () => Waited > Stop,
            Hooked: () => Hooked,
            LitGame: () =>
            {
                GameLooks++;
                return Task.FromResult(Game(this));
            },
            LitScreen: () =>
            {
                ScreenLooks++;
                return Task.FromResult(Screen(this));
            },
            LetGo: (pid, exe) =>
            {
                LetGo.Add((pid, exe));
                Hooked = null; // its screen records it from here
            },
            Delay: wait =>
            {
                Waits.Add(wait);
                Waited++;
                return Task.CompletedTask;
            },
            Info: line => Log.Add("info " + line),
            Warn: line => Log.Add("warn " + line))).GetAwaiter().GetResult();
    }

    [Test]
    public static void Three_black_looks_with_a_lit_screen_let_the_hook_go()
    {
        var f = new Fake { Game = _ => 0.0, Screen = _ => 0.4 };
        f.Run();
        Assert.Equal("42:game", string.Join(",", f.LetGo.Select(g => $"{g.Pid}:{g.Exe}")), "let go once, for that game");
        Assert.Equal(4, f.GameLooks, "three black looks, and one more after the screen's: still black");
        Assert.Equal(2, f.ScreenLooks, "the screen is asked twice, three seconds apart");
        Assert.True(f.Log.Contains("warn capture: game's hook gives a black picture while its screen shows one: the screen records it"), string.Join(" | ", f.Log));
    }

    [Test]
    public static void A_dark_game_on_a_dark_screen_stays_hooked()
    {
        var f = new Fake { Game = _ => 0.0, Screen = _ => 0.001, Stop = 20 };
        f.Run();
        Assert.Equal(0, f.LetGo.Count, "a loading screen: black on its screen too");
        Assert.True(f.Waits.Contains(GameWatch.Later), "and it is looked at again a minute later, not every ten seconds");
        Assert.Equal(1, f.Log.Count(l => l.StartsWith("info", StringComparison.Ordinal)), "said once for that game");
    }

    [Test]
    public static void A_notification_over_a_black_game_is_no_picture()
    {
        // A toast or a pointer lights a percent of the screen; a real picture lights far more.
        var f = new Fake { Game = _ => 0.0, Screen = _ => 0.02 };
        f.Run();
        Assert.Equal(0, f.LetGo.Count, "two percent lit is not the game's picture");
    }

    [Test]
    public static void One_lit_look_starts_the_count_again()
    {
        var f = new Fake { Stop = 5 };
        f.Game = x => x.GameLooks == 3 ? 0.4 : 0.0; // black, black, lit, black, black: never three in a row
        f.Run();
        Assert.Equal(0, f.LetGo.Count, "no three in a row before the watch ended");
        Assert.Equal(0, f.ScreenLooks, "the screen was never asked");
    }

    [Test]
    public static void A_look_that_could_not_be_taken_is_no_black()
    {
        var f = new Fake { Game = _ => null };
        f.Run();
        Assert.Equal((0, 0), (f.LetGo.Count, f.ScreenLooks), "no look, no verdict");
    }

    [Test]
    public static void A_screen_that_cannot_be_looked_at_keeps_the_hook()
    {
        var f = new Fake { Game = _ => 0.0, Screen = _ => null }; // the game is on another screen than the recorded one
        f.Run();
        Assert.Equal(0, f.LetGo.Count, "nothing to compare with: the hook is kept");
    }

    [Test]
    public static void Another_game_starts_from_zero()
    {
        var f = new Fake { Screen = _ => 0.4 };
        f.Game = x =>
        {
            if (x.GameLooks == 3)
                x.Hooked = (43, "other"); // during the third black look at the first game
            return 0.0;
        };
        f.Run();
        Assert.Equal("43", string.Join(",", f.LetGo.Select(g => g.Pid)), "the first game left before the verdict; the second gets three looks of its own");
        Assert.Equal(7, f.GameLooks, "three at the first, three at the second and one more before letting go");
    }

    [Test]
    public static void No_look_while_nothing_is_hooked()
    {
        var f = new Fake { Hooked = null };
        f.Run();
        Assert.Equal((0, 0), (f.GameLooks, f.ScreenLooks), "the watch costs nothing while no game gives the picture");
    }

    [Test]
    public static void A_game_that_shows_its_picture_again_is_kept()
    {
        var f = new Fake { Screen = _ => 0.4 };
        f.Game = x => x.GameLooks <= 3 ? 0.0 : 0.4; // black for half a minute (a cut-scene's fade), lit when looked at once more
        f.Run();
        Assert.Equal(0, f.LetGo.Count, "its picture came back before the verdict");
    }
}
