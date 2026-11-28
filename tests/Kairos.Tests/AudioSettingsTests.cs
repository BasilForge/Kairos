using Kairos.Settings;

namespace Kairos.Tests;

/// <summary>The two audio layouts: everyone who had Kairos keeps "all PC sound together"; new installs separate the sources.</summary>
public static class AudioSettingsTests
{
    static string TempFile() => Path.Combine(Path.GetTempPath(), "kairos-tests", Guid.NewGuid().ToString("N"), "settings.json");

    [Test]
    public static void An_existing_settings_file_keeps_its_audio()
    {
        string path = TempFile();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, """{ "audio": { "system": true, "systemVolume": 0.7, "mic": false, "separateTracks": false } }""");
        var s = SettingsStore.Load(path);
        Assert.Equal(AudioLayout.Together, s.Audio.Layout, "1.0's audio, as it was");
        Assert.Equal(0.7, s.Audio.SystemVolume, "volume kept");
        Assert.Equal(false, s.Audio.SeparateTracks, "tracks kept");
        Assert.Equal(0, s.Audio.Sources.Count, "no rows made for the together layout");
    }

    [Test]
    public static void A_new_install_separates_the_sources()
    {
        var s = SettingsStore.Load(TempFile());
        Assert.Equal(AudioLayout.Separate, s.Audio.Layout, "new installs");
        Assert.Equal("Microphone,Game,Discord,OtherSounds", string.Join(",", s.Audio.Sources.Select(r => r.Kind)), "the built-in rows");
        Assert.True(s.Audio.Sources.All(r => r.Volume == 1 && !r.Muted), "each full, heard");
        Assert.Equal(4, s.Audio.Sources.Select(r => r.Id).Distinct().Count(), "ids are unique");
    }

    /// <summary>
    /// 1.2's betas wrote a "Track for editing" switch a row: it is gone (a track of its own is what the layout is for).
    /// A file with one switched off loads, and the row has its track.
    /// </summary>
    [Test]
    public static void A_file_with_a_track_switch_off_still_loads_and_the_row_has_a_track()
    {
        var s = new AppSettings();
        s.Audio.Layout = AudioLayout.Separate;
        s.Normalize();
        string json = SettingsStore.Serialize(s).Replace("\"kind\"", "\"ownTrack\": false, \"kind\"", StringComparison.Ordinal);
        Assert.True(json.Split("\"ownTrack\": false").Length == 5, "the old switch, off, on each of the four rows");
        var back = SettingsStore.Deserialize(json);
        back.Normalize();
        var plan = Kairos.Engine.Audio.TrackPlanner.Plan(back.Audio);
        Assert.Equal("Mix,Microphone,Game,Discord,Other sounds", string.Join(",", plan.Names), "each row has its own track");
    }

    /// <summary>
    /// Playback devices added as rows (a mixer's channels) come back after a restart as they were: their kind, the
    /// device's own id (what libobs opens), name, level and mute, written to the file and read again.
    /// </summary>
    [Test]
    public static void Playback_device_rows_come_back_after_a_restart()
    {
        string path = TempFile();
        var s = new AppSettings();
        s.Audio.Layout = AudioLayout.Separate;
        s.Normalize();
        const string music = "{0.0.0.00000000}.{11111111-2222-3333-4444-555555555555}";
        s.Audio.Sources.Add(new AudioSource { Id = "output:a1", Kind = AudioSourceKind.Output, Target = music, Label = "Music (TC-Helicon GoXLR)", Volume = 0.7, Muted = true });
        SettingsStore.Save(path, s);
        Assert.True(File.ReadAllText(path).Contains("\"Output\"", StringComparison.Ordinal), "the kind is written by name");
        var a = SettingsStore.Load(path).Audio.Sources.Single(r => r.Id == "output:a1");
        Assert.True(a is { Kind: AudioSourceKind.Output, Target: music, Label: "Music (TC-Helicon GoXLR)", Volume: 0.7, Muted: true }, "the device row as it was, muted");
    }

    [Test]
    public static void Rows_survive_a_round_trip_and_built_ins_come_back()
    {
        var s = new AppSettings();
        s.Audio.Layout = AudioLayout.Separate;
        s.Normalize();
        s.Audio.Sources.Add(new AudioSource { Id = "app:spotify", Kind = AudioSourceKind.App, Target = "Spotify", Volume = 0.4 });
        s.Audio.Sources.RemoveAll(r => r.Kind is AudioSourceKind.Discord or AudioSourceKind.Microphone);
        var back = SettingsStore.Deserialize(SettingsStore.Serialize(s));
        back.Normalize();
        Assert.True(back.Audio.Sources.Any(r => r.Kind == AudioSourceKind.Microphone), "a row that can't be removed can't go missing");
        Assert.True(back.Audio.Sources.All(r => r.Kind != AudioSourceKind.Discord), "Discord, removed (its X), stays so");
        var spotify = back.Audio.Sources.Single(r => r.Id == "app:spotify");
        Assert.True(spotify.Target == "Spotify" && spotify.Volume == 0.4, "an added app row as it was");
    }

    [Test]
    public static void Volumes_and_mutes_of_rows_are_live()
    {
        var before = new AppSettings();
        before.Audio.Layout = AudioLayout.Separate;
        before.Normalize();
        var after = SettingsStore.Deserialize(SettingsStore.Serialize(before));
        after.Audio.Sources[0].Volume = 0.3;
        after.Audio.Sources[1].Muted = true;
        Assert.True(!SettingsDiff.NeedsRebuild(before, after), "set on the running sources");
        after.Audio.Sources.Add(new AudioSource { Id = "app:spotify", Kind = AudioSourceKind.App, Target = "Spotify" });
        Assert.True(SettingsDiff.NeedsRebuild(before, after), "a row, so a track, more needs new encoders");
        var layout = SettingsStore.Deserialize(SettingsStore.Serialize(before));
        layout.Audio.Layout = AudioLayout.Together;
        Assert.True(SettingsDiff.NeedsRebuild(before, layout), "another layout");
    }

    [Test]
    public static void Volumes_travel_to_the_engine_on_one_line_while_dragging()
    {
        var window = new AppSettings();
        window.Audio.Layout = AudioLayout.Separate;
        window.Normalize();
        window.Audio.Sources[0].Volume = 0.25;
        window.Audio.Sources[1].Muted = true;
        window.Audio.MicVolume = 1.5;
        string line = Kairos.App.Ipc.LiveLine(window.Audio);
        Assert.True(line.StartsWith("live ") && !line.Contains('\n'), "one pipe line");

        var live = Kairos.App.Ipc.ParseLive(line["live ".Length..]);
        Assert.Equal(0.25, live.Rows.Single(r => r.Id == window.Audio.Sources[0].Id).Volume, "a row's volume");
        Assert.Equal(true, live.Rows.Single(r => r.Id == window.Audio.Sources[1].Id).Muted, "a row's mute");
        Assert.Equal(1.5, live.MicVolume, "the together layout's volumes too");
        var engine = new AppSettings();
        engine.Audio.Layout = AudioLayout.Separate;
        engine.Normalize();
        live.SetOn(engine.Audio);
        Assert.True(engine.Audio.Sources[0].Volume == 0.25 && engine.Audio.Sources[1].Muted, "set on settings as they are sent");
    }

    [Test]
    public static void The_live_values_of_a_row_are_read_by_its_id()
    {
        var s = new AppSettings();
        s.Audio.Layout = AudioLayout.Separate;
        s.Normalize();
        s.Audio.Sources[3].Muted = true;
        s.Audio.Sources[3].Volume = 0.3;
        var live = LiveAudio.Of(s.Audio);
        Assert.Equal((0.3, true), live.For("other"), "the row's volume and mute");
        Assert.Equal((1.0, false), live.For("app:new"), "a row it does not know: as recorded");
    }

    /// <summary>
    /// libobs applies a source's volume after its filters: the part above full goes to the gain filter, before the
    /// limiter, so 200 % still never passes -1 dBFS.
    /// </summary>
    [Test]
    public static void Volumes_above_full_go_through_the_gain_before_the_limiter()
    {
        static string Shown((float Volume, double GainDb) split) => FormattableString.Invariant($"{split.Volume:0.##} {split.GainDb:0.##}");
        Assert.Equal("1 6.02", Shown(LiveAudio.Split(2.0)), "200 %: full on the source, +6 dB in the gain");
        Assert.Equal("1 3.52", Shown(LiveAudio.Split(1.5)), "150 %");
        Assert.Equal("1 0", Shown(LiveAudio.Split(1.0)), "100 %: nothing in the gain");
        Assert.Equal("0.5 0", Shown(LiveAudio.Split(0.5)), "below full: on the source, as before");
        Assert.Equal("1 6.02", Shown(LiveAudio.Split(3)), "past 200 %: held at 200 %");
        Assert.Equal("0 0", Shown(LiveAudio.Split(-1)), "below nothing: silent");
    }

    /// <summary>Noise suppression is off unless chosen (an old file and a new install alike) and builds the microphone again when switched.</summary>
    [Test]
    public static void Noise_suppression_starts_off_and_switching_it_rebuilds()
    {
        Assert.True(!new AppSettings().Audio.NoiseSuppression && !SettingsStore.NewInstall().Audio.NoiseSuppression, "off by default");
        var before = new AppSettings();
        var after = SettingsStore.Copy(before);
        after.Audio.NoiseSuppression = true;
        Assert.True(SettingsDiff.NeedsRebuild(before, after), "the microphone is built with its filter");
        Assert.True(SettingsStore.Deserialize(SettingsStore.Serialize(after)).Audio.NoiseSuppression, "kept in the settings file");
    }
}
