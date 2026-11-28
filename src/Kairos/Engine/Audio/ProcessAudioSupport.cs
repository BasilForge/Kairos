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
    /// the exclude mode, it did not fail, and no app plays on another
    /// playback device (the exclude mode takes every device: a second headset's chat, or a mixer app such as Sonar
    /// replaying every app, would be recorded, or twice). <paramref name="othersOffDefault"/> asks Windows: asked last.
    /// </summary>
    public static bool WithoutKairos(Settings.AudioSettings a, Func<bool> othersOffDefault) =>
        ExcludeAvailable && !ExcludeFailed && a.Layout == Settings.AudioLayout.Together && a.System && a.SystemDevice is "" or "default"
        && !othersOffDefault();
}
