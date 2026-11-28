using Kairos.App;

namespace Kairos.Tests;

/// <summary>The black box's stats record, every 5 s off the window thread: it goes on when that thread is stuck.</summary>
public static class StatsLineTests
{
    [Test]
    public static void The_stats_line_reads_whole()
    {
        Assert.Equal("stats: frames +150 · lagged +0 · cpu 1.2% · ram 310 MB · gpu 260/15229 MB · window tick 0.4 s",
            LogLines.Stats(150, 0, 1.24, 310, (260UL << 20, 15229UL << 20, 52UL << 20), null, TimeSpan.FromSeconds(0.4), null), "a quiet moment");
        Assert.Equal("stats: frames +0 · lagged +3 · cpu 0.0% · ram 300 MB · gpu ? · hook silent 12 s · window tick 95.0 s · step rebuild: taking the pipeline down",
            LogLines.Stats(0, 3, 0, 300, null, TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(95), "rebuild: taking the pipeline down"),
            "a stuck window thread: its tick's age and its step");
    }
}
