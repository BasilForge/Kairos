using Kairos.Settings;

namespace Kairos.Tests;

/// <summary>
/// Which settings apply at once and which build the recorder again (emptying the replay), and what the window writes at
/// once when both kinds wait.
/// </summary>
public static class SettingsDiffTests
{
    /// <summary>A new install's settings (every source on its own row), the camera on so its live parts count.</summary>
    static AppSettings Made(Action<AppSettings>? change = null)
    {
        var s = new AppSettings();
        s.Audio.Layout = AudioLayout.Separate;
        s.Camera.Enabled = true;
        change?.Invoke(s);
        s.Normalize();
        return s;
    }

    static AppSettings Changed(AppSettings before, Action<AppSettings> change)
    {
        var s = SettingsStore.Copy(before);
        change(s);
        s.Normalize();
        return s;
    }

    [Test]
    public static void Every_live_setting_applies_without_a_rebuild()
    {
        var before = Made();
        string root = Path.GetPathRoot(before.Output.Folder)!;
        var live = new (string What, Action<AppSettings> Change)[]
        {
            ("save key", s => s.Hotkeys.Save = "Ctrl+F8"),
            ("quick clip key", s => s.Hotkeys.Quick = "Ctrl+Shift+F5"),
            ("pause key", s => s.Hotkeys.ToggleBuffer = "Ctrl+F6"),
            ("record key", s => s.Hotkeys.Record = "Ctrl+F7"),
            ("pause recording key", s => s.Hotkeys.PauseRecord = "Ctrl+Shift+F7"),
            ("screenshot key", s => s.Hotkeys.Screenshot = "Alt+F5"),
            ("sound", s => s.General.SoundOnSave = false),
            ("card", s => s.General.ToastOnSave = false),
            ("language", s => s.General.Language = "de"),
            ("start with Windows", s => s.General.StartWithWindows = false),
            ("update checks", s => s.General.CheckUpdates = false),
            ("voice sensitivity", s => s.Voice.Sensitivity = VoiceSensitivity.Strict),
            ("share choices", s => { s.Share.Tags = "#clutch"; s.Share.CopyMb = 10; }),
            ("camera place", s => { s.Camera.X = 0.2; s.Camera.Y = 0.3; }),
            ("camera size", s => s.Camera.Size = 0.4),
            ("camera shape", s => s.Camera.Shape = CameraShape.Round),
            ("camera green screen", s => { s.Camera.GreenScreen = true; s.Camera.KeyColor = CameraKey.Blue; }),
            ("cursor", s => s.Capture.CaptureCursor = false),
            ("per-app folders", s => s.Output.PerAppFolders = false),
            ("folder limit", s => s.Output.MaxFolderGb = 50),
            ("free local copies", s => s.Output.FreeLocalCopies = !s.Output.FreeLocalCopies),
            ("system volume", s => s.Audio.SystemVolume = 0.5),
            ("microphone volume", s => s.Audio.MicVolume = 1.5),
            ("row volume", s => s.Audio.Sources[0].Volume = 0.3),
            ("row mute", s => s.Audio.Sources[1].Muted = true),
            ("instant replay off", s => s.Replay.Enabled = false),
            ("fresh after each save", s => s.Replay.FreshAfterSave = true),
            ("a folder on the same drive", s => s.Output.Folder = Path.Combine(root, "Other clips")),
            ("Smart Save on (its microphone row is there)", s => s.Voice.Enabled = true),
        };
        foreach (var (what, change) in live)
            Assert.True(!SettingsDiff.NeedsRebuild(before, Changed(before, change)), $"{what}: applied at once");
    }

    [Test]
    public static void What_the_recorder_is_built_from_still_rebuilds()
    {
        var before = Made();
        string other = Path.GetPathRoot(before.Output.Folder)!.StartsWith("C", StringComparison.OrdinalIgnoreCase) ? @"D:\Clips" : @"C:\Clips";
        var rebuilds = new (string What, Action<AppSettings> Change)[]
        {
            ("mode", s => s.Capture.Mode = CaptureMode.Window), // Games joined Full screen in 1.2: a file's Game reads as Screen
            ("frame rate", s => s.Video.Fps = 30),
            ("format", s => s.Video.Codec = VideoCodec.Hevc),
            ("HDR clips", s => s.Video.Hdr = true), // the canvas and the encoder are chosen at the build
            ("quality", s => s.Video.Quality = QualityPreset.Light),
            ("resolution", s => s.Video.Resolution = OutputResolution.P1080),
            ("length", s => s.Replay.Seconds = 120),
            ("quick clip", s => s.Replay.QuickEnabled = true),
            ("sound layout", s => s.Audio.Layout = AudioLayout.Together),
            ("microphone", s => s.Audio.SelectMic("usb-mic")),
            ("system sound device", s => s.Audio.SystemDevice = "speakers-2"),
            ("camera off", s => s.Camera.Enabled = false),
            ("camera layout", s => s.Camera.Layout = CameraLayout.Vertical),
            ("camera device", s => s.Camera.Device = "cam:2"),
            ("camera's own file", s => s.Camera.SeparateFile = true),
            ("replay in RAM", s => s.Replay.OnDisk = false),
            ("replay's drive", s => s.Replay.DiskDrive = "Z:"),
            ("a folder on another drive, the replay's ring following it", s => s.Output.Folder = other),
            ("only while gaming", s => s.General.OnlyWhenGaming = true),
        };
        foreach (var (what, change) in rebuilds)
            Assert.True(SettingsDiff.NeedsRebuild(before, Changed(before, change)), $"{what}: built again");

        var together = Made(s => s.Audio.Layout = AudioLayout.Together);
        Assert.True(SettingsDiff.NeedsRebuild(together, Changed(together, s => s.Audio.Mic = !s.Audio.Mic)), "the microphone on or off");
        var chosenDrive = Made(s => s.Replay.DiskDrive = "Z:");
        Assert.True(!SettingsDiff.NeedsRebuild(chosenDrive, Changed(chosenDrive, s => s.Output.Folder = other)), "the ring on a drive of its own: any folder at once");
        var ram = Made(s => s.Replay.OnDisk = false);
        Assert.True(!SettingsDiff.NeedsRebuild(ram, Changed(ram, s => s.Output.Folder = other)), "the replay in RAM: any folder at once");
    }

