using Kairos.App;
using Kairos.Engine;
using Kairos.Settings;
using Kairos.Ui;

namespace Kairos.Tests;

/// <summary>Full recordings: start, pause, resume and stop with hotkeys, and Kairos as a plain recorder (instant replay off).</summary>
public static class RecordingTests
{
    static readonly DateTime T0 = new(2026, 10, 14, 20, 0, 0, DateTimeKind.Utc);

    static StatusDto Status(bool recording = false, bool recordingPaused = false, double seconds = 0, long bytes = 0,
        bool bufferActive = true, bool pausedByUser = false) =>
        new(new EngineStatus(bufferActive, recording, 60, 0, 0, 0, 300, 300, "obs_nvenc_av1_tex", 2560, 1440, 700, 600,
                @"D:\Clips", false, null, recordingPaused, seconds, bytes),
            null, null, pausedByUser, false, "1.17.0");

    [Test]
    public static void The_recording_time_leaves_out_the_pauses()
    {
        var clock = new RecordingClock();
        clock.Start(T0);
        Assert.Near(3, clock.Seconds(T0.AddSeconds(3)), 0.001, "running");
        clock.Pause(T0.AddSeconds(3));
        Assert.True(clock.Paused, "paused");
        Assert.Near(3, clock.Seconds(T0.AddSeconds(4)), 0.001, "stands still while paused");
        clock.Resume(T0.AddSeconds(4));
        Assert.Near(5, clock.Seconds(T0.AddSeconds(6)), 0.001, "3 s + 2 s, without the 1 s pause");
        clock.Start(T0.AddSeconds(100));
        Assert.Near(0, clock.Seconds(T0.AddSeconds(100)), 0.001, "a new recording starts from zero");
    }

    [Test]
    public static void A_second_press_within_a_second_is_a_double_fire()
    {
        Assert.True(RecordingStop.IsDoubleFire(T0, T0.AddMilliseconds(500)), "0.5 s after the start");
    }

    [Test]
    public static void A_press_after_a_second_stops()
    {
        Assert.True(!RecordingStop.IsDoubleFire(T0, T0.AddSeconds(1)), "exactly 1 s");
        Assert.True(!RecordingStop.IsDoubleFire(T0, T0.AddSeconds(30)), "30 s");
    }

    [Test]
    public static void A_stop_is_forced_after_ten_seconds()
    {
        Assert.True(!RecordingStop.MustForce(T0, T0.AddSeconds(9.9), true), "9.9 s");
        Assert.True(RecordingStop.MustForce(T0, T0.AddSeconds(10), true), "10 s");
    }

    [Test]
    public static void A_press_while_stopping_keeps_the_first_ask_time()
    {
        Assert.True(!RecordingStop.IsStopping(null), "nothing asked yet");
        Assert.True(RecordingStop.IsStopping(T0), "asked, file still open");
        Assert.True(RecordingStop.MustForce(T0, T0.AddSeconds(10), true), "10 s from the first press, however often pressed since");
    }

    [Test]
    public static void A_stop_that_closed_is_never_forced()
    {
        Assert.True(!RecordingStop.MustForce(T0, T0.AddSeconds(60), false), "the file closed");
        Assert.True(!RecordingStop.MustForce(null, T0.AddSeconds(60), true), "no stop was asked");
    }

    [Test]
    public static void The_pause_hotkey_is_the_recording_hotkey_with_shift_unless_set()
    {
        var fresh = new AppSettings();
        fresh.Normalize();
        Assert.Equal("Alt+Shift+F7", fresh.Hotkeys.EffectivePause(), "default, next to Alt+F7");
        Assert.Equal(null, fresh.Hotkeys.PauseRecord, "and only derived: nothing written for it");
        Assert.True(fresh.Hotkeys.ByAction().Contains(("pauseRecord", "Alt+Shift+F7")), "the engine watches the key in use");
        var mine = SettingsStore.Deserialize("""{"hotkeys":{"save":"Ctrl+F8","toggleBuffer":"Ctrl+Shift+F8","record":"Ctrl+F7"}}""");
        Assert.Equal("Ctrl+Shift+F7", mine.Hotkeys.EffectivePause(), "settings from before: next to the user's Ctrl+F7");
        Assert.Equal(null, mine.Hotkeys.PauseRecord, "still derived");
        var cleared = SettingsStore.Deserialize("""{"hotkeys":{"record":"Ctrl+F7","pauseRecord":""}}""");
        Assert.Equal("", cleared.Hotkeys.EffectivePause(), "cleared by the user: stays cleared");
        Assert.Equal("", HotkeyParser.WithShift("Ctrl+Shift+F7"), "already with Shift: no default");
        Assert.Equal("", HotkeyParser.WithShift(""), "no recording hotkey: none");
    }

