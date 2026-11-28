using Kairos.Engine;
using Kairos.Ui;

namespace Kairos.Tests;

/// <summary>The frames chart's numbers, from the engine's running counters.</summary>
public static class FrameRateHistoryTests
{
    /// <summary>Counters with <paramref name="encoded"/> pictures given to the encoder, <paramref name="skipped"/> of them skipped, none late.</summary>
    static FrameCount At(uint encoded, uint skipped = 0, uint lagged = 0) => new(lagged, encoded, skipped, encoded);

    [Test]
    public static void A_point_each_second_from_the_counters()
    {
        var history = new FrameRateHistory();
        history.Add(At(1000, 5), 0);
        history.Add(At(1030, 5), 0.5); // not a second yet
        Assert.Equal(0, history.Rates.Count, "half a second brings no point");
        history.Add(At(1060, 5), 1);
        Assert.Equal(60.0, history.Latest, "sixty pictures in that second");
        history.Add(At(1090, 8), 2);
        Assert.Equal(30.0, history.Latest, "thirty in the next");
        Assert.Equal(3.0 / 90, history.LostShare, "lost out of what was given since the window began looking");
    }

    [Test]
    public static void A_new_engine_counts_from_zero_without_a_wild_value()
    {
        var history = new FrameRateHistory();
        history.Add(At(5000, 40), 0);
        history.Add(At(5060, 40), 1);
        history.Add(At(10), 2); // restarted
        Assert.Equal(0, history.Rates.Count, "the line starts again");
        Assert.Equal(null, history.LostShare, "and so does what it lost");
        history.Add(At(70), 3);
        Assert.Equal(60.0, history.Latest, "from its own counters");
    }

    [Test]
    public static void It_keeps_two_minutes()
    {
        var history = new FrameRateHistory();
        for (uint i = 0; i < FrameRateHistory.Points + 50; i++)
            history.Add(At(i * 60), i);
        Assert.Equal(FrameRateHistory.Points, history.Rates.Count, "the oldest go");
    }

    [Test]
    public static void Stopped_it_is_empty()
    {
        var history = new FrameRateHistory();
        history.Add(At(0), 0);
        history.Add(At(60), 1);
        history.Stop();
        Assert.Equal(0, history.Rates.Count, "nothing is being written");
        Assert.Equal(null, history.LostShare, "nothing lost either");
    }

    /// <summary>The caption says what was lost lately: a burst older than 20 s drops out, a new pipeline starts again.</summary>
    [Test]
    public static void The_lost_share_is_over_the_last_20_seconds()
    {
        var history = new FrameRateHistory();
        history.Add(At(0), 0);
        history.Add(At(60, skipped: 30), 1); // a burst at the start
        Assert.True(history.LostShare > 0.4, $"the burst shows ({history.LostShare})");
        for (uint t = 2; t <= 30; t++)
            history.Add(At(t * 60, skipped: 30), t);
        Assert.Equal(0.0, history.LostShare, "older than 20 s: gone");
        history.Add(At(30, skipped: 0, lagged: 0), 31); // a rebuilt pipeline counts from zero
        Assert.Equal(null, history.LostShare, "nothing to say yet about the new one");
        history.Add(At(90, lagged: 6), 32);
        Assert.Equal(0.1, history.LostShare, "late pictures out of those rendered, the new pipeline alone");
    }

    /// <summary>No new frames (the scene let go, nothing encoded) is idle, never 0 of 0 (C01).</summary>
    [Test]
    public static void No_new_frames_is_idle_not_a_share()
    {
        var history = new FrameRateHistory();
        history.Add(At(600), 0);
        for (uint t = 1; t <= 25; t++)
            history.Add(At(600), t);
        Assert.Equal(null, history.LostShare, "nothing written for 20 s: no share");
        Assert.Equal(0.0, history.Latest, "and the line says 0 a second");
    }
}
