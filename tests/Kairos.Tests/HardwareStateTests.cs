using System.IO.Compression;
using Kairos.App;
using Kairos.Engine;
using Kairos.Settings;
using Kairos.Ui;

namespace Kairos.Tests;

/// <summary>What the engine learns about a PC's encoders, the NVIDIA driver note, the report, Automatic on the Quality page.</summary>
public static class HardwareStateTests
{
    [Test]
    public static void Failed_encoders_are_kept_until_the_hardware_changes()
    {
        string path = Path.Combine(Folder(), "hardware.json");
        var state = HardwareState.Load(path, "gtx960|560.94");
        state.Failed = ["obs_nvenc_hevc_tex"];
        state.Relieve("Game", T0, LagRelief.HalfRate);
        state.Save(path);
        var again = HardwareState.Load(path, "gtx960|560.94");
        Assert.True(again.Failed.SequenceEqual(["obs_nvenc_hevc_tex"]) && again.ReliefFor("game") == LagRelief.HalfRate, "the same PC: remembered");
        var updated = HardwareState.Load(path, "gtx960|581.57");
        Assert.True(updated.Failed.Count == 0 && updated.ReliefFor("game") == 0, "a new driver: tried again from the start");
    }

    /// <summary>
    /// REALTIME from the start: where NVIDIA's encoder froze at it (with hardware scheduling
    /// and a full graphics card memory, as Sunshine's notes say) libobs's own class is kept for the PC for a quiet week
    /// (one stop may have had another cause), or until a new driver.
    /// </summary>
    [Test]
    public static void Realtime_that_froze_the_encoder_is_left_out_for_a_week_or_until_the_driver_changes()
    {
        string path = Path.Combine(Folder(), "hardware.json");
        var state = HardwareState.Load(path, "4070ti|581.57");
        Assert.True(state.RealtimeFroze == null, "a new PC: REALTIME");
        state.RealtimeFroze = T0;
        state.Save(path);
        var kept = HardwareState.Load(path, "4070ti|581.57");
        Assert.True(kept.RealtimeFroze == T0 && !kept.RetryRealtimeIfQuiet(T0.AddDays(6)), "the same PC within a week: left out");
        Assert.True(kept.RetryRealtimeIfQuiet(T0.AddDays(7)) && kept.RealtimeFroze == null, "a week later: REALTIME again");
        Assert.True(HardwareState.Load(path, "4070ti|591.44").RealtimeFroze == null, "a new driver: REALTIME again");
    }

