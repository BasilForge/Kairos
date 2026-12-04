namespace Kairos.Engine.Audio;

/// <summary>
/// Whether Windows can give one app's own sound (process loopback): Windows 10 version 2004 (build 19041, May 2020)
/// and later. Separate sources, an app's or a game's sound alone, and the "Other sounds" row all need it; on an older
/// Windows all of the PC's sound is recorded together.
/// </summary>
public static class ProcessAudioSupport
{
    public const int FirstBuild = 19041;

    /// <summary>This Windows (the tests set it to try an older one).</summary>
    public static bool Available { get; internal set; } = Environment.OSVersion.Version.Build >= FirstBuild;

    /// <summary>
    /// The first build where Windows gives every process's sound but one process tree (process loopback's exclude mode,
    /// Microsoft's documented minimum): "All PC sound" is then recorded without Kairos's own sound.
    /// </summary>
    public const int ExcludeFirstBuild = 20348;

    /// <summary>This Windows has the exclude mode (the tests set it).</summary>
    public static bool ExcludeAvailable { get; internal set; } = Environment.OSVersion.Version.Build >= ExcludeFirstBuild;

    /// <summary>Windows did not give the sound without Kairos in this session: the device is recorded from then on.</summary>
    internal static volatile bool ExcludeFailed;

    /// <summary>
    /// "All PC sound" on the Default device is recorded as every app's sound but Kairos's (its save sound never reaches
    /// the clip, so nothing is muted for it), only where that is what the device itself would record: this Windows has
    /// the exclude mode, it did not fail, spatial sound is off (with it on, Windows leaves a game's voices out of it, as out
    /// of one app's: <see cref="CoreAudio.SpatialSoundOn"/>), and no app plays on another
    /// playback device (the exclude mode takes every device: a second headset's chat, or a mixer app such as Sonar
    /// replaying every app, would be recorded, or twice). <paramref name="spatialOn"/> and <paramref name="othersOffDefault"/>
    /// ask Windows: asked last.
    /// </summary>
    public static bool WithoutKairos(Settings.AudioSettings a, Func<bool> spatialOn, Func<bool> othersOffDefault) =>
        ExcludeAvailable && !ExcludeFailed && a.Layout == Settings.AudioLayout.Together && a.System && a.SystemDevice is "" or "default"
        && !spatialOn() && !othersOffDefault();

    /// <summary>
    /// "All PC sound" from a playback device records Windows' default communications playback device too, in the same
    /// track, as SteelSeries Moments does (its Chat track): a game's voice chat can play there (Call of Duty's), where the
    /// device's own capture never hears it. Only when: the system sound is a device's own capture (every app's sound but
    /// Kairos's takes every device already: twice); the communications device is neither the one recorded nor Windows'
    /// default device ("Default" records that one; a chosen device leaves it out, music and all); it is no Bluetooth headset's call link (opening it drops the headset to call quality); it and the
    /// recorded device are not a virtual device and a real one (a mixer app's by its name, or any software sound card:
    /// Sonar, Voicemeeter, FxSound and THX Spatial play their devices' sound on the real one: twice); and an app other
    /// than Kairos has sound there. Windows is asked last, the slowest last.
    /// </summary>
    /// <param name="fromDevice">The system sound is a playback device's own capture.</param>
    /// <param name="systemDevice">The device chosen for it ("" or "default": Windows' default, <paramref name="defaultId"/>).</param>
    /// <param name="software">The device is a software sound card (<see cref="CoreAudio.Software"/>), asked when its name does not say.</param>
    /// <returns>The communications device to record, or null.</returns>
    public static string? CallsToRecord(bool fromDevice, string systemDevice, Func<string?> defaultId, Func<string?> callsId,
        Func<string, bool> handsFree, Func<string, string?> name, Func<string, bool> software, Func<string, bool> othersPlayOn)
    {
        if (!fromDevice || callsId() is not { } calls)
            return null;
        string? main = defaultId();
        if ((systemDevice is "" or "default" ? main : systemDevice) is not { } recorded || calls.Equals(main, StringComparison.OrdinalIgnoreCase)
            || calls.Equals(recorded, StringComparison.OrdinalIgnoreCase) || handsFree(calls))
            return null;
        bool Virtual(string id) => Mixed(name(id)) || software(id);
        return Virtual(calls) == Virtual(recorded) && othersPlayOn(calls) ? calls : null;
    }

    /// <summary>
    /// The communications device recorded beside Default (<see cref="CallsToRecord"/>) is now Windows' default device
    /// (<paramref name="defaultNow"/>: picked in the taskbar, or the one before it gone), which libobs's Default follows: it
    /// would be in the clip twice. A chosen device never follows Windows' default.
    /// </summary>
    public static bool CallsNowRecorded(string systemDevice, string callsId, string? defaultNow) =>
        systemDevice is "" or "default" && callsId.Equals(defaultNow, StringComparison.OrdinalIgnoreCase);

    /// <summary>A mixer app's device (<see cref="VirtualAudio.Classify"/>); a headset's own Game or Chat device is its hardware.</summary>
    static bool Mixed(string? name) => name != null && VirtualAudio.Classify(name) is { ChatApart: false };

    /// <summary>
    /// The system sound is one app's own (Windows' capture of a process's sound): the game's alone in Games and screen, the
    /// apps' alone in Apps, or each app on its own with a row that can hold a game (the game, an added app, Other sounds).
    /// With spatial sound on, Windows leaves a game's voices out of it and the Status page says so; it is never widened to
    /// all PC sound by itself, since whoever chose it keeps voice chat and the rest out of the clips.
    /// </summary>
    /// <param name="built">The mode the scene was built in (Apps with no app chosen records the screen).</param>
    public static bool OneAppsSound(Settings.AppSettings s, Settings.CaptureMode built) => s.Audio.Layout == Settings.AudioLayout.Separate
        ? s.Audio.Sources.Any(r => r.Kind is Settings.AudioSourceKind.Game or Settings.AudioSourceKind.App or Settings.AudioSourceKind.OtherSounds)
        : SceneRules.GameSoundOnly(s) || s.Audio.SourceAudioOnly && built == Settings.CaptureMode.Window;
}
