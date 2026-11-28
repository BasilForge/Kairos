using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Kairos.Ui;

/// <summary>What Kairos (the recorder and this window together) takes from the PC at one reading.</summary>
/// <param name="CpuPercent">Of the whole machine, as Task Manager's CPU column (null at the first reading).</param>
/// <param name="EncoderPercent">The recorder's busiest video engine on any graphics card (<see cref="LoadMeter.BusiestVideoEngine"/>), as
/// Task Manager's video graphs; null when it has none.</param>
/// <param name="MemoryBytes">Private working set, as Task Manager's Memory column (the full working set on older Windows).</param>
public sealed record LoadReading(double? CpuPercent, double? EncoderPercent, long MemoryBytes);

/// <summary>
/// Reads the Status page's load line once a second while that page shows (the window owns it; nothing runs in the recorder
/// for it). CPU and memory come from the two processes' own counters; the encoder from the GPU Engine
/// performance counters Task Manager reads.
/// </summary>
public sealed class LoadMeter : IDisposable
{
    readonly SafeProcessHandle _engine;
    readonly IntPtr _query, _encoder;
    (TimeSpan Cpu, long At)? _before;

    /// <summary>The recorder with process id <paramref name="enginePid"/>; throws when it cannot be opened (it ended).</summary>
    public LoadMeter(int enginePid)
    {
        _engine = OpenProcess(QueryLimited | VmRead, false, (uint)enginePid);
        if (_engine.IsInvalid)
            throw new InvalidOperationException("the recorder could not be opened");
        EnginePid = enginePid;
        // One query, opened here and closed with the meter: the encoder figure is read only while the page shows.
        if (PdhOpenQueryW(null, IntPtr.Zero, out _query) == 0
            && PdhAddEnglishCounterW(_query, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out _encoder) == 0)
            PdhCollectQueryData(_query);
        else
            _encoder = IntPtr.Zero;
    }

    public int EnginePid { get; }

    public LoadReading Read()
    {
        using var self = new SafeProcessHandle(GetCurrentProcess(), ownsHandle: false);
        TimeSpan cpu = CpuTime(_engine) + CpuTime(self);
        long now = Environment.TickCount64;
        double? share = _before is { } b ? CpuShare(b.Cpu, cpu, TimeSpan.FromMilliseconds(now - b.At), Environment.ProcessorCount) : null;
        _before = (cpu, now);
        return new LoadReading(share, Encoder(), Memory(_engine) + Memory(self));
    }

    /// <summary>CPU time used over <paramref name="wall"/> as a share of all <paramref name="processors"/> (percent).</summary>
    public static double CpuShare(TimeSpan before, TimeSpan now, TimeSpan wall, int processors) =>
        wall <= TimeSpan.Zero || processors <= 0 ? 0 : Math.Max(0, (now - before).TotalMilliseconds) / wall.TotalMilliseconds / processors * 100;

    /// <summary>The recorder's busiest video engine now (<see cref="BusiestVideoEngine"/>), null when it has none.</summary>
    double? Encoder()
    {
        if (_encoder == IntPtr.Zero || PdhCollectQueryData(_query) != 0)
            return null;
        uint size = 0;
        if (PdhGetFormattedCounterArrayW(_encoder, PdhFmtDouble | PdhFmtNoCap100, ref size, out _, IntPtr.Zero) != PdhMoreData || size == 0)
            return null;
        IntPtr buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArrayW(_encoder, PdhFmtDouble | PdhFmtNoCap100, ref size, out uint count, buffer) != 0)
                return null;
            var engines = new List<(string Name, double Value)>((int)count);
            for (int i = 0; i < count; i++)
            {
                var item = Marshal.PtrToStructure<CounterItem>(buffer + i * Marshal.SizeOf<CounterItem>());
                if (item.Status is 0 or 1 /* PDH_CSTATUS_VALID_DATA, PDH_CSTATUS_NEW_DATA */ && Marshal.PtrToStringUni(item.Name) is { } name)
                    engines.Add((name, item.Value));
            }
            return BusiestVideoEngine(engines, EnginePid);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>
    /// The recorder's busiest video engine ("pid_N_…_engtype_…"), null when it has none. Each maker names its encoder its
    /// own way: NVIDIA VideoEncode, AMD's VCN "Video Codec" (VideoCodec), and Intel's driver reports it as a Video Decode
    /// node (measured on a UHD 770: Quick Sync's H.264 load showed there and nowhere else). The recorder decodes no video
    /// while it records, so its load on any of them is its encoding. Video Processing and 3D are left out.
    /// </summary>
    internal static double? BusiestVideoEngine(IEnumerable<(string Name, double Value)> engines, int pid)
    {
        double? busiest = null;
        foreach (var (name, value) in engines)
            if (name.StartsWith($"pid_{pid}_", StringComparison.Ordinal) && name.LastIndexOf("_engtype_", StringComparison.Ordinal) is int at and >= 0
                && name.AsSpan(at + 9) is var type
                && (type.StartsWith("VideoEncode", StringComparison.OrdinalIgnoreCase) || type.StartsWith("VideoCodec", StringComparison.OrdinalIgnoreCase)
                    || type.StartsWith("VideoDecode", StringComparison.OrdinalIgnoreCase)))
                busiest = Math.Max(busiest ?? 0, value);
        return busiest is { } b ? Math.Min(100, b) : null;
    }

