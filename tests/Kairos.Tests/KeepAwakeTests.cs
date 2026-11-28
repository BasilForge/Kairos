using Kairos.App;

namespace Kairos.Tests;

/// <summary>A recording keeps the PC awake; Kairos's own sounds keep the recorded sound muted until the last one ends.</summary>
public static class KeepAwakeTests
{
    [Test]
    public static void A_recording_holds_and_a_pause_or_a_stop_lets_go()
    {
        Assert.True(KeepAwake.Wanted(recording: true, paused: false), "a recording that runs");
        Assert.True(!KeepAwake.Wanted(recording: true, paused: true), "paused: the PC may sleep");
        Assert.True(!KeepAwake.Wanted(recording: false, paused: false), "the replay alone never keeps the PC awake");
    }

    [Test]
    public static void Two_save_sounds_keep_the_mute_until_the_last_ends()
    {
        var holds = new MuteHolds();
        object pipeline = new(), rebuilt = new();
        holds.Begin(pipeline);
        holds.Begin(pipeline);
        Assert.True(!holds.End(pipeline), "the first sound ended: the second still plays, the mute stays");
        Assert.True(holds.End(pipeline), "the last one ended: heard again");
        Assert.True(!holds.End(pipeline), "nothing left to end");
        holds.Begin(pipeline);
        holds.Begin(rebuilt);
        Assert.True(!holds.End(pipeline), "a sound of the pipeline replaced since counts for nothing");
        Assert.True(holds.End(rebuilt), "the new one's own sound does");
    }
}
