using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Kairos.Engine;

namespace Kairos.App;

/// <summary>
/// A crash outside Kairos's own code (libobs, a graphics driver, a plugin), which <see cref="Resilience"/> never sees:
/// where it happened is written beside the logs (crash-&lt;time&gt;.log, sent with a report like them, and a small dump
/// that stays on the PC), and a new engine is started from the crash itself. Windows' own restart needs its error
/// reporting, which tweaked Windows builds turn off, and leaves no word on where the crash was.
/// <para>
/// That covers a crash on a thread of libobs's or a driver's own. One inside a native call made from Kairos's own
/// threads is ended by .NET itself, with no handler called: its last words (the code and the call it was in) go to
/// runtime-&lt;time&gt;.log instead of nowhere, and Windows' restart is the one that answers it.
/// </para>
/// </summary>
public static unsafe class CrashGuard
{
    const int ContinueSearch = 0, DumpsKept = 5;
    const uint FromAddress = 0x4, UnchangedRefCount = 0x2;
    const int StdError = -12, Unbuffered = 4;

    /// <summary>A hang inside the crash's own handling ends the process after this long: a dead engine must not stay.</summary>
    static readonly TimeSpan HandlingLimit = TimeSpan.FromSeconds(15);

    static string _folder = "";
    static Func<string?> _restartArguments = () => null;
    static int _earlyEnds, _armed, _handled, _restarted;
    static long _armedAt;
    static delegate* unmanaged<IntPtr, int> _previous;
    static string? _runtimeWords;

    /// <summary>A self-test's crash comes seconds after its start: its new process is started all the same.</summary>
    internal static bool RestartAtOnceForTest;