    static TimeSpan CpuTime(SafeProcessHandle process) =>
        GetProcessTimes(process, out _, out _, out long kernel, out long user) ? TimeSpan.FromTicks(kernel + user) : TimeSpan.Zero;

    static long Memory(SafeProcessHandle process)
    {
        var counters = new MemoryCounters { Size = (uint)Marshal.SizeOf<MemoryCounters>() };
        if (K32GetProcessMemoryInfo(process, ref counters, counters.Size))
            return (long)(counters.PrivateWorkingSetSize > 0 ? counters.PrivateWorkingSetSize : counters.WorkingSetSize);
        // Windows before the private working set was told (2023): the whole working set.
        var older = new MemoryCounters { Size = 72 };
        return K32GetProcessMemoryInfo(process, ref older, older.Size) ? (long)older.WorkingSetSize : 0;
    }

    /// <summary>Bytes a process wrote since it started (its files; its pipe answers are a few KB an hour beside them).</summary>
    public static long Written(SafeProcessHandle process) => GetProcessIoCounters(process, out var io) ? (long)io.WriteTransferCount : 0;

    public void Dispose()
    {
        if (_query != IntPtr.Zero)
            PdhCloseQuery(_query);
        _engine.Dispose();
    }

    const uint QueryLimited = 0x1000, VmRead = 0x0010, PdhFmtDouble = 0x200, PdhFmtNoCap100 = 0x8000;
    const int PdhMoreData = unchecked((int)0x800007D2);

    [StructLayout(LayoutKind.Sequential)]
    struct CounterItem
    {
        public IntPtr Name;
        public uint Status;
        public double Value;
    }

    /// <summary>PROCESS_MEMORY_COUNTERS_EX2.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct MemoryCounters
    {
        public uint Size, PageFaultCount;
        public UIntPtr PeakWorkingSetSize;
        public ulong WorkingSetSize;
        public UIntPtr QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage, QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage, PagefileUsage, PeakPagefileUsage, PrivateUsage;
        public ulong PrivateWorkingSetSize, SharedCommitUsage;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct IoCounters
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    [DllImport("kernel32.dll", SetLastError = true)] static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] static extern bool GetProcessTimes(SafeProcessHandle process, out long created, out long exited, out long kernel, out long user);
    [DllImport("kernel32.dll")] static extern bool K32GetProcessMemoryInfo(SafeProcessHandle process, ref MemoryCounters counters, uint size);
    [DllImport("kernel32.dll")] static extern bool GetProcessIoCounters(SafeProcessHandle process, out IoCounters counters);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhOpenQueryW(string? source, IntPtr user, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhAddEnglishCounterW(IntPtr query, string path, IntPtr user, out IntPtr counter);
    [DllImport("pdh.dll")] static extern int PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint size, out uint count, IntPtr buffer);
    [DllImport("pdh.dll")] static extern int PdhCloseQuery(IntPtr query);
}
