using System.Net.Http;
using Kairos.Engine.Updates;
using Kairos.Settings;

namespace Kairos.Tests;

/// <summary>When Kairos looks for an update, what it says, and when it may restart into one.</summary>
public static class UpdateRulesTests
{
    static readonly DateTime T0 = new(2026, 10, 17, 12, 0, 0, DateTimeKind.Utc);

    /// <summary>An engine whose replay never runs (turned off, or failing) looks too: five minutes after its start, at once in error.</summary>
    [Test]
    public static void The_first_check_waits_a_minute_after_the_buffer_or_five_after_the_start()
    {
        Assert.True(!UpdateRules.ShouldCheck(false, T0, T0, true, null, T0.AddHours(5)), "turned off: never");
        Assert.True(!UpdateRules.ShouldCheck(true, null, T0, false, null, T0.AddSeconds(299)), "no replay: not before five minutes");
        Assert.True(UpdateRules.ShouldCheck(true, null, T0, false, null, T0.AddSeconds(301)), "no replay: five minutes after the start");
        Assert.True(!UpdateRules.ShouldCheck(true, T0, T0, false, null, T0.AddSeconds(59)), "59 s after the buffer: not yet");
        Assert.True(UpdateRules.ShouldCheck(true, T0, T0, false, null, T0.AddSeconds(61)), "61 s after the buffer: yes");
        Assert.True(UpdateRules.ShouldCheck(true, null, T0, true, null, T0.AddSeconds(1)), "the engine in error: at once");
        foreach (var (buffer, error, why) in new (DateTime?, bool, string)[] { (T0, false, "buffer"), (null, false, "start"), (null, true, "error") })
        {
            Assert.True(!UpdateRules.ShouldCheck(true, buffer, T0, error, T0.AddHours(1), T0.AddHours(23)), $"{why}: looked 22 h ago: no");
            Assert.True(UpdateRules.ShouldCheck(true, buffer, T0, error, T0.AddHours(1), T0.AddHours(25).AddSeconds(1)), $"{why}: a day later: yes");
        }
        Assert.True(UpdateRules.ShouldCheck(true, T0, T0, false, T0.AddDays(30), T0.AddHours(2)), "a last look in the future (a clock set back): looks again");
    }

    /// <summary>The last look is kept beside the seen versions: Kairos started again (an update, a restart) looks once a day, not at each start.</summary>
    [Test]
    public static void The_last_check_is_kept_across_starts()
    {
        string seen = SeenFile();
        Directory.CreateDirectory(Path.GetDirectoryName(seen)!);
        var service = new UpdateService(new FakeUpdater(() => null), seen, localSource: false);
        Assert.Equal(null, service.LastCheck, "never looked");
        service.Check(T0.AddMinutes(3)).GetAwaiter().GetResult();
        var restarted = new UpdateService(new FakeUpdater(() => null), seen, localSource: false);
        Assert.Equal(T0.AddMinutes(3), restarted.LastCheck, "a new engine knows when the last one looked");
        Assert.True(!UpdateRules.ShouldCheck(true, null, T0.AddMinutes(10), true, restarted.LastCheck, T0.AddMinutes(20)), "and does not look again today");
        File.Delete(Path.ChangeExtension(seen, ".checked"));
    }

