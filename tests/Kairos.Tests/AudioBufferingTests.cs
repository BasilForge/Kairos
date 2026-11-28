using Kairos.App;
using Kairos.Engine;

namespace Kairos.Tests;

/// <summary>libobs's sound buffering, read from its own log lines: written in the health line, mended once it grew too far.</summary>
public static class AudioBufferingTests
{
    static AudioBuffering After(params string[] lines)
    {
        var b = new AudioBuffering();
        foreach (string line in lines)
            b.Note(line);
        return b;
    }

    [Test]
    public static void The_total_is_read_from_libobs_s_line()
    {
        var b = After("adding 21 milliseconds of audio buffering, total audio buffering is now 960 milliseconds (source: Microphone)");
        Assert.Equal(960, b.Ms, "the total, not what was added");
        Assert.Equal(0, new AudioBuffering().Ms, "none until libobs says one");
        Assert.Equal(0, After("total audio buffering is now a lot").Ms, "a line that does not read changes nothing");
    }

    [Test]
    public static void Half_a_second_or_the_limit_is_mended()
    {
        Assert.True(!After("adding 42 milliseconds of audio buffering, total audio buffering is now 499 milliseconds (source: Game)").HealDue, "under half a second: left");
        Assert.True(After("adding 21 milliseconds of audio buffering, total audio buffering is now 512 milliseconds (source: Game)").HealDue, "half a second");
        var maxed = After("adding 42 milliseconds of audio buffering, total audio buffering is now 42 milliseconds (source: Game)", "Max audio buffering reached!");
        Assert.True(maxed.Maxed && maxed.HealDue, "libobs's own limit, whatever the number");
    }

    [Test]
    public static void The_health_line_says_it_only_when_there_is_some()
    {
        string none = LogLines.Health(null, null, 1.5, 300, "C:", 100);
        Assert.True(!none.Contains("sound buffer", StringComparison.Ordinal), none);
        string some = LogLines.Health(null, null, 1.5, 300, "C:", 100, soundBufferMs: 960);
        Assert.True(some.EndsWith(" · sound buffer 960 ms", StringComparison.Ordinal), some);
    }
}
