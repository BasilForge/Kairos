namespace Kairos.Tests;

/// <summary>A test that cannot run on this PC says so with Assert.Skip: one that wrote "skipped" and returned counted as passed.</summary>
public static class SkipTests
{
    [Test]
    public static void No_test_passes_by_skipping_itself()
    {
        var quiet = Directory.EnumerateFiles(Path.Combine(TestKit.Repo, "tests", "Kairos.Tests"), "*.cs")
            .Where(f => Path.GetFileName(f) != "Program.cs" // the runner's own count of the classes CI leaves out
                        && System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(f), @"Console\.WriteLine\([^;]*skipped"))
            .Select(Path.GetFileName).ToList();
        Assert.Equal("", string.Join(",", quiet), "each says SKIP through Assert.Skip");
    }
}

/// <summary>The test run itself: what it writes goes with it, and speech is told where to run (a game may be on this PC).</summary>
public static class TestRunnerTests
{
    [Test]
    public static void A_run_writes_into_its_own_folder_and_says_where_speech_runs()
    {
        string temp = Path.GetTempPath();
        Assert.True(temp.Contains($@"kairos-tests\run-{Environment.ProcessId}", StringComparison.OrdinalIgnoreCase),
            "temp files into this run's own folder, removed at its end: " + temp);
        Assert.True(Environment.GetEnvironmentVariable(Kairos.Engine.Captions.CrispNative.ProcessorSwitch) != null,
            "speech on the processor unless the run says otherwise");
    }
}
