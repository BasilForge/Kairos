using System.Runtime.InteropServices;

namespace Kairos.App;

/// <summary>The screens Windows has: each one's device ("\\.\DISPLAY1"), the GPU that drives it, and its id as libobs names it.</summary>
public static class Displays
{
    public sealed record Screen(string Device, string Gpu, string MonitorId, bool Primary);

    /// <summary>Every attached screen (no handle opened: EnumDisplayDevices only).</summary>
    public static List<Screen> All()
    {
        var list = new List<Screen>();
        var adapter = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
        for (uint i = 0; EnumDisplayDevices(null, i, ref adapter, 0); i++, adapter.cb = Marshal.SizeOf<DISPLAY_DEVICE>())
        {
            if ((adapter.StateFlags & AttachedToDesktop) == 0)
                continue;
            var monitor = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
            string id = EnumDisplayDevices(adapter.DeviceName, 0, ref monitor, 1 /* EDD_GET_DEVICE_INTERFACE_NAME */) ? monitor.DeviceID : "";
            list.Add(new Screen(adapter.DeviceName, adapter.DeviceString, id, (adapter.StateFlags & PrimaryDevice) != 0));
        }
        return list;
    }

    /// <summary>The screen libobs captures for <paramref name="monitorId"/> (empty: the primary one); null when unknown.</summary>
    public static Screen? For(string? monitorId) => Pick(All(), monitorId);

    public static Screen? Pick(IReadOnlyList<Screen> screens, string? monitorId) =>
        screens.FirstOrDefault(s => monitorId is { Length: > 0 } && s.MonitorId.Equals(monitorId, StringComparison.OrdinalIgnoreCase))
        ?? (monitorId is { Length: > 0 } && screens.Count > 1 ? null : screens.FirstOrDefault(s => s.Primary) ?? screens.FirstOrDefault());

    /// <summary>
    /// What a pipeline was built for: the captured screen (the primary one when none is chosen), its id and its own mode
    /// (<see cref="Mode"/>: a game's exclusive full screen keeps the key) and whether it is in Windows HDR (<paramref name="hdr"/>:
    /// the clip records HDR then); "none" when the chosen screen is gone (<see cref="Pick"/>).
    /// </summary>
    public static string Key(IReadOnlyList<Screen> screens, Func<string, (int W, int H, int Hz)> mode, string? monitorId, Func<string, bool>? hdr = null) =>
        Pick(screens, monitorId) is { } s ? $"{s.Device} {s.MonitorId} {mode(s.Device)}{(hdr?.Invoke(s.Device) == true ? " HDR" : "")}" : "none";

    /// <summary>
    /// Whether screen <paramref name="device"/> ("\\.\DISPLAY1") is in Windows HDR now: its output's colours are PQ (what
    /// libobs's gs_is_monitor_hdr reads, here with no graphics). False when unknown.
    /// </summary>
    public static bool Hdr(string? device)
    {
        if (device == null)
            return false;
        try
        {
            using var factory = Vortice.DXGI.DXGI.CreateDXGIFactory1<Vortice.DXGI.IDXGIFactory1>();
            for (uint a = 0; factory.EnumAdapters1(a, out var adapter).Success; a++)
                using (adapter)
                    for (uint o = 0; adapter.EnumOutputs(o, out var output).Success; o++)
                        using (output)
                        {
                            if (!device.Equals(output.Description.DeviceName, StringComparison.OrdinalIgnoreCase))
                                continue;
                            using var six = output.QueryInterfaceOrNull<Vortice.DXGI.IDXGIOutput6>();
                            return six?.Description1.ColorSpace == Vortice.DXGI.ColorSpaceType.RgbFullG2084NoneP2020;
                        }
        }
        catch (Exception e) when (e is COMException or DllNotFoundException or SharpGen.Runtime.SharpGenException)
        {
            // Unknown: SDR, as before.
        }
        return false;
    }

    /// <summary>
    /// The screen's own mode: its size and refresh rate as set in Windows (60 Hz and 1080p when unknown). Not the mode a
    /// game in exclusive full screen holds for a while: the hardware profile (and what failed on it) stays the same.
    /// </summary>
    public static (int Width, int Height, int Hz) Mode(string? device)
    {
        var mode = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
        bool read = EnumDisplaySettings(device, -2 /* ENUM_REGISTRY_SETTINGS */, ref mode) && mode.dmPelsWidth > 0
                    || EnumDisplaySettings(device, -1 /* ENUM_CURRENT_SETTINGS */, ref mode);
        return read && mode.dmPelsWidth > 0
            ? (mode.dmPelsWidth, mode.dmPelsHeight, mode.dmDisplayFrequency > 1 ? NominalHz(mode.dmDisplayFrequency) : 60)
            : (1920, 1080, 60);
    }

