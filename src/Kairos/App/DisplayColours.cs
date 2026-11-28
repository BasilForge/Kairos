using System.Runtime.InteropServices;
using System.Text;

namespace Kairos.App;

/// <summary>
/// The screens' colour setting from their graphics driver: NVIDIA's digital vibrance (NVAPI), else AMD's saturation (ADL).
/// Each driver library is loaded on first use only (no game listed: never). Intel has no such setting: no screen of its
/// is found, so nothing changes on it.
/// </summary>
public sealed class DisplayColours : IDisplayColours
{
    NvidiaColours? _nvidia;
    AmdColours? _amd;
    bool _loaded;

    public ColourLevel? Read(string device)
    {
        Load();
        return _nvidia?.Read(device) ?? _amd?.Read(device);
    }

    public bool Write(string device, int level)
    {
        Load();
        return _nvidia?.Write(device, level) == true || _amd?.Write(device, level) == true;
    }

    public void Forget()
    {
        _nvidia?.Forget();
        _amd?.Forget();
    }

    void Load()
    {
        if (_loaded)
            return;
        _loaded = true;
        _nvidia = NvidiaColours.Load();
        _amd = AmdColours.Load();
        string found = string.Join(" and ", new[] { _nvidia != null ? "NVIDIA" : null, _amd != null ? "AMD" : null }.OfType<string>());
        Engine.ObsLog.Info($"game colours: {(found.Length > 0 ? found + " colour settings found" : "no NVIDIA or AMD driver: nothing to change")}");
    }
}

/// <summary>
/// NVIDIA's digital vibrance through nvapi64.dll's query interface (the community-known ids for the vibrance calls, which
/// NVIDIA's public header leaves out): 0 is the screen's own (50 %), the info's top its most. A laptop's own panel on the
/// other graphics chip (Optimus) has no NVIDIA handle: none.
/// </summary>
sealed unsafe class NvidiaColours
{
    readonly delegate* unmanaged[Cdecl]<byte*, IntPtr*, int> _handleOf;
    readonly delegate* unmanaged[Cdecl]<IntPtr, uint, DvcInfo*, int> _info;
    readonly delegate* unmanaged[Cdecl]<IntPtr, uint, int, int> _set;
    readonly Dictionary<string, IntPtr> _handles = new(StringComparer.OrdinalIgnoreCase);

    NvidiaColours(IntPtr handleOf, IntPtr info, IntPtr set)
    {
        _handleOf = (delegate* unmanaged[Cdecl]<byte*, IntPtr*, int>)handleOf;
        _info = (delegate* unmanaged[Cdecl]<IntPtr, uint, DvcInfo*, int>)info;
        _set = (delegate* unmanaged[Cdecl]<IntPtr, uint, int, int>)set;
    }

    const uint Initialize = 0x0150E828, AssociatedDisplayHandle = 0x35C29134, GetDvcInfo = 0x4085DE45, SetDvcLevel = 0x172409B4;

    [StructLayout(LayoutKind.Sequential)]
    struct DvcInfo
    {
        public uint Version;
        public int Current, Min, Max;
    }

    public static NvidiaColours? Load()
    {
        if (!NativeLibrary.TryLoad("nvapi64.dll", typeof(NvidiaColours).Assembly, DllImportSearchPath.System32, out IntPtr lib)
            || !NativeLibrary.TryGetExport(lib, "nvapi_QueryInterface", out IntPtr query))
            return null;
        var ask = (delegate* unmanaged[Cdecl]<uint, IntPtr>)query;
        IntPtr init = ask(Initialize), handleOf = ask(AssociatedDisplayHandle), info = ask(GetDvcInfo), set = ask(SetDvcLevel);
        if (init == IntPtr.Zero || handleOf == IntPtr.Zero || info == IntPtr.Zero || set == IntPtr.Zero
            || ((delegate* unmanaged[Cdecl]<int>)init)() != 0)
            return null;
        return new NvidiaColours(handleOf, info, set);
    }

    IntPtr Handle(string device)
    {
        if (_handles.TryGetValue(device, out IntPtr h))
            return h;
        byte[] name = Encoding.ASCII.GetBytes(device + "\0");
        fixed (byte* p = name)
            if (_handleOf(p, &h) != 0)
                h = IntPtr.Zero;
        _handles[device] = h;
        return h;
    }

    public ColourLevel? Read(string device)
    {
        IntPtr h = Handle(device);
        if (h == IntPtr.Zero)
            return null;
        var info = new DvcInfo { Version = (uint)sizeof(DvcInfo) | (1u << 16) };
        return _info(h, 0, &info) == 0 && info.Max > info.Min ? new ColourLevel(info.Current, info.Min, info.Max) : null;
    }

    public bool Write(string device, int level)
    {
        IntPtr h = Handle(device);
        return h != IntPtr.Zero && _set(h, 0, level) == 0;
    }

