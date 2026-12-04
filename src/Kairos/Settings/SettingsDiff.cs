namespace Kairos.Settings;

/// <summary>Decides whether a settings change has to rebuild the capture pipeline (which empties the replay buffer).</summary>
public static class SettingsDiff
{
    public static bool NeedsRebuild(AppSettings before, AppSettings after) => PipelineKey(before) != PipelineKey(after);

    /// <summary>
    /// The window's changes over the file as it is now: each section (Capture, Video, Audio...) that differs between what
    /// the window last saved (<paramref name="saved"/>) and what it holds (<paramref name="edited"/>) goes over the file's
    /// (<paramref name="disk"/>); every other section keeps what another writer (the engine) put there meanwhile.
    /// </summary>
    public static AppSettings Merge(AppSettings saved, AppSettings edited, AppSettings disk)
    {
        var merged = SettingsStore.Copy(disk);
        var mine = SettingsStore.Copy(edited);
        foreach (var section in typeof(AppSettings).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
            if (section.CanWrite && Json(section.GetValue(saved)) != Json(section.GetValue(edited)))
                section.SetValue(merged, section.GetValue(mine));
        merged.Normalize();
        return merged;
    }

    static string Json(object? section) => System.Text.Json.JsonSerializer.Serialize(section);

    /// <summary>
    /// What the window writes at once: <paramref name="edited"/> whole when nothing in it needs a rebuild against
    /// <paramref name="saved"/>; else <paramref name="saved"/> with only the live parts of <paramref name="edited"/> (the
    /// rest waits for Save).
    /// </summary>
    public static AppSettings LiveSave(AppSettings saved, AppSettings edited)
    {
        var written = NeedsRebuild(saved, edited) ? TakeLive(SettingsStore.Copy(saved), SettingsStore.Copy(edited)) : SettingsStore.Copy(edited);
        written.Normalize();
        return written;
    }

    /// <summary>
    /// The settings with everything the pipeline ignores (<see cref="TakeLive"/>) at its defaults: the engine sets those on
    /// the running pipeline. Smart Save on/off stays where it opens the microphone, and the clips folder's drive where the
    /// replay's ring follows it.
    /// </summary>
    static string PipelineKey(AppSettings s)
    {
        var neutral = new AppSettings();
        // The same rows, at 1, not muted and with no delay; the rest (device, name, track, filters) stays as the copy of s has it: it is built.
        neutral.Audio.Sources = [.. s.Audio.Sources.Select(r => new AudioSource { Id = r.Id })];
        var key = TakeLive(SettingsStore.Copy(s), neutral);
        key.General.OnlyWhenGaming = Engine.SceneRules.PausesWithoutGame(s); // whether the replay waits for a game
        key.Voice.Enabled = VoiceOpensMic(s.Audio) && s.Voice.Enabled;
        key.Output.Folder = RingDrive(s.Replay, s.Output.Folder);
        if (!s.Camera.Enabled)
            key.Camera = new CameraSettings(); // a camera that is off builds nothing: its choices wait for it
        return SettingsStore.Serialize(key);
    }

    /// <summary>
    /// The parts set on the running engine without a rebuild, from <paramref name="from"/> onto <paramref name="to"/> (both
    /// throwaway copies: they share objects afterwards). The one list both directions use, so they can never drift apart.
    /// </summary>
    static AppSettings TakeLive(AppSettings to, AppSettings from)
    {
        to.Hotkeys = from.Hotkeys;
        bool onlyWhenGaming = to.General.OnlyWhenGaming; // starts or ends the game watcher: a rebuild
        to.General = from.General;
        to.General.OnlyWhenGaming = onlyWhenGaming;
        bool voiceOn = to.Voice.Enabled;
        to.Voice = from.Voice;
        if (VoiceOpensMic(to.Audio))
            to.Voice.Enabled = voiceOn;
        to.Share = from.Share;
        // The camera's place, size, shape and green screen are set on the running scene.
        to.Camera = to.Camera with { X = from.Camera.X, Y = from.Camera.Y, Size = from.Camera.Size, Shape = from.Camera.Shape,
            GreenScreen = from.Camera.GreenScreen, KeyColor = from.Camera.KeyColor };
        // The cursor is set on the running captures: building them again let a game left with Alt+Tab go for good.
        to.Capture.CaptureCursor = from.Capture.CaptureCursor;
        // Read when a clip is saved, never by the captures.
        to.Output.PerAppFolders = from.Output.PerAppFolders;
        to.Output.MaxFolderGb = from.Output.MaxFolderGb;
        to.Output.FreeLocalCopies = from.Output.FreeLocalCopies;
        // The replay is told its new folder; its ring moves only with a rebuild.
        if (RingDrive(to.Replay, to.Output.Folder) == RingDrive(to.Replay, from.Output.Folder))
            to.Output.Folder = from.Output.Folder;
        LiveAudio.Of(from.Audio).SetOn(to.Audio);
        to.Audio.OtherLeftOut = from.Audio.OtherLeftOut; // Other sounds' left-out apps are set on the running source
        to.Audio.OtherKeptIn = from.Audio.OtherKeptIn;
        // Instant replay on/off only starts or stops the buffer; a rebuild would also end a full recording.
        to.Replay.Enabled = from.Replay.Enabled;
        to.Replay.FreshAfterSave = from.Replay.FreshAfterSave; // read when a clip is saved
        to.Colours = from.Colours; // the screens' colours and the capture's colour filter are set on the running engine
        to.Filters = from.Filters; // the window writes the games' filter files itself
        to.Trophies = from.Trophies; // the trophy watcher starts or stops on the running engine
        to.Appearance = from.Appearance; // the window recolours itself
        return to;
    }

    /// <summary>Smart Save on needs a microphone source the pipeline has not built (all sound together with the microphone off, or no Microphone row).</summary>
    static bool VoiceOpensMic(AudioSettings a) => (a.Layout == AudioLayout.Together && !a.Mic) || Engine.Audio.RowAudio.NeedsListenOnlyMic(a, voiceOn: true);

    /// <summary>The drive of a ring that follows the clips folder (on the disk, no drive chosen), else "".</summary>
    static string RingDrive(ReplaySettings r, string folder) =>
        r.OnDisk && r.DiskDrive == null ? (Path.GetPathRoot(folder) ?? "").TrimEnd('\\').ToUpperInvariant() : "";
}
