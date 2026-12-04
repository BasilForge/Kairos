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
    public static void Rows_survive_a_round_trip_and_built_ins_come_only_into_an_empty_list()
    {
        var s = new AppSettings();
        s.Audio.Layout = AudioLayout.Separate;
        s.Normalize();
        s.Audio.Sources.Add(new AudioSource { Id = "app:spotify", Kind = AudioSourceKind.App, Target = "Spotify", Volume = 0.4 });
        s.Audio.Sources.RemoveAll(r => r.Kind is AudioSourceKind.Discord or AudioSourceKind.Microphone);
        var back = SettingsStore.Deserialize(SettingsStore.Serialize(s));
        back.Normalize();
        Assert.True(back.Audio.Sources.All(r => r.Kind is not (AudioSourceKind.Microphone or AudioSourceKind.Discord)), "removed rows stay removed");
        var spotify = back.Audio.Sources.Single(r => r.Id == "app:spotify");
        Assert.True(spotify.Target == "Spotify" && spotify.Volume == 0.4, "an added app row as it was");
    }

    [Test]
    public static void A_removed_built_in_row_stays_removed()
    {
        var s = new AppSettings();
        s.Audio.Layout = AudioLayout.Separate;
        s.Normalize();
        s.Audio.Sources.RemoveAll(r => r.Kind is AudioSourceKind.OtherSounds or AudioSourceKind.Microphone);
        s.Normalize();
        Assert.Equal("Game,Discord", string.Join(",", s.Audio.Sources.Select(r => r.Kind)), "neither comes back");
        s.Audio.Sources.Clear();
        s.Normalize();
        Assert.Equal("Microphone,Game,Discord,OtherSounds", string.Join(",", s.Audio.Sources.Select(r => r.Kind)), "an empty list gets the four built-ins");
    }

    [Test]
    public static void More_than_five_rows_are_kept()
    {
        var s = new AppSettings();
        s.Audio.Layout = AudioLayout.Separate;
        s.Normalize();
        for (int i = 1; i <= 3; i++)
            s.Audio.Sources.Add(new AudioSource { Id = "app:a" + i, Kind = AudioSourceKind.App, Target = "a" + i });
        s.Normalize();
        var back = SettingsStore.Deserialize(SettingsStore.Serialize(s));
        back.Normalize();
        Assert.Equal("mic,game,discord,app:a1,app:a2,app:a3,other", string.Join(",", back.Audio.Sources.Select(r => r.Id)), "seven rows, in order");
    }

    [Test]
    public static void The_new_row_fields_round_trip_and_are_clamped()
    {
        var s = new AppSettings();
        s.Audio.Layout = AudioLayout.Separate;
        s.Normalize();
        var mic = s.Audio.Sources[0];
        (mic.Name, mic.Track, mic.NoiseSuppression, mic.NoiseGate, mic.OffsetMs) = ("My mic", 3, true, true, 120);
        var back = SettingsStore.Deserialize(SettingsStore.Serialize(s));
        back.Normalize();
        var row = back.Audio.Sources[0];
        Assert.True(row is { Name: "My mic", Track: 3, NoiseSuppression: true, NoiseGate: true, OffsetMs: 120 }, "kept");
        row.Track = 9;
        row.OffsetMs = 5000;
        back.Audio.Sources[1].OffsetMs = -2000;
        back.Normalize();
        Assert.True(row.Track == 0 && row.OffsetMs == 2000 && back.Audio.Sources[1].OffsetMs == -950, "out of range: automatic, 2000, -950");
    }

    [Test]
    public static void A_1_2_3_file_moves_noise_suppression_onto_the_microphone_row()
    {
        string json = """
            { "version": 4, "audio": { "layout": "Separate", "noiseSuppression": true, "sources": [
              { "id": "mic", "kind": "Microphone" }, { "id": "game", "kind": "Game" }, { "id": "discord", "kind": "Discord" },
              { "id": "app:spotify", "kind": "App", "target": "Spotify" }, { "id": "other", "kind": "OtherSounds" } ] } }
            """;
        var s = SettingsStore.Deserialize(json);
        s.Upgrade(false, s.Capture?.Mode ?? CaptureMode.Screen);
        s.Normalize();
        Assert.True(s.Audio.Sources[0].NoiseSuppression, "the microphone row has it");
        Assert.Equal("mic,game,discord,app:spotify,other", string.Join(",", s.Audio.Sources.Select(r => r.Id)), "rows and order as they were");
        Assert.True(s.Audio.Sources.Skip(1).All(r => !r.NoiseSuppression), "no other row");
        Assert.Equal(AppSettings.CurrentVersion, s.Version, "now current");
    }

    [Test]
    public static void The_first_separate_rows_keep_noise_suppression_on_the_microphone()
    {
        var s = new AppSettings();
        s.Audio.Layout = AudioLayout.Together;
        s.Audio.NoiseSuppression = true;
        s.Normalize();
        s.Audio.Layout = AudioLayout.Separate; // as the Audio page's switch does
        s.Normalize();
        Assert.True(s.Audio.Sources.Single(r => r.Kind == AudioSourceKind.Microphone).NoiseSuppression, "the microphone row has it");
        Assert.True(s.Audio.Sources.Where(r => r.Kind != AudioSourceKind.Microphone).All(r => !r.NoiseSuppression), "no other row");
        var off = new AppSettings();
        off.Audio.Layout = AudioLayout.Separate;
        off.Normalize();
        Assert.True(off.Audio.Sources.All(r => !r.NoiseSuppression), "off stays off");
    }

    [Test]
    public static void Delay_and_other_sounds_lists_are_live_track_name_and_filters_rebuild()
    {
        var before = new AppSettings();
        before.Audio.Layout = AudioLayout.Separate;
        before.Normalize();
        static AppSettings Edit(AppSettings from, Action<AppSettings> change)
        {
            var copy = SettingsStore.Copy(from);
            change(copy);
            return copy;
        }
        Assert.True(!SettingsDiff.NeedsRebuild(before, Edit(before, e => e.Audio.Sources[0].OffsetMs = 200)), "delay is live");
        Assert.True(!SettingsDiff.NeedsRebuild(before, Edit(before, e => e.Audio.OtherLeftOut.Add("Spotify"))), "left out is live");
        Assert.True(!SettingsDiff.NeedsRebuild(before, Edit(before, e => e.Audio.OtherKeptIn.Add("WaveLink"))), "kept in is live");
        Assert.True(SettingsDiff.NeedsRebuild(before, Edit(before, e => e.Audio.Sources[0].Track = 4)), "track");
        Assert.True(SettingsDiff.NeedsRebuild(before, Edit(before, e => e.Audio.Sources[0].Name = "Me")), "name");
        Assert.True(SettingsDiff.NeedsRebuild(before, Edit(before, e => e.Audio.Sources[0].NoiseSuppression = true)), "noise suppression");
        Assert.True(SettingsDiff.NeedsRebuild(before, Edit(before, e => e.Audio.Sources[0].NoiseGate = true)), "noise gate");
        Assert.True(SettingsDiff.NeedsRebuild(before, Edit(before, e => e.Audio.Sources[0].Target = "other-device")), "device");
    }

    [Test]
    public static void Mixer_apps_start_left_out_and_can_be_kept_in()
    {
        var a = new AudioSettings();
        Assert.True(a.LeavesOut("WaveLink"), "a mixer app starts left out");
        a.OtherKeptIn.Add("WaveLink");
        Assert.True(!a.LeavesOut("WaveLink"), "put back");
        Assert.True(!a.LeavesOut("Spotify"), "an ordinary app is heard");
        a.OtherLeftOut.Add("Spotify");
        Assert.True(a.LeavesOut("spotify"), "the user's choice, any case");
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
        Assert.Equal((0.3, true, 0), live.For("other"), "the row's volume, mute and delay");
        Assert.Equal((1.0, false, 0), live.For("app:new"), "a row it does not know: as recorded");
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