    static readonly DateTime T0 = new(2026, 10, 24, 20, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// The screen was kept on Windows Graphics Capture for good after one black look (a PC on 1.1.1: a copy of every
    /// one of 280 refreshes a second under Apex). The file's old field is left unread: Desktop Duplication first again.
    /// </summary>
    [Test]
    public static void A_screen_kept_on_windows_graphics_capture_is_tried_with_duplication_again()
    {
        string path = Path.Combine(Folder(), "hardware.json");
        File.WriteAllText(path, """{ "Fingerprint": "pc", "Failed": [ "obs_qsv11_v2" ], "ScreenWgc": true }""");
        var state = HardwareState.Load(path, "pc");
        Assert.True(state.Fingerprint == "pc" && state.Failed.SequenceEqual(["obs_qsv11_v2"]), "the rest of the file still read");
        state.Save(path);
        Assert.True(!File.ReadAllText(path).Contains("ScreenWgc"), "gone from the file");
    }

    /// <summary>
    /// One PC-wide step made the desktop and every game record lighter for one game that fell behind (a PC held
    /// relief 4: x264 1080p30 instead of 1440p60). Now only that game records lighter.
    /// </summary>
    [Test]
    public static void Lighter_recording_is_kept_for_the_game_that_fell_behind_only()
    {
        string path = Path.Combine(Folder(), "hardware.json");
        var state = HardwareState.Load(path, "pc");
        state.Relieve("R5Apex", T0, LagRelief.HalfRate);
        Assert.True(state.ReliefFor("r5apex") == LagRelief.HalfRate && state.ReliefFor("R5APEX") == LagRelief.HalfRate, "that game, by its exe name");
        Assert.True(state.ReliefFor("eldenring") == 0 && state.ReliefFor(null) == 0, "any other game and the desktop: as chosen");
        state.Relieve("r5apex", T0.AddMinutes(2), LagRelief.P1080);
        state.Save(path);
        var again = HardwareState.Load(path, "pc");
        Assert.True(again.ReliefFor("R5Apex") == LagRelief.P1080 && again.Games.Count == 1, "one entry a game, kept in hardware.json");
    }

    /// <summary>A relief 4, kept for the whole PC by an older Kairos, goes at the first start: as chosen again.</summary>
    [Test]
    public static void A_relief_an_older_kairos_kept_for_the_whole_pc_is_dropped()
    {
        string path = Path.Combine(Folder(), "hardware.json");
        File.WriteAllText(path, """{ "Fingerprint": "pc", "Failed": [], "AutoStep": 2, "AutoStepAt": "2026-10-01T12:00:00Z", "Relief": 4, "ReliefAt": "2026-10-02T12:00:00Z", "ReliefNumbering": 2, "AutoStepNumbering": 1 }""");
        var state = HardwareState.Load(path, "pc");
        Assert.True(state.Games.Count == 0 && state.ReliefFor("r5apex") == 0, "no game relieved");
        state.Save(path);
        string saved = File.ReadAllText(path);
        Assert.True(!saved.Contains("\"Relief\":") && !saved.Contains("\"AutoStep") && !saved.Contains("ReliefAt"), "the old fields gone from the file");
        File.WriteAllText(path, """{ "Fingerprint": "pc", "ReliefNumbering": 2, "Games": { "r5apex": { "Relief": 3 } } }""");
        Assert.Equal(0, HardwareState.Load(path, "pc").ReliefFor("r5apex"), "a step kept under other numbers: from none again");
    }

    [Test]
    public static void New_video_settings_clear_every_game_relief()
    {
        var state = new HardwareState();
        Assert.True(!state.ChoseVideo(), "nothing kept: nothing to save");
        state.Relieve("r5apex", T0, LagRelief.HalfRate);
        state.Relieve("eldenring", T0, LagRelief.LightEncoder);
        Assert.True(state.ChoseVideo() && state.Games.Count == 0, "the user's new choice: every game as chosen");
    }

    [Test]
    public static void An_outdated_nvidia_driver_asks_for_an_update_then_a_restart()
    {
        var state = new HardwareState();
        Assert.Equal("status.nvidiaDriver", state.NvidiaNote("31.0.15.6094"), "first: update it");
        Assert.Equal("status.nvidiaDriver", state.NvidiaNote("31.0.15.6094"), "still the same driver: update it");
        Assert.Equal("status.nvidiaRestart", state.NvidiaNote("32.0.15.8157"), "a new driver NVENC still calls old: restart");
        Text.Language = "en";
        Assert.True(StatusLogic.CaptureWarning(new EngineStatus(true, false, 60, 0, 0, 0, 300, 300, "obs_x264", 1920, 1080, 0, 0, @"D:\Clips", false, null,
            NvidiaNote: "status.nvidiaRestart")).Contains("restart", StringComparison.OrdinalIgnoreCase),
            "the Status page says it");
    }

    [Test]
    public static void A_report_holds_the_logs_and_settings()
    {
        string data = Folder(), desktop = Folder();
        Directory.CreateDirectory(Path.Combine(data, "logs"));
        File.WriteAllText(Path.Combine(data, "logs", "kairos-1.log"), "replay start failed");
        File.WriteAllText(Path.Combine(data, "settings.json"), "{}");
        string zip = Report.Save(data, desktop, new DateTime(2026, 10, 20, 1, 30, 0));
        using var archive = ZipFile.OpenRead(zip);
        Assert.Equal("logs/kairos-1.log,settings.json", string.Join(",", archive.Entries.Select(e => e.FullName).Order()), "the log and the settings");
        Assert.Equal("Kairos report 2026-10-20 01-30-00.zip", Path.GetFileName(zip), "named with the time");
    }

    [Test]
    public static void A_report_skips_empty_logs_and_holds_what_the_engine_said()
    {
        string data = Folder(), desktop = Folder();
        string logs = Path.Combine(data, "logs");
        Directory.CreateDirectory(logs);
        for (int i = 0; i < 8; i++)
        {
            string log = Path.Combine(logs, $"kairos-{i}.log");
            File.WriteAllText(log, "engine line");
            File.SetLastWriteTimeUtc(log, new DateTime(2026, 10, 20, 1, i, 0, DateTimeKind.Utc));
            string empty = Path.Combine(logs, $"settings-{i}.log");
            File.WriteAllText(empty, "");
            File.SetLastWriteTimeUtc(empty, new DateTime(2026, 10, 20, 2, i, 0, DateTimeKind.Utc)); // newer, but empty
        }
        string zip = Report.Save(data, desktop, new DateTime(2026, 10, 20, 1, 30, 0), "{\"engine\":{\"encoder\":\"obs_x264\"}}");
        using var archive = ZipFile.OpenRead(zip);
        var names = archive.Entries.Select(e => e.FullName).ToList();
        Assert.Equal(6, names.Count(n => n.StartsWith("logs/kairos-", StringComparison.Ordinal)), "the six newest logs that say something");
        Assert.True(!names.Any(n => n.StartsWith("logs/settings-", StringComparison.Ordinal)), "no empty log");
        using var status = new StreamReader(archive.GetEntry("status.json")!.Open());
        Assert.True(status.ReadToEnd().Contains("obs_x264"), "what the engine said");
    }

    [Test]
    public static void A_report_holds_the_log_the_running_engine_is_writing()
    {
        string data = Folder(), desktop = Folder();
        Directory.CreateDirectory(Path.Combine(data, "logs"));
        // Held open as the engine holds its log: the folder may list it as empty until it is closed.
        using (var running = new FileStream(Path.Combine(data, "logs", "kairos-now.log"), FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
        {
            running.Write("capture started"u8);
            running.Flush();
            string zip = Report.Save(data, desktop, new DateTime(2026, 10, 20, 1, 45, 0));
            using var archive = ZipFile.OpenRead(zip);
            Assert.True(archive.GetEntry("logs/kairos-now.log") is { Length: > 0 }, "the running log, with what it says so far");
        }
    }

    [Test]
    public static void The_frame_rate_says_when_it_is_too_high()
    {
        Text.Language = "en";
        var vm = new SettingsViewModel();
        vm.SeedSettings(new AppSettings());
        vm.Fps = 144;
        vm.Seed(null, new CapsDto([], [], [], [], [], "32.2.2", RefreshHz: 60));
        Assert.Equal("Your screen shows 60 frames a second: more are never seen", vm.FpsWarning, "above the screen's rate");
        vm.Fps = 60;
        Assert.Equal("", vm.FpsWarning, "at the screen's rate");
        var fresh = SettingsStore.Load(Path.Combine(Folder(), "none.json")).Video;
        Assert.True(fresh is { Auto: false, Codec: VideoCodec.H264, Quality: QualityPreset.High }, "a new install: H.264 at High, no Automatic (owner, 2026-11-26)");
    }

    [Test]
    public static void An_encoder_is_left_out_for_good_only_after_failing_in_two_runs()
    {
        string path = Path.Combine(Folder(), "hardware.json");
        var state = HardwareState.Load(path, "pc");
        var fallback = new EncoderFallback(state.Failed, state.NoBFrames);
        fallback.Failed("obs_qsv11_v2");
        Assert.Equal(0, state.Failed.Count, "a failure this run is not kept by itself");
        state.NoteFailure("obs_qsv11_v2");
        Assert.True(state.Failed.Count == 0 && state.Suspect.SequenceEqual(["obs_qsv11_v2"]), "once: only suspected");
        state.Save(path);
        var next = HardwareState.Load(path, "pc");
        Assert.True(new EncoderFallback(next.Failed, next.NoBFrames).Usable(["obs_qsv11_v2", "obs_x264"]).Contains("obs_qsv11_v2"), "the next run tries it again");
        next.NoteFailure("obs_qsv11_v2");
        Assert.True(next.Failed.SequenceEqual(["obs_qsv11_v2"]) && next.Suspect.Count == 0, "twice: left out from now on");
    }

    [Test]
    public static void An_encoder_left_out_for_good_is_tried_again_after_a_week()
    {
        var day = new DateTime(2026, 11, 21, 12, 0, 0, DateTimeKind.Utc);
        var state = new HardwareState { Suspect = ["obs_qsv11_v2"] };
        state.NoteFailure("obs_qsv11_v2", day);
        Assert.True(!state.RetryFailedIfOld(day.AddDays(6)), "not within the week");
        Assert.True(state.Failed.SequenceEqual(["obs_qsv11_v2"]), "still left out");
        Assert.True(state.RetryFailedIfOld(day.AddDays(7)), "a week later");
        Assert.True(state.Failed.Count == 0 && state.FailedAt.Count == 0 && state.Suspect.SequenceEqual(["obs_qsv11_v2"]), "suspected again: the next start tries it");
        state.NoteFailure("obs_qsv11_v2", day.AddDays(7));
        Assert.True(state.Failed.SequenceEqual(["obs_qsv11_v2"]), "one more failure: left out for another week");
    }

    [Test]
    public static void An_encoder_that_works_on_a_later_try_is_no_longer_left_out()
    {
        var state = new HardwareState { Suspect = ["obs_qsv11_v2"] };
        state.NoteFailure("obs_qsv11_v2"); // the second run it fails in: left out
        Assert.True(state.NoteWorked("obs_qsv11_v2"), "half an hour later it started: something to keep");
        Assert.True(state.Failed.Count == 0 && state.FailedAt.Count == 0 && state.Suspect.Count == 0, "the next start picks it again");
    }

    [Test]
    public static void An_old_file_without_dates_is_read()
    {
        string path = Path.Combine(Folder(), "hardware.json");
        File.WriteAllText(path, """{ "Fingerprint": "pc", "Failed": ["obs_qsv11_v2"] }""");
        var day = new DateTime(2026, 11, 21, 12, 0, 0, DateTimeKind.Utc);
        var state = HardwareState.Load(path, "pc");
        Assert.True(state.RetryFailedIfOld(day), "its failure is dated: something to keep");
        Assert.True(state.Failed.SequenceEqual(["obs_qsv11_v2"]) && state.FailedAt["obs_qsv11_v2"] == day, "counted as failed today");
        Assert.True(!state.RetryFailedIfOld(day.AddDays(6)) && state.RetryFailedIfOld(day.AddDays(7)), "and tried again a week from then");
    }

    [Test]
    public static void An_encoder_that_works_again_is_no_longer_suspected()
    {
        var state = new HardwareState();
        state.NoteFailure("obs_nvenc_hevc_tex");
        Assert.True(state.NoteWorked("obs_nvenc_hevc_tex") && state.Suspect.Count == 0, "a passing failure (a driver reset) is forgotten");
        Assert.True(!state.NoteWorked("obs_nvenc_hevc_tex"), "nothing to forget");
    }

    [Test]
    public static void A_59_hz_screen_counts_as_60()
    {
        Assert.Equal(60, Displays.NominalHz(59), "59.94 Hz, which Windows calls 59");
        Assert.Equal(120, Displays.NominalHz(119), "119.88");
        Assert.Equal(144, Displays.NominalHz(143), "143.86");
        Assert.Equal(30, Displays.NominalHz(29), "29.97");
        Assert.Equal(60, Displays.NominalHz(60), "60 as it is");
        Assert.Equal(165, Displays.NominalHz(165), "165 as it is");
        Assert.Equal(100, Displays.NominalHz(100), "100 as it is");
    }

    [Test]
    public static void A_game_eases_a_step_after_a_quiet_day_and_after_a_week_when_it_came_back()
    {
        var t0 = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
        var state = new HardwareState();
        state.Relieve("r5apex", t0, LagRelief.P1080);
        state.Relieve("eldenring", t0.AddHours(2), LagRelief.LightEncoder);
        Assert.True(!state.EaseQuiet(t0.AddHours(20)), "under a day: kept");
        Assert.True(state.EaseQuiet(t0.AddHours(25)) && state.ReliefFor("r5apex") == LagRelief.Fps60, "one stall: a day");
        Assert.Equal(LagRelief.LightEncoder, state.ReliefFor("eldenring"), "each game on its own day");
        state.Relieve("r5apex", t0.AddDays(2), LagRelief.P1080); // behind again soon after
        Assert.True(state.EaseQuiet(t0.AddDays(5)) && state.ReliefFor("r5apex") == LagRelief.P1080, "it came back: not after a day (the other eased)");
        Assert.True(state.EaseQuiet(t0.AddDays(10)) && state.ReliefFor("r5apex") == LagRelief.Fps60, "a week");
        Assert.True(state.EaseQuiet(t0.AddDays(11)) && state.ReliefFor("r5apex") == LagRelief.LightEncoder, "no stall since: a day again");
        Assert.True(state.Games.ContainsKey("eldenring") && state.ReliefFor("eldenring") == 0, "as chosen again, remembered for a week");
        Assert.True(state.EaseQuiet(t0.AddDays(12)) && !state.Games.ContainsKey("eldenring") && state.ReliefFor("r5apex") == 0, "then forgotten");
    }
}
