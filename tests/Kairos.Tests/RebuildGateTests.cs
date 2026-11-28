using Kairos.App;

namespace Kairos.Tests;

/// <summary>A rebuild never ends a recording or drops a clip being written: it waits for them, then runs once.</summary>
public static class RebuildGateTests
{
    [Test]
    public static void A_rebuild_waits_for_a_recording_or_a_save_and_runs_once_after()
    {
        var gate = new RebuildGate();
        Assert.True(gate.Ask("settings saved", busy: false), "nothing running: built now");
        Assert.Equal(null, gate.Waiting, "nothing waits");

        Assert.True(!gate.Ask("settings saved", busy: true), "a recording runs: it waits");
        Assert.Equal("settings saved", gate.Waiting, "and says why");
        Assert.True(!gate.Ask("a wake from sleep", busy: true), "another while it waits");
        Assert.Equal("settings saved", gate.Waiting, "keeps the first reason");

        Assert.True(!gate.Due(busy: true), "still recording: not yet");
        Assert.True(gate.Due(busy: false), "the recording ended: built now");
        Assert.True(!gate.Due(busy: false), "once");
        Assert.Equal(null, gate.Waiting, "nothing waits after");

        Assert.True(!gate.Ask("the replay's disk failed", busy: true), "waits again");
        Assert.True(gate.Ask("settings saved", busy: false), "a build asked once nothing runs takes it");
        Assert.True(!gate.Due(busy: false), "so nothing is left to build after");
    }
}
