namespace Kairos.Engine;

/// <summary>
/// Makes a clip save that did not happen visible (it used to fail in silence): a press while instant replay is off,
/// paused, waiting for a game or just starting; a save OBS never finished writing; a file that came out empty or on a
/// full disk. Also says, now and then, that the clips' disk is nearly full. The engine shows what it reports (text keys).
/// </summary>
public sealed class SaveWatch
{
    /// <summary>What a save request found.</summary>
    public enum Request { Started, Off, Starting, Busy, NoRoom, Paused }

    /// <summary>Under this, a save is followed by a "low disk space" note.</summary>
    public const long LowDiskBytes = 10L << 30;

    /// <summary>
    /// A recording is stopped with this little left on its disk, while its file can still close properly (a user's ran
    /// 21 h 52 min until the disk was full).
    /// </summary>
    public static bool RecordingMustStop(long freeBytes) => freeBytes is >= 0 and < 1L << 30;

    /// <summary>Under this after a save, the disk ran out while the clip was written.</summary>
    public const long FullDiskBytes = 64L << 20;

    static readonly TimeSpan LowDiskEvery = TimeSpan.FromHours(6);

    DateTime? _since;
    TimeSpan _limit;
    DateTime _lowDiskSaid = DateTime.MinValue;
    DateTime? _askedLate; // the ask time of a save said "not saved", until it is reported written after all

    /// <summary>How long writing a save may take before it counts as failed: 30 s plus the buffer at 40 MB/s (a slow disk).</summary>
    public static TimeSpan WriteLimit(long bufferBytes) => TimeSpan.FromSeconds(30 + Math.Max(0, bufferBytes) / (40.0 * 1024 * 1024));

    /// <summary>
    /// Why instant replay could not save: turned off, paused by the user, waiting for a game, or <paramref name="failed"/>
    /// to start (the encoder would not open, for one).
    /// </summary>
    public static string OffReason(bool enabled, bool paused, bool waiting, bool failed = false) =>
        !enabled ? "toast.notSaved.off" : paused ? "toast.notSaved.paused" : waiting ? "toast.notSaved.waiting"
        : failed ? "toast.notSaved.failed" : "toast.notSaved.off";

    /// <summary>
    /// How long a save of the disk replay may take before it counts as failed: it always says how its save went, but writes
    /// in Windows's background mode, which a game loading from that disk can starve for minutes (audit, 2026-11-27: called
    /// failed at <see cref="WriteLimit"/>, an Exit or a rebuild then went while it was still written). Ten times longer:
    /// a write stuck past that is said, and Exit no longer waits for it.
    /// </summary>
    public static TimeSpan DiskWriteLimit(long bufferBytes) => WriteLimit(bufferBytes) * 10;

    /// <summary>The write limit of a save of the disk replay (<paramref name="onDisk"/>) or of the one in RAM.</summary>
    public static TimeSpan Limit(bool onDisk, long bufferBytes) => onDisk ? DiskWriteLimit(bufferBytes) : WriteLimit(bufferBytes);

    /// <summary>A save was asked for: the reason to show (a text key), or null.</summary>
    /// <param name="onDisk">The disk replay writes it (<see cref="DiskWriteLimit"/>).</param>
    public string? Requested(Request request, DateTime now, long bufferBytes, string? offReason, bool onDisk = false)
    {
        switch (request)
        {
            case Request.Started:
                _since = now;
                _askedLate = null;
                _limit = Limit(onDisk, bufferBytes);
                return null;
            case Request.Off:
                return offReason ?? "toast.notSaved.off";
            case Request.Starting:
                return "toast.notSaved.starting";
            case Request.NoRoom:
                return "toast.notSaved.disk";
            case Request.Busy:
                return "toast.notSaved.busy"; // pressed again while one is written: said, so the second moment is never taken as saved (audit 2026-11-28)
            case Request.Paused:
                return "toast.recordPaused"; // in RAM the replay shares the paused recording's encoders: nothing to save until it goes on
            default:
                return null;
        }
    }

    /// <summary>OBS says the clip is written: null when it looks right, else why it is not a clip.</summary>
    /// <param name="freeBytes">Free space left on the clip's disk, or -1 when unknown.</param>
    public string? Saved(long fileBytes, long freeBytes)
    {
        _since = null;
        if (fileBytes <= 0)
            return "toast.notSaved.write";
        if (freeBytes >= 0 && freeBytes < FullDiskBytes)
            return "toast.notSaved.disk";
        return null;
    }

    /// <summary>
    /// On the engine's tick: the reason, once, when a save was never finished: recording <paramref name="behind"/> a game
    /// (libobs writes a clip only once its encoder reaches the press, minutes late then), else a write that never ended.
    /// </summary>
    public string? Tick(DateTime now, bool behind = false)
    {
        if (_since is not { } since || now - since <= _limit)
            return null;
        _since = null;
        _askedLate = since;
        return behind ? "toast.notSaved.behind" : "toast.notSaved.write";
    }

    /// <summary>A save is being written (asked for, not reported yet).</summary>
    public bool Pending => _since != null;

    /// <summary>The pipeline was built again: the save it was writing is gone, and is not reported later as not written.</summary>
    public void Cancel() => _since = _askedLate = null;

    /// <summary>Call right after <see cref="Saved"/>: when this clip was said not saved already, the time it was asked for (once), else null.</summary>
    public DateTime? TakeLate()
    {
        var asked = _askedLate;
        _askedLate = null;
        return asked;
    }

    /// <summary>After a save: true when the disk is nearly full and that was not said in the last hours.</summary>
    public bool ShouldWarnLowDisk(long freeBytes, DateTime now)
    {
        if (freeBytes < 0 || freeBytes >= LowDiskBytes || now - _lowDiskSaid < LowDiskEvery)
            return false;
        _lowDiskSaid = now;
        return true;
    }

    /// <summary>Kept free beside a clip a save writes (NVIDIA's own floor): the system and the game keep room.</summary>
    public const long SaveMarginBytes = 300L << 20;

    /// <summary>A clip of <paramref name="clipBytes"/> fits on a disk with <paramref name="freeBytes"/> left (-1: unknown, tried).</summary>
    public static bool Fits(long freeBytes, long clipBytes) => freeBytes < 0 || freeBytes >= clipBytes + SaveMarginBytes;

    /// <summary>
    /// About how big a clip of the last <paramref name="heldSeconds"/> is: at the rate the disk ring was written
    /// (<paramref name="ringBytes"/> over <paramref name="ringSeconds"/>), never over the top bitrate's size; the top
    /// bitrate's size alone with no ring (in RAM) or under 5 s of it.
    /// </summary>
    public static long ClipBytes(long ringBytes, double ringSeconds, double heldSeconds, int maxKbps)
    {
        long top = (long)(maxKbps * 1000L / 8.0 * heldSeconds);
        return ringBytes > 0 && ringSeconds >= 5 ? Math.Min(top, (long)(ringBytes / ringSeconds * heldSeconds)) : top;
    }

    /// <summary>Free space on the disk holding <paramref name="path"/>, or -1 when it cannot be read.</summary>
    public static long FreeBytes(string path)
    {
        try
        {
            string? root = Path.GetPathRoot(Path.GetFullPath(path));
            return string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal) ? -1 : new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return -1;
        }
    }
}
