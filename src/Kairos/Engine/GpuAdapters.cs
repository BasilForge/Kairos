using Vortice.DXGI;

namespace Kairos.Engine;

/// <summary>The graphics adapters in DXGI's order (the number libobs and FFmpeg take), and the one libobs draws on.</summary>
public static class GpuAdapters
{
    /// <summary>An adapter: its name, its id (LUID), its own memory, and whether it is Windows's software one.</summary>
    public readonly record struct AdapterInfo(string Name, long Luid, ulong DedicatedMemory, bool Software);

    const ulong GiB = 1UL << 30;

    /// <summary>Every adapter, in IDXGIFactory1.EnumAdapters1's order; none when DXGI cannot list them.</summary>
    public static List<AdapterInfo> List()
    {
        var list = new List<AdapterInfo>();
        try
        {
            using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
            for (uint i = 0; factory.EnumAdapters1(i, out var adapter).Success; i++)
                using (adapter)
                {
                    var d = adapter.Description1;
                    list.Add(new AdapterInfo(d.Description, Luid(d.Luid), (ulong)d.DedicatedVideoMemory, (d.Flags & AdapterFlags.Software) != 0));
                }
        }
        catch (SharpGen.Runtime.SharpGenException)
        {
            // No DXGI answer: adapter 0, as before.
        }
        return list;
    }

    /// <summary>The adapter Windows names for high performance; null before Windows 10 1803 or when it cannot tell.</summary>
    public static long? HighPerformanceLuid()
    {
        try
        {
            using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
            using var newer = factory.QueryInterfaceOrNull<IDXGIFactory6>();
            if (newer == null || newer.EnumAdapterByGpuPreference(0, GpuPreference.HighPerformance, out IDXGIAdapter1? adapter).Failure || adapter == null)
                return null;
            using (adapter)
                return Luid(adapter.Description1.Luid);
        }
        catch (SharpGen.Runtime.SharpGenException)
        {
            return null;
        }
    }

    /// <summary>The adapter's number in DXGI's order (what FFmpeg's D3D11 device takes); 0 when it is not found.</summary>
    public static int IndexOf(long luid) => Math.Max(0, List().FindIndex(a => a.Luid == luid));

    /// <summary>
    /// The adapter libobs draws on: the first (the one driving the screen), except on a laptop (it has a battery) whose first
    /// one is its own small chip (under 1 GiB of memory of its own) while Windows's high-performance one is a real card (2 GiB
    /// or more): that card then, so a game on it shares its picture with libobs and NVENC or AMF encode where the picture is.
    /// A desktop with its chip turned on (an RTX 4070 Ti beside a UHD 770) has no battery: the first, as always.
    /// </summary>
    public static int Pick(List<AdapterInfo> list, long? highPerformance, bool hasBattery)
    {
        int k = hasBattery && highPerformance is { } luid ? list.FindIndex(a => a.Luid == luid) : -1;
        return k > 0 && list[0].DedicatedMemory < GiB && list[k].DedicatedMemory >= 2 * GiB && !list[k].Software ? k : 0;
    }

    static long Luid(Vortice.Luid id) => id.LowPart | ((long)id.HighPart << 32);
}
