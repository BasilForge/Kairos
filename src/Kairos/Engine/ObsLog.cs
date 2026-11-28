using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Kairos.Native;

namespace Kairos.Engine;

/// <summary>Routes libobs and Kairos log lines into one file per run (<see cref="LogWriter"/>), old ones cleared (<see cref="LogFiles"/>).</summary>
public static class ObsLog
{
    const ulong StandardSnprintfBehavior = 0x2;

    static LogWriter? _log;
    static ObsLogHandler? _handler;

    /// <summary>This run's log (made at its first line).</summary>
    public static string? CurrentPath { get; private set; }

    public static string FileName(DateTime time, string prefix = "kairos", string extension = ".log") =>
        $"{prefix}-{time.ToString("yyyy-MM-dd HH-mm-ss", System.Globalization.CultureInfo.InvariantCulture)}{extension}";

    /// <param name="prefix">"kairos" for the engine; "settings" for the settings window.</param>
    /// <param name="box">The engine: this run's black box beside its log (<see cref="BoxLog"/>).</param>
    public static void Open(string logDir, string prefix = "kairos", bool box = false)
    {
        if (_log != null)
            return;
        Directory.CreateDirectory(logDir);
        // The black box's read-outs (blackbox-*.log) share the logs' budget.
        var logs = new DirectoryInfo(logDir).GetFiles("*.log").Select(f => (f.FullName, f.Length, f.LastWriteTimeUtc));
        foreach (string old in LogFiles.ToDelete(logs, DateTime.UtcNow))
        {
            try { File.Delete(old); } catch (IOException) { } catch (UnauthorizedAccessException) { } // the other process's own
        }

        var time = DateTime.Now;
        CurrentPath = Path.Combine(logDir, FileName(time, prefix));
        if (box)
            _boxLog = new BoxLog(logDir, time);
        _log = new LogWriter(CurrentPath, tick: box ? OnWriterTick : null);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Flush();
    }

    static BoxLog? _boxLog;
    static string? _readOutWhy;
    static DateTime _boxFlushed;

    /// <summary>
    /// The black box's new records into this run's blackbox-&lt;time&gt;.log now, on the caller's thread (a disk write: only
    /// where that is fine). Without <paramref name="always"/>, at most once per 10 minutes (<see cref="BoxLog.ReadOut"/>).
    /// </summary>
    public static void ReadOut(string why, bool always = false) => _boxLog?.ReadOut(why, always);

    /// <summary>A read-out asked of the log writer's thread (lowest priority): returns at once, from any thread.</summary>
    public static void ReadOutSoon(string why)
    {
        if (_boxLog == null)
            return;
        Interlocked.CompareExchange(ref _readOutWhy, why, null); // the first reason asked is kept
        _log?.Wake();
    }

    /// <summary>The last run's box, left by a crash, a kill or a power cut, read out into that run's own file.</summary>
    public static void ReadOutPrevious(string logDir)
    {
        if (_boxLog is { } box)
            BoxLog.ReadOutPrevious(logDir, box.BoxPath);
    }

    /// <summary>A stats record (<see cref="App.LogLines.Stats"/>): the black box's only.</summary>
    public static void Stats(string line) => _boxLog?.Line('t', ThreadName(), line);

    /// <summary>Whether a line of <paramref name="level"/> asks for a read-out: errors only (warnings come by the dozen).</summary>
    internal static bool ReadsOut(string level) => level is "error" or "obs-error";

    /// <summary>On the log writer's thread after each write and every 5 s: a read-out asked for, and the box's pages to the disk.</summary>
    static void OnWriterTick()
    {
        if (Interlocked.Exchange(ref _readOutWhy, null) is { } why)
            ReadOut(why);
        if (DateTime.UtcNow - _boxFlushed >= TimeSpan.FromSeconds(5))
        {
            _boxFlushed = DateTime.UtcNow;
            _boxLog?.Box?.Flush();
        }
    }

    static string ThreadName() => Environment.CurrentManagedThreadId == WindowThreadId ? "window"
        : Thread.CurrentThread.Name ?? "t" + Environment.CurrentManagedThreadId;

    /// <summary>The window thread's managed id (the engine sets it at its start): its records say "window", its steps are watched.</summary>
    public static volatile int WindowThreadId;

    sealed record StepNow(string What, long Ticks, StepNow? Before);
    static volatile StepNow? _windowStep;

