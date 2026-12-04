namespace Kairos.Engine;

/// <summary>
/// The encoders that could not start this session (an AMD driver without OpenCL fails every AMF encoder): each one is
/// left out of the next pick, down <see cref="EncoderCatalog.Pick"/>'s order to x264, which runs anywhere.
/// </summary>
public sealed class EncoderFallback
{
    readonly List<string> _excluded;
    /// <summary>
    /// NVIDIA's encoders tried without B-frames this run: never kept, as one passing failure (a full graphics card memory,
    /// a driver reset) cost B-frames until the driver changed. A card before Turing has none in HEVC by its name
    /// (<see cref="SmartSetup.Limited"/>).
    /// </summary>
    readonly List<string> _noBFrames = [];
    readonly List<string> _noHdr;
    /// <summary>
    /// AMD's encoders tried without their bitrate cap this run (<see cref="EncoderCatalog.RetriesLighter"/>): never kept, as one
    /// failed start (a driver reset, a busy card) would leave every later clip at AMF's own 30 Mbps peak.
    /// </summary>
    readonly List<string> _lighterThisRun = [];
    /// <summary>When each encoder was left out this run, and how often each was tried again (<see cref="Forgive"/>).</summary>
    readonly Dictionary<string, DateTime> _excludedAt = [];
    readonly Dictionary<string, int> _retries = [];

    public EncoderFallback() : this([], [])
    {
    }

    /// <summary>
    /// What failed on this PC before (kept with its hardware), so it is not tried again at each start. A failure this run
    /// is left out for this run only (the keeper decides what it keeps); an encoder that could not start in HDR goes into
    /// the keeper's list (<see cref="App.HardwareState.NoHdr"/>), so the next launch records SDR on it from the start.
    /// </summary>
    public EncoderFallback(IEnumerable<string> failed, List<string> noHdr)
    {
        _excluded = [.. failed];
        _noHdr = noHdr;
    }

    /// <summary>The encoders that failed with B-frames this run (AMD's: with its cap too).</summary>
    public IReadOnlyCollection<string> WithoutBFrames => [.. _noBFrames, .. _lighterThisRun];

    /// <summary>The encoder failed with B-frames once: it is tried again without them.</summary>
    public bool NoBFrames(string id) => _noBFrames.Contains(id) || _lighterThisRun.Contains(id);

    /// <summary>The ids that failed, in order.</summary>
    public IReadOnlyList<string> Excluded => _excluded;

    /// <summary>The encoder ids still worth picking from.</summary>
    public IReadOnlyList<string> Usable(IReadOnlyList<string> ids) => [.. ids.Where(id => !_excluded.Contains(id))];

    /// <summary>An HDR clip could not start on <paramref name="id"/> (a card without 10-bit encoding): SDR on it, said on the Status page.</summary>
    public bool NoHdr(string id) => _noHdr.Contains(id);

    /// <summary>The encoders that could not start in HDR, here or in a run before (<see cref="HdrVideo.TenBit"/> skips them).</summary>
    public IReadOnlyCollection<string> WithoutHdr => _noHdr;

    /// <summary>
    /// Notes that <paramref name="id"/> could not start: true when another try is worth it, first the same encoder without
    /// B-frames when it had them (NVIDIA's; AMD's without its cap too), for this run, then in SDR when it was
    /// <paramref name="hdr"/> (kept, unless it fails in SDR too), then the next encoder.
    /// </summary>
    public bool Failed(string id, bool withBFrames = false, bool hdr = false, DateTime? now = null)
    {
        if (withBFrames && !NoBFrames(id))
        {
            (EncoderCatalog.ById(id).Vendor == EncoderVendor.Amd ? _lighterThisRun : _noBFrames).Add(id);
            return true;
        }
        _lighterThisRun.Remove(id); // it failed without its cap too, so the cap was not why: the next try has it again
        if (hdr && !NoHdr(id))
        {
            _noHdr.Add(id);
            return true;
        }
        if (!hdr)
            _noHdr.Remove(id); // it failed in SDR too, so HDR was not why (a full card, NVENC's session limit): HDR again next launch
        if (id == EncoderCatalog.X264 || _excluded.Contains(id))
            return false;
        _excluded.Add(id);
        _excludedAt[id] = now ?? DateTime.UtcNow;
        return true;
    }