    /// <summary>
    /// A look that found an update (or failed) is not kept: the update lives only in memory, so a start the next day
    /// within 24 h would have had no tray item, no card and no reminder until the day after.
    /// </summary>
    [Test]
    public static void A_found_update_is_looked_for_again_at_the_next_start()
    {
        string seen = SeenFile();
        Directory.CreateDirectory(Path.GetDirectoryName(seen)!);
        string? available = null;
        new UpdateService(new FakeUpdater(() => available), seen, localSource: false).Check(T0).GetAwaiter().GetResult();
        available = "1.2.1";
        var found = new UpdateService(new FakeUpdater(() => available), seen, localSource: false);
        Assert.Equal(T0, found.LastCheck, "an up-to-date look is kept");
        found.Check(T0.AddHours(2)).GetAwaiter().GetResult();
        Assert.Equal(T0.AddHours(2), found.LastCheck, "this session waits a day as before");
        var restarted = new UpdateService(new FakeUpdater(() => available), seen, localSource: false);
        Assert.Equal(null, restarted.LastCheck, "nothing kept after the look that found one");
        Assert.True(UpdateRules.ShouldCheck(true, null, T0.AddHours(18), true, restarted.LastCheck, T0.AddHours(18).AddSeconds(1)), "the next start looks again");
        restarted.Check(T0.AddHours(18)).GetAwaiter().GetResult();
        Assert.Equal("1.2.1", restarted.Status?.Version, "and offers it again");

        new UpdateService(new FakeUpdater(() => throw new HttpRequestException("offline")), seen, localSource: false).Check(T0.AddHours(20)).GetAwaiter().GetResult();
        Assert.Equal(null, new UpdateService(new FakeUpdater(() => null), seen, localSource: false).LastCheck, "a failed look is not kept either");
        File.Delete(Path.ChangeExtension(seen, ".checked"));
    }

    [Test]
    public static void Each_version_is_announced_once()
    {
        var seen = new HashSet<string> { "1.0.1" };
        Assert.True(!UpdateRules.ShouldNotify("1.0.1", seen), "said already");
        Assert.True(UpdateRules.ShouldNotify("1.0.2", seen), "a newer one");
    }

    /// <summary>
    /// A downloaded update goes in only when nothing is lost: it never ends a recording, and never closes the settings
    /// window while it is in use (unsaved changes, the editor, sharing).
    /// </summary>
    [Test]
    public static void A_downloaded_update_waits_for_a_recording_and_a_window_in_use()
    {
        Assert.Equal(UpdateState.WaitingForRecording, UpdateRules.WhenDownloaded(recording: true, windowBusy: false), "recording");
        Assert.Equal(UpdateState.WaitingForRecording, UpdateRules.WhenDownloaded(recording: true, windowBusy: true), "recording and the window in use");
        Assert.Equal(UpdateState.WaitingForWindow, UpdateRules.WhenDownloaded(recording: false, windowBusy: true), "the window in use");
        Assert.Equal(UpdateState.Ready, UpdateRules.WhenDownloaded(recording: false, windowBusy: false), "nothing under way");
    }

    /// <summary>The window says it is in use with each status question (twice a second); a closed window stops asking.</summary>
    [Test]
    public static void A_window_is_in_use_only_while_it_keeps_saying_so()
    {
        Assert.True(UpdateRules.WindowBusy(saidBusy: true, askedAt: T0, now: T0.AddSeconds(1)), "said so a second ago");
        Assert.True(!UpdateRules.WindowBusy(saidBusy: true, askedAt: T0, now: T0.AddSeconds(3)), "no question for 3 s: closed");
        Assert.True(!UpdateRules.WindowBusy(saidBusy: false, askedAt: T0, now: T0.AddSeconds(1)), "said it is free");
    }

    [Test]
    public static void Notes_link_only_for_github()
    {
        Assert.Equal(null, UpdateRules.NotesUrl("1.0.1", localSource: true), "a local folder has no page");
        Assert.Equal("https://github.com/BasilForge/Kairos/releases/tag/v1.0.1", UpdateRules.NotesUrl("1.0.1", localSource: false), "GitHub");
    }

