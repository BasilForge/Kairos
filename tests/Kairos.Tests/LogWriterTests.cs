using Kairos.Engine;

namespace Kairos.Tests;

/// <summary>
/// The log's writer: a line is only queued by whoever says it (libobs's graphics thread never waits on the disk), one
/// low thread writes, sleeping while nothing comes; an error is written at once; old logs go after two weeks.
/// </summary>
public static class LogWriterTests
{
    static string NewFolder()
    {
        string dir = Path.Combine(Path.GetTempPath(), "kairos-tests", "log-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>The message of each line written (after "HH:mm:ss.fff [level] ").</summary>
    static string[] Messages(string text) =>
        [.. text.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries).Select(l => l[(l.IndexOf("] ", StringComparison.Ordinal) + 2)..])];

    /// <summary>Stuck on its first line until let go: a drive that stalls under the writer.</summary>
    sealed class StallingWriter : StringWriter
    {
        public readonly ManualResetEventSlim Stuck = new(), Release = new();

        public override void WriteLine(string? value)
        {
            if (!Stuck.IsSet)
            {
                Stuck.Set();
                Release.Wait(TimeSpan.FromSeconds(20));
            }
            base.WriteLine(value);
        }
    }

    [Test]
    public static void Lines_reach_the_file_in_order_off_the_callers_thread()
    {
        var file = new StallingWriter();
        var log = new LogWriter("unused", open: () => file);
        log.Add("error", "start"); // written at once: the writer is then stuck in the file
        Assert.True(file.Stuck.Wait(TimeSpan.FromSeconds(10)), "the writer took the line");
        var threads = Enumerable.Range(0, 4).Select(t => new Thread(() =>
        {
            for (int i = 0; i < 250; i++)
                log.Add("info", $"t{t} {i}");
        })).ToList();
        threads.ForEach(t => t.Start());
        Assert.True(threads.All(t => t.Join(TimeSpan.FromSeconds(10))), "every line said while the writer was stuck on the drive: no one waited on it");
        file.Release.Set();
        log.Flush();
        var lines = Messages(file.ToString());
        Assert.Equal(1001, lines.Length, "every line");
        for (int t = 0; t < 4; t++)
        {
            var own = lines.Where(l => l.StartsWith($"t{t} ", StringComparison.Ordinal)).Select(l => int.Parse(l[(l.IndexOf(' ') + 1)..])).ToList();
            Assert.True(own.SequenceEqual(Enumerable.Range(0, 250)), $"thread {t}'s lines in its own order");
        }
        log.Dispose();
    }

    [Test]
    public static void An_error_line_is_on_disk_within_moments()
    {
        string path = Path.Combine(NewFolder(), "kairos-x.log");
        var log = new LogWriter(path);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        log.Add("error", "fatal: something broke");
        while (!Read(path).Contains("fatal: something broke", StringComparison.Ordinal) && clock.Elapsed < TimeSpan.FromSeconds(3))
            Thread.Sleep(10);
        Assert.True(Read(path).Contains("[error] fatal: something broke", StringComparison.Ordinal), "in the file without a flush");
        log.Add("info", "an ordinary line");
        clock.Restart();
        while (!Read(path).Contains("an ordinary line", StringComparison.Ordinal) && clock.Elapsed < TimeSpan.FromSeconds(3))
            Thread.Sleep(10);
        Assert.True(Read(path).Contains("[info] an ordinary line", StringComparison.Ordinal), "an ordinary line follows a moment later, by itself");
        log.Dispose();
    }

    /// <summary>The file as the settings window's report reads it: shared, while the writer has it open.</summary>
    static string Read(string path)
    {
        if (!File.Exists(path))
            return "";
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        return reader.ReadToEnd();
    }

    [Test]
    public static void A_log_file_is_made_only_when_a_line_comes()
    {
        string dir = NewFolder(), quiet = Path.Combine(dir, "settings-quiet.log"), said = Path.Combine(dir, "settings-said.log");
        new LogWriter(quiet).Dispose();
        Assert.True(!File.Exists(quiet), "a window that said nothing leaves no empty log");
        var log = new LogWriter(said);
        log.Add("warn", "one line");
        log.Dispose();
        Assert.Equal("one line", Messages(File.ReadAllText(said)).Single(), "a run that said something has its file");
    }

    [Test]
    public static void A_line_repeated_is_written_once_with_its_count()
    {
        var file = new StringWriter();
        var log = new LogWriter("unused", open: () => file);
        foreach (string line in new[] { "A", "A", "A", "B", "B", "C" })
            log.Add("info", line);
        log.Add("warn", "C"); // the same words at another level: another line
        log.Add("warn", "C");
        log.Dispose(); // a count still open is written at the end too
        Assert.Equal("A | … the line above came 2 more times | B | … the line above came 1 more time | C | C | … the line above came 1 more time",
            string.Join(" | ", Messages(file.ToString())), "each repeat counted, not written");
    }

    [Test]
    public static void Past_the_cap_only_warnings_and_errors_are_written()
    {
        var file = new StringWriter();
        var log = new LogWriter("unused", sessionCap: 1024, open: () => file);
        for (int i = 0; i < 40; i++)
            log.Add("info", $"info line {i} " + new string('x', 40));
        log.Add("obs-warn", "a warning");
        log.Add("error", "an error");
        log.Add("obs", "a libobs line");
        log.Dispose();
        var lines = Messages(file.ToString());
        int cap = Array.FindIndex(lines, l => l == "log: 1 KB written this session: warnings and errors only from here");
        Assert.True(cap > 5 && cap < 40, $"one cap line once the cap is reached ({cap})");
        Assert.True(lines.Count(l => l.StartsWith("log: ", StringComparison.Ordinal)) == 1, "said once");
        Assert.Equal("a warning | an error", string.Join(" | ", lines.Skip(cap + 1)), "after it: warnings and errors only");
    }

    [Test]
    public static void Old_logs_go_after_14_days_or_past_50_MB_or_200_files()
    {
        var now = new DateTime(2026, 11, 9, 12, 0, 0, DateTimeKind.Utc);
        (string, long, DateTime) Log(string name, int mb, double daysAgo) => (name, (long)mb << 20, now.AddDays(-daysAgo));

        var aged = LogFiles.ToDelete([Log("new", 1, 0), Log("13 days", 1, 13), Log("15 days", 1, 15)], now);
        Assert.Equal("15 days", string.Join(",", aged), "two weeks kept, older goes");

        var big = LogFiles.ToDelete([Log("newest", 30, 0.1), Log("second", 30, 0.2), Log("third", 1, 0.3), Log("fourth", 1, 0.4)], now);
        Assert.Equal("third,fourth", string.Join(",", big), "once 50 MB are kept, the older ones go (the newest always stays)");

        var many = LogFiles.ToDelete(Enumerable.Range(0, 205).Select(i => Log($"log {i}", 0, i / 1000.0)), now);
        Assert.Equal("log 200,log 201,log 202,log 203,log 204", string.Join(",", many), "200 files at most: the oldest go");
    }
}
