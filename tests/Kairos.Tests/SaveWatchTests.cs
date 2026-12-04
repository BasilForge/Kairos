using Kairos.App;
using Kairos.Engine;

namespace Kairos.Tests;

/// <summary>A save that did not happen is said (it used to fail in silence), and a nearly full disk is said now and then.</summary>
public static class SaveWatchTests
{
    static readonly DateTime T0 = new(2026, 10, 16, 20, 0, 0, DateTimeKind.Utc);
    const long GB = 1L << 30, MB = 1L << 20;

    [Test]
    public static void A_press_that_cannot_save_says_why()
    {
        var watch = new SaveWatch();
        Assert.Equal("toast.notSaved.off", watch.Requested(SaveWatch.Request.Off, T0, 0, SaveWatch.OffReason(enabled: false, paused: false, waiting: false)), "instant replay off");
        Assert.Equal("toast.notSaved.paused", SaveWatch.OffReason(enabled: true, paused: true, waiting: false), "paused");
        Assert.Equal("toast.notSaved.waiting", SaveWatch.OffReason(enabled: true, paused: false, waiting: true), "waiting for a game");
        Assert.Equal("toast.notSaved.starting", watch.Requested(SaveWatch.Request.Starting, T0, 0, null), "just started");
        Assert.Equal("toast.notSaved.busy", watch.Requested(SaveWatch.Request.Busy, T0, 0, null), "a second press while one is written: said, never taken as saved");
        Assert.Equal("toast.recordPaused", watch.Requested(SaveWatch.Request.Paused, T0, 0, null), "a replay in RAM with the recording paused: said why");
        Assert.Equal(null, watch.Requested(SaveWatch.Request.Started, T0, 0, null), "started: nothing yet");
    }

    [Test]
    public static void A_clip_that_does_not_fit_is_refused_before_it_is_written()
    {
        Assert.Equal("toast.notSaved.disk", new SaveWatch().Requested(SaveWatch.Request.NoRoom, T0, 0, null), "what the user can do: free space or another folder");
        Assert.True(SaveWatch.Fits(2 * GB, 1 * GB), "room to spare");
        Assert.True(!SaveWatch.Fits(1 * GB + 100 * MB, 1 * GB), "fits, but under the 300 MB the system and the game keep");
        Assert.True(SaveWatch.Fits(-1, 100 * GB), "free space unknown (a network folder): tried");
        // 5 min at 50 Mb/s top: 1.875 GB; the disk ring wrote 600 MB in its 300 s: 600 MB a clip.
        Assert.Equal(1_875_000_000L, SaveWatch.ClipBytes(0, 300, 300, 50_000), "in RAM: the top bitrate's size");
        Assert.Equal(600 * MB, SaveWatch.ClipBytes(600 * MB, 300, 300, 50_000), "on the disk: the ring's own rate");
        Assert.Equal(60 * MB, SaveWatch.ClipBytes(600 * MB, 300, 30, 50_000), "a quick clip: its seconds at that rate");
        Assert.Equal(1_875_000_000L, SaveWatch.ClipBytes(10 * GB, 300, 300, 50_000), "never over the top bitrate's size");
        Assert.Equal(12_500_000L, SaveWatch.ClipBytes(MB, 2, 2, 50_000), "under 5 s of ring: the top bitrate's");
    }

    [Test]
    public static void A_replay_that_could_not_start_says_so_not_off()
    {
        Assert.Equal("toast.notSaved.failed", SaveWatch.OffReason(enabled: true, paused: false, waiting: false, failed: true), "encoder busy");
        Assert.Equal("toast.notSaved.off", SaveWatch.OffReason(enabled: false, paused: false, waiting: false, failed: true), "turned off says off");
        Assert.Equal("toast.notSaved.paused", SaveWatch.OffReason(enabled: true, paused: true, waiting: false, failed: true), "paused says paused");
        Assert.Equal("toast.notSaved.waiting", SaveWatch.OffReason(enabled: true, paused: false, waiting: true, failed: true), "waiting says waiting");
    }

    [Test]
    public static void A_save_never_written_is_said_once_after_a_generous_wait()
    {
        var watch = new SaveWatch();
        long buffer = 2 * GB;
        var limit = SaveWatch.WriteLimit(buffer);
        Assert.True(limit >= TimeSpan.FromSeconds(60) && limit <= TimeSpan.FromSeconds(120), $"2 GB may take a while on a slow disk ({limit})");
        Assert.True(SaveWatch.WriteLimit(0) == TimeSpan.FromSeconds(30), "never under 30 s");
        watch.Requested(SaveWatch.Request.Started, T0, buffer, null);
        Assert.Equal(null, watch.Tick(T0 + limit - TimeSpan.FromSeconds(1)), "still writing");
        Assert.Equal("toast.notSaved.write", watch.Tick(T0 + limit + TimeSpan.FromSeconds(1)), "never finished");
        Assert.Equal(null, watch.Tick(T0 + limit + TimeSpan.FromSeconds(10)), "said once");

        watch.Requested(SaveWatch.Request.Started, T0, buffer, null);
        Assert.Equal(null, watch.Saved(500 * MB, 100 * GB), "written fine");
        Assert.Equal(null, watch.Tick(T0 + limit + TimeSpan.FromSeconds(1)), "a finished save is not reported later");
    }