    /// <summary>The user picked <paramref name="codec"/>: its encoders left out are tried again (true when one was).</summary>
    public bool Retry(Kairos.Settings.VideoCodec codec)
    {
        bool any = false;
        foreach (string id in EncoderCatalog.IdsOf(codec))
        {
            _excludedAt.Remove(id);
            any |= _excluded.Remove(id);
        }
        return any;
    }

    /// <summary>How often <paramref name="id"/> was tried again this run after failing.</summary>
    public int Retries(string id) => _retries.GetValueOrDefault(id);

    /// <summary>How long an encoder is left out before its next try: half an hour, twice as long each time, a day at most.</summary>
    public static TimeSpan Wait(int retries) => TimeSpan.FromMinutes(Math.Min(24 * 60, 30 * Math.Pow(2, Math.Min(retries, 10))));

    /// <summary>
    /// The encoders left out this run long enough ago may be picked again (a driver reset or a full graphics card passes;
    /// a run used to stay on x264 until Kairos restarted). True when one may. Those that failed in earlier runs wait for
    /// the kept state's week; B-frame limits stay for the run, HDR ones with the hardware.
    /// </summary>
    public bool Forgive(DateTime now)
    {
        var due = _excludedAt.Where(e => now - e.Value >= Wait(Retries(e.Key))).Select(e => e.Key).ToList();
        foreach (string id in due)
        {
            _excluded.Remove(id);
            _excludedAt.Remove(id);
            _retries[id] = Retries(id) + 1;
        }
        return due.Count > 0;
    }
}

/// <summary>
/// libobs's sound buffering, read from its log lines: it grows when a source's sound comes late (a microphone that
/// stutters as it starts took it to the 960 ms limit in a second, once in a user's 78 runs) and never shrinks for the
/// life of the process. Past half a second every clip's sound ends that much early, and at the limit late sound is cut.
/// </summary>
public sealed class AudioBuffering
{
    const string Total = "total audio buffering is now ";
    volatile int _ms;
    volatile bool _maxed;

    /// <summary>The total in milliseconds: 0 until libobs adds some.</summary>
    public int Ms => _ms;

    /// <summary>libobs reached its own limit ("Max audio buffering reached!").</summary>
    public bool Maxed => _maxed;

    /// <summary>Grown far enough to be worth a new engine, which starts from none.</summary>
    public bool HealDue => _maxed || _ms >= 500;

    /// <summary>A libobs log line that names its sound buffering (its audio thread calls this).</summary>
    public void Note(string line)
    {
        if (line.StartsWith("Max audio buffering reached", StringComparison.Ordinal))
            _maxed = true;
        else if (line.IndexOf(Total, StringComparison.Ordinal) is var at and >= 0)
        {
            int from = at + Total.Length, to = from;
            while (to < line.Length && char.IsAsciiDigit(line[to]))
                to++;
            if (int.TryParse(line.AsSpan(from, to - from), out int ms))
                _ms = ms;
        }
    }
}

/// <summary>
/// A sound device libobs could not open, read from its log lines: WASAPI refuses a Bluetooth headset in hands-free
/// mode (0x88890008) and libobs retries every 3 s for ever, in silence.
/// </summary>
public sealed class AudioDeviceTrouble
{
    const string System = "(source: Desktop audio)";

    /// <summary>The system-sound device that could not start (its name once libobs says it), or null while it runs.</summary>
    public string? SystemDevice { get; private set; }

    /// <summary>A libobs log line: true when it says the system-sound device failed.</summary>
    public bool Note(string line)
    {
        if (!line.EndsWith(System, StringComparison.Ordinal))
            return false;
        if (line.StartsWith("WASAPI: Device '", StringComparison.Ordinal) && line.Contains("failed to start", StringComparison.Ordinal))
        {
            SystemDevice = Quoted(line);
            return true;
        }
        if (line.StartsWith("Device '", StringComparison.Ordinal) && line.Contains("invalidated", StringComparison.Ordinal) && SystemDevice != null)
        {
            SystemDevice = Quoted(line);
            return true;
        }
        if (line.Contains("] initialized", StringComparison.Ordinal))
            SystemDevice = null;
        return false;
    }

    static string? Quoted(string line)
    {
        int a = line.IndexOf('\''), b = a < 0 ? -1 : line.IndexOf('\'', a + 1);
        return a >= 0 && b > a ? line[(a + 1)..b] : null;
    }
}
