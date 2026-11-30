using Kairos.Engine;
using Kairos.Settings;

namespace Kairos.Tests;

/// <summary>A game that refuses the hook gets a few helpers, one at a time, never one every 2 s.</summary>
public static class HookAttemptsTests
{
    const uint Game = 100, Other = 200;
    static readonly DateTime Start = new(2026, 11, 5, 12, 0, 0, DateTimeKind.Utc);

    static DateTime At(double seconds) => Start.AddSeconds(seconds);

    /// <summary>The engine's look once a second for a game that never takes the hook; a helper lives 4 s.</summary>
    static List<int> RefusingGame(HookAttempts tries, uint pid, int fromSecond, int seconds, int maxTries = HookAttempts.MaxTries)
    {
        var started = new List<int>();
        int helperEnds = -1;
        for (int t = fromSecond; t < fromSecond + seconds; t++)
        {
            bool helper = t < helperEnds;
            var step = tries.Update(pid, hookIn: false, helper, mayTry: true, At(t), maxTries);
            if (!step.Target)
                continue;
            Assert.True(!helper, $"a second helper beside the running one at {t} s");
            started.Add(t);
            helperEnds = t + 4;
        }
        return started;
    }

    [Test]
    public static void A_game_that_refuses_gets_three_helpers_then_none()
    {
        var tries = new HookAttempts();
        var started = RefusingGame(tries, Game, 0, 900); // the 15 minutes of the user's match: 438 helpers before
        Assert.Equal("0,15,45", string.Join(",", started), "when the helpers start");
        Assert.True(tries.GaveUpOn(Game), "left to the screen");
    }

    [Test]
    public static void Giving_up_waits_for_the_last_helper_to_have_its_chance()
    {
        var tries = new HookAttempts();
        RefusingGame(tries, Game, 0, 46);
        Assert.True(!tries.GaveUpOn(Game), "just after the last try");
        RefusingGame(tries, Game, 46, 10);
        Assert.True(tries.GaveUpOn(Game), "the last helper had its time");
    }

    [Test]
    public static void A_game_that_takes_the_hook_needs_one_helper()
    {
        var tries = new HookAttempts();
        Assert.True(tries.Update(Game, false, false, true, At(0)).Target, "the first try");
        Assert.True(!tries.Update(Game, false, true, true, At(1)).Target, "no hook yet: libobs must not start another in a second");
        // The engine looks only while the capture has no picture: the hook in, a picture comes within seconds (looks stop).
        for (int t = 2; t < 6; t++)
            Assert.True(tries.Update(Game, true, t < 4, true, At(t)).Target, $"the hook is in: libobs takes it, no helper ({t} s)");
        Assert.True(!tries.GaveUpOn(Game), "it is hooked");
    }

    /// <summary>
    /// a user's EA SPORTS FC 27 (1.2.0): the hook went in and the game stopped each capture at once, 1,665 tries in 95
    /// minutes and never a picture. After a minute of that it is left to the screen, as one Kairos cannot open.
    /// </summary>
    [Test]
    public static void A_hook_that_is_in_but_never_gives_a_picture_is_left_to_the_screen()
    {
        var tries = new HookAttempts();
        Assert.True(tries.Update(Game, false, false, true, At(0)).Target, "the first helper");
        for (int t = 2; t < 61; t++)
            Assert.True(tries.Update(Game, true, false, true, At(t)).Target, $"the hook is in, no picture yet ({t} s)");
        Assert.True(!tries.Update(Game, true, false, true, At(62)).Target, "a minute in with no picture: let go");
        Assert.True(tries.GaveUpOn(Game), "left to the screen");
    }

    [Test]
    public static void A_hooked_game_with_short_gaps_in_its_picture_is_kept()
    {
        var tries = new HookAttempts();
        // Looks come only while the capture has no picture: a few seconds now and then over ten minutes (a loading screen).
        for (int t = 0; t < 600; t += 30)
            for (int s = 0; s < 5; s++)
                Assert.True(tries.Update(Game, true, false, true, At(t + s)).Target, $"the hook is in ({t + s} s)");
        Assert.True(!tries.GaveUpOn(Game), "it gives its picture");
    }

