using System.Globalization;
using Kairos.App;

namespace Kairos.Ui;

/// <summary>What the Status page says: the instant replay card and the recording card.</summary>
public static class StatusLogic
{
    /// <summary>The instant replay card: offline | error | starting | paused | off | waiting | active. A recording has its own card.</summary>
    public static string ReplayState(StatusDto? status, bool replayEnabled)
    {
        if (status == null)
            return "offline";
        var e = status.Engine;
        if (status.Error != null && e?.BufferActive != true && e?.Recording != true)
            return "error";
        if (e == null)
            return "starting";
        if (!replayEnabled)
            return "off"; // a plain recorder: nothing kept in the background
        if (status.PausedByUser)
            return "paused";
        return status.WaitingForGame ? "waiting" : "active";
    }

    /// <summary>What encodes, as the Status page's badge names it: the graphics card ("AMD Radeon RX 6750 XT"), or the CPU.</summary>
    public static string EncoderName(Engine.EngineStatus engine) => engine switch
    {
        { Encoder: null or "" } => "",
        { EncoderGpu: { Length: > 0 } gpu } => string.Join(' ', gpu.Replace("(R)", "").Replace("(TM)", "").Replace("(tm)", "").Split(' ', StringSplitOptions.RemoveEmptyEntries)),
        { Encoder: var id } => Engine.EncoderCatalog.ById(id).Vendor switch
        {
            Engine.EncoderVendor.Software => Text.Get("load.cpu"),
            Engine.EncoderVendor.Nvidia => "NVIDIA NVENC",
            Engine.EncoderVendor.Amd => "AMD AMF",
            _ => "Intel Quick Sync",
        },
    };

    /// <summary>
    /// The Status page's one notice, or "": the first that holds, from what ruins or blocks clips (no sound, falling behind)
    /// down to information (a disk replay in RAM). <paramref name="deviceName"/> names a refused sound device as the
    /// Audio page does (libobs says "default", or an id).
    /// </summary>
    public static string CaptureWarning(Engine.EngineStatus? engine, Func<string, string>? deviceName = null) => engine switch
    {
        { NvidiaNote: { } nvidia } => Text.Get(nvidia),
        { AudioDeviceTrouble: { } device } => Text.Format("status.audioDevice", deviceName?.Invoke(device) ?? device),
        { Behind: true } => Text.Get("status.behind"),
        { CaptureNotice: { } key } => Text.Get(key),
        { CardFailed: true } => Text.Get("status.cardFailed"),
        { CameraBusy: true } => Text.Get("status.cameraBusy"),
        { EncoderFallback: { } wanted, Encoder: { } id } => Text.Format("status.encoderFallback", Text.Ltr(Engine.EncoderCatalog.Describe(Engine.EncoderCatalog.ById(id))), Text.Ltr(wanted)),
        { NoHdr: true } => Text.Get("status.noHdr"),
        { SpatialSound: true } => Text.Get("status.spatialSound"),
        { DiskFellBack: true } => Text.Get("status.diskReplayFailed"),
        _ => "",
    };

    /// <summary>
    /// The line under the instant replay title: what to try when it could not start (in the user's language; libobs's own
    /// words go to the log), or how to turn it on (the hotkeys sit in the buttons).
    /// </summary>
    public static string ReplayDetail(string state) => state switch
    {
        "error" => Text.Get("fix.closeRecorders"),
        "off" => Text.Get("status.offHint"),
        _ => "",
    };

    /// <summary>The recording card: idle | recording | paused.</summary>
    public static string RecordState(StatusDto? status) => status?.Engine is { Recording: true } e
        ? e.RecordingPaused ? "paused" : "recording"
        : "idle";

    /// <summary>"12:34 • 1.2 GB": how long the recording is (without its pauses) and how big so far.</summary>
    public static string RecordingDetail(double seconds, long bytes) =>
        Text.Ltr($"{Text.Duration((int)seconds)} • {Size(bytes)}");

    public static string Size(long bytes) => bytes >= 1L << 30
        ? (bytes / (double)(1L << 30)).ToString("0.0", CultureInfo.InvariantCulture) + " " + Text.Get("unit.gb")
        : $"{bytes >> 20} {Text.Get("unit.mb")}";
}
