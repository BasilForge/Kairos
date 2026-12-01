using System.IO.Compression;
using Kairos.Engine;
using Kairos.Settings;
using Kairos.Ui;

namespace Kairos.Tests;

/// <summary>"Save a report": Windows's own records of driver resets, power and sleep, and the black box's read-outs.</summary>
public static class ReportTests
{
    static readonly DateTime From = new(2026, 11, 11, 0, 0, 0, DateTimeKind.Utc), To = new(2026, 11, 25, 0, 0, 0, DateTimeKind.Utc);

    [Test]
    public static void The_crash_query_takes_hangs()
    {
        string query = Report.CrashQuery(From, To);
        Assert.True(query.Contains("@Name='Application Hang'") && query.Contains("EventID=1002"), "Windows's record of a frozen Kairos ended: " + query);
        Assert.True(query.Contains("EventID=1000") && query.Contains("EventID=1026"), "the crashes as before");
    }

    [Test]
    public static void The_system_query_names_its_sources()
    {
        string query = Report.SystemQuery(From, To);
        foreach (string part in new[] { "@Name='Display'", "EventID=4101", "@Name='nvlddmkm'", "@Name='amdkmdag'", "@Name='amdwddmg'", "@Name='igfx'",
                     "@Name='Microsoft-Windows-Kernel-Power'", "EventID=41", "EventID=42", "EventID=107", "@Name='Microsoft-Windows-Power-Troubleshooter'",
                     "2026-11-11T00:00:00.000Z", "2026-11-25T00:00:00.000Z" })
            Assert.True(query.Contains(part, StringComparison.Ordinal), $"{part} in {query}");
    }

    [Test]
    public static void Sleep_and_wake_are_told_apart()
    {
        Assert.True(Report.SleepOrWake("Microsoft-Windows-Kernel-Power", 42) && Report.SleepOrWake("Microsoft-Windows-Kernel-Power", 107)
                    && Report.SleepOrWake("Microsoft-Windows-Power-Troubleshooter", 1), "sleep, wake and its source: at most 10, so a night's sleep never pushes out a reset");
        Assert.True(!Report.SleepOrWake("Display", 4101) && !Report.SleepOrWake("Microsoft-Windows-Kernel-Power", 41) && !Report.SleepOrWake("nvlddmkm", 153),
            "a driver reset and a power cut always kept");
    }

    [Test]
    public static void A_wake_source_device_is_tagged()
    {
        string text = Report.WakeSourceHidden("The system has returned from a low power state.\r\nWake Source: Device -Lina's Galaxy Buds Pro\r\nNext line");
        Assert.True(text.Contains("Wake Source: Device -" + ObsLog.Hidden("Lina's Galaxy Buds Pro")) && !text.Contains("Lina") && text.Contains("Next line"), text);
        Assert.Equal("Wake Source: Power Button", Report.WakeSourceHidden("Wake Source: Power Button"), "a source that is no device stays");
    }

    [Test]
    public static void The_running_box_goes_whole()
    {
        string data = TestKit.Folder(), desktop = TestKit.Folder(), logs = Directory.CreateDirectory(Path.Combine(data, "logs")).FullName;
        string boxPath = Path.Combine(logs, "box-2026-11-25 09-00-00.bin");
        using (var box = BlackBox.Open(boxPath, 64 << 10)!)
        {
            box.Write('l', "window", "[error] read out already");
            box.TakeNew();
            box.Write('l', "window", "[info] after it");
        }
        string zip = Report.Save(data, desktop, new DateTime(2026, 11, 25, 9, 30, 0), profile: @"C:\Users\Sam");
        using var archive = ZipFile.OpenRead(zip);
        string running = new StreamReader(archive.GetEntry("logs/blackbox-running.log")!.Open()).ReadToEnd();
        Assert.True(running.Contains("read out already") && running.Contains("after it"), "the whole ring, as the spec says: " + running);
    }

