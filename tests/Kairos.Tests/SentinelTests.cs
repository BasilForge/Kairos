using Kairos.App;

namespace Kairos.Tests;

/// <summary>running.txt while an engine runs: the next start knows the last one ended without a clean exit, and how often early.</summary>
public static class SentinelTests
{
    [Test]
    public static void An_unclean_end_is_seen_and_early_ends_of_one_version_counted()
    {
        Assert.Equal((false, 0), Sentinel.Read(null, "1.2.0"), "no file: the last engine left cleanly");
        Assert.Equal((true, 1), Sentinel.Read("1.2.0|0|0", "1.2.0"), "it ended before ten minutes: one early end");
        Assert.Equal((true, 2), Sentinel.Read("1.2.0|1|0", "1.2.0"), "the second in a row");
        Assert.Equal((true, 0), Sentinel.Read("1.2.0|3|1", "1.2.0"), "it ran ten minutes first: no early end");
        Assert.Equal((true, 0), Sentinel.Read("1.1.0|2|0", "1.2.0"), "another version's ends count for that one only");
        Assert.Equal((true, 0), Sentinel.Read("not a sentinel", "1.2.0"), "garbage: unclean, nothing counted");
    }

    [Test]
    public static void A_clean_exit_leaves_no_file_and_a_crash_is_seen_by_the_next_start()
    {
        string path = Path.Combine(Path.GetTempPath(), "kairos-tests", "sentinel-" + Guid.NewGuid().ToString("N"), "running.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Assert.Equal((false, 0), Sentinel.Begin(path, "1.2.0"), "a first start");
        Sentinel.End(path);
        Assert.True(!File.Exists(path), "a clean exit takes its file");
        Assert.Equal((false, 0), Sentinel.Begin(path, "1.2.0"), "so the next start finds nothing");
        Assert.Equal((true, 1), Sentinel.Begin(path, "1.2.0"), "no End (a crash): seen, an early one");
        Sentinel.Healthy(path, "1.2.0", 1);
        Assert.Equal((true, 0), Sentinel.Begin(path, "1.2.0"), "a crash after ten minutes is no early one");
        Sentinel.End(path);
    }
}
