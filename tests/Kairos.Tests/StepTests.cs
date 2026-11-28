using Kairos.App;
using Kairos.Engine;

namespace Kairos.Tests;

/// <summary>Steps: what the window thread is in the middle of, so a stuck one says where it was.</summary>
public static class StepTests
{
    [Test]
    public static void A_step_on_the_window_thread_lasts_until_it_ends()
    {
        ObsLog.WindowThreadId = Environment.CurrentManagedThreadId;
        try
        {
            using (ObsLog.Step("rebuild: taking the pipeline down"))
            {
                Assert.Equal("rebuild: taking the pipeline down", ObsLog.WindowStep?.What, "in it");
                Assert.True(DateTime.UtcNow - ObsLog.WindowStep!.Value.Since < TimeSpan.FromMinutes(1), "since when");
                using (ObsLog.Step("replay: letting an output go"))
                    Assert.Equal("replay: letting an output go", ObsLog.WindowStep?.What, "a step inside it");
                Assert.Equal("rebuild: taking the pipeline down", ObsLog.WindowStep?.What, "back to the outer one");
            }
            Assert.Equal(null, ObsLog.WindowStep?.What, "none once it ended");
        }
        finally
        {
            ObsLog.WindowThreadId = 0;
        }
    }

    [Test]
    public static void A_step_elsewhere_is_not_the_windows()
    {
        ObsLog.WindowThreadId = -1; // the window thread is another one
        using (ObsLog.Step("clip: asking the replay to save"))
            Assert.Equal(null, ObsLog.WindowStep?.What, "another thread's step");
        ObsLog.WindowThreadId = 0;
    }

    [Test]
    public static void The_stuck_line_names_the_step()
    {
        Assert.Equal("window thread stuck for 92 s at: rebuild: stopping an output (since 03:13:50)",
            LogLines.WindowStuck(TimeSpan.FromSeconds(92.4), "rebuild: stopping an output", new DateTime(2026, 11, 20, 3, 13, 50)), "with a step");
        Assert.Equal("window thread stuck for 120 s at: no step said", LogLines.WindowStuck(TimeSpan.FromSeconds(120), null, null), "outside every step");
    }
}
