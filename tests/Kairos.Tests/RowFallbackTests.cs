using Kairos.Engine.Audio;

namespace Kairos.Tests;

/// <summary>Separate sources: all the PC's sound in a failing row's place, without recording a muted app or emptying the mix.</summary>
public static class RowFallbackTests
{
    static FallbackRow Row(string id, bool failing = false, bool muted = false, bool offDefault = false) => new(id, failing, muted, offDefault);

    [Test]
    public static void A_failing_row_is_covered_and_the_rows_in_the_stand_in_leave_the_mix()
    {
        var plan = RowFallback.Plan([Row("game", failing: true), Row("discord"), Row("other")]);
        Assert.True(plan.Use, "the game's sound cannot be captured: all the PC's sound meanwhile");
        Assert.Equal("game", string.Join(",", plan.Covered), "in the game row's place and track");
        Assert.Equal("discord,game,other", string.Join(",", plan.LeaveMix.Order()), "every app row is in the stand-in already: none twice in the mix");
    }

    [Test]
    public static void A_muted_failing_row_needs_no_fallback()
    {
        var plan = RowFallback.Plan([Row("game"), Row("discord", failing: true, muted: true)]);
        Assert.True(!plan.Use, "nothing of a muted row is wanted: nothing stands in for it");
        Assert.Equal(0, plan.Covered.Count, "and nothing is missing");
        Assert.Equal(0, plan.LeaveMix.Count, "the game row stays in the mix as it was");
    }

    [Test]
    public static void A_muted_row_is_never_inside_the_fallback()
    {
        var plan = RowFallback.Plan([Row("game", failing: true), Row("discord", muted: true)]);
        Assert.True(!plan.Use, "all the PC's sound would hold the muted voice chat: not recorded");
        Assert.Equal("game", string.Join(",", plan.Covered), "the game row gets no stand-in (its row says it cannot be captured)");
        Assert.Equal(0, plan.LeaveMix.Count, "and no row leaves the mix");
    }

    [Test]
    public static void A_working_row_on_another_device_stays_in_the_mix()
    {
        var plan = RowFallback.Plan([Row("game", failing: true), Row("discord", offDefault: true)]);
        Assert.True(plan.Use, "the stand-in runs");
        Assert.True(!plan.LeaveMix.Contains("discord"), "the default device's sound does not hold an app playing on the chat device");
        Assert.True(plan.LeaveMix.Contains("game"), "the failing row itself is replaced");
    }

    [Test]
    public static void Two_failing_rows_share_one_fallback_on_both_tracks()
    {
        var plan = RowFallback.Plan([Row("game", failing: true), Row("discord", failing: true), Row("other")]);
        Assert.Equal("game,discord", string.Join(",", plan.Covered), "both, in the rows' order");
        Assert.True(plan.Same(RowFallback.Plan([Row("game", failing: true), Row("discord", failing: true), Row("other")])), "the same rows: the same plan");
        Assert.True(!plan.Same(RowFallback.Plan([Row("game", failing: true), Row("discord"), Row("other")])), "one works again: another plan");
    }

    [Test]
    public static void No_failing_row_no_fallback()
    {
        Assert.True(RowFallback.Plan([Row("game"), Row("discord", muted: true)]).Same(FallbackPlan.None), "every row captures its own sound");
    }

    [Test]
    public static void A_row_is_off_the_default_device_when_its_whole_tree_plays_elsewhere()
    {
        var processes = new[] { new ProcInfo(10, 1, "game"), new ProcInfo(11, 10, "game-child"), new ProcInfo(20, 1, "discord"), new ProcInfo(21, 20, "discord-voice") };
        var assignment = new Dictionary<string, uint[]> { ["game"] = [10], ["discord"] = [20], ["empty"] = [] };
        var off = RowFallback.OffDefault(assignment, processes, onDefault: new HashSet<uint> { 11 }, elsewhere: new HashSet<uint> { 21 });
        Assert.Equal("discord", string.Join(",", off), "the voice chat's child plays on the chat device only; the game's on the default one");
        off = RowFallback.OffDefault(assignment, processes, onDefault: new HashSet<uint> { 11, 20 }, elsewhere: new HashSet<uint> { 21 });
        Assert.Equal(0, off.Count, "an app on both devices is in the default device's sound");
    }
}