    /// <summary>What the window thread is in the middle of, and since when (UTC); null outside every step.</summary>
    public static (string What, DateTime Since)? WindowStep => _windowStep is { } s ? (s.What, new DateTime(s.Ticks, DateTimeKind.Utc)) : null;

    /// <summary>
    /// A call that can block for long begins ("rebuild: letting the encoders go"): a record in the black box, and on the
    /// window thread its step until the returned scope ends, so a stuck window thread says where it was.
    /// </summary>
    public static StepScope Step(string what)
    {
        _boxLog?.Line('s', ThreadName(), what);
        if (Environment.CurrentManagedThreadId != WindowThreadId)
            return default;
        _windowStep = new StepNow(what, DateTime.UtcNow.Ticks, _windowStep);
        return new StepScope(true);
    }

    /// <summary>The end of a <see cref="Step"/>: the window thread is back in the step it was in before.</summary>
    public readonly struct StepScope(bool window) : IDisposable
    {
        public void Dispose()
        {
            if (window && _windowStep is { } step)
                _windowStep = step.Before;
        }
    }

    /// <summary>Every line said so far into the file, on this thread (before the process ends: a crash, a kill).</summary>
    public static void Flush() => _log?.Flush();

    public static void HookLibobs()
    {
        _handler = OnObsLog;
        Obs.base_set_log_handler(_handler, IntPtr.Zero);
    }

    public static void Info(string message) => Write("info", message);
    public static void Warn(string message) => Write("warn", message);
    public static void Error(string message) => Write("error", message);

    static void Write(string level, string message)
    {
        _boxLog?.Line('l', ThreadName(), $"[{level}] {message}");
        _log?.Add(level, message);
        if (ReadsOut(level))
            ReadOutSoon("an error");
    }

    /// <summary>The user's folder (C:\Users\name): its name is personal, and logs are sent to us.</summary>
    internal static readonly string Profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>
    /// The clips folder, where the process knows it: chosen anywhere (D:\Sara\Clips), its path can hold a name as well, so
    /// it is written as %CLIPS% (before the user's folder, which may hold it).
    /// </summary>
    public static volatile string? ClipsFolder;