    [Test]
    public static void A_disabled_cameras_choices_need_no_rebuild()
    {
        var before = Made(s => s.Camera.Enabled = false);
        var chosen = Changed(before, s =>
        {
            s.Camera.Device = "cam:2";
            s.Camera.Layout = CameraLayout.Vertical;
            s.Camera.SeparateFile = true;
        });
        Assert.True(!SettingsDiff.NeedsRebuild(before, chosen), "off: its choices wait for it");
        Assert.True(SettingsDiff.NeedsRebuild(chosen, Changed(chosen, s => s.Camera.Enabled = true)), "turned on: built with them");
    }

    [Test]
    public static void A_live_change_beside_a_rebuild_change_is_written_alone()
    {
        var saved = Made();
        var edited = Changed(saved, s =>
        {
            s.Video.Fps = 30;
            s.Hotkeys.Save = "Ctrl+F8";
            s.Output.Folder = Path.GetPathRoot(s.Output.Folder)!.StartsWith("C", StringComparison.OrdinalIgnoreCase) ? @"D:\Clips" : @"C:\Clips";
        });
        var written = SettingsDiff.LiveSave(saved, edited);
        Assert.True(written.Hotkeys.Save == "Ctrl+F8" && written.Video.Fps == 60, "the key at once, the frame rate waits for Save");
        Assert.Equal(saved.Output.Folder, written.Output.Folder, "a folder that moves the ring waits too");
        Assert.True(SettingsDiff.NeedsRebuild(written, edited), "still a change for Save");
        Assert.True(!SettingsDiff.NeedsRebuild(saved, written), "what was written applies without a rebuild");

        var keyOnly = Changed(saved, s => s.Hotkeys.Save = "Ctrl+F8");
        Assert.Equal(SettingsStore.Serialize(keyOnly), SettingsStore.Serialize(SettingsDiff.LiveSave(saved, keyOnly)), "only live changes: written whole");
    }

    /// <summary>The engine writes the settings file too (a sound mixer set up): a live save never undoes that.</summary>
    [Test]
    public static void A_live_save_keeps_what_the_engine_wrote_meanwhile()
    {
        var window = Made();
        var disk = Changed(window, s =>
        {
            s.Audio.MixersSetUp.Add("SteelSeries Sonar");
            s.Audio.Sources.Add(new AudioSource { Id = "output:chat", Kind = AudioSourceKind.Output, Target = "sonar-chat", Label = "Chat" });
        });
        var edited = Changed(window, s => s.Hotkeys.Save = "Ctrl+F8");
        var written = SettingsDiff.LiveSave(disk, edited);
        Assert.True(written.Audio.MixersSetUp.Contains("SteelSeries Sonar") && written.Audio.Sources.Any(r => r.Id == "output:chat"), "the engine's write kept");
        Assert.Equal("Ctrl+F8", written.Hotkeys.Save, "the window's key written");
    }

    /// <summary>
    /// A change applied by itself keeps what the engine wrote during its pause (review 2026-11-14: the window's whole copy
    /// went over a mixer set up, the replay's drive and the toast's "record the desktop too").
    /// </summary>
    [Test]
    public static void A_rebuild_change_written_over_the_file_keeps_the_engines_sections()
    {
        var saved = Made();
        var edited = Changed(saved, s => s.Video.Fps = 30);
        var disk = Changed(saved, s =>
        {
            s.General.OnlyWhenGaming = !s.General.OnlyWhenGaming; // the toast's choice
            s.Audio.MixersSetUp.Add("SteelSeries Sonar");
        });
        var merged = SettingsDiff.Merge(saved, edited, disk);
        Assert.Equal(30, merged.Video.Fps, "the window's change");
        Assert.True(merged.General.OnlyWhenGaming == disk.General.OnlyWhenGaming && merged.Audio.MixersSetUp.Contains("SteelSeries Sonar"),
            "the engine's sections kept");

        var both = Changed(saved, s => s.Audio.Mic = !s.Audio.Mic);
        var mergedBoth = SettingsDiff.Merge(saved, both, disk);
        Assert.True(mergedBoth.Audio.Mic == both.Audio.Mic && !mergedBoth.Audio.MixersSetUp.Contains("SteelSeries Sonar"),
            "a section changed in both: the window's own (the engine sets it up again at the next build)");
        Assert.Equal(disk.General.OnlyWhenGaming, mergedBoth.General.OnlyWhenGaming, "the others still the engine's");
    }
}