    /// <summary>A PC that skipped nearly every frame wrote a clip hours after the press: said as late, never as a fresh save.</summary>
    [Test]
    public static void A_save_written_after_it_was_said_not_saved_is_late()
    {
        var watch = new SaveWatch();
        watch.Requested(SaveWatch.Request.Started, T0, 0, null);
        watch.Tick(T0 + TimeSpan.FromMinutes(5)); // gave up
        watch.Saved(500 * MB, 100 * GB); // the engine calls Saved, then TakeLate, on the same event
        Assert.Equal(T0, watch.TakeLate(), "the time the clip was asked for");
    }

    [Test]
    public static void A_save_in_time_is_not_late()
    {
        var watch = new SaveWatch();
        watch.Requested(SaveWatch.Request.Started, T0, 0, null);
        watch.Saved(500 * MB, 100 * GB);
        Assert.Equal(null, watch.TakeLate(), "written before the limit");
    }

    [Test]
    public static void Late_is_told_once()
    {
        var watch = new SaveWatch();
        watch.Requested(SaveWatch.Request.Started, T0, 0, null);
        watch.Tick(T0 + TimeSpan.FromMinutes(5));
        watch.Saved(500 * MB, 100 * GB);
        Assert.Equal(T0, watch.TakeLate(), "told");
        Assert.Equal(null, watch.TakeLate(), "not again");
    }

    [Test]
    public static void A_new_request_clears_the_old_give_up()
    {
        var watch = new SaveWatch();
        watch.Requested(SaveWatch.Request.Started, T0, 0, null);
        watch.Tick(T0 + TimeSpan.FromMinutes(5));
        watch.Requested(SaveWatch.Request.Started, T0 + TimeSpan.FromMinutes(6), 0, null);
        watch.Saved(500 * MB, 100 * GB);
        Assert.Equal(null, watch.TakeLate(), "the newer press is waited for and saved in time");
    }

    /// <summary>
    /// The disk replay always says how its save went, in Windows's background mode a game can starve: a 10-min clip on a
    /// hard disk the game loads from takes minutes. Called failed at the RAM limit, the engine let an Exit or a rebuild go
    /// while it was still written (audit, 2026-11-27).
    /// </summary>
    [Test]
    public static void A_disk_save_a_game_starves_is_still_being_written()
    {
        var watch = new SaveWatch();
        long buffer = 4500 * MB;
        watch.Requested(SaveWatch.Request.Started, T0, buffer, null, onDisk: true);
        Assert.Equal(null, watch.Tick(T0 + SaveWatch.WriteLimit(buffer) + TimeSpan.FromSeconds(1)), "past the RAM limit: not called failed");
        Assert.True(watch.Pending, "still being written: an Exit, a rebuild or an update waits for it");
        Assert.Equal("toast.notSaved.write", watch.Tick(T0 + SaveWatch.DiskWriteLimit(buffer) + TimeSpan.FromSeconds(1)), "stuck far longer: said");
        Assert.True(!watch.Pending, "and Exit no longer waits for it");
        Assert.True(SaveWatch.DiskWriteLimit(buffer) > SaveWatch.WriteLimit(buffer), "the disk's wait is the longer one");
    }

    [Test]
    public static void An_empty_file_or_a_full_disk_is_not_a_saved_clip()
    {
        var watch = new SaveWatch();
        Assert.Equal("toast.notSaved.write", watch.Saved(0, 100 * GB), "empty or missing file");
        Assert.Equal("toast.notSaved.disk", watch.Saved(300 * MB, 10 * MB), "the disk ran out while writing");
        Assert.Equal(null, watch.Saved(300 * MB, -1), "free space unknown (network folder): trusted");
    }

    [Test]
    public static void A_nearly_full_disk_is_said_at_most_every_few_hours()
    {
        var watch = new SaveWatch();
        Assert.True(!watch.ShouldWarnLowDisk(50 * GB, T0), "plenty of room");
        Assert.True(watch.ShouldWarnLowDisk(8 * GB, T0), "under 10 GB");
        Assert.True(!watch.ShouldWarnLowDisk(7 * GB, T0.AddHours(1)), "not on every save");
        Assert.True(watch.ShouldWarnLowDisk(6 * GB, T0.AddHours(7)), "again hours later");
        Assert.True(!watch.ShouldWarnLowDisk(-1, T0.AddDays(1)), "unknown: nothing said");
    }

    [Test]
    public static void Every_message_reads_in_both_languages()
    {
        foreach (string key in new[] { "toast.notSaved", "toast.notSaved.off", "toast.notSaved.paused", "toast.notSaved.waiting",
                     "toast.notSaved.starting", "toast.notSaved.write", "toast.notSaved.disk", "toast.lowDisk", "toast.lowDiskBody" })
            foreach (string language in new[] { "ar", "en" })
            {
                Text.Language = language;
                Assert.True(Text.Get(key) != key && Text.Get(key).Length > 0, $"{key} ({language})");
            }
        Text.Language = "en";
        Assert.Equal("8.2 GB left on C:", Text.Format("toast.lowDiskBody", "8.2 GB", "C:"), "low disk body");
    }
}