    /// <summary>The screen's handle (HMONITOR) from its place as Windows sets it now, or 0 when unknown.</summary>
    public static IntPtr Monitor(string? device)
    {
        var mode = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
        return device != null && EnumDisplaySettings(device, -1 /* ENUM_CURRENT_SETTINGS */, ref mode)
            ? MonitorFromPoint(new Point(mode.dmPositionX, mode.dmPositionY), 0 /* MONITOR_DEFAULTTONULL */)
            : IntPtr.Zero;
    }

    static readonly int[] Rates = [24, 25, 30, 48, 50, 60, 72, 75, 90, 100, 120, 144, 165, 170, 175, 180, 200, 240, 280, 300, 360, 480, 500, 540];

    /// <summary>Windows says 59 for a 59.94 Hz screen (and 119, 143...): the rate it is sold as.</summary>
    public static int NominalHz(int hz) => Array.IndexOf(Rates, hz) < 0 && Array.IndexOf(Rates, hz + 1) >= 0 ? hz + 1 : hz;

    /// <summary>Every display adapter Windows has a driver for: its name and driver version (from the registry, read only).</summary>
    public static List<(string Name, string Driver)> Adapters()
    {
        var list = new List<(string, string)>();
        using var cls = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
        foreach (string sub in cls?.GetSubKeyNames() ?? [])
        {
            if (sub.Length != 4 || !char.IsDigit(sub[0]))
                continue;
            try
            {
                using var key = cls!.OpenSubKey(sub);
                if (key?.GetValue("DriverDesc") is string name && !list.Any(a => a.Item1 == name))
                    list.Add((name, key.GetValue("DriverVersion") as string ?? ""));
            }
            catch (System.Security.SecurityException)
            {
                // A key Windows keeps to itself: not a display adapter Kairos needs.
            }
        }
        return list;
    }

    public static string CpuName()
    {
        using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
        return (key?.GetValue("ProcessorNameString") as string)?.Trim() ?? "";
    }

    /// <summary>Running on a battery now (a laptop unplugged).</summary>
    public static bool OnBattery() => GetSystemPowerStatus(out var power) && power.ACLineStatus == 0 && power.BatteryFlag != 128;

    /// <summary>The PC has a battery, plugged in or not (a laptop): Windows says neither "no battery" (128) nor "unknown" (255).</summary>
    public static bool HasBattery() => GetSystemPowerStatus(out var power) && (power.BatteryFlag & 128) == 0;

