using Kairos.Engine.Voice;

namespace Kairos.Tests;

/// <summary>Smart Save's line follows how close the user's own talk comes to the phrase (a tester's talk saved a screenshot every minute or two).</summary>
public static class TalkFloorTests
{
    static TalkFloor Heard(params (double Score, int Times)[] talk)
    {
        var floor = new TalkFloor();
        foreach (var (score, times) in talk)
            for (int i = 0; i < times; i++)
                floor.Add(score);
        return floor;
    }

    [Test]
    public static void Before_enough_talk_the_line_stays_under_where_talk_began_to_match()
    {
        Assert.Near(TalkFloor.StartCap, new TalkFloor().Limit(0.100), 1e-9, "a cap of 0.100: held at the start cap");
        Assert.Near(0.060, new TalkFloor().Limit(0.060), 1e-9, "a stricter sensitivity keeps its own");
    }

    [Test]
    public static void Talk_that_comes_close_lowers_the_line_below_it()
    {
        // The tester of 2026-10-23: talk at 0.09-0.14 against a 0.100 cap (80 saves in three hours), as many as are kept.
        var floor = Heard((0.092, 38), (0.10, 60), (0.11, 48), (0.12, 35), (0.13, 19));
        double line = floor.Limit(0.100);
        Assert.True(line < 0.090, $"0.09 talk no longer matches ({line:F3})");
        Assert.True(line > 0.075, $"an attempt at 0.07 still does ({line:F3})");
    }

    [Test]
    public static void Talk_far_from_the_phrase_leaves_the_sensitivity_as_it_is()
    {
        // The voice of 2026-10-12: talk at 0.114 and up.
        Assert.Near(0.094, Heard((0.114, 20), (0.13, 40), (0.15, 40)).Limit(0.094), 1e-9, "the sensitivity's own line");
    }

    [Test]
    public static void The_line_never_goes_where_the_phrase_cannot_be_said_and_starts_again_for_a_new_phrase()
    {
        var floor = Heard((0.05, 100));
        Assert.Near(TalkFloor.Lowest, floor.Limit(0.100), 1e-9, "talk as close as an attempt: the lowest line, not none");
        floor.Clear();
        Assert.Equal(0, floor.Count, "a new phrase: its talk is heard anew");
        floor.Add(double.NaN);
        Assert.Equal(0, floor.Count, "no score: nothing kept");
    }
}
