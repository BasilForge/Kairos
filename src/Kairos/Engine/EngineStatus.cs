using Kairos.Settings;

namespace Kairos.Engine;

/// <summary>What Automatic records with: the encoder, the GPU (or the CPU) it runs on, the picture's height, the rate and quality.</summary>
public sealed record AutoPick(string Encoder, string Device, int Height, int Fps, QualityPreset Quality);

public sealed record EngineStatus(
    bool BufferActive,
    bool Recording,
    double Fps,
    uint LaggedFrames,
    uint SkippedFrames,
    uint TotalFrames,
    int BufferSeconds,
    int BufferTargetSeconds,
    string Encoder,
    int Width,
    int Height,
    long WorkingSetMb,
    int EstimatedBufferMb,
    string ClipsFolder,
    bool FolderFellBack,
    string? LastError,
    bool RecordingPaused = false,
    double RecordingSeconds = 0,
    long RecordingBytes = 0,
    string? CaptureNotice = null,
    /// <summary>Separate sources: the rows this engine captures that hear nothing now (no game, the app closed). Only
    /// rows it has: a row chosen on the page but not saved yet, or any row while sound is recorded together, is not one.</summary>
    IReadOnlyList<string>? QuietAudioRows = null,
    /// <summary>The codec the user chose when another encoder records instead (its encoder could not start), else null.</summary>
    string? EncoderFallback = null,
    /// <summary>The system-sound device Windows refuses, else null.</summary>
    string? AudioDeviceTrouble = null,
    /// <summary>Automatic: what it records with; null when the user chose.</summary>
    AutoPick? Auto = null,
    /// <summary>NVENC called the NVIDIA driver outdated: the note's key, else null.</summary>
    string? NvidiaNote = null,
    /// <summary>The camera is on (its light too) and gives a picture: the Status page's mark.</summary>
    bool CameraOn = false,
    /// <summary>The replay was asked for on the disk but is in RAM (no room, the drive missing, a write failed).</summary>
    bool DiskFellBack = false,
    /// <summary>Still falling behind with no lighter step to come (<see cref="LagRelief.Warn"/>): only the user can help now.</summary>
    bool Behind = false,
    /// <summary>
    /// Pictures libobs rendered this session, what <see cref="LaggedFrames"/> is out of (both run for the whole session;
    /// <see cref="SkippedFrames"/> and <see cref="TotalFrames"/> are the encoder's, each pipeline's own).
    /// </summary>
    uint RenderedFrames = 0,
    /// <summary>Separate sources: the quiet rows whose app plays on a device added as a row, heard there (row id, device id).</summary>
    IReadOnlyDictionary<string, string>? AudioRowsHeardOn = null,
    /// <summary>Separate sources: the app rows (the game, Discord, an added app) whose process sound cannot be captured.</summary>
    IReadOnlyList<string>? FailedAudioRows = null,
    /// <summary>The chosen clips folder refused Kairos in a place security apps guard: clips go to <see cref="ClipsFolder"/> instead.</summary>
    bool FolderBlocked = false,
    /// <summary>No folder takes clips (<see cref="ClipsFolder"/> is the chosen one, which refuses them too).</summary>
    bool FolderUnusable = false,
    /// <summary>The camera is open but gives no picture (another app may hold it); Kairos keeps trying.</summary>
    bool CameraBusy = false,
    /// <summary>
    /// Spatial sound (Windows Sonic, Dolby Atmos or DTS) is on while one app's own sound is recorded (the game's, the apps',
    /// or each app on its own): Windows leaves a game's voices out of it.
    /// </summary>
    bool SpatialSound = false,
    /// <summary>Separate sources: the apps Other sounds hears now, and those with sound the leave-out rule keeps out of it.</summary>
    IReadOnlyList<Audio.OtherApp>? OtherApps = null,
    /// <summary>The graphics card that encodes (libobs's, when it is the encoder's), or null: the processor, or another card.</summary>
    string? EncoderGpu = null,
    /// <summary>The processor records because the graphics card's encoder could not start (this run or before).</summary>
    bool CardFailed = false,
    /// <summary>HDR clips on and the screen in HDR, but the clip is SDR: the card's encoders could not start in HDR.</summary>
    bool NoHdr = false)
{
    /// <summary>The four counters as the lag guard reads them.</summary>
    public FrameCount Frames => new(LaggedFrames, RenderedFrames, SkippedFrames, TotalFrames);
}