    [Test]
    public static void A_local_feed_is_used_only_when_its_folder_exists()
    {
        string dir = Path.Combine(Path.GetTempPath(), "kairos-tests", "feed-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, "update-source.txt");
        try
        {
            Assert.Equal(null, UpdateRules.LocalSource(file), "no file: GitHub");
            File.WriteAllText(file, Path.Combine(dir, "missing") + Environment.NewLine);
            Assert.Equal(null, UpdateRules.LocalSource(file), "a folder that is not there: GitHub");
            File.WriteAllText(file, "  " + dir + "  " + Environment.NewLine);
            Assert.Equal(dir, UpdateRules.LocalSource(file), "an existing folder (spaces and line ends trimmed)");
            Assert.Equal(dir, UpdateRules.LocalFeed(dir), "named in the settings folder: a development build (the tests') takes it");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public static void An_old_settings_file_checks_for_updates()
    {
        Assert.True(SettingsStore.Deserialize("""{"general":{}}""").General.CheckUpdates, "missing: on");
        Assert.True(!SettingsStore.Deserialize("""{"general":{"checkUpdates":false}}""").General.CheckUpdates, "turned off stays off");
    }

    sealed class FakeUpdater(Func<string?> check, bool downloadFails = false) : IUpdater
    {
        public bool Failing { get; set; } = downloadFails;
        public bool ApplyFails { get; init; }
        public string[]? AppliedWith { get; private set; }
        public Task<UpdateFound?> Check() => Task.FromResult(check() is { } v ? new UpdateFound(v, null) : null);
        public Task Download(Action<int> progress, CancellationToken ct)
        {
            if (Failing)
                throw new HttpRequestException("offline");
            progress(50);
            progress(100);
            return Task.CompletedTask;
        }
        public void ApplyAndExit(string[] restartArgs)
        {
            if (ApplyFails)
                throw new InvalidOperationException("Cannot find Update.exe to apply updates");
            AppliedWith = restartArgs;
        }
    }

    /// <summary>
    /// A new update's card shows once each start until it is answered; closed with X it never shows by itself again, after
    /// a restart too, and only General's Check now offers it again (owner, 2026-11-26).
    /// </summary>
    [Test]
    public static void An_update_closed_with_x_is_offered_again_only_by_check_now()
    {
        string seen = SeenFile();
        var updater = new FakeUpdater(() => "1.0.1");
        var service = new UpdateService(updater, seen, localSource: false);
        service.Check(T0).GetAwaiter().GetResult();
        service.Reminded();
        var restarted = new UpdateService(updater, seen, localSource: false);
        restarted.Check(T0.AddDays(1)).GetAwaiter().GetResult();
        Assert.True(restarted.RemindDue() && restarted.Status is { Dismissed: false }, "not answered: shown again at the next start");

        restarted.Dismiss();
        Assert.True(!restarted.RemindDue() && restarted.Status is { Dismissed: true, State: UpdateState.Available }, "closed: still there, not shown");
        var again = new UpdateService(updater, seen, localSource: false);
        again.Check(T0.AddDays(2)).GetAwaiter().GetResult();
        Assert.True(!again.RemindDue() && again.Status is { Dismissed: true }, "closed: not shown after a restart either");
        again.Check(T0.AddDays(2), asked: true).GetAwaiter().GetResult();
        Assert.True(again.Status is { Dismissed: false }, "Check now: offered again");
        File.Delete(seen);
    }

    static string SeenFile() => Path.Combine(Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "kairos-tests")).FullName,
        "seen-" + Guid.NewGuid().ToString("N") + ".txt");

    /// <summary>Offline, GitHub down or rate-limited: nothing is shown, and the next try is a day later.</summary>
    [Test]
    public static void A_failed_check_is_quiet_and_retried_tomorrow()
    {
        var service = new UpdateService(new FakeUpdater(() => throw new HttpRequestException("offline")), SeenFile(), localSource: false);
        service.Check(T0.AddMinutes(2)).GetAwaiter().GetResult();
        Assert.Equal(null, service.Status, "nothing to show");
        Assert.True(service.LastCheck == T0.AddMinutes(2), "the try counts");
        Assert.True(!UpdateRules.ShouldCheck(true, T0, T0, false, service.LastCheck, T0.AddHours(3)), "not again for a day");
    }

    [Test]
    public static void A_new_version_is_told_once_and_can_be_downloaded_again_after_a_failure()
    {
        string seen = SeenFile();
        var updater = new FakeUpdater(() => "1.0.1", downloadFails: true);
        var service = new UpdateService(updater, seen, localSource: false);
        service.Check(T0).GetAwaiter().GetResult();
        Assert.Equal(UpdateState.Available, service.Status!.State, "available");
        Assert.Equal("https://github.com/BasilForge/Kairos/releases/tag/v1.0.1", service.Status.NotesUrl, "its notes");
        Assert.True(service.RemindDue(), "to show (the engine waits for no game in front)");
        Assert.True(service.RemindDue(), "still, until it showed");
        service.Reminded();
        Assert.True(!service.RemindDue(), "shown: not again while Kairos runs");
        service.Check(T0.AddDays(1)).GetAwaiter().GetResult();
        Assert.True(!service.RemindDue(), "nor at the next day's look");

        service.Download().GetAwaiter().GetResult();
        Assert.Equal(UpdateState.Failed, service.Status!.State, "a failed download says so");
        updater.Failing = false;
        service.Download().GetAwaiter().GetResult();
        Assert.Equal(100, service.Status!.Percent, "works when tried again: all of it");
        Assert.True(service.Settle(recording: false, windowBusy: false), "and can go in");
        Assert.True(service.Apply(openWindow: false), "Velopack took over");
        Assert.Equal("--background", string.Join(" ", updater.AppliedWith!), "after a recording: back in the tray, no window over a game");
        File.Delete(seen);
    }

    /// <summary>
    /// When a downloaded update goes in is decided by the engine on its own thread (where recordings start and stop),
    /// never on the thread the download finished on: a recording that starts meanwhile is never ended.
    /// </summary>
    [Test]
    public static void The_engine_decides_when_a_downloaded_update_goes_in()
    {
        string seen = SeenFile();
        var service = new UpdateService(new FakeUpdater(() => "1.0.1"), seen, localSource: false);
        service.Check(T0).GetAwaiter().GetResult();
        Assert.True(!service.Settle(recording: false, windowBusy: false), "not downloaded: nothing to put in");
        service.Download().GetAwaiter().GetResult();
        Assert.Equal(UpdateState.Downloading, service.Status!.State, "downloaded, nothing decided yet");
        Assert.True(!service.Settle(recording: true, windowBusy: false), "a recording: not now");
        Assert.Equal(UpdateState.WaitingForRecording, service.Status!.State, "waits for the recording");
        Assert.True(!service.Settle(recording: false, windowBusy: true), "the window in use: not now");
        Assert.Equal(UpdateState.WaitingForWindow, service.Status!.State, "waits for the window");
        Assert.True(service.Settle(recording: false, windowBusy: false), "both done: now");
        Assert.Equal(UpdateState.Ready, service.Status!.State, "ready");
        File.Delete(seen);
    }

    /// <summary>When Velopack's updater cannot start, Kairos still leaves properly (a half-closed engine would keep its lock).</summary>
    [Test]
    public static void An_updater_that_cannot_start_never_stops_Kairos_leaving()
    {
        string seen = SeenFile();
        var service = new UpdateService(new FakeUpdater(() => "1.0.1") { ApplyFails = true }, seen, localSource: false);
        service.Check(T0).GetAwaiter().GetResult();
        service.Download().GetAwaiter().GetResult();
        Exception? thrown = null;
        try
        {
            Assert.True(!service.Apply(openWindow: true), "said it could not (Kairos keeps running)");
            Assert.Equal(UpdateState.Failed, service.Status!.State, "and the bar says the update failed");
        }
        catch (Exception e)
        {
            thrown = e;
        }
        Assert.True(thrown == null, "Apply let this through: " + thrown?.Message);
        File.Delete(seen);
    }
}
