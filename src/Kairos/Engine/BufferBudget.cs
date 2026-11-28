using System.Runtime.InteropServices;

namespace Kairos.Engine;

/// <summary>How much RAM the replay buffer may hold.</summary>
public static class BufferBudget
{
    const int FloorMb = 512;
    /// <summary>The least a replay in RAM is given when free memory is short (a shorter clip beats none).</summary>
    const int LeastMb = 64;

    /// <summary>
    /// The worst-case estimate plus 25% and 64 MB headroom, but never more than a quarter of physical RAM
    /// (with a 512 MB floor) nor half the RAM free when it is built (<paramref name="freeBytes"/>; 64 MB at least): libobs
    /// then drops the oldest seconds sooner instead of running the PC out of memory, the length chosen kept whenever it
    /// fits. 0 means unknown for either.
    /// </summary>
    public static int CapMb(int estimateMb, long physicalBytes, long freeBytes = 0)
    {
        int wanted = estimateMb * 5 / 4 + 64;
        if (physicalBytes > 0)
        {
            int quarter = (int)Math.Min(int.MaxValue, physicalBytes / 4 / (1024 * 1024));
            wanted = Math.Min(wanted, Math.Max(FloorMb, quarter));
        }
        if (freeBytes > 0)
            wanted = Math.Min(wanted, Math.Max(LeastMb, (int)Math.Min(int.MaxValue, freeBytes / 2 / (1024 * 1024))));
        return wanted;
    }

    public static long PhysicalMemoryBytes => GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;

    /// <summary>The physical memory free now (Windows's available), 0 when it cannot be read.</summary>
    public static long FreeMemoryBytes
    {
        get
        {
            var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
            return GlobalMemoryStatusEx(ref status) ? (long)status.AvailPhys : 0;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatus
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