    [Test]
    public static void A_hooked_game_left_behind_another_window_is_kept()
    {
        var tries = new HookAttempts();
        for (int t = 0; t < 600; t++)
            Assert.True(tries.Update(Game, true, false, true, At(t), inFront: false).Target, $"alt-tabbed out, no picture ({t} s)");
        Assert.True(tries.Update(Game, true, false, true, At(600)).Target, "back in front");
        Assert.True(!tries.GaveUpOn(Game), "ten minutes behind another window are not held against it");
    }

    [Test]
    public static void The_hook_coming_after_the_last_try_still_counts()
    {
        var tries = new HookAttempts();
        RefusingGame(tries, Game, 0, 47);
        Assert.True(tries.Update(Game, true, false, true, At(48)).Target, "the hook is in");
        Assert.True(!tries.GaveUpOn(Game), "not given up");
    }

    [Test]
    public static void A_stuck_helper_stops_the_tries_and_is_ended()
    {
        var tries = new HookAttempts();
        tries.Update(Game, false, false, true, At(0));
        for (int t = 1; t < 16; t++)
        {
            var step = tries.Update(Game, false, true, true, At(t));
            Assert.True(!step.Target, $"never another beside it ({t} s)");
            Assert.True(!step.EndHelper, $"it may still end by itself ({t} s)");
        }
        Assert.True(tries.Update(Game, false, true, true, At(16)).EndHelper, "15 s on: ended");
        Assert.True(tries.Update(Game, false, false, true, At(17)).Target, "gone: the next try may start");
    }

    [Test]
    public static void A_helper_that_cannot_be_ended_means_giving_up()
    {
        var tries = new HookAttempts();
        tries.Update(Game, false, false, true, At(0));
        for (int t = 1; t < 62; t++)
            Assert.True(!tries.Update(Game, false, true, true, At(t)).Target, $"never another beside it ({t} s)");
        Assert.True(tries.GaveUpOn(Game), "left to the screen");
    }

    [Test]
    public static void A_helper_left_from_before_holds_the_first_try()
    {
        var tries = new HookAttempts();
        Assert.True(!tries.Update(Game, false, true, true, At(0)).Target, "one is running");
        Assert.True(tries.Update(Game, false, false, true, At(1)).Target, "it ended");
    }

    [Test]
    public static void A_reused_process_id_starts_anew()
    {
        var tries = new HookAttempts();
        RefusingGame(tries, Game, 0, 60);
        Assert.True(tries.GaveUpOn(Game), "the old game");
        tries.Forget(Game);
        Assert.True(!tries.GaveUpOn(Game) && tries.Update(Game, false, false, true, At(60)).Target, "another game on its id: tried");
    }

    [Test]
    public static void Each_game_has_its_own_tries()
    {
        var tries = new HookAttempts();
        RefusingGame(tries, Game, 0, 60);
        Assert.True(tries.Update(Other, false, false, true, At(60)).Target, "another game is tried");
        Assert.True(!tries.GaveUpOn(Other), "and not given up on");
        Assert.True(!tries.Update(Game, false, false, true, At(120)).Target, "back to the first: no more helpers");
        Assert.True(tries.GaveUpOn(Game), "still left to the screen");
    }

    [Test]
    public static void Nothing_is_tried_while_the_game_is_not_in_front()
    {
        var tries = new HookAttempts();
        for (int t = 0; t < 60; t++)
            Assert.True(!tries.Update(Game, false, false, false, At(t)).Target, $"not in front ({t} s)");
        Assert.True(!tries.GaveUpOn(Game), "nothing was tried");
        Assert.True(tries.Update(Game, false, false, true, At(60)).Target, "in front: the first try, at once");
    }

    [Test]
    public static void A_second_look_in_the_same_moment_keeps_the_target()
    {
        var tries = new HookAttempts();
        Assert.True(tries.Update(Game, false, false, true, At(0)).Target, "the try");
        Assert.True(tries.Update(Game, false, false, true, At(0.1)).Target, "libobs has not started it yet");
        Assert.True(!tries.Update(Game, false, true, true, At(1)).Target, "the next look takes it away");
        Assert.Equal("15", string.Join(",", RefusingGame(tries, Game, 5, 15)), "that was one try: the second comes at 15 s");
    }

    [Test]
    public static void A_rebuild_keeps_the_count()
    {
        var engine = new HookAttempts(); // the engine's, one per process (not built: no libobs here)
        var first = new CapturePipeline(new AppSettings()) { HookTries = engine };
        Assert.Equal("0,15", string.Join(",", RefusingGame(first.HookTries, Game, 0, 20)), "two tries, then the settings are saved");
        var second = new CapturePipeline(new AppSettings()) { HookTries = engine };
        Assert.Equal("45", string.Join(",", RefusingGame(second.HookTries, Game, 20, 900)), "the third try only, never three new ones");
        Assert.True(second.HookTries.GaveUpOn(Game), "left to the screen");
    }