    public void Forget() => _handles.Clear();
}

/// <summary>
/// AMD's saturation through ADL (atiadlxx.dll, installed with AMD's driver; its newer ADLX is a C++ interface .NET cannot
/// call directly): the screen's adapter and display found by its device name, the range read from the driver.
/// </summary>
sealed class AmdColours
{
    const int Ok = 0, Saturation = 1 << 2, MaxPath = 256;
    static readonly AdlMalloc Malloc = size => Marshal.AllocHGlobal(size); // kept: ADL holds it while it runs
    readonly Dictionary<string, (int Adapter, int Display)?> _screens = new(StringComparer.OrdinalIgnoreCase);

    public static AmdColours? Load()
    {
        try
        {
            return ADL_Main_Control_Create(Malloc, 1) == Ok ? new AmdColours() : null;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return null; // no AMD driver
        }
    }

    public ColourLevel? Read(string device) =>
        Find(device) is var (adapter, display)
        && ADL_Display_Color_Get(adapter, display, Saturation, out int current, out int def, out _, out int max, out _) == Ok && max > def
            ? new ColourLevel(current, def, max)
            : null;

    public bool Write(string device, int level) =>
        Find(device) is var (adapter, display) && ADL_Display_Color_Set(adapter, display, Saturation, level) == Ok;

    public void Forget() => _screens.Clear();

    (int Adapter, int Display)? Find(string device)
    {
        if (_screens.TryGetValue(device, out var known))
            return known;
        (int, int)? found = null;
        if (ADL_Adapter_NumberOfAdapters_Get(out int count) == Ok && count > 0)
        {
            int size = Marshal.SizeOf<AdapterInfo>();
            IntPtr list = Marshal.AllocHGlobal(size * count);
            try
            {
                for (int i = 0; i < count; i++)
                    Marshal.StructureToPtr(new AdapterInfo { Size = size }, list + i * size, false);
                if (ADL_Adapter_AdapterInfo_Get(list, size * count) == Ok)
                    for (int i = 0; i < count && found == null; i++)
                    {
                        var adapter = Marshal.PtrToStructure<AdapterInfo>(list + i * size);
                        if (string.Equals(adapter.DisplayName, device, StringComparison.OrdinalIgnoreCase))
                            found = DisplayOf(adapter.AdapterIndex);
                    }
            }
            finally
            {
                Marshal.FreeHGlobal(list);
            }
        }
        _screens[device] = found;
        return found;
    }

    /// <summary>The adapter's display that is connected and shown (its first).</summary>
    static (int, int)? DisplayOf(int adapter)
    {
        if (ADL_Display_DisplayInfo_Get(adapter, out int count, out IntPtr infos, 0) != Ok || infos == IntPtr.Zero)
            return null;
        try
        {
            int size = Marshal.SizeOf<DisplayInfo>();
            for (int i = 0; i < count; i++)
            {
                var info = Marshal.PtrToStructure<DisplayInfo>(infos + i * size);
                if ((info.InfoValue & 0x3) == 0x3 /* connected and mapped */ && info.LogicalAdapterIndex == adapter)
                    return (adapter, info.LogicalIndex);
            }
            return null;
        }
        finally
        {
            Marshal.FreeHGlobal(infos); // ADL made it with Malloc
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate IntPtr AdlMalloc(int size);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    struct AdapterInfo
    {
        public int Size, AdapterIndex;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = MaxPath)] public string Udid;
        public int BusNumber, DeviceNumber, FunctionNumber, VendorId;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = MaxPath)] public string AdapterName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = MaxPath)] public string DisplayName;
        public int Present, Exist;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = MaxPath)] public string DriverPath;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = MaxPath)] public string DriverPathExt;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = MaxPath)] public string PnpString;
        public int OsDisplayIndex;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    struct DisplayInfo
    {
        public int LogicalIndex, PhysicalIndex, LogicalAdapterIndex, PhysicalAdapterIndex, ControllerIndex;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = MaxPath)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = MaxPath)] public string Manufacturer;
        public int Type, OutputType, Connector, InfoMask, InfoValue;
    }

    const string Lib = "atiadlxx.dll";
    [DllImport(Lib), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int ADL_Main_Control_Create(AdlMalloc malloc, int connectedOnly);
    [DllImport(Lib), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int ADL_Adapter_NumberOfAdapters_Get(out int count);
    [DllImport(Lib), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int ADL_Adapter_AdapterInfo_Get(IntPtr info, int size);
    [DllImport(Lib), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int ADL_Display_DisplayInfo_Get(int adapter, out int count, out IntPtr infos, int forceDetect);
    [DllImport(Lib), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int ADL_Display_Color_Get(int adapter, int display, int type, out int current, out int def, out int min, out int max, out int step);
    [DllImport(Lib), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int ADL_Display_Color_Set(int adapter, int display, int type, int current);
}