    /// <summary>A derived pause key follows the recording key (1.1 froze the first one into the file), saved and read back too.</summary>
    [Test]
    public static void A_derived_pause_key_follows_a_new_record_key()
    {
        var s = new AppSettings();
        s.Normalize();
        s.Hotkeys.Record = "Alt+F6";
        s.Normalize();
        Assert.Equal("Alt+Shift+F6", s.Hotkeys.EffectivePause(), "next to the new recording key");
        var back = SettingsStore.Copy(s);
        Assert.Equal(null, back.Hotkeys.PauseRecord, "saved and read back: still derived");
        back.Hotkeys.Record = "Ctrl+F7";
        Assert.Equal("Ctrl+Shift+F7", back.Hotkeys.EffectivePause(), "and following the next one");
    }

    static AppSettings LoadFile(string json)
    {
        string path = Path.Combine(Path.GetTempPath(), "kairos-tests", Guid.NewGuid().ToString("N"), "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, json);
        try
        {
            return SettingsStore.Load(path);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    /// <summary>
    /// A real settings file (2026-11): recording Alt+F7 but pause Alt+Shift+F9, left by 1.0's Alt+F9 (OBS's F9 keys). A
    /// version 2 file's pause key that is only the derived one is let go once: Alt+Shift+F7 from then on.
    /// </summary>
    [Test]
    public static void The_1_0_pause_key_left_by_an_old_record_key_is_let_go()
    {
        var left = LoadFile("""{"version":2,"hotkeys":{"save":"Alt+F8","record":"Alt+F7","pauseRecord":"Alt+Shift+F9"}}""");
        Assert.Equal(null, left.Hotkeys.PauseRecord, "1.0's derived key let go");
        Assert.Equal("Alt+Shift+F7", left.Hotkeys.EffectivePause(), "next to the recording key now");
        Assert.Equal(AppSettings.CurrentVersion, left.Version, "marked done");
        var derived = LoadFile("""{"version":2,"hotkeys":{"record":"Ctrl+F7","pauseRecord":"Ctrl+Shift+F7"}}""");
        Assert.Equal(null, derived.Hotkeys.PauseRecord, "1.1's derived key written in: derived again");
        var still10 = LoadFile("""{"version":2,"hotkeys":{"record":"Alt+F9","pauseRecord":"Alt+Shift+F9"}}""");
        Assert.Equal("Alt+Shift+F9", still10.Hotkeys.EffectivePause(), "the user's own Alt+F9 recording key keeps its neighbour");
        var old = LoadFile("""{"hotkeys":{"record":"Alt+F7","pauseRecord":"Alt+Shift+F9"}}""");
        Assert.Equal("Alt+Shift+F7", old.Hotkeys.EffectivePause(), "a file with no version (1.0.1) too");
        Assert.Equal("Alt+Shift+F7", LoadFile("""{"version":2,"hotkeys":null}""").Hotkeys.EffectivePause(), "a file with no hotkeys at all loads");
    }

    [Test]
    public static void A_chosen_pause_key_stays()
    {
        Assert.Equal("Ctrl+P", LoadFile("""{"version":2,"hotkeys":{"record":"Alt+F7","pauseRecord":"Ctrl+P"}}""").Hotkeys.PauseRecord, "chosen before 1.2");
        Assert.Equal("", LoadFile("""{"version":2,"hotkeys":{"record":"","pauseRecord":""}}""").Hotkeys.PauseRecord, "cleared, with no recording key");
        Assert.Equal("Alt+Shift+F9", LoadFile("""{"version":3,"hotkeys":{"record":"Alt+F7","pauseRecord":"Alt+Shift+F9"}}""").Hotkeys.PauseRecord,
            "chosen after the update: the user's own");
    }

    /// <summary>The window: the box shows the key in use; picking the recording's keys plus Shift keeps it following them.</summary>
    [Test]
    public static void Picking_the_default_pause_key_keeps_it_derived()
    {
        var s = new AppSettings();
        s.Normalize();
        var vm = new SettingsViewModel { SettingsPath = Path.Combine(Path.GetTempPath(), "kairos-pause-" + Guid.NewGuid().ToString("N") + ".json"), Send = (_, _) => null };
        vm.SeedSettings(s);
        Assert.Equal("Alt+Shift+F7", vm.HkPauseRecord, "shown: the key in use");
        vm.HkPauseRecord = "Ctrl+P";
        Assert.Equal("Ctrl+P", vm.HkPauseRecord, "chosen");
        vm.HkPauseRecord = "Alt+Shift+F7";
        vm.HkRecord = "Alt+F6";
        Assert.Equal("Alt+Shift+F6", vm.HkPauseRecord, "the derived key picked again: it follows the recording key");
        vm.HkPauseRecord = "";
        vm.HkRecord = "Alt+F5";
        Assert.Equal("", vm.HkPauseRecord, "Backspace: none, whatever the recording key");
        vm.ResetHotkeys();
        Assert.Equal("Alt+Shift+F7", vm.HkPauseRecord, "Restore default keys: derived again");
    }

    [Test]
    public static void Turning_instant_replay_off_or_on_keeps_a_recording_going()
    {
        var before = new AppSettings();
        var after = SettingsStore.Deserialize(SettingsStore.Serialize(before));
        after.Replay.Enabled = false;
        Assert.True(!SettingsDiff.NeedsRebuild(before, after), "no rebuild: the recording would stop");
    }

    [Test]
    public static void A_replay_error_is_said_in_the_users_language()
    {
        Text.Language = "ar";
        try
        {
            Assert.Equal(Text.Get("fix.closeRecorders"), StatusLogic.ReplayDetail("error"), "what to try, not OBS's English");
            Assert.Equal(Text.Get("status.offHint"), StatusLogic.ReplayDetail("off"), "off: how to turn it on, as before");
            Assert.Equal("", StatusLogic.ReplayDetail("active"), "nothing to say");
        }
        finally
        {
            Text.Language = "en";
        }
    }

    [Test]
    public static void A_capture_notice_shows_its_text()
    {
        Text.Language = "en";
        var engine = Status().Engine!;
        Assert.Equal(Text.Get("status.captureGone"), StatusLogic.CaptureWarning(engine with { CaptureNotice = "status.captureGone" }), "the notice's line");
        Assert.True(StatusLogic.CaptureWarning(engine with { CaptureNotice = "status.captureGone" }) != "status.captureGone", "a text, not its key");
        Assert.Equal("", StatusLogic.CaptureWarning(engine), "nothing to say");
        Assert.Equal("", StatusLogic.CaptureWarning(null), "no engine");
    }

    [Test]
    public static void A_busy_camera_is_said_on_the_status_page()
    {
        Text.Language = "en";
        var engine = Status().Engine!;
        Assert.Equal(Text.Get("status.cameraBusy"), StatusLogic.CaptureWarning(engine with { CameraBusy = true }), "what the user can do");
        Assert.Equal(Text.Get("status.captureGone"), StatusLogic.CaptureWarning(engine with { CameraBusy = true, CaptureNotice = "status.captureGone" }),
            "the picture's own notice comes first");
        Assert.Equal("", StatusLogic.CaptureWarning(engine), "a camera with a picture: nothing");
    }

    [Test]
    public static void Changing_a_volume_keeps_the_replay()
    {
        var before = new AppSettings();
        var after = SettingsStore.Deserialize(SettingsStore.Serialize(before));
        after.Audio.SystemVolume = 0.4;
        after.Audio.MicVolume = 1.7;
        Assert.True(!SettingsDiff.NeedsRebuild(before, after), "a volume is set on the running source");
        after.Audio.MicDevice = "other";
        Assert.True(SettingsDiff.NeedsRebuild(before, after), "a new device still needs a new source");
    }

    [Test]
    public static void Instant_replay_and_the_recording_each_have_their_own_state()
    {
        Assert.Equal("active", StatusLogic.ReplayState(Status(), replayEnabled: true), "instant replay on");
        Assert.Equal("active", StatusLogic.ReplayState(Status(recording: true), replayEnabled: true), "a recording does not change it");
        Assert.Equal("paused", StatusLogic.ReplayState(Status(bufferActive: false, pausedByUser: true), replayEnabled: true), "paused");
        Assert.Equal("off", StatusLogic.ReplayState(Status(bufferActive: false), replayEnabled: false), "turned off: a plain recorder");
        Assert.Equal("off", StatusLogic.ReplayState(Status(recording: true, bufferActive: false), replayEnabled: false), "off while recording");
        Assert.Equal("offline", StatusLogic.ReplayState(null, replayEnabled: true), "engine not running");

        Assert.Equal("idle", StatusLogic.RecordState(Status()), "not recording");
        Assert.Equal("recording", StatusLogic.RecordState(Status(recording: true)), "recording");
        Assert.Equal("paused", StatusLogic.RecordState(Status(recording: true, recordingPaused: true)), "recording paused");
        Assert.Equal("idle", StatusLogic.RecordState(null), "engine not running");
    }

    [Test]
    public static void The_recording_card_shows_its_time_and_size()
    {
        Text.Language = "en";
        Assert.Equal("12:34 • 1.2 GB", StatusLogic.RecordingDetail(754, 1_300_000_000), "time and size");
        Assert.Equal("1:02:05 • 850 MB", StatusLogic.RecordingDetail(3725, 891_289_600), "over an hour");
        Assert.Equal("0:00 • 0 MB", StatusLogic.RecordingDetail(0, 0), "just started");
    }

    [Test]
    public static void Recording_is_start_and_stop_and_the_background_one_is_instant_replay()
    {
        Text.Language = "en";
        Assert.Equal(("Start recording", "Stop"), (Text.Get("status.record"), Text.Get("status.stopRecord")), "recording card");
        Assert.Equal(("Instant replay is on", "Instant replay is off"), (Text.Get("status.active"), Text.Get("status.off")), "instant replay card");
        Assert.Equal(("Start / stop recording", "Pause / resume instant replay"), (Text.Get("hotkeys.record"), Text.Get("hotkeys.toggle")), "hotkeys");
        Text.Language = "ar";
        Assert.Equal(("بدء التسجيل", "إيقاف"), (Text.Get("status.record"), Text.Get("status.stopRecord")), "بطاقة التسجيل");
        Assert.Equal(("الإعادة الفورية تعمل", "الإعادة الفورية"), (Text.Get("status.active"), Text.Get("capture.replay")), "الإعادة الفورية");
        foreach (string key in Text.AllKeys())
            Assert.True(!Text.Get(key).Contains("full recording", StringComparison.OrdinalIgnoreCase) && !Text.Get(key).Contains("تسجيل كامل")
                        && !Text.Get(key).Contains("التسجيل الكامل"), key);
    }

    [Test]
    public static void Only_a_problem_or_instant_replay_off_takes_the_line_under_the_title()
    {
        Text.Language = "en";
        Assert.Equal("", StatusLogic.ReplayDetail("active"), "on: the hotkey sits in Save clip instead");
        Assert.Equal("", StatusLogic.ReplayDetail("waiting"), "waiting for a game");
        Assert.Equal("Turn it on in Capture", StatusLogic.ReplayDetail("off"), "instant replay off");
        Assert.Equal(Text.Get("fix.closeRecorders"), StatusLogic.ReplayDetail("error"), "the problem: what to try (the details are in the log)");
        Assert.Equal("", StatusLogic.ReplayDetail("offline"), "engine not running");
    }

    [Test]
    public static void The_tray_menu_changes_when_the_recording_is_paused()
    {
        string running = TrayController.MenuKey(TrayState.Recording, false, 30, paused: false, recording: true, "ar");
        string paused = TrayController.MenuKey(TrayState.Recording, false, 30, paused: false, recording: true, "ar", recordingPaused: true);
        Assert.True(running != paused, "pause / resume item");
    }

    /// <summary>When the chosen encoder could not start, the Status page says what records instead and why.</summary>
    [Test]
    public static void The_status_says_which_encoder_records_after_a_fallback()
    {
        Text.Language = "en";
        var engine = Status().Engine!;
        var fell = engine with { Encoder = "obs_x264", EncoderFallback = "HEVC" };
        Assert.Equal("Recording with H.264 (CPU), because HEVC doesn't work on this PC", StatusLogic.CaptureWarning(fell), "the fallback line");
        Assert.Equal(Text.Get("status.captureGone"), StatusLogic.CaptureWarning(fell with { CaptureNotice = "status.captureGone" }), "a capture notice comes first");
    }

    /// <summary>A system-sound device Windows refuses (a Bluetooth headset in hands-free mode) is said, not retried in silence.</summary>
    [Test]
    public static void A_refused_sound_device_is_said()
    {
        Text.Language = "en";
        var trouble = new AudioDeviceTrouble();
        Assert.True(!trouble.Note("[win-wasapi: 'Desktop audio'] update settings:"), "nothing yet");
        Assert.True(trouble.Note("WASAPI: Device 'default' failed to start (source: Desktop audio)"), "refused");
        Assert.Equal("default", trouble.SystemDevice, "which device");
        trouble.Note("Device '26 (soundcore Q20i)' invalidated.  Retrying (source: Desktop audio)");
        Assert.Equal("26 (soundcore Q20i)", trouble.SystemDevice, "its name once libobs says it");
        Assert.True(trouble.Note("WASAPI: Device 'Microphone Array (Realtek(R) Audio)' [48000 Hz] initialized (source: Microphone)") == false
            && trouble.SystemDevice != null, "the mic starting changes nothing for the system sound");
        trouble.Note("WASAPI: Device '26 (soundcore Q20i)' [48000 Hz] initialized (source: Desktop audio)");
        Assert.True(trouble.SystemDevice == null, "started: nothing to say");
        var engine = Status().Engine! with { AudioDeviceTrouble = "26 (soundcore Q20i)" };
        Assert.Equal("Kairos can't hear the sound from 26 (soundcore Q20i). In Audio, pick it by name, or set the headset to Stereo",
            StatusLogic.CaptureWarning(engine), "the line");
    }

    /// <summary>libobs names the refused device "default" or by its id ("Kairos can't hear the sound from default"): the Status page names it.</summary>
    [Test]
    public static void A_refused_sound_device_is_named_as_the_audio_page_lists_it()
    {
        Text.Language = "en";
        var vm = new SettingsViewModel();
        vm.SeedSettings(new AppSettings());
        const string q20i = "{0.0.0.00000000}.{6a1f}";
        vm.Seed(null, new CapsDto([], [], [], [new("Default", "default"), new("Headphones (soundcore Q20i)", q20i)], [], "32.2.2", DefaultSpeaker: q20i));
        string Says(string device)
        {
            vm.SeedStatus(Status() with { Engine = Status().Engine! with { AudioDeviceTrouble = device } });
            return vm.CaptureWarning;
        }
        Assert.True(Says("default").StartsWith("Kairos can't hear the sound from Headphones (soundcore Q20i).", StringComparison.Ordinal), "Default: the device Windows has");
        Assert.True(Says(q20i).StartsWith("Kairos can't hear the sound from Headphones (soundcore Q20i).", StringComparison.Ordinal), "an id: its name");
        Assert.True(Says("26 (soundcore Q20i)").StartsWith("Kairos can't hear the sound from 26 (soundcore Q20i).", StringComparison.Ordinal),
            "a name libobs gave that is not listed: as it is");
    }

    /// <summary>
    /// One notice shows: what ruins or blocks clips first, information last. A disk replay in RAM, or a capture notice that
    /// lasts the session, hid "Kairos can't hear the sound" and "the recording can't keep up".
    /// </summary>
    [Test]
    public static void The_status_page_says_what_ruins_clips_first()
    {
        Text.Language = "en";
        var e = Status().Engine! with
        {
            NvidiaNote = "status.nvidiaDriver", AudioDeviceTrouble = "Speakers", Behind = true, CaptureNotice = "status.captureGone", CardFailed = true,
            CameraBusy = true, Encoder = EncoderCatalog.X264, EncoderFallback = "HEVC", NoHdr = true, SpatialSound = true, DiskFellBack = true,
        };
        (string Says, Func<EngineStatus, EngineStatus> Then)[] order =
        [
            (Text.Get("status.nvidiaDriver"), s => s with { NvidiaNote = null }),
            (Text.Format("status.audioDevice", "Speakers"), s => s with { AudioDeviceTrouble = null }),
            (Text.Get("status.behind"), s => s with { Behind = false }),
            (Text.Get("status.captureGone"), s => s with { CaptureNotice = null }),
            (Text.Get("status.cardFailed"), s => s with { CardFailed = false }),
            (Text.Get("status.cameraBusy"), s => s with { CameraBusy = false }),
            ("Recording with H.264 (CPU), because HEVC doesn't work on this PC", s => s with { EncoderFallback = null }),
            (Text.Get("status.noHdr"), s => s with { NoHdr = false }),
            (Text.Get("status.spatialSound"), s => s with { SpatialSound = false }),
            (Text.Get("status.diskReplayFailed"), s => s with { DiskFellBack = false }),
        ];
        foreach (var (says, then) in order)
        {
            Assert.Equal(says, StatusLogic.CaptureWarning(e), says);
            e = then(e);
        }
        Assert.Equal("", StatusLogic.CaptureWarning(e), "nothing left to say");
    }

    /// <summary>
    /// The chosen app open with no picture (minimized, it blocks capture, it runs as admin) was said to be "not open". The
    /// notice follows the app while the screen shows, and goes when the window is recorded again.
    /// </summary>
    [Test]
    public static void An_open_app_without_a_picture_is_not_said_to_be_closed()
    {
        Text.Language = "en";
        var presence = new WindowPresence();
        Assert.Equal(null, presence.Notice(open: true), "the window recorded: nothing");
        presence.Update(hasPicture: false);
        presence.Update(hasPicture: false);
        Assert.Equal("status.captureNoPicture", presence.Notice(open: true), "open, no picture twice: the screen, and why");
        Assert.Equal("status.captureGone", presence.Notice(open: false), "closed while the screen shows");
        presence.Update(hasPicture: true);
        Assert.Equal(null, presence.Notice(open: true), "its picture back");
        Assert.Equal("The chosen app shows no picture (minimized, or it blocks capture), so Kairos records the full screen",
            StatusLogic.CaptureWarning(Status().Engine! with { CaptureNotice = "status.captureNoPicture" }), "the line");
    }

    // Full recordings, written in fragments, end as normal MP4s, index first (q15).

    /// <summary>A recording as the muxer writes it: fragments, every sound track with its name.</summary>
    static string Fragmented()
    {
        TestFfmpeg.Load();
        string dir = Path.Combine(Path.GetTempPath(), "kairos-tests", "record-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "Recording.mp4");
        Engine.Share.ClipCutter.Cut(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Share", "clip-h264-5tracks.mp4"), path, 0,
            double.PositiveInfinity, null, CancellationToken.None, "+frag_keyframe+empty_moov+delay_moov", allTracks: true);
        Assert.True(ClipCutterTests.Boxes(path).Contains("moof"), "the fixture is in fragments");
        return path;
    }

    [Test]
    public static void A_finished_recording_becomes_a_normal_mp4()
    {
        string path = Fragmented();
        try
        {
            var before = Engine.Share.ClipTranscoder.Probe(path);
            Assert.True(RecordingFinish.Faststart(path, CancellationToken.None, spare: 0), "finished");
            var boxes = ClipCutterTests.Boxes(path);
            Assert.True(!boxes.Contains("moof") && boxes.IndexOf("moov") < boxes.IndexOf("mdat"), "index first: " + string.Join(",", boxes));
            var after = Engine.Share.ClipTranscoder.Probe(path);
            Assert.Near(before.Duration, after.Duration, 0.5, "length");
            Assert.Equal(string.Join("|", before.AudioNames ?? []), string.Join("|", after.AudioNames ?? []), "every track with its name");
            Assert.Equal(1, Directory.GetFiles(Path.GetDirectoryName(path)!).Length, "no copy left beside it");
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, true);
        }
    }

    [Test]
    public static void A_recording_without_room_stays_as_it_was()
    {
        string path = Fragmented();
        try
        {
            long size = new FileInfo(path).Length;
            Assert.True(!RecordingFinish.Faststart(path, CancellationToken.None, spare: long.MaxValue / 2), "no room");
            Assert.True(ClipCutterTests.Boxes(path).Contains("moof"), "still in fragments");
            Assert.Equal(size, new FileInfo(path).Length, "untouched");
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, true);
        }
    }

    [Test]
    public static void A_recording_in_use_stays_fragmented()
    {
        string path = Fragmented();
        try
        {
            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) // a player has it open
                Assert.True(!RecordingFinish.Faststart(path, CancellationToken.None, spare: 0, heldMs: 50), "in use");
            Assert.True(ClipCutterTests.Boxes(path).Contains("moof"), "still in fragments");
            Assert.Equal(1, Directory.GetFiles(Path.GetDirectoryName(path)!).Length, "no copy left beside it");
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, true);
        }
    }
}
