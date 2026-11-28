using Kairos.Engine;

namespace Kairos.Tests;

/// <summary>The black box read out into blackbox-&lt;time&gt;.log on a problem: what, when, how often and how much.</summary>
public static class BlackBoxReadOutTests
{
    static readonly DateTime RunA = new(2026, 11, 25, 3, 13, 50), RunB = new(2026, 11, 25, 9, 0, 0);

    static string ReadOutText(BoxLog log) => File.Exists(log.ReadOutPath) ? File.ReadAllText(log.ReadOutPath) : "";

    static int Count(string text, string part) => (text.Length - text.Replace(part, "").Length) / part.Length;

    [Test]
    public static void A_read_out_holds_the_lines_before_it()
    {
        using var log = new BoxLog(TestKit.Folder(), RunA, ringBytes: 64 << 10);
        log.Line('l', "window", "[info] x happened");
        log.Line('d', "t7", "libobs detail");
        log.Line('l', "t7", "[obs-error] y failed");
        Assert.True(log.ReadOut("an error", always: false), "written");
        string text = ReadOutText(log);
        Assert.True(text.Contains("--- black box: an error ---") && text.Contains("window [info] x happened")
                    && text.Contains("t7 [obs-debug] libobs detail") && text.Contains("t7 [obs-error] y failed"), text);
        Assert.Equal("blackbox-2026-11-25 03-13-50.log", Path.GetFileName(log.ReadOutPath), "named after its run");
    }

    [Test]
    public static void A_second_read_out_within_ten_minutes_does_not()
    {
        var now = RunA.ToUniversalTime();
        using var log = new BoxLog(TestKit.Folder(), RunA, ringBytes: 64 << 10, clock: () => now);
        log.Line('l', "w", "[error] one");
        Assert.True(log.ReadOut("an error", always: false), "the first");
        now = now.AddMinutes(5);
        log.Line('l', "w", "[error] two");
        Assert.True(!log.ReadOut("an error", always: false), "five minutes later: not again");
        now = now.AddMinutes(6);
        log.Line('l', "w", "[error] three");
        Assert.True(log.ReadOut("pictures stopped", always: false), "eleven minutes after the first");
        string text = ReadOutText(log);
        Assert.Equal(2, Count(text, "--- black box:"), "two read-outs");
        Assert.True(text.Contains("[error] two") && text.Contains("[error] three"), "what waited is in the second: " + text);
    }

    [Test]
    public static void Only_errors_ask_for_a_read_out()
    {
        Assert.True(ObsLog.ReadsOut("error") && ObsLog.ReadsOut("obs-error"), "errors");
        Assert.True(!ObsLog.ReadsOut("warn") && !ObsLog.ReadsOut("obs-warn") && !ObsLog.ReadsOut("info") && !ObsLog.ReadsOut("obs"),
            "never a warning (one 1.1.2 log had 44 of one harmless warning)");
    }

    [Test]
    public static void Always_read_outs_ignore_the_limit_and_hold_only_what_is_new()
    {
        var now = RunA.ToUniversalTime();
        using var log = new BoxLog(TestKit.Folder(), RunA, ringBytes: 64 << 10, clock: () => now);
        log.Line('l', "w", "[error] first");
        log.ReadOut("an error", always: false);
        now = now.AddMinutes(1);
        log.Line('s', "window", "rebuild: stopping output 'Kairos replay'");
        Assert.True(log.ReadOut("the window thread is stuck", always: true), "a minute later, always");
        string text = ReadOutText(log);
        string second = text[text.IndexOf("--- black box: the window thread is stuck ---", StringComparison.Ordinal)..];
        Assert.True(second.Contains("window [step] rebuild: stopping output 'Kairos replay'") && !second.Contains("first"), "only the new: " + second);
    }

    [Test]
    public static void The_last_runs_box_joins_its_own_file()
    {
        string folder = TestKit.Folder();
        var a = new BoxLog(folder, RunA, ringBytes: 64 << 10); // never closed: killed
        try
        {
            a.Line('l', "window", "[info] before the kill");
            using var b = new BoxLog(folder, RunB, ringBytes: 64 << 10);
            b.Line('l', "window", "[info] the new run");
            BoxLog.ReadOutPrevious(folder, b.BoxPath);
            string aText = File.ReadAllText(Path.Combine(folder, "blackbox-2026-11-25 03-13-50.log"));
            Assert.True(aText.Contains("--- black box: the last run ended without a clean exit ---") && aText.Contains("before the kill"), aText);
            Assert.True(!File.Exists(b.ReadOutPath), "the new run's own file not made");
            Assert.Equal("[info] the new run", string.Join(",", b.Box!.TakeNew().Select(r => r.Text)), "the new run's box untouched");
        }
        finally
        {
            a.Dispose();
        }
    }

    [Test]
    public static void A_read_out_file_stops_at_its_cap()
    {
        var now = RunA.ToUniversalTime();
        using var log = new BoxLog(TestKit.Folder(), RunA, ringBytes: 64 << 10, cap: 8 << 10, cutTo: 2 << 10, clock: () => now);
        string line = new('x', 200);
        for (int round = 0; File.Exists(log.ReadOutPath) is false || new FileInfo(log.ReadOutPath).Length < 8 << 10; round++)
        {
            for (int i = 0; i < 20; i++)
                log.Line('l', "w", $"[error] {round}-{i} {line}");
            log.ReadOut("an error", always: false);
            now = now.AddMinutes(11);
        }
        long full = new FileInfo(log.ReadOutPath).Length;
        log.Line('l', "w", "[error] past the cap");
        Assert.True(!log.ReadOut("an error", always: false), "past the cap: no more error read-outs");
        for (int i = 0; i < 100; i++)
            log.Line('l', "w", $"[info] stuck {i} {line}");
        Assert.True(log.ReadOut("the window thread is stuck", always: true), "an always one still");
        long added = new FileInfo(log.ReadOutPath).Length - full;
        Assert.True(added > 0 && added <= (2 << 10) + 300, $"cut to its newest part: {added} bytes");
        Assert.True(File.ReadAllText(log.ReadOutPath).Contains("stuck 99"), "the newest kept");
    }

    [Test]
    public static void The_newest_three_boxes_stay()
    {
        string folder = TestKit.Folder();
        foreach (int day in new[] { 20, 21, 22, 23, 24 })
            File.WriteAllBytes(Path.Combine(folder, $"box-2026-11-{day} 10-00-00.bin"), [0]);
        using var log = new BoxLog(folder, RunA, ringBytes: 64 << 10);
        var left = Directory.GetFiles(folder, "box-*.bin").Select(Path.GetFileName).Order().ToList();
        Assert.Equal("box-2026-11-23 10-00-00.bin,box-2026-11-24 10-00-00.bin,box-2026-11-25 03-13-50.bin", string.Join(",", left), "the two newest and its own");
    }

    [Test]
    public static void A_box_line_is_masked_before_it_is_written()
    {
        string folder = TestKit.Folder();
        using (var log = new BoxLog(folder, RunA, ringBytes: 64 << 10))
            log.Line('l', "w", $"[info] saved to {ObsLog.Profile}\\Videos\\x.mp4");
        string raw = System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(folder, "box-2026-11-25 03-13-50.bin")));
        Assert.True(!raw.Contains(ObsLog.Profile, StringComparison.OrdinalIgnoreCase) && raw.Contains("%USERPROFILE%\\Videos"), "the box file itself names no one");
    }
}
