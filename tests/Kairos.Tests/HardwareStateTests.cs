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
        Assert.True(state.ReliefFor("eldenring") == 0 && state.ReliefFor(null) == 0 && state.ReliefFor(LagRelief.Desktop) == 0, "any other game and the desktop: as chosen");
        state.Relieve("r5apex", T0.AddMinutes(2), LagRelief.P1080);
        state.Save(path);
        var again = HardwareState.Load(path, "pc");
        Assert.True(again.ReliefFor("R5Apex") == LagRelief.P1080 && again.Games.Count == 1, "one entry a game, kept in hardware.json");
    }

    /// <summary>
    /// A user at 1440p120 lost nearly every frame for hours with no game in front, and nothing got lighter: the desktop
    /// now has its own step, kept and eased as a game's.
    /// </summary>
    [Test]
    public static void The_desktop_keeps_its_own_step()
    {
        string path = Path.Combine(Folder(), "hardware.json");
        var state = HardwareState.Load(path, "pc");
        state.Relieve(LagRelief.Desktop, T0, LagRelief.Fps60);
        state.Save(path);
        var again = HardwareState.Load(path, "pc");
        Assert.Equal(LagRelief.Fps60, again.ReliefFor(LagRelief.Desktop), "kept in hardware.json");
        Assert.True(again.EaseQuiet(T0.AddHours(25)) && again.ReliefFor(LagRelief.Desktop) == LagRelief.LightEncoder, "eased after a quiet day, as a game's");
        Assert.True(again.ChoseVideo() && again.ReliefFor(LagRelief.Desktop) == 0, "the user's new choice: as chosen");
    }

    /// <summary>The desktop's step is its own: a game keeps its own (none here), even one whose exe is named desktop.</summary>
    [Test]
    public static void A_game_in_front_uses_its_own_step_not_the_desktops()
    {
        var state = new HardwareState();
        state.Relieve(LagRelief.Desktop, T0, LagRelief.P1080);
        Assert.True(state.ReliefFor("r5apex") == 0, "a game without a step of its own: as chosen");
        Assert.True(state.ReliefFor("desktop") == 0 && state.ReliefFor("Desktop") == 0, "desktop.exe is a game like any other");
        state.Relieve("desktop", T0, LagRelief.LightEncoder);
        Assert.True(state.ReliefFor(LagRelief.Desktop) == LagRelief.P1080 && state.Games.Count == 2, "and its step leaves the desktop's as it is");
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
        Assert.Equal("status.nvidiaDriver", state.NvidiaNote(true, "31.0.15.6094", T0), "first: update it");
        Assert.Equal("status.nvidiaDriver", state.NvidiaNote(true, "31.0.15.6094", T0), "still the same driver: update it");
        Assert.Equal("status.nvidiaRestart", state.NvidiaNote(true, "32.0.15.8157", T0), "a new driver NVENC still calls old: restart");
        Text.Language = "en";
        Assert.True(StatusLogic.CaptureWarning(new EngineStatus(true, false, 60, 0, 0, 0, 300, 300, "obs_x264", 1920, 1080, 0, 0, @"D:\Clips", false, null,
            NvidiaNote: "status.nvidiaRestart")).Contains("restart", StringComparison.OrdinalIgnoreCase),
            "the Status page says it");
    }

    /// <summary>
    /// "Restart the PC" stuck for good: a card whose newest driver is still too old for NVENC (a GTX 700) heard it at every
    /// start. Still too old after a restart, the new driver is itself: "update it" again.
    /// </summary>
    [Test]
    public static void A_driver_still_outdated_after_the_restart_asks_for_an_update_again()
    {
        string path = Path.Combine(Folder(), "hardware.json");
        var boot1 = T0;
        var state = HardwareState.Load(path, "gtx780|425.31");
        Assert.Equal("status.nvidiaDriver", state.NvidiaNote(true, "26.21.14.3136", boot1), "outdated: update it");
        state.Save(path);
        state = HardwareState.Load(path, "gtx780|474.44"); // updated: a new fingerprint keeps the note's memory
        Assert.Equal("status.nvidiaRestart", state.NvidiaNote(true, "30.0.14.7444", boot1), "a new driver, not restarted: restart");
        state.Save(path);
        state = HardwareState.Load(path, "gtx780|474.44");
        Assert.Equal("status.nvidiaRestart", state.NvidiaNote(true, "30.0.14.7444", boot1.AddSeconds(70)), "Kairos started again, the same boot (the clock drifts): restart");
        Assert.Equal("status.nvidiaDriver", state.NvidiaNote(true, "30.0.14.7444", boot1.AddHours(5)), "restarted and still outdated: this driver is too old, update it");
        Assert.True(state.NvidiaOutdatedDriver == "30.0.14.7444" && state.NvidiaRestartBoot == null, "this driver is the outdated one now");
        Assert.Equal("status.nvidiaDriver", state.NvidiaNote(true, "30.0.14.7444", boot1.AddDays(1)), "every later boot: update it, never restart");
        Assert.Equal("status.nvidiaRestart", state.NvidiaNote(true, "31.0.15.5222", boot1.AddDays(1)), "a newer driver again: restart");
        Assert.True(HardwareState.SameBoot(T0, T0.AddSeconds(-119)) && !HardwareState.SameBoot(T0, T0.AddMinutes(2)), "one boot within 2 minutes");
    }

    /// <summary>
    /// NVENC called driver A old; the player updated it while Kairos was not running, and NVENC worked for months. A later
    /// Kairos that needs a newer driver than B said "restart the PC" at its first start, which was false.
    /// </summary>
    [Test]
    public static void A_driver_nvenc_loaded_with_forgets_the_outdated_one()
    {
        var state = new HardwareState();
        Assert.Equal("status.nvidiaDriver", state.NvidiaNote(true, "31.0.15.6094", T0), "outdated: update it");
        Assert.True(state.NvidiaNote(false, "32.0.15.8157", T0.AddDays(1)) == null && state.NvidiaOutdatedDriver == null && state.NvidiaRestartBoot == null,
            "updated and NVENC loads: no note, and the old driver forgotten (EngineApp saves the change)");
        Assert.Equal("status.nvidiaDriver", state.NvidiaNote(true, "32.0.15.8157", T0.AddDays(90)), "a later Kairos needs a newer driver: update it, not restart");
    }

    /// <summary>
    /// The card's note says reinstalling its driver usually fixes it, but a reinstall at the same version changes no
    /// version: the encoders left out waited up to a week. Each Windows start tries them once.
    /// </summary>
    [Test]
    public static void A_new_windows_boot_tries_the_failed_encoders_again()
    {
        var boot = T0;
        var state = new HardwareState { Suspect = ["h264_texture_amf"] };
        Assert.True(!state.RetryFailedIfNewBoot(boot) && state.Boot == boot, "first seen (an older file): kept, nothing left out to try");
        state.NoteFailure("h264_texture_amf", boot);
        Assert.True(!state.RetryFailedIfNewBoot(boot.AddSeconds(90)) && state.Failed.SequenceEqual(["h264_texture_amf"]), "the same boot: still left out");
        Assert.True(state.RetryFailedIfNewBoot(boot.AddHours(3)), "Windows started again: tried again");
        Assert.True(state.Failed.Count == 0 && state.FailedAt.Count == 0 && state.Suspect.SequenceEqual(["h264_texture_amf"]) && state.Boot == boot.AddHours(3),
            "suspected: this start tries it");
        state.NoteFailure("h264_texture_amf", boot.AddHours(3));
        Assert.True(state.Failed.SequenceEqual(["h264_texture_amf"]), "one more failure: left out again");
        Assert.True(!state.RetryFailedIfNewBoot(boot.AddHours(3)), "and not again in this boot");
        var older = new HardwareState { Failed = ["h264_texture_amf"] };
        Assert.True(older.RetryFailedIfNewBoot(boot) && older.Failed.Count == 0, "an older Kairos's file (no boot kept): tried once");
        var hdr = new HardwareState { Boot = boot, NoHdr = ["obs_nvenc_hevc_tex"] };
        Assert.True(!hdr.RetryFailedIfNewBoot(boot.AddSeconds(30)) && hdr.NoHdr.Count == 1, "an HDR start that failed: SDR for this boot");
        Assert.True(hdr.RetryFailedIfNewBoot(boot.AddHours(3)) && hdr.NoHdr.Count == 0, "Windows started again: HDR tried again (a full card passes)");
    }

    [Test]
    public static void A_card_that_could_not_start_is_named_and_explained_on_the_Status_page()
    {
        Text.Language = "en";
        var cpu = EncoderCatalog.ById(EncoderCatalog.X264);
        Assert.True(EncoderCatalog.CardFailed(cpu, ["h264_texture_amf", "h264_fallback_amf"], reliefOnCpu: false), "the CPU after AMD's encoders failed");
        Assert.True(!EncoderCatalog.CardFailed(cpu, [], reliefOnCpu: false), "the CPU with nothing failed: a card without an encoder");
        Assert.True(!EncoderCatalog.CardFailed(cpu, ["h265_texture_amf"], reliefOnCpu: true),
            "lag relief chose the CPU: the card works, though its HEVC encoder is left out");
        Assert.True(!EncoderCatalog.CardFailed(EncoderCatalog.ById("h264_texture_amf"), ["h265_texture_amf"], reliefOnCpu: false), "the card records");
        var engine = new EngineStatus(true, false, 30, 0, 0, 0, 300, 300, EncoderCatalog.X264, 1920, 1080, 0, 0, @"D:\Clips", false, null,
            CardFailed: true);
        Assert.Equal(Text.Get("status.cardFailed"), StatusLogic.CaptureWarning(engine with { EncoderFallback = "AV1" }),
            "said before the format's note: why the CPU records, and the fix");
        Assert.Equal("CPU", StatusLogic.EncoderName(engine), "the badge: the CPU");
        var amd = engine with { Encoder = "h264_texture_amf", EncoderGpu = "AMD Radeon RX 6750 XT", CardFailed = false };
        Assert.Equal("AMD Radeon RX 6750 XT", StatusLogic.EncoderName(amd), "the badge: the card by its name");
        Assert.Equal("", StatusLogic.CaptureWarning(amd), "nothing to say while the card records");
        Assert.Equal("Intel Arc A770 Graphics", StatusLogic.EncoderName(amd with { Encoder = "obs_qsv11_v2", EncoderGpu = "Intel(R) Arc(TM) A770 Graphics" }),
            "without (R) and (TM)");
        Assert.Equal("NVIDIA NVENC", StatusLogic.EncoderName(amd with { Encoder = "obs_nvenc_av1_tex", EncoderGpu = null }), "no card name: the encoder's");
    }

    /// <summary>
    /// The badge named libobs's card for any encoder: a screen on the motherboard's Intel chip with NVENC encoding on the
    /// RTX read "Intel UHD Graphics 770". libobs's card only when it is the encoder's maker's.
    /// </summary>
    [Test]
    public static void The_badge_names_libobs_card_only_when_it_is_the_encoders()
    {
        Assert.True(Gpus.EncoderCard(EncoderVendor.Nvidia, "Intel(R) UHD Graphics 770") == null, "NVENC while libobs draws on the Intel chip: the encoder's name");
        Assert.Equal("NVIDIA GeForce RTX 4070", Gpus.EncoderCard(EncoderVendor.Nvidia, "NVIDIA GeForce RTX 4070"), "NVENC on libobs's card");
        Assert.Equal("AMD Radeon RX 6750 XT", Gpus.EncoderCard(EncoderVendor.Amd, "AMD Radeon RX 6750 XT"), "AMD");
        Assert.Equal("Radeon RX 580 Series", Gpus.EncoderCard(EncoderVendor.Amd, "Radeon RX 580 Series"), "AMD by Radeon alone");
        Assert.Equal("Intel(R) Arc(TM) A770 Graphics", Gpus.EncoderCard(EncoderVendor.Intel, "Intel(R) Arc(TM) A770 Graphics"), "Intel");
        Assert.True(Gpus.EncoderCard(EncoderVendor.Intel, "NVIDIA GeForce RTX 4070") == null, "Quick Sync while libobs draws on the RTX");
        Assert.True(Gpus.EncoderCard(EncoderVendor.Software, "NVIDIA GeForce RTX 4070") == null && Gpus.EncoderCard(null, "NVIDIA GeForce RTX 4070") == null
                    && Gpus.EncoderCard(EncoderVendor.Nvidia, null) == null, "the CPU, no encoder, no card known: none");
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

    /// <summary>
    /// Before libobs starts (the boot's wait, an update check first) the engine sends no encoders: the Quality page said
    /// "your graphics card can't record" on any card and ticked H.264 over the chosen format until it was reopened.
    /// </summary>
    [Test]
    public static void The_quality_page_says_nothing_of_the_card_before_its_encoders_are_known()
    {
        Text.Language = "en";
        var s = new AppSettings();
        s.Video.Codec = VideoCodec.Hevc;
        s.Normalize();
        var vm = new SettingsViewModel();
        vm.SeedSettings(s);
        vm.Seed(null, new CapsDto([], [], [], [], [], "32.2.2"));
        Assert.True(!vm.CpuOnly, "no encoders yet: not known, nothing said");
        Assert.Equal(VideoCodec.Hevc, vm.Codec, "the saved choice ticked");
        Assert.True(vm.Av1Available && vm.HevcAvailable && vm.H264Available, "nothing greyed out");
        Assert.True(SettingsViewModel.AskCapsAgain(encodersKnown: false, cameOnline: true, TimeSpan.Zero), "the engine came back: asked at once");
        Assert.True(!SettingsViewModel.AskCapsAgain(false, false, TimeSpan.FromSeconds(1)) && SettingsViewModel.AskCapsAgain(false, false, TimeSpan.FromSeconds(5)),
            "while it answers with none: every few seconds, no sooner");
        Assert.True(!SettingsViewModel.AskCapsAgain(true, true, TimeSpan.FromHours(1)), "known: not asked again");
        vm.Seed(null, new CapsDto([], [], [], [], [EncoderCatalog.X264], "32.2.2"));
        Assert.True(vm.CpuOnly && vm.CpuOnlyText == Text.Get("quality.cpuOnly"), "libobs runs, no card encoder: said");
        Assert.Equal(VideoCodec.H264, vm.Codec, "what records instead");
    }

    /// <summary>NVENC calls the driver too old: the Quality page blamed the card while the Status page said to update the driver.</summary>
    [Test]
    public static void An_outdated_nvidia_driver_is_named_on_the_quality_page_too()
    {
        Text.Language = "en";
        var vm = new SettingsViewModel();
        vm.SeedSettings(new AppSettings());
        var engine = new EngineStatus(true, false, 30, 0, 0, 0, 300, 300, EncoderCatalog.X264, 1920, 1080, 0, 0, @"D:\Clips", false, null,
            NvidiaNote: "status.nvidiaDriver");
        vm.Seed(new StatusDto(engine, null, null, false, false, "test"), new CapsDto([], [], [], [], [EncoderCatalog.X264], "32.2.2"));
        Assert.True(vm.CpuOnly, "NVENC did not load: no card encoder");
        Assert.Equal(Text.Get("status.nvidiaDriver"), vm.CpuOnlyText, "the driver, as the Status page says");
        vm.SeedStatus(new StatusDto(engine with { NvidiaNote = null }, null, null, false, false, "test"));
        Assert.Equal(Text.Get("quality.cpuOnly"), vm.CpuOnlyText, "no note: a card without an encoder");
    }

    [Test]
    public static void An_encoder_is_left_out_for_good_only_after_failing_in_two_runs()
    {
        string path = Path.Combine(Folder(), "hardware.json");
        var state = HardwareState.Load(path, "pc");
        var fallback = new EncoderFallback(state.Failed, state.NoHdr);
        fallback.Failed("obs_qsv11_v2");
        Assert.Equal(0, state.Failed.Count, "a failure this run is not kept by itself");
        state.NoteFailure("obs_qsv11_v2");
        Assert.True(state.Failed.Count == 0 && state.Suspect.SequenceEqual(["obs_qsv11_v2"]), "once: only suspected");
        state.Save(path);
        var next = HardwareState.Load(path, "pc");
        Assert.True(new EncoderFallback(next.Failed, next.NoHdr).Usable(["obs_qsv11_v2", "obs_x264"]).Contains("obs_qsv11_v2"), "the next run tries it again");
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

    /// <summary>
    /// TiredActor (2026-12-04): AMD's encoders failed (its OpenCL broken) and were left out for a week; the fingerprint holds
    /// NVIDIA's driver only, so a reinstalled AMD driver changed nothing. A new driver of any card tries them again.
    /// </summary>
    [Test]
    public static void A_new_graphics_driver_tries_the_failed_encoders_again()
    {
        var day = new DateTime(2026, 12, 4, 13, 37, 0, DateTimeKind.Utc);
        var state = new HardwareState { Drivers = "32.0.21045.29003", Suspect = ["h264_texture_amf"] };
        state.NoteFailure("h264_texture_amf", day);
        Assert.True(!state.RetryFailedIfNewDrivers("32.0.21045.29003") && state.Failed.SequenceEqual(["h264_texture_amf"]), "the same driver: still left out");
        Assert.True(!state.RetryFailedIfNewDrivers("") && state.Failed.Count == 1, "drivers unread: nothing changes");
        Assert.True(state.RetryFailedIfNewDrivers("32.0.22021.1009"), "a new driver: tried again");
        Assert.True(state.Failed.Count == 0 && state.FailedAt.Count == 0 && state.Suspect.SequenceEqual(["h264_texture_amf"]) && state.Drivers == "32.0.22021.1009",
            "suspected: this start tries it");
        state.NoteFailure("h264_texture_amf", day);
        Assert.True(state.Failed.SequenceEqual(["h264_texture_amf"]), "one more failure: left out again");
        var older = new HardwareState { Failed = ["h264_texture_amf"] };
        Assert.True(older.RetryFailedIfNewDrivers("32.0.21045.29003") && older.Failed.Count == 0, "an older Kairos's file (no drivers kept): tried once");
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

    /// <summary>
    /// AMD's retry without its bitrate cap (and B-frames) is for the run only: kept in hardware.json, one failed start (a
    /// driver reset, a busy card, an HDR clip the card cannot encode) left every later AMD clip at AMF's own 30 Mbps peak
    /// for good. NVIDIA's start without B-frames too: one passing failure (a full graphics card memory, a driver reset) cost
    /// B-frames until the driver changed (a card before Turing has none in HEVC by its name: SmartSetup.Limited).
    /// </summary>
    [Test]
    public static void A_start_without_b_frames_or_amds_cap_is_kept_for_this_run_only()
    {
        string path = Path.Combine(Folder(), "hardware.json");
        var state = HardwareState.Load(path, "pc");
        var fallback = new EncoderFallback(state.Failed, state.NoHdr);
        var amd = new EncoderChoice("h265_texture_amf", EncoderVendor.Amd, VideoCodec.Hevc);
        Assert.True(fallback.Failed(amd.Id, withBFrames: EncoderCatalog.RetriesLighter(amd, null), hdr: true) && fallback.NoBFrames(amd.Id)
                    && fallback.WithoutBFrames.Contains(amd.Id), "HDR with the cap failed: tried without it (the log says so)");
        Assert.True(fallback.Failed("obs_nvenc_hevc_tex", withBFrames: true) && fallback.NoBFrames("obs_nvenc_hevc_tex"), "NVIDIA's start with B-frames failed: without them this run");
        state.Save(path);
        var kept = HardwareState.Load(path, "pc");
        var next = new EncoderFallback(kept.Failed, kept.NoHdr);
        Assert.True(!next.NoBFrames(amd.Id) && !next.NoBFrames("obs_nvenc_hevc_tex"), "the next run: AMD with its cap again, NVIDIA with B-frames again");
        Assert.True(fallback.Failed(amd.Id, withBFrames: EncoderCatalog.RetriesLighter(amd with { NoBFrames = true }, null), hdr: true)
                    && fallback.NoHdr(amd.Id) && !fallback.NoBFrames(amd.Id), "without the cap it failed too, so the cap was not why: SDR with the cap");
    }

    /// <summary>NVIDIA's B-frames kept off for good by an older Kairos after one failure: dropped at the first start.</summary>
    [Test]
    public static void B_frames_an_older_kairos_kept_off_are_dropped()
    {
        string path = Path.Combine(Folder(), "hardware.json");
        File.WriteAllText(path, """{ "Fingerprint": "pc", "Failed": [ "obs_qsv11_v2" ], "NoBFrames": [ "obs_nvenc_h264_tex" ] }""");
        var state = HardwareState.Load(path, "pc");
        Assert.True(state.Failed.SequenceEqual(["obs_qsv11_v2"]), "the rest of the file still read");
        Assert.True(!new EncoderFallback(state.Failed, state.NoHdr).NoBFrames("obs_nvenc_h264_tex"), "NVENC with B-frames again");
        state.Save(path);
        Assert.True(!File.ReadAllText(path).Contains("NoBFrames"), "gone from the file");
    }

    /// <summary>
    /// HDR clips on a card without 10-bit encoding: "no HDR" lived for one run, so every launch failed a start or two, then
    /// recorded SDR saying nothing while the switch stayed on. Now kept for each encoder, and said on the Status page.
    /// </summary>
    [Test]
    public static void An_encoder_that_could_not_start_in_HDR_is_kept_in_SDR_and_said()
    {
        string path = Path.Combine(Folder(), "hardware.json");
        string[] pascal = ["obs_nvenc_hevc_tex", "obs_nvenc_h264_tex", "obs_x264"];
        var h264 = EncoderCatalog.ById("obs_nvenc_h264_tex");
        var state = HardwareState.Load(path, "gtx1060|581.57");
        var fallback = new EncoderFallback(state.Failed, state.NoHdr);
        Assert.Equal("obs_nvenc_hevc_tex", HdrVideo.TenBit(h264, pascal, true, true, fallback.WithoutHdr)?.Id, "HDR clips: HEVC Main10 first");
        Assert.True(fallback.Failed("obs_nvenc_hevc_tex", hdr: true) && fallback.Excluded.Count == 0, "it could not start in HDR: the same encoder in SDR");
        state.Save(path);
        var next = HardwareState.Load(path, "gtx1060|581.57");
        Assert.True(next.NoHdr.SequenceEqual(["obs_nvenc_hevc_tex"]), "kept in hardware.json");
        var nextRun = new EncoderFallback(next.Failed, next.NoHdr);
        Assert.True(nextRun.NoHdr("obs_nvenc_hevc_tex") && HdrVideo.TenBit(h264, pascal, true, true, nextRun.WithoutHdr) == null,
            "the next launch: SDR from the start, no failed start");
        Assert.True(HdrVideo.TenBit(EncoderCatalog.ById("obs_nvenc_hevc_tex"), pascal, true, true, nextRun.WithoutHdr) == null, "HEVC chosen: HEVC in SDR");
        Assert.True(HdrVideo.CardRefused(h264, pascal, screenHdr: true, hdrClips: true, nextRun.WithoutHdr), "the note: HDR clips on, an HDR screen, SDR because of the card");
        Assert.True(!HdrVideo.CardRefused(h264, pascal, screenHdr: false, hdrClips: true, nextRun.WithoutHdr), "no note: the screen is not in HDR");
        Assert.True(!HdrVideo.CardRefused(h264, pascal, screenHdr: true, hdrClips: false, nextRun.WithoutHdr), "no note: HDR clips off");
        Assert.True(!HdrVideo.CardRefused(h264, ["obs_nvenc_h264_tex", "obs_x264"], true, true, nextRun.WithoutHdr), "no note: no 10-bit encoder on the card at all");
        Assert.True(!HdrVideo.CardRefused(h264, pascal, true, true, []), "no note: nothing failed in HDR");
        Assert.True(!HdrVideo.CardRefused(EncoderCatalog.ById(EncoderCatalog.X264), pascal, true, true, nextRun.WithoutHdr), "no note: the CPU records");
        Text.Language = "en";
        var engine = new EngineStatus(true, false, 60, 0, 0, 0, 300, 300, "obs_nvenc_h264_tex", 2560, 1440, 0, 0, @"D:\Clips", false, null, NoHdr: true);
        Assert.Equal("Your graphics card can't record HDR, so clips are SDR", StatusLogic.CaptureWarning(engine), "the Status page says it");
        Assert.True(next.ChoseFormat(VideoCodec.H264) && next.NoHdr.Count == 0 && !nextRun.NoHdr("obs_nvenc_hevc_tex"),
            "the user chose video settings: HDR tried again (this run too)");
        next.NoHdr.Add("obs_nvenc_hevc_tex");
        Assert.True(next.RetryFailedIfNewDrivers("32.0.15.8180") && next.NoHdr.Count == 0, "a new driver: HDR tried again");
    }

    /// <summary>
    /// Apps sizes its clips from the primary screen and Full screen from its own: a player whose Full screen screen is
    /// another one switches between two canvases, each its own fingerprint. hardware.json kept one, so a switch and the
    /// next save threw away what the other had learnt (encoders that failed, lighter steps, a REALTIME freeze).
    /// </summary>
    [Test]
    public static void A_switch_to_another_canvas_and_back_keeps_what_each_learnt()
    {
        string path = Path.Combine(Folder(), "hardware.json");
        const string full = "rx6600|i5|1080x1920@60", apps = "rx6600|i5|2560x1440@165";
        var f = HardwareState.Load(path, full);
        f.Failed = ["h264_texture_amf"];
        f.RealtimeFroze = T0;
        f.Relieve("valorant", T0, LagRelief.HalfRate);
        f.RecordersTold.Add("medal");
        f.Save(path);
        var a = HardwareState.Load(path, apps);
        Assert.True(a.Failed.Count == 0 && a.RealtimeFroze == null && a.ReliefFor("valorant") == 0 && a.RecordersTold.SequenceEqual(["medal"]),
            "Apps' canvas: tried from the start (a recorder told of stays told)");
        a.NoteFailure("h265_texture_amf");
        a.Save(path);
        var back = HardwareState.Load(path, full);
        Assert.True(back.Failed.SequenceEqual(["h264_texture_amf"]) && back.RealtimeFroze == T0 && back.ReliefFor("valorant") == LagRelief.HalfRate,
            "Full screen again: its learning kept");
        back.Save(path);
        Assert.True(HardwareState.Load(path, apps).Suspect.SequenceEqual(["h265_texture_amf"]), "Apps again: its own kept too");
        Assert.True(HardwareState.Load(path, "rx6600|i5|3840x2160@60").Failed.Count == 0, "a new screen: from the start");
    }

    /// <summary>
    /// New video settings chosen under one canvas reach what the other kept too (<see cref="HardwareState.Before"/>): a switch
    /// back brought VALORANT's 30 fps step back over the user's new choice, easing one step a quiet day.
    /// </summary>
    [Test]
    public static void New_video_settings_reach_the_other_canvas_too()
    {
        string path = Path.Combine(Folder(), "hardware.json");
        const string full = "rx6600|i5|1080x1920@60", apps = "rx6600|i5|2560x1440@165";
        var f = HardwareState.Load(path, full);
        f.Relieve("valorant", T0, LagRelief.HalfRate);
        f.Save(path);
        var a = HardwareState.Load(path, apps);
        Assert.True(a.ChoseVideo(), "Full screen's step: something to keep");
        a.Save(path);
        Assert.Equal(0, HardwareState.Load(path, full).ReliefFor("valorant"), "Full screen again: as chosen");
    }

    /// <summary>A format picked under one canvas: its encoders the other canvas left out are tried there again too.</summary>
    [Test]
    public static void A_picked_format_is_tried_again_under_the_other_canvas_too()
    {
        string path = Path.Combine(Folder(), "hardware.json");
        const string full = "rx6600|i5|1080x1920@60", apps = "rx6600|i5|2560x1440@165";
        var f = HardwareState.Load(path, full);
        f.Failed = ["h264_texture_amf"];
        f.Suspect = ["h264_fallback_amf", "h265_texture_amf"];
        f.Save(path);
        var a = HardwareState.Load(path, apps);
        Assert.True(!a.ChoseFormat(VideoCodec.Av1), "nothing of AV1's left out: nothing to keep");
        Assert.True(a.ChoseFormat(VideoCodec.H264), "Full screen's H.264 encoders: something to keep");
        a.Save(path);
        var back = HardwareState.Load(path, full);
        Assert.True(back.Failed.Count == 0 && back.FailedAt.Count == 0 && back.Suspect.SequenceEqual(["h265_texture_amf"]),
            "Full screen again: its H.264 encoders tried again, HEVC's as they were");
    }

    /// <summary>
    /// The owner's two canvases (Apps the primary 1440p280 screen, Full screen the 240 Hz one): NVENC could not start in
    /// Apps, then in Full screen, then in Apps again, in one run (its sessions held by another app). The switch back brought
    /// this run's suspicion with it, and the same run's failure counted as another run's: NVENC left out for a week.
    /// </summary>
    [Test]
    public static void Failing_again_after_a_switch_back_is_no_other_runs_failure()
    {
        string path = Path.Combine(Folder(), "hardware.json");
        const string apps = "4070ti|2560x1440@280", full = "4070ti|1920x1080@240", nvenc = "obs_nvenc_h264_tex";
        var run = new HashSet<(string, string)>(); // the engine's, for the whole run
        var a = HardwareState.Load(path, apps);
        a.NoteFailure(nvenc, thisRun: run);
        a.Save(path);
        var f = HardwareState.Load(path, full);
        f.NoteFailure(nvenc, thisRun: run);
        Assert.True(f.Failed.Count == 0 && f.Suspect.SequenceEqual([nvenc]), "Full screen's first failure: suspected there too");
        f.Save(path);
        var back = HardwareState.Load(path, apps);
        back.NoteFailure(nvenc, thisRun: run);
        Assert.True(back.Failed.Count == 0 && back.Suspect.SequenceEqual([nvenc]), "Apps again in the same run: still only suspected");
        back.Save(path);
        var next = HardwareState.Load(path, apps);
        next.NoteFailure(nvenc, thisRun: []);
        Assert.True(next.Failed.SequenceEqual([nvenc]), "the next run fails too: left out");
        next.Save(path);
        var other = HardwareState.Load(path, full);
        other.NoteFailure(nvenc, thisRun: [(apps, nvenc)]);
        Assert.True(other.Failed.SequenceEqual([nvenc]), "Full screen suspected it in a run before: this run's suspicion under Apps changes nothing there");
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
