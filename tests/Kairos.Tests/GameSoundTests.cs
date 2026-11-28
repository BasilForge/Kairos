using Kairos.Engine.Audio;

namespace Kairos.Tests;

/// <summary>"Game sound only": the game in front gives its sound whether or not its picture can be hooked.</summary>
public static class GameSoundTests
{
    [Test]
    public static void An_unhookable_game_still_gives_its_sound()
    {
        Assert.Equal(4242u, GameSound.Pid(hookTarget: 0, followed: 4242), "no hook: the game followed since it was in front");
    }

    [Test]
    public static void The_hooked_game_wins()
    {
        Assert.Equal(7u, GameSound.Pid(hookTarget: 7, followed: 4242), "the game whose picture is recorded is the one heard");
    }

    [Test]
    public static void No_game_no_sound_source()
    {
        Assert.Equal(0u, GameSound.Pid(0, 0), "nothing targeted, nothing followed: the source captures nothing");
    }

    [Test]
    public static void The_game_in_front_is_followed_until_it_closes()
    {
        var running = new HashSet<uint> { 4242 };
        Assert.Equal((4242u, false), GameSound.Follow(default, 4242, 0, running.Contains), "a game comes in front");
        Assert.Equal((4242u, false), GameSound.Follow((4242, false), 0, 0, running.Contains), "left for the desktop: it still plays");
        Assert.Equal((9u, false), GameSound.Follow((4242, false), 9, 0, running.Contains), "another game in front takes over");
        running.Clear();
        Assert.Equal((0u, false), GameSound.Follow((4242, false), 0, 0, running.Contains), "closed: nothing followed");
    }

    /// <summary>A game played in a window had no sound at all with "Only the app or game sound": only one filling its screen was followed.</summary>
    [Test]
    public static void A_windowed_game_is_followed_when_no_followed_game_runs()
    {
        var running = new HashSet<uint> { 30 };
        Assert.Equal((30u, true), GameSound.Follow(default, 0, 30, running.Contains), "nothing followed: the game in a window");
        Assert.Equal((30u, true), GameSound.Follow((4242, false), 0, 30, running.Contains), "the game followed has closed: the one in a window");
        Assert.Equal((30u, true), GameSound.Follow((30, true), 0, 0, running.Contains), "left for another window: it still plays");
    }

    /// <summary>Alt-tab from a full-screen game to a window from a game library's folder (a tool, another small game) never moves the sound.</summary>
    [Test]
    public static void A_full_screen_game_keeps_the_sound_from_a_windowed_one()
    {
        var running = new HashSet<uint> { 21, 30 };
        Assert.Equal((21u, false), GameSound.Follow((21, false), 0, 30, running.Contains), "the full-screen game still runs: it stays");
    }

    [Test]
    public static void A_windowed_game_takes_the_sound_from_another_windowed_one()
    {
        var running = new HashSet<uint> { 30, 31 };
        Assert.Equal((31u, true), GameSound.Follow((30, true), 0, 31, running.Contains), "the window in front now is the game played");
    }

    [Test]
    public static void A_game_filling_its_screen_always_takes_the_sound()
    {
        var running = new HashSet<uint> { 21, 30 };
        Assert.Equal((21u, false), GameSound.Follow((30, true), 21, 0, running.Contains), "from a windowed game");
        Assert.Equal((21u, false), GameSound.Follow((30, true), 21, 30, running.Contains), "and before a windowed one in the same look");
    }
}
