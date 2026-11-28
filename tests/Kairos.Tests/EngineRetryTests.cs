using Kairos.App;

namespace Kairos.Tests;

/// <summary>An engine that could not start tries again, ever more slowly, never just once (and a new engine knows its tries).</summary>
public static class EngineRetryTests
{
    [Test]
    public static void Starts_are_tried_again_after_3_s_15_s_a_minute_then_every_5_minutes()
    {
        Assert.Equal("3,15,60,300,300,300", string.Join(",", Enumerable.Range(0, 6).Select(n => EngineRestart.RetryDelay(n).TotalSeconds)),
            "the waits after each failure");
    }

    [Test]
    public static void A_new_engine_carries_its_tries()
    {
        string args = EngineRestart.Arguments(123, false, 2);
        Assert.Equal("--background --after 123 --tries 2", args, "the tries go with the new engine");
        Assert.Equal(2, EngineRestart.Tries(args.Split(' ')), "read back");
        Assert.Equal("--background --after 123 --paused", EngineRestart.Arguments(123, true), "no tries: none said, the pause kept");
        string crashed = EngineRestart.Arguments(123, false, crashed: true);
        Assert.True(EngineRestart.Crashed(crashed.Split(' ')) && !EngineRestart.Crashed(args.Split(' ')), "a crash's new engine knows the old one is not waited for");
        EngineRestart.EndOld(["--after", Environment.ProcessId.ToString()]); // never this process itself, nor one that started after it
        Assert.Equal(0, EngineRestart.Tries(["--background"]), "a start with Windows");
        Assert.Equal(0, EngineRestart.Tries(["--background", "--tries"]), "no number");
        Assert.Equal(0, EngineRestart.Tries(["--tries", "-1"]), "nonsense");
    }
}