    /// <summary>The game's id given to a program started after it (Windows reuses ids): the game has closed.</summary>
    [Test]
    public static void A_game_whose_id_now_runs_another_program_has_closed()
    {
        var pipeline = new CapturePipeline(new AppSettings());
        uint self = (uint)Environment.ProcessId;
        long started = App.ProcessList.StartedAt(self)!.Value;
        Assert.True(!pipeline.ClosedForTest("Game:Class:Game.exe", self), "the game it targeted: open");
        Assert.True(pipeline.ClosedForTest("Game:Class:Game.exe", self, started - 10_000_000), "its id runs a program started since: closed");
    }

    [Test]
    public static void Another_game_on_a_known_id_starts_anew()
    {
        var tries = new HookAttempts();
        Assert.True(!tries.Seen(Game, "Sam.exe"), "a first sight: nothing to forget");
        RefusingGame(tries, Game, 0, 60);
        Assert.True(!tries.Seen(Game, "SAM.EXE"), "the same game: nothing forgotten");
        Assert.True(tries.GaveUpOn(Game), "the same game keeps its tries");
        // True: the pipeline forgets the black hook it kept for that id too (kept across rebuilds, as the tries are).
        Assert.True(tries.Seen(Game, "Alex.exe"), "another game on its id: said");
        Assert.True(!tries.GaveUpOn(Game) && tries.Update(Game, false, false, true, At(60)).Target, "another game on its id: tried");
    }

    /// <summary>An app not known as a game (<see cref="GameDetect.HookTries"/>) that refuses: one helper, then the screen.</summary>
    [Test]
    public static void An_unknown_app_gets_one_try()
    {
        var tries = new HookAttempts();
        Assert.Equal("0", string.Join(",", RefusingGame(tries, Game, 0, 120, maxTries: 1)), "one helper");
        Assert.True(tries.GaveUpOn(Game), "left to the screen");
        Assert.Equal("0,15,45", string.Join(",", RefusingGame(new HookAttempts(), Game, 0, 120, maxTries: 9)), "never more than three");
    }

    [Test]
    public static void A_first_try_that_failed_is_known_before_the_last()
    {
        var tries = new HookAttempts();
        Assert.True(!tries.Failed(Game, At(0)), "never tried");
        RefusingGame(tries, Game, 0, 7);
        Assert.True(tries.Failed(Game, At(7)), "the first helper's life passed: the Borderless look may start now");
        Assert.True(!tries.GaveUpOn(Game), "while it still has tries left");
        var fresh = new HookAttempts();
        RefusingGame(fresh, Game, 0, 3);
        Assert.True(!fresh.Failed(Game, At(3)), "its helper may still bring the hook");
    }

    [Test]
    public static void The_first_hook_waits_for_other_hooks_and_wrappers_loading_with_the_game()
    {
        Assert.Equal(TimeSpan.Zero, HookNeighbours.FirstTryAfter(otherHooks: false, wrapper: false), "nothing else loads in: at once");
        Assert.Equal(TimeSpan.FromSeconds(6), HookNeighbours.FirstTryAfter(otherHooks: true, wrapper: false), "RTSS or Discord: a few seconds");
        Assert.Equal(TimeSpan.FromSeconds(15), HookNeighbours.FirstTryAfter(otherHooks: true, wrapper: true), "a ReShade-style wrapper: later");
        string game = @"D:\Games\Sam Quest\Bin\SamQuest.exe";
        Assert.Equal("dxgi.dll", HookNeighbours.Wrapper(game, f => f == @"D:\Games\Sam Quest\Bin\dxgi.dll"), "ReShade beside the game");
        Assert.Equal("d3d9.dll", HookNeighbours.Wrapper(game, f => f.EndsWith(@"Bin\d3d9.dll", StringComparison.Ordinal)), "an older game's wrapper");
        Assert.Equal(null, HookNeighbours.Wrapper(game, f => f == @"D:\Games\Sam Quest\dxgi.dll"), "a DLL in another folder is not loaded");
        Assert.Equal(null, HookNeighbours.Wrapper(game, _ => false), "none");
    }
}