    /// <summary>
    /// <paramref name="line"/> without the user's folder <paramref name="profile"/> (either slash, any case, or as JSON
    /// writes it): a log or report sent for help carries no one's name. Kairos's and libobs's lines alike.
    /// </summary>
    public static string Redact(string line, string profile, string token = "%USERPROFILE%")
    {
        if (profile.Length < 4)
            return line;
        return line.Replace(profile, token, StringComparison.OrdinalIgnoreCase)
            .Replace(profile.Replace('\\', '/'), token, StringComparison.OrdinalIgnoreCase)
            .Replace(profile.Replace(@"\", @"\\"), token, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A log line as it is written: no clips folder, no user's folder, no window title or device name Kairos knows.</summary>
    internal static string Private(string line)
    {
        line = Redact(ClipsFolder is { } clips ? Redact(line, clips.TrimEnd('\\', '/'), "%CLIPS%") : line, Profile);
        if (_masks is { } m)
            line = m.Find.Replace(line, x => m.To.TryGetValue(x.Value, out string? to) ? to : "<hidden>"); // the search and the dictionary may fold case apart
        return line.Contains("title: ", StringComparison.Ordinal) ? TitleLine.Replace(line, "<window>") : line;
    }

    /// <summary>
    /// A sound or camera device's name as logs and reports show it ("Sam's AirPods", "iPhone von Alex" name their owner): a
    /// short tag of its hash, the same everywhere, so support can still tell one device from another.
    /// </summary>
    public static string Hidden(string name) => "device#" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..6];

    /// <summary>
    /// A window Kairos listed or captures (libobs's "title:class:exe"): its title is masked in every line from now on, and
    /// the whole string keeps its class and exe. A one-word title ("Settings", "VALORANT") or one inside its exe's name
    /// ("Roblox" of RobloxPlayerBeta.exe) names no one, and masking it would take words out of every line: it stays.
    /// </summary>
    public static void HideWindow(string? window)
    {
        if (window == null || App.WindowTarget.Title(window) is not { } title || !title.Trim().Contains(' ')
            || Letters(App.WindowTarget.ExeName(window) ?? "").Contains(Letters(title), StringComparison.Ordinal))
            return;
        Hide([(window, window[window.IndexOf(':')..]), (title, "<window>")]);
    }

    static string Letters(string s) => new string([.. s.Where(char.IsLetterOrDigit)]).ToLowerInvariant();

    /// <summary>A sound or camera device Kairos listed: its name becomes its tag (<see cref="Hidden"/>) in every line from now on.</summary>
    public static void HideDevice(string? name)
    {
        if (name is { Length: > 0 } && !name.Equals("Default", StringComparison.OrdinalIgnoreCase))
            Hide([(name, Hidden(name))]);
    }

    /// <summary>The values to mask and what each becomes, found by one search (rebuilt when one is added: rare).</summary>
    sealed record Masks(Regex Find, Dictionary<string, string> To);

    static volatile Masks? _masks;
    static readonly object MaskGate = new();
    static readonly Dictionary<string, string> MaskTo = new(StringComparer.OrdinalIgnoreCase);
    static readonly Queue<string> MaskOrder = new();
    // shortcut: the newest 500 values are masked (a PC's windows and devices over weeks); raise it if reports show older ones.
    const int MaxMasks = 500;
    static readonly Regex TitleLine = new(@"(?<=\btitle: )[^\r\n]+", RegexOptions.CultureInvariant);

    static void Hide(IEnumerable<(string Value, string As)> values)
    {
        lock (MaskGate)
        {
            bool changed = false;
            foreach (var (value, to) in values)
                if (value.Trim().Length >= 3 && MaskTo.TryAdd(value, to))
                {
                    MaskOrder.Enqueue(value);
                    changed = true;
                }
            if (!changed)
                return;
            while (MaskOrder.Count > MaxMasks)
                MaskTo.Remove(MaskOrder.Dequeue());
            // The longest first: a window's whole string before its title inside it. Whole words only ("Media Player Classic"
            // never inside a longer word); lookarounds, not \b, so a title may start with "(".
            var find = new Regex(@"(?<!\w)(?:" + string.Join("|", MaskTo.Keys.OrderByDescending(k => k.Length).Select(Regex.Escape)) + @")(?!\w)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            _masks = new Masks(find, new Dictionary<string, string>(MaskTo, StringComparer.OrdinalIgnoreCase));
        }
    }

    /// <summary>NVENC's test said the NVIDIA driver is older than the SDK libobs needs (NVENC is then not there).</summary>
    public static bool NvencOutdated { get; private set; }

    /// <summary>Since when the game's hook has no capture: it freed one and made no new one yet (read from its own log lines).</summary>
    public static DateTime? HookSilentSince
    {
        get => Volatile.Read(ref _hookSilentTicks) is var ticks and not 0 ? new DateTime(ticks, DateTimeKind.Utc) : null;
        set => Volatile.Write(ref _hookSilentTicks, value?.Ticks ?? 0); // libobs's threads write it, the window thread reads it
    }
    static long _hookSilentTicks;

    /// <summary>The sound devices libobs reports trouble with (read from its own log lines).</summary>
    public static readonly AudioDeviceTrouble AudioDevices = new();

    /// <summary>libobs's sound buffering (read from its own log lines).</summary>
    public static readonly AudioBuffering AudioBuffering = new();

    static unsafe void OnObsLog(int level, IntPtr format, IntPtr args, IntPtr param)
    {
        bool debug = level > ObsConst.LogInfo; // the black box's only: too many for the log
        if (debug && _boxLog == null)
            return;
        try
        {
            byte* buffer = stackalloc byte[4096];
            int n = __stdio_common_vsprintf(StandardSnprintfBehavior, buffer, 4096, format, IntPtr.Zero, args);
            string text = n < 0 ? Marshal.PtrToStringUTF8(format) ?? "" : Encoding.UTF8.GetString(buffer, Math.Min(n, 4095));
            if (debug)
            {
                _boxLog?.Line('d', ThreadName(), text);
                return;
            }
            Write(level switch { ObsConst.LogError => "obs-error", ObsConst.LogWarning => "obs-warn", _ => "obs" }, text);
            if (text.StartsWith("WASAPI: Device", StringComparison.Ordinal) || text.StartsWith("Device '", StringComparison.Ordinal))
                AudioDevices.Note(text);
            else if (text.Contains("audio buffering", StringComparison.Ordinal))
                AudioBuffering.Note(text);
            else if (text.Contains("outdated_driver", StringComparison.Ordinal))
                NvencOutdated = true; // "[NVENC] Test process failed: outdated_driver": NVENC did not load
            else if (text.Contains("capture freed", StringComparison.Ordinal))
                HookSilentSince = DateTime.UtcNow;
            else if (text.Contains("capture successful", StringComparison.Ordinal) || text.Contains("capture stopped", StringComparison.Ordinal))
                HookSilentSince = null;
        }
        catch
        {
            // Never let an exception cross back into libobs.
        }
    }

    [DllImport("ucrtbase.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern unsafe int __stdio_common_vsprintf(ulong options, byte* buffer, nuint bufferCount, IntPtr format, IntPtr locale, IntPtr args);
}

/// <summary>A line as it was said: when (UTC ticks), how serious ("info", "obs-warn" …), what.</summary>
readonly record struct LogLine(long Ticks, string Level, string Message);

/// <summary>
/// One log file's writer. <see cref="Add"/> only queues the line, on any thread: libobs's graphics, encoder and sound
/// threads never wait on the disk (each of their lines was a write on them). One thread at the lowest priority writes:
/// asleep with no timer while nothing is queued, woken by the first line, it gathers what comes in the next 250 ms and
/// writes it at once; an error wakes it at once. The file is made at the first line (a run that says nothing leaves no
/// empty file); past the session's cap only warnings and errors are written; a line said again and again is written once,
/// then how many more times it came.
/// </summary>
internal sealed class LogWriter : IDisposable
{
    const int GatherMs = 250, TickMs = 5000;
    readonly Action? _tick;
    /// <summary>A line repeated this long is counted out in the file, and counted again from there.</summary>
    static readonly long FoldTicks = TimeSpan.FromSeconds(60).Ticks;

    readonly long _cap;
    readonly Func<TextWriter> _open;
    readonly ConcurrentQueue<LogLine> _queue = new();
    readonly AutoResetEvent _wake = new(false);
    readonly object _gate = new();
    readonly Thread _thread;
    /// <summary>Lines queued and not taken yet: the one that makes it 1 wakes the writer.</summary>
    int _queued;
    int _urgent;
    volatile bool _closing;
    TextWriter? _file;
    long _bytes;
    bool _capped;
    LogLine? _last;
    int _repeats;
    long _firstRepeat, _lastRepeat;

    /// <param name="sessionCap">Bytes written before only warnings and errors are.</param>
    /// <param name="open">The file (tests: a writer of their own).</param>
    /// <param name="tick">Run on this thread after each write, and every 5 s while nothing comes (the black box's work).</param>
    public LogWriter(string path, long sessionCap = 20L << 20, Func<TextWriter>? open = null, Action? tick = null)
    {
        _cap = sessionCap;
        _tick = tick;
        _open = open ?? (() => new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite), new UTF8Encoding(false)));
        _thread = new Thread(Loop) { IsBackground = true, Name = "Kairos log", Priority = ThreadPriority.Lowest };
        _thread.Start();
    }

    /// <summary>Queues the line (it never waits on the disk); an error is written at once.</summary>
    public void Add(string level, string message)
    {
        _queue.Enqueue(new LogLine(DateTime.UtcNow.Ticks, level, message));
        bool error = level is "error" or "obs-error";
        if (error)
            Volatile.Write(ref _urgent, 1);
        if (Interlocked.Increment(ref _queued) == 1 || error)
            _wake.Set();
    }

    /// <summary>Everything queued into the file now, on the caller's thread, a repeat's count too.</summary>
    public void Flush()
    {
        lock (_gate)
        {
            Drain();
            try
            {
                CountRepeats();
                _file?.Flush();
            }
            catch (Exception e) when (Lost(e))
            {
            }
        }
    }

    public void Dispose()
    {
        _closing = true;
        _wake.Set();
        _thread.Join(TimeSpan.FromSeconds(2));
        Flush();
        lock (_gate)
        {
            try { _file?.Dispose(); } catch (Exception e) when (Lost(e)) { }
            _file = null;
        }
    }

    /// <summary>Wakes the writer with no line (a read-out asked for).</summary>
    public void Wake() => _wake.Set();

    void Loop()
    {
        while (!_closing)
        {
            bool woken = _wake.WaitOne(_tick == null ? Timeout.Infinite : TickMs);
            if (woken && Volatile.Read(ref _urgent) == 0 && !_closing)
                _wake.WaitOne(GatherMs);
            Volatile.Write(ref _urgent, 0);
            lock (_gate)
            {
                Drain();
                try { _file?.Flush(); } catch (Exception e) when (Lost(e)) { } // to Windows: kept even if Kairos is killed next
            }
            try
            {
                _tick?.Invoke();
            }
            catch (Exception e) when (Lost(e))
            {
                // an error here would end this thread, and the log with it
            }
        }
    }

    /// <summary>The queued lines into the file, repeats folded (under <see cref="_gate"/>).</summary>
    void Drain()
    {
        while (_queue.TryDequeue(out var line))
        {
            Interlocked.Decrement(ref _queued);
            try
            {
                if (_last is { } last && last.Level == line.Level && last.Message == line.Message)
                {
                    if (_repeats++ == 0)
                        _firstRepeat = line.Ticks;
                    _lastRepeat = line.Ticks;
                    if (line.Ticks - _firstRepeat >= FoldTicks)
                        CountRepeats();
                    continue;
                }
                CountRepeats();
                _last = line;
                Write(line);
            }
            catch (Exception e) when (Lost(e))
            {
            }
        }
    }

    void CountRepeats()
    {
        if (_repeats == 0 || _last is not { } last)
            return;
        int n = _repeats;
        _repeats = 0;
        Write(last with { Ticks = _lastRepeat, Message = $"… the line above came {n} more time{(n == 1 ? "" : "s")}" });
    }

    void Write(LogLine line)
    {
        if (_capped && line.Level is not ("warn" or "error" or "obs-warn" or "obs-error"))
            return;
        Put(line);
        if (!_capped && _bytes >= _cap)
        {
            _capped = true;
            Put(new LogLine(line.Ticks, "warn",
                $"log: {(_cap >= 1 << 20 ? $"{_cap >> 20} MB" : $"{_cap >> 10} KB")} written this session: warnings and errors only from here"));
        }
    }

    void Put(LogLine line)
    {
        var time = new DateTime(line.Ticks, DateTimeKind.Utc).ToLocalTime();
        string text = $"{time.ToString("HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture)} [{line.Level}] {ObsLog.Private(line.Message)}";
        _file ??= _open();
        _file.WriteLine(text);
        _bytes += Encoding.UTF8.GetByteCount(text) + 2;
    }

    /// <summary>A file that cannot be made or written (a full disk) loses lines, never the process (an error on this thread would end it).</summary>
    static bool Lost(Exception e) => e is not OutOfMemoryException;
}

/// <summary>
/// One engine run's black box (box-&lt;time&gt;.bin, <see cref="BlackBox"/>) and its read-outs into blackbox-&lt;time&gt;.log,
/// the same time as the run's log: a problem stays in one file even across a restart. A read-out holds only what is new;
/// one without "always" (an error, pictures stopped, a lost device) comes at most once per 10 minutes; past the file's cap
/// only "always" ones (a stuck thread, the next start after an unclean exit) are added, each cut to its newest part.
/// Lines are masked (<see cref="ObsLog.Private"/>) before they reach the box: its file names no one either.
/// </summary>
internal sealed class BoxLog : IDisposable
{
    const long DefaultCap = 8L << 20, DefaultCutTo = 1L << 20;
    static readonly TimeSpan Every = TimeSpan.FromMinutes(10);

