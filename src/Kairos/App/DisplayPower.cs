using System.Runtime.InteropServices;

namespace Kairos.App;

/// <summary>
/// The screens turning off, on or dimmed (Windows's console display state), told to <c>changed</c> on a thread of Windows's
/// own: a freeze in the night often comes right when they go off. A callback registration, so no window is needed; Windows
/// tells the state once at the start.
/// </summary>
sealed class DisplayPower : IDisposable
{
    static Guid ConsoleDisplayState = new("6FE69556-704A-47A0-8F24-C28D936FDA47");
    const uint DeviceNotifyCallback = 2, PowerSettingChange = 0x8013;

    readonly Action<int> _changed;
    readonly Callback _callback; // kept: Windows calls it as long as the registration lives
    IntPtr _registration;

    public DisplayPower(Action<int> changed)
    {
        _changed = changed;
        _callback = OnChange;
        var recipient = new Subscribe { Callback = _callback };
        if (PowerSettingRegisterNotification(ref ConsoleDisplayState, DeviceNotifyCallback, ref recipient, out _registration) != 0)
            _registration = IntPtr.Zero; // no lines about the screens, nothing else lost
    }

    uint OnChange(IntPtr context, uint type, IntPtr setting)
    {
        try
        {
            if (type == PowerSettingChange && setting != IntPtr.Zero && Marshal.PtrToStructure<Setting>(setting) is { DataLength: >= 4 } s
                && s.PowerSetting == ConsoleDisplayState)
                _changed(s.Data);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // never back into Windows with an exception
        }
        return 0;
    }

    public void Dispose()
    {
        if (_registration != IntPtr.Zero)
            PowerSettingUnregisterNotification(_registration);
        _registration = IntPtr.Zero;
    }

    delegate uint Callback(IntPtr context, uint type, IntPtr setting);

    [StructLayout(LayoutKind.Sequential)]
    struct Subscribe
    {
        [MarshalAs(UnmanagedType.FunctionPtr)] public Callback Callback;
        public IntPtr Context;
    }

    /// <summary>POWERBROADCAST_SETTING with its data as one DWORD (the display state).</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct Setting
    {
        public Guid PowerSetting;
        public uint DataLength;
        public int Data;
    }

    [DllImport("powrprof.dll")]
    static extern uint PowerSettingRegisterNotification(ref Guid settingGuid, uint flags, ref Subscribe recipient, out IntPtr registration);

    [DllImport("powrprof.dll")]
    static extern uint PowerSettingUnregisterNotification(IntPtr registration);
}