    [StructLayout(LayoutKind.Sequential)]
    struct SYSTEM_POWER_STATUS { public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag; public int BatteryLifeTime, BatteryFullLifeTime; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public int dmFields, dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettings(string? device, int mode, ref DEVMODE devMode);
    [DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(Point point, uint flags);

    record struct Point(int X, int Y);

    const uint AttachedToDesktop = 0x1, PrimaryDevice = 0x4;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool EnumDisplayDevices(string? device, uint index, ref DISPLAY_DEVICE info, uint flags);

    /// <summary>
    /// Windows's SDR white on screen <paramref name="device"/> ("\\.\DISPLAY1"), in nits: what its "SDR content brightness"
    /// slider gives SDR pictures under Windows HDR; null when Windows cannot tell. Read from DisplayConfig, no handle opened.
    /// </summary>
    public static float? SdrWhiteNits(string? device)
    {
        if (device == null || GetDisplayConfigBufferSizes(OnlyActivePaths, out uint pathCount, out uint modeCount) != 0)
            return null;
        var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
        var modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
        if (QueryDisplayConfig(OnlyActivePaths, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero) != 0)
            return null; // the screens changed between the two calls: unknown this time
        foreach (var path in paths.AsSpan(0, (int)pathCount))
        {
            var source = new DISPLAYCONFIG_SOURCE_DEVICE_NAME
            {
                Header = new() { Type = 1 /* GET_SOURCE_NAME */, Size = Marshal.SizeOf<DISPLAYCONFIG_SOURCE_DEVICE_NAME>(), AdapterLow = path.SourceAdapterLow, AdapterHigh = path.SourceAdapterHigh, Id = path.SourceId },
            };
            if (DisplayConfigGetDeviceInfo(ref source) != 0 || !device.Equals(source.ViewGdiDeviceName, StringComparison.OrdinalIgnoreCase))
                continue;
            var white = new DISPLAYCONFIG_SDR_WHITE_LEVEL
            {
                Header = new() { Type = 11 /* GET_SDR_WHITE_LEVEL */, Size = Marshal.SizeOf<DISPLAYCONFIG_SDR_WHITE_LEVEL>(), AdapterLow = path.TargetAdapterLow, AdapterHigh = path.TargetAdapterHigh, Id = path.TargetId },
            };
            return DisplayConfigGetDeviceInfo(ref white) == 0 ? Nits(white.SdrWhiteLevel) : null;
        }
        return null;
    }

    /// <summary>Windows's SDR white level in nits: 1000 is 80 nits, and its slider spans 80 to 480; 0 is unknown.</summary>
    internal static float? Nits(uint level) => level == 0 ? null : Math.Clamp(level * 80f / 1000f, 80f, 480f);

    const uint OnlyActivePaths = 2; // QDC_ONLY_ACTIVE_PATHS

    [StructLayout(LayoutKind.Sequential)]
    internal struct DISPLAYCONFIG_PATH_INFO
    {
        public uint SourceAdapterLow;
        public int SourceAdapterHigh;
        public uint SourceId, SourceModeIndex, SourceFlags;
        public uint TargetAdapterLow;
        public int TargetAdapterHigh;
        public uint TargetId, TargetModeIndex, OutputTechnology, Rotation, Scaling, RefreshNumerator, RefreshDenominator, ScanLineOrdering, TargetAvailable, TargetFlags;
        public uint Flags;
    }

    /// <summary>Only a buffer here: QueryDisplayConfig fills it beside the paths.</summary>
    [StructLayout(LayoutKind.Sequential, Size = 64)]
    internal struct DISPLAYCONFIG_MODE_INFO
    {
        public uint InfoType;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DISPLAYCONFIG_DEVICE_INFO_HEADER
    {
        public int Type, Size;
        public uint AdapterLow;
        public int AdapterHigh;
        public uint Id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct DISPLAYCONFIG_SOURCE_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER Header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string ViewGdiDeviceName;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DISPLAYCONFIG_SDR_WHITE_LEVEL
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER Header;
        public uint SdrWhiteLevel;
    }

    [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint pathCount, [Out] DISPLAYCONFIG_PATH_INFO[] paths, ref uint modeCount, [Out] DISPLAYCONFIG_MODE_INFO[] modes, IntPtr topology);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_SOURCE_DEVICE_NAME request);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_SDR_WHITE_LEVEL request);

    /// <summary>The work area (the screen less the taskbar) of the screen under the mouse, in WPF's units; null when unknown.</summary>
    public static System.Windows.Size? WorkAreaAtCursor()
    {
        if (!GetCursorPos(out var at))
            return null;
        IntPtr monitor = MonitorFromPoint(at, 2 /* MONITOR_DEFAULTTONEAREST */);
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(monitor, ref info))
            return null;
        double scale = GetDpiForMonitor(monitor, 0 /* MDT_EFFECTIVE_DPI */, out uint dpi, out _) == 0 && dpi > 0 ? 96.0 / dpi : 1;
        return new System.Windows.Size((info.Work.Right - info.Work.Left) * scale, (info.Work.Bottom - info.Work.Top) * scale);
    }

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int cbSize; public RECT Monitor, Work; public uint Flags; }
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);

    /// <summary>DWM_TIMING_INFO's refresh count, composed frame count and refresh period (dwmapi.h packs it to 1 byte: 292 bytes).</summary>
    public static unsafe (ulong Refreshes, ulong Composed, double PeriodMs)? DwmTiming()
    {
        byte* info = stackalloc byte[292];
        new Span<byte>(info, 292).Clear();
        *(uint*)info = 292;
        if (DwmGetCompositionTimingInfo(IntPtr.Zero, info) != 0)
            return null;
        ulong period = *(ulong*)(info + 12), refreshes = *(ulong*)(info + 36), composed = *(ulong*)(info + 56);
        return (refreshes, composed, period * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
    }

    [DllImport("dwmapi.dll")] static extern unsafe int DwmGetCompositionTimingInfo(IntPtr window, byte* info);
}