    /// <summary>
    /// From here on a crash is written into <paramref name="logFolder"/> and answered with a new engine started with
    /// <paramref name="restartArguments"/> (null from it: none, Kairos is leaving), unless <see cref="MayRestart"/> says no.
    /// </summary>
    /// <param name="earlyEnds">The ends of this version before it ran ten minutes, in a row (<see cref="Sentinel"/>).</param>
    /// <param name="ownErrorFile">The runtime's last words into a file even when a console or a pipe would take them (a self-test).</param>
    public static void Arm(string logFolder, Func<string?> restartArguments, int earlyEnds, bool ownErrorFile = false)
    {
        if (Interlocked.Exchange(ref _armed, 1) != 0)
            return;
        _folder = logFolder;
        _restartArguments = restartArguments;
        _earlyEnds = earlyEnds;
        _armedAt = Environment.TickCount64;
        try
        {
            var dumps = new DirectoryInfo(logFolder).GetFiles("crash-*.dmp").Select(f => (f.FullName, f.LastWriteTimeUtc)).ToList();
            foreach (string old in DumpsToDelete(dumps, DumpsKept - 1)) // room for the one a crash would write
                File.Delete(old);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // the dumps of earlier crashes stay
        }
        Try(() => KeepRuntimeWords(ownErrorFile));
        // After the runtime's own filter (it is set at the runtime's start), which is called last.
        _previous = (delegate* unmanaged<IntPtr, int>)SetUnhandledExceptionFilter((IntPtr)(delegate* unmanaged<IntPtr, int>)&OnCrash);
        // An exception of Kairos's own that ends the process (Resilience has written it): the same new engine.
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.IsTerminating)
                Try(Restart);
        };
    }

    /// <summary>
    /// Whether a crash is answered with a new engine: not right after a start, and not for a version that already ended
    /// early twice in a row (it would crash and start for ever; the next start by the user looks for a fixed version).
    /// </summary>
    internal static bool MayRestart(int earlyEnds, TimeSpan ranFor) => earlyEnds < 2 && ranFor >= TimeSpan.FromSeconds(60);

    /// <summary>What is written about a crash: its code, and the module and offset it happened at.</summary>
    internal static string Report(uint code, ulong address, string? module, ulong moduleBase, string version, DateTime utc)
    {
        string name = code switch
        {
            0xC0000005 => " (access violation)",
            0xC000001D => " (illegal instruction)",
            0xC00000FD => " (stack overflow)",
            0xC0000094 => " (division by zero)",
            0xC0000006 => " (a page of the program could not be read from the disk)",
            0xC0000409 => " (stack buffer overrun)",
            0xC0000374 => " (heap corruption)",
            0xE0434352 => " (a .NET exception)",
            0xE06D7363 => " (a C++ exception)",
            _ => "",
        };
        string at = module == null
            ? $"0x{address:X16} (in no module)"
            : $"{Path.GetFileName(module)}+0x{address - moduleBase:X}";
        string text = $"Kairos {version} crashed\n"
                      + $"time: {utc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)} UTC\n"
                      + $"exception: 0x{code:X8}{name}\n"
                      + $"at: {at}\n"
                      + (module == null ? "" : $"module: {module}\n");
        return ObsLog.Redact(text, ObsLog.Profile);
    }

    /// <summary>
    /// What .NET writes when it ends the process itself ("Fatal error", the code, the call it was in) goes to the error
    /// output, which a windowed program does not have: a file beside the logs takes it. Empty ones are taken away, at a
    /// clean exit (<see cref="Leave"/>) and at the next start.
    /// </summary>
    static void KeepRuntimeWords(bool always)
    {
        foreach (var left in new DirectoryInfo(_folder).GetFiles("runtime-*.log").Where(f => f.Length == 0))
            Try(left.Delete);
        IntPtr has = GetStdHandle(StdError);
        if (!always && has != IntPtr.Zero && has != (IntPtr)(-1))
            return; // a development run: the console or the test's pipe shows them
        // The runtime writes through the C library's error stream, which a windowed program starts without.
        string path = Path.Combine(_folder, ObsLog.FileName(DateTime.Now, "runtime"));
        IntPtr errors = __acrt_iob_func(2);
        if (_wfreopen(path, "w", errors) == IntPtr.Zero)
            return;
        setvbuf(errors, IntPtr.Zero, Unbuffered, 0); // the process ends right after the words: nothing may wait in a buffer
        _runtimeWords = path;
    }

    /// <summary>A clean exit: nothing was said, so no file is left.</summary>
    public static void Leave() => Try(() =>
    {
        if (_runtimeWords is not { } path)
            return;
        _runtimeWords = null;
        fclose(__acrt_iob_func(2));
        if (new FileInfo(path).Length == 0)
            File.Delete(path);
    });

    /// <summary>The dumps beyond the <paramref name="keep"/> newest.</summary>
    internal static IReadOnlyList<string> DumpsToDelete(IReadOnlyList<(string Path, DateTime Written)> dumps, int keep) =>
        dumps.OrderByDescending(d => d.Written).Skip(keep).Select(d => d.Path).ToList();

    [UnmanagedCallersOnly]
    static int OnCrash(IntPtr pointers)
    {
        // Once: a second thread crashing meanwhile, or a crash in here, goes straight on.
        if (Interlocked.Exchange(ref _handled, 1) == 0)
            Try(() => Handle(pointers));
        return _previous != null ? _previous(pointers) : ContinueSearch;
    }

    static void Handle(IntPtr pointers)
    {
        var record = ((ExceptionPointers*)pointers)->Record;
        uint code = record->Code;
        new Thread(() =>
        {
            Thread.Sleep(HandlingLimit);
            TerminateProcess(GetCurrentProcess(), code);
        }) { IsBackground = true }.Start();

        ulong address = (ulong)record->Address;
        string? module = ModuleAt(record->Address, out ulong moduleBase);
        var now = DateTime.Now;
        string report = Report(code, address, module, moduleBase, AppInfo.Version, now.ToUniversalTime());
        string file = Path.Combine(_folder, ObsLog.FileName(now, "crash"));
        // The order is what matters most first: the word on the crash, the new engine, then the slower extras.
        Try(() =>
        {
            Directory.CreateDirectory(_folder);
            File.WriteAllText(file, report);
        });
        Try(Restart);
        Try(() => WriteDump(Path.ChangeExtension(file, ".dmp"), pointers));
        // The log's writer may be what crashed, or hold its lock: not waited for long.
        Try(() => Task.Run(() =>
        {
            ObsLog.Error("crash: " + report.Replace("\n", " | ").TrimEnd(' ', '|'));
            ObsLog.Flush();
        }).Wait(2000));
    }

    static void Restart()
    {
        if (Interlocked.Exchange(ref _restarted, 1) != 0)
            return;
        bool may = RestartAtOnceForTest || MayRestart(_earlyEnds, TimeSpan.FromMilliseconds(Environment.TickCount64 - _armedAt));
        if (!may || _restartArguments() is not { } arguments)
            return;
        Process.Start(new ProcessStartInfo(Environment.ProcessPath!, arguments) { UseShellExecute = false })?.Dispose();
    }

    static string? ModuleAt(IntPtr address, out ulong moduleBase)
    {
        moduleBase = 0;
        if (!GetModuleHandleExW(FromAddress | UnchangedRefCount, address, out IntPtr module) || module == IntPtr.Zero)
            return null;
        moduleBase = (ulong)module;
        char* path = stackalloc char[1024];
        uint length = GetModuleFileNameW(module, path, 1024);
        return length == 0 ? null : new string(path, 0, (int)length);
    }

    static void WriteDump(string path, IntPtr pointers)
    {
        using var file = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        var info = new DumpException { ThreadId = GetCurrentThreadId(), Pointers = pointers, ClientPointers = 0 };
        MiniDumpWriteDump(GetCurrentProcess(), (uint)Environment.ProcessId, file.SafeFileHandle.DangerousGetHandle(), 0, &info, IntPtr.Zero, IntPtr.Zero);
    }

    static void Try(Action action)
    {
        try
        {
            action();
        }
        catch (Exception)
        {
            // a crash is being handled: whatever fails here, the rest still runs and the process still ends
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ExceptionPointers
    {
        public ExceptionRecord* Record;
        public IntPtr Context;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ExceptionRecord
    {
        public uint Code, Flags;
        public ExceptionRecord* Inner;
        public IntPtr Address;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct DumpException
    {
        public uint ThreadId;
        public IntPtr Pointers;
        public int ClientPointers;
    }

    [DllImport("kernel32.dll")]
    static extern IntPtr SetUnhandledExceptionFilter(IntPtr filter);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetModuleHandleExW(uint flags, IntPtr address, out IntPtr module);

    [DllImport("kernel32.dll")]
    static extern uint GetModuleFileNameW(IntPtr module, char* path, uint size);

    [DllImport("kernel32.dll")]
    static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll")]
    static extern IntPtr GetStdHandle(int which);

    [DllImport("ucrtbase.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern IntPtr __acrt_iob_func(uint index);

    [DllImport("ucrtbase.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    static extern IntPtr _wfreopen(string path, string mode, IntPtr stream);

    [DllImport("ucrtbase.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern int setvbuf(IntPtr stream, IntPtr buffer, int mode, nuint size);

    [DllImport("ucrtbase.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern int fclose(IntPtr stream);

    [DllImport("kernel32.dll")]
    static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool TerminateProcess(IntPtr process, uint exitCode);

    [DllImport("dbghelp.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool MiniDumpWriteDump(IntPtr process, uint pid, IntPtr file, int type, DumpException* exception, IntPtr userStream, IntPtr callback);
}