    [Test]
    public static void A_report_pairs_read_outs_with_logs()
    {
        string data = TestKit.Folder(), desktop = TestKit.Folder(), logs = Directory.CreateDirectory(Path.Combine(data, "logs")).FullName;
        const string profile = @"C:\Users\Sam";
        File.WriteAllText(Path.Combine(logs, "kairos-2026-11-25 03-13-50.log"), "03:13:50.000 [info] x\n");
        File.WriteAllText(Path.Combine(logs, "blackbox-2026-11-25 03-13-50.log"), "03:13:50.000 --- black box: an error ---\n");
        File.WriteAllText(Path.Combine(logs, "blackbox-2026-11-01 10-00-00.log"), "03:13:50.000 --- black box: long gone ---\n");
        using (var box = BlackBox.Open(Path.Combine(logs, "box-2026-11-25 09-00-00.bin"), 64 << 10)!)
            box.Write('l', "window", @"[info] saved to C:\Users\Sam\x.mp4");
        string zip = Report.Save(data, desktop, new DateTime(2026, 11, 25, 9, 30, 0), profile: profile);
        using var archive = ZipFile.OpenRead(zip);
        var names = archive.Entries.Select(e => e.FullName).ToList();
        Assert.True(names.Contains("logs/kairos-2026-11-25 03-13-50.log") && names.Contains("logs/blackbox-2026-11-25 03-13-50.log"), "a log and its read-out: " + string.Join(", ", names));
        Assert.True(!names.Contains("logs/blackbox-2026-11-01 10-00-00.log"), "a read-out whose log is not sent stays");
        string running = new StreamReader(archive.GetEntry("logs/blackbox-running.log")!.Open()).ReadToEnd();
        Assert.True(running.Contains(@"window [info] saved to %USERPROFILE%\x.mp4") && !running.Contains("Sam"), "the box as it is now, no one's name: " + running);
    }

    /// <summary>
    /// A user's window closed four times saving a 120 fps clip at 60 (a stack overflow, 2026-12-01), and their report held
    /// only the engine's logs: the window's own (the editor's) and what .NET said as it ended it come too.
    /// </summary>
    [Test]
    public static void A_report_takes_the_windows_logs_and_the_runtimes_last_words()
    {
        string data = TestKit.Folder(), desktop = TestKit.Folder(), logs = Directory.CreateDirectory(Path.Combine(data, "logs")).FullName;
        var at = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        void Log(string name, string text, int hour)
        {
            string path = Path.Combine(logs, name);
            File.WriteAllText(path, text);
            File.SetLastWriteTimeUtc(path, at.AddHours(hour));
        }
        for (int i = 1; i <= 7; i++)
            Log($"kairos-2026-12-01 0{i}-00-00.log", "00:00:00.000 [info] engine\n", i);
        for (int i = 1; i <= 3; i++)
            Log($"settings-2026-12-01 0{i}-30-00.log", "00:00:00.000 [info] editor: saved\n", i);
        Log("runtime-2026-12-01 08-37-00.log", "Stack overflow.\nRepeat 9000 times:\n   at Kairos.Ui.Edit.X()\n", 8);
        Log("runtime-2026-12-01 08-38-00.log", "", 8);
        string zip = Report.Save(data, desktop, new DateTime(2026, 12, 1, 9, 0, 0));
        using var archive = ZipFile.OpenRead(zip);
        var names = archive.Entries.Select(e => e.FullName).ToList();
        string all = string.Join(", ", names);
        Assert.Equal(6, names.Count(n => n.StartsWith("logs/kairos-", StringComparison.Ordinal)), "the engine's six newest: " + all);
        Assert.True(!names.Contains("logs/kairos-2026-12-01 01-00-00.log"), "not its oldest: " + all);
        Assert.True(names.Contains("logs/settings-2026-12-01 03-30-00.log") && names.Contains("logs/settings-2026-12-01 02-30-00.log")
                    && !names.Contains("logs/settings-2026-12-01 01-30-00.log"), "the window's two newest: " + all);
        Assert.True(names.Contains("logs/runtime-2026-12-01 08-37-00.log") && !names.Contains("logs/runtime-2026-12-01 08-38-00.log"),
            "what .NET said as it ended a process, an empty one left: " + all);
    }

    /// <summary>A clips folder chosen anywhere can hold a name (D:\Sara\Clips): the report's settings and status say %CLIPS%, as the logs do.</summary>
    [Test]
    public static void The_clips_folder_is_hidden_in_the_reports_settings_and_status()
    {
        string data = TestKit.Folder(), desktop = TestKit.Folder();
        File.WriteAllText(Path.Combine(data, Path.GetFileName(SettingsStore.DefaultPath)), """{"Output":{"Folder":"D:\\Sara\\Clips"}}""");
        string zip = Report.Save(data, desktop, new DateTime(2026, 11, 26, 9, 30, 0), """{"last":"D:\\Sara\\Clips\\Game\\a.mp4"}""",
            profile: @"C:\Users\Sam", clips: @"D:\Sara\Clips");
        using var archive = ZipFile.OpenRead(zip);
        foreach (string entry in new[] { Path.GetFileName(SettingsStore.DefaultPath), "status.json" })
        {
            string text = new StreamReader(archive.GetEntry(entry)!.Open()).ReadToEnd();
            Assert.True(text.Contains("%CLIPS%") && !text.Contains("Sara"), $"{entry}: no one's name: {text}");
        }
    }
}