    readonly object _gate = new();
    readonly Func<DateTime> _clock;
    readonly long _cap, _cutTo;
    DateTime? _limitedAt;

    public BlackBox? Box { get; }
    public string BoxPath { get; }
    public string ReadOutPath { get; }

    /// <param name="time">The run's start, local, as in its log's name.</param>
    public BoxLog(string logDir, DateTime time, int ringBytes = 4 << 20, long cap = DefaultCap, long cutTo = DefaultCutTo, Func<DateTime>? clock = null)
    {
        _clock = clock ?? (() => DateTime.UtcNow);
        _cap = cap;
        _cutTo = cutTo;
        BoxPath = Path.Combine(logDir, ObsLog.FileName(time, "box", ".bin"));
        ReadOutPath = Path.Combine(logDir, ObsLog.FileName(time, "blackbox"));
        // The two newest stay beside this one (the last run's is read out by the start after an unclean exit).
        foreach (var old in new DirectoryInfo(logDir).GetFiles("box-*.bin").OrderByDescending(f => f.Name, StringComparer.Ordinal).Skip(2))
        {
            try { old.Delete(); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        Box = BlackBox.Open(BoxPath, ringBytes);
    }

    /// <summary>A record, masked, on the caller's thread (a memory copy).</summary>
    public void Line(char kind, string thread, string text) => Box?.Write(kind, thread, ObsLog.Private(text));

    /// <summary>The new records into <see cref="ReadOutPath"/> under "--- black box: why ---"; whether anything was written.</summary>
    public bool ReadOut(string why, bool always)
    {
        if (Box is not { } box)
            return false;
        lock (_gate)
        {
            var now = _clock();
            if (!always && _limitedAt is { } at && now - at < Every)
                return false;
            long size = Size(ReadOutPath);
            if (!always && size >= _cap)
                return false;
            var records = box.TakeNew();
            if (!always)
                _limitedAt = now;
            if (records.Count == 0 && !always)
                return false;
            return Append(ReadOutPath, why, records, size >= _cap ? _cutTo : long.MaxValue, now);
        }
    }

    /// <summary>The newest box that is not <paramref name="ownBox"/> (the last run's), read out into that run's own file.</summary>
    public static void ReadOutPrevious(string logDir, string? ownBox)
    {
        try
        {
            string own = ownBox == null ? "" : Path.GetFullPath(ownBox);
            var previous = new DirectoryInfo(logDir).GetFiles("box-*.bin")
                .Where(f => !f.FullName.Equals(own, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f => f.Name, StringComparer.Ordinal).FirstOrDefault();
            if (previous == null)
                return;
            var records = BlackBox.Read(previous.FullName, markReadOut: true);
            if (records.Count == 0)
                return;
            string readOut = Path.Combine(logDir, "blackbox-" + previous.Name["box-".Length..^".bin".Length] + ".log");
            Append(readOut, "the last run ended without a clean exit", records, Size(readOut) >= DefaultCap ? DefaultCutTo : long.MaxValue, DateTime.UtcNow);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    public void Dispose() => Box?.Dispose();

    /// <summary>Records as the read-outs write them (a report's look at the box as it is now).</summary>
    internal static string Lines(IEnumerable<BoxRecord> records) => string.Join(Environment.NewLine, records.Select(Format));

    static long Size(string path)
    {
        try { return File.Exists(path) ? new FileInfo(path).Length : 0; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }

    /// <summary>The records as log lines (only the newest <paramref name="keep"/> bytes of them), appended under their reason.</summary>
    static bool Append(string path, string why, IReadOnlyList<BoxRecord> records, long keep, DateTime nowUtc)
    {
        var lines = records.Select(Format).ToList();
        if (keep != long.MaxValue)
        {
            long bytes = 0;
            int from = lines.Count;
            while (from > 0 && bytes + Encoding.UTF8.GetByteCount(lines[from - 1]) + 2 <= keep)
                bytes += Encoding.UTF8.GetByteCount(lines[--from]) + 2;
            lines = lines[from..];
        }
        var text = new StringBuilder();
        text.Append(Time(nowUtc)).Append(" --- black box: ").Append(why).AppendLine(" ---");
        foreach (string line in lines)
            text.AppendLine(line);
        try
        {
            File.AppendAllText(path, text.ToString(), new UTF8Encoding(false));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    static string Time(DateTime utc) =>
        DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime().ToString("HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>"HH:mm:ss.fff thread [level] text", as the log writes its lines, the thread added.</summary>
    static string Format(BoxRecord r) => $"{Time(new DateTime(r.Ticks, DateTimeKind.Utc))} {r.Thread} {ObsLog.Private(r.Kind switch
    {
        'l' => r.Text,
        'd' => "[obs-debug] " + r.Text,
        's' => "[step] " + r.Text,
        't' => "[stats] " + r.Text,
        _ => $"[{r.Kind}] {r.Text}",
    })}";
}

/// <summary>Which logs go: a run's log each start (updates, restarts, a boot) would push yesterday's out before it is sent.</summary>
internal static class LogFiles
{
    static readonly TimeSpan KeepFor = TimeSpan.FromDays(14);
    const long KeepBytes = 50L << 20;
    const int KeepCount = 200;

    /// <summary>Older than 14 days; then, the newest kept first, every older one once 50 MB or 200 files are kept.</summary>
    internal static IReadOnlyList<string> ToDelete(IEnumerable<(string Path, long Bytes, DateTime WrittenUtc)> files, DateTime nowUtc)
    {
        var gone = new List<string>();
        long kept = 0;
        int count = 0;
        foreach (var f in files.OrderByDescending(f => f.WrittenUtc))
        {
            if (nowUtc - f.WrittenUtc > KeepFor || kept >= KeepBytes || count >= KeepCount)
            {
                gone.Add(f.Path);
                continue;
            }
            kept += f.Bytes;
            count++;
        }
        return gone;
    }
}
