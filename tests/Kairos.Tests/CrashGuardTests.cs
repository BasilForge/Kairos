using Kairos.App;
using Kairos.Engine;

namespace Kairos.Tests;

/// <summary>A crash outside Kairos's own code: what is written down about it, and when Kairos starts itself again.</summary>
public static class CrashGuardTests
{
    static readonly DateTime T0 = new(2026, 11, 21, 4, 34, 47, DateTimeKind.Utc);

    [Test]
    public static void The_report_names_the_module_and_the_offset()
    {
        string report = CrashGuard.Report(0xC0000005, 0x7FF812345678, @"C:\x\obs.dll", 0x7FF812340000, "1.2.0", T0);
        Assert.True(report.Contains("0xC0000005 (access violation)"), "the exception's code, with its name when it has one");
        Assert.True(report.Contains("obs.dll+0x5678"), "where: the module and the offset inside it");
        Assert.True(report.Contains("1.2.0"), "which Kairos");
        Assert.True(report.Contains("2026-11-21 04:34:47"), "when (UTC)");
    }

    [Test]
    public static void A_crash_in_no_module_gives_its_bare_address()
    {
        string report = CrashGuard.Report(0xC000001D, 0x1, null, 0, "1.2.0", T0);
        Assert.True(report.Contains("0x0000000000000001 (in no module)"), "no module holds the address: the address itself");
        Assert.True(report.Contains("0xC000001D (illegal instruction)"), "another known code");
        Assert.True(CrashGuard.Report(0xDEADBEEF, 1, null, 0, "1.2.0", T0).Contains("0xDEADBEEF\n"), "an unknown code is left bare");
    }

    [Test]
    public static void A_version_that_ended_early_twice_is_not_restarted()
    {
        Assert.True(CrashGuard.MayRestart(0, TimeSpan.FromMinutes(5)), "a crash after minutes of running: start again");
        Assert.True(CrashGuard.MayRestart(1, TimeSpan.FromMinutes(5)), "one early end before it: still");
        Assert.True(!CrashGuard.MayRestart(2, TimeSpan.FromMinutes(5)), "two early ends in a row: no third start by itself");
        Assert.True(!CrashGuard.MayRestart(0, TimeSpan.FromSeconds(30)), "a crash right after the start is not answered with another start");
    }

    [Test]
    public static void The_user_folder_is_not_in_the_report()
    {
        string module = Path.Combine(ObsLog.Profile, "AppData", "Local", "Kairos", "current", "obs.dll");
        string report = CrashGuard.Report(0xC0000005, 0x7FF812345678, module, 0x7FF812340000, "1.2.0", T0);
        Assert.True(!report.Contains(ObsLog.Profile, StringComparison.OrdinalIgnoreCase), "no user's name in a report sent for help");
        Assert.True(report.Contains(@"%USERPROFILE%\AppData\Local\Kairos\current\obs.dll"), "the rest of the path is kept");
    }

    [Test]
    public static void Only_the_newest_dumps_are_kept()
    {
        var files = Enumerable.Range(0, 8).Select(i => ($"crash-{i}.dmp", T0.AddHours(i))).ToList();
        var gone = CrashGuard.DumpsToDelete(files, keep: 5);
        Assert.Equal("crash-0.dmp,crash-1.dmp,crash-2.dmp", string.Join(",", gone.Order()), "the oldest beyond five go");
        Assert.Equal(0, CrashGuard.DumpsToDelete(files.Take(5).ToList(), keep: 5).Count, "five or fewer: all kept");
    }
}
