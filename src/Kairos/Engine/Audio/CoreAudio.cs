using System.Runtime.InteropServices;

namespace Kairos.Engine.Audio;

/// <summary>The Windows Core Audio interfaces Kairos uses (mmdeviceapi.h, audioclient.h, audiopolicy.h), in vtable order.</summary>
static class CoreAudio
{
    public const int Render = 0, Capture = 1, Active = 1, Console = 0, Multimedia = 1, Communications = 2, ClsctxAll = 23;

    /// <summary>Where processes play, for the playback devices added as rows (ids as libobs names them).</summary>
    public sealed class RowDeviceSessions
    {
        /// <summary>Playing on a row's device now (process, device).</summary>
        public Dictionary<uint, string> Playing { get; } = [];
        /// <summary>With an idle session left on a row's device (Windows keeps one until the app closes).</summary>
        public Dictionary<uint, string> Idle { get; } = [];
        /// <summary>Playing on a device that is no row now.</summary>
        public HashSet<uint> PlayingElsewhere { get; } = [];
        /// <summary>Of those, playing on Windows' default playback device: where an app's own sound goes.</summary>
        public HashSet<uint> PlayingOnMain { get; } = [];
    }

    /// <summary>The processes playing now on Windows' default playback device, and those playing on any other (<see cref="RowFallback.OffDefault"/>).</summary>
    public sealed class DefaultDeviceSessions
    {
        public HashSet<uint> OnDefault { get; } = [];
        public HashSet<uint> Elsewhere { get; } = [];
    }

    /// <summary>The processes with an audio session on any active output device (playing or idle, not ended); not system sounds.</summary>
    /// <param name="split">Playback devices added as rows (their ids, as libobs names them), told apart in <paramref name="rows"/>.</param>
    /// <param name="all">Filled with every session seen (<see cref="SoundMap"/>).</param>
    public static HashSet<uint> ProcessesWithSound(IReadOnlySet<string>? split = null, RowDeviceSessions? rows = null, DefaultDeviceSessions? byDefault = null,
        List<SoundMap.Session>? all = null)
    {
        var pids = new HashSet<uint>();
        string? main = byDefault != null || rows != null ? DefaultRenderId() : null;
        EachSession((id, pid, state) =>
        {
            pids.Add(pid);
            all?.Add(new(id, pid, state == 1 /* active */));
            if (byDefault != null && main != null && state == 1 /* active */)
                (id == main ? byDefault.OnDefault : byDefault.Elsewhere).Add(pid);
            string? splitId = split != null && split.Contains(id) ? id : null;
            if (rows != null && splitId != null)
                (state == 1 /* active */ ? rows.Playing : rows.Idle).TryAdd(pid, splitId);
            else if (rows != null && state == 1)
            {
                rows.PlayingElsewhere.Add(pid);
                if (id == main)
                    rows.PlayingOnMain.Add(pid);
            }
        });
        return pids;
    }

    /// <summary>Every app's audio session not ended on each active playback device: the device's id, the process, its state (1: playing).</summary>
    static void EachSession(Action<string, uint, int> each)
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        try
        {
            if (enumerator.EnumAudioEndpoints(Render, Active, out var devices) != 0)
                return;
            devices.GetCount(out uint count);
            for (uint i = 0; i < count; i++)
            {
                if (devices.Item(i, out var device) != 0)
                    continue;
                string id = device.GetId(out string got) == 0 ? got : "";
                Guid iid = typeof(IAudioSessionManager2).GUID;
                if (device.Activate(ref iid, ClsctxAll, IntPtr.Zero, out object activated) == 0)
                {
                    var manager = (IAudioSessionManager2)activated;
                    if (manager.GetSessionEnumerator(out var sessions) == 0)
                    {
                        sessions.GetCount(out int n);
                        for (int s = 0; s < n; s++)
                            if (sessions.GetSession(s, out object session) == 0)
                            {
                                var control = (IAudioSessionControl2)session;
                                if (control.GetState(out int state) == 0 && state != 2 /* expired */ &&
                                    control.GetProcessId(out uint pid) == 0 && pid != 0)
                                    each(id, pid, state);
                                Marshal.ReleaseComObject(session);
                            }
                        Marshal.ReleaseComObject(sessions);
                    }
                    Marshal.ReleaseComObject(manager);
                }
                Marshal.ReleaseComObject(device);
            }
            Marshal.ReleaseComObject(devices);
        }
        finally
        {
            Marshal.ReleaseComObject(enumerator);
        }
    }

    /// <summary>
    /// An app other than Kairos has a sound session on a playback device that is not the default one: process
    /// loopback's exclude mode would record it, the default device's own capture would not.
    /// </summary>
    public static bool OthersPlayOffDefault()
    {
        string? main = DefaultRenderId();
        return OthersPlay(id => id != main);
    }

    /// <summary>An app other than Kairos has a sound session on the playback device <paramref name="id"/>.</summary>
    public static bool OthersPlayOn(string id) => OthersPlay(device => device.Equals(id, StringComparison.OrdinalIgnoreCase));

    /// <summary>An app other than Kairos has a sound session (playing or idle) on a playback device <paramref name="on"/> takes.</summary>
    static bool OthersPlay(Func<string, bool> on)
    {
        uint self = (uint)Environment.ProcessId;
        var found = new HashSet<uint>();
        EachSession((id, pid, _) =>
        {
            if (on(id) && pid != self)
                found.Add(pid);
        });
        // Program files only for the few found there, never a snapshot of every process (Kairos's own windows play from
        // its tree, never another app).
        return found.Any(pid => App.ForegroundApp.ImagePath((int)pid) is not { } path
                                || !Path.GetFileNameWithoutExtension(path).Equals(App.ProcessList.SelfName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The processes with sound, and where they play for the playback devices recorded as rows of <paramref name="rows"/>
    /// (<see cref="DeviceRowPlayers"/>; null when no row is one), in one look at the devices.
    /// </summary>
    public static (HashSet<uint> All, RowDeviceSessions? OnRows, DefaultDeviceSessions ByDefault) Sound(IReadOnlyList<Settings.AudioSource> rows,
        List<SoundMap.Session>? all = null)
    {
        var outputs = rows.Where(r => r.Kind == Settings.AudioSourceKind.Output).Select(r => r.Target).ToHashSet();
        var sessions = outputs.Count > 0 ? new RowDeviceSessions() : null;
        var byDefault = new DefaultDeviceSessions();
        return (ProcessesWithSound(sessions != null ? outputs : null, sessions, byDefault, all), sessions, byDefault);
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    internal class MMDeviceEnumerator;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int state, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IMMNotificationClient client);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IMMNotificationClient client);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object activated);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    /// <summary>
    /// The id of the default playback device (what "Default" records: libobs opens Windows' console default, which a tool
    /// can set apart from the multimedia one), or null when there is none.
    /// </summary>
    public static string? DefaultRenderId() => DefaultId(Render, Console);

    /// <summary>The id of Windows' default communications playback device (where calls and voice chat often go).</summary>
    public static string? DefaultCallsId() => DefaultId(Render, Communications);

    /// <summary>
    /// The id of the default recording device as the microphone's "Default" opens it (libobs asks for the default
    /// communications device), or null when there is none.
    /// </summary>
    public static string? DefaultCaptureId() => DefaultId(Capture, Communications);

    static string? DefaultId(int flow, int role)
    {
        try
        {
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            try
            {
                return enumerator.GetDefaultAudioEndpoint(flow, role, out IMMDevice device) == 0 && device.GetId(out string id) == 0 ? id : null;
            }
            finally
            {
                Marshal.ReleaseComObject(enumerator);
            }
        }
        catch (COMException)
        {
            return null;
        }
    }

    /// <summary>The device <paramref name="id"/> is a Bluetooth headset's call link (<see cref="IsHandsFree"/>); false when it cannot be read.</summary>
    public static bool HandsFree(string id) => OnDevice(id, IsHandsFree, false);

    /// <summary>The device <paramref name="id"/>'s name, as libobs lists it too; null when it cannot be read.</summary>
    public static string? DeviceName(string id) => OnDevice(id, FriendlyName, null);

    /// <summary><paramref name="read"/> of the device <paramref name="id"/>, or <paramref name="otherwise"/> when Windows cannot open it.</summary>
    static T OnDevice<T>(string id, Func<IMMDevice, T> read, T otherwise)
    {
        try
        {
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            try
            {
                if (enumerator.GetDevice(id, out IMMDevice device) != 0)
                    return otherwise;
                try
                {
                    return read(device);
                }
                finally
                {
                    Marshal.ReleaseComObject(device);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(enumerator);
            }
        }
        catch (Exception e) when (e is COMException or InvalidCastException)
        {
            return otherwise;
        }
    }

    /// <summary>
    /// Windows spatial sound (Windows Sonic, Dolby Atmos or DTS) is on for the default playback device (the console one, as
    /// <see cref="DefaultRenderId"/> and libobs's Default take it): a game then hands its surround mix to
    /// Windows' spatial renderer, and Windows' capture of a process's sound keeps only the front left and right, so the
    /// voices in the centre are lost (the device's own capture keeps them). Windows is asked how many spatial objects it
    /// would give, none while spatial sound is off: no stream is opened, nothing plays. Any failure is off.
    /// <paramref name="log"/>: Windows' raw answer goes to the log (once a build).
    /// </summary>
    public static bool SpatialSoundOn(bool log = false)
    {
        try
        {
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            try
            {
                if (enumerator.GetDefaultAudioEndpoint(Render, Console, out IMMDevice device) != 0)
                    return false;
                try
                {
                    Guid iid = typeof(ISpatialAudioClient).GUID;
                    int activated = device.Activate(ref iid, ClsctxAll, IntPtr.Zero, out object client), counted = -1;
                    uint objects = 0;
                    if (activated == 0)
                        try
                        {
                            counted = ((ISpatialAudioClient)client).GetMaxDynamicObjectCount(out objects);
                        }
                        finally
                        {
                            Marshal.ReleaseComObject(client);
                        }
                    uint given = counted == 0 ? objects : 0;
                    int formFactor = given > 0 || log ? FormFactor(device) : -1; // read only where it is weighed or said
                    bool on = SpatialOn(given, formFactor);
                    if (log)
                    {
                        string tag = device.GetId(out string id) == 0 ? ObsLog.Hidden(id) : "a playback device";
                        ObsLog.Info(FormattableString.Invariant(
                            $"audio: spatial sound for {tag}: {(on ? "on" : "off")} ({objects} objects, form factor {formFactor}, activate 0x{activated:X8}, count 0x{counted:X8})"));
                    }
                    return on;
                }
                finally
                {
                    Marshal.ReleaseComObject(device);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(enumerator);
            }
        }
        catch (Exception e) when (e is COMException or InvalidCastException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Spatial sound is on: Windows gives spatial objects for the device (none while it is off).</summary>
    /// <param name="formFactor">PKEY_AudioEndpoint_FormFactor; -1 unread.</param>
    internal static bool SpatialOn(uint objects, int formFactor) =>
        // shortcut: HDMI, DisplayPort (9) and S/PDIF (8) count as off, as Dolby Atmos for home theatre is untested there;
        // count them once a tester confirms the device's own capture keeps the whole mix
        objects > 0 && formFactor is not (8 or 9);

    /// <summary>ISpatialAudioClient (spatialaudioclient.h): only what Kairos asks, in vtable order.</summary>
    [ComImport, Guid("BBF8E066-AAAA-49BE-9A4D-FD2A858EA27F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ISpatialAudioClient
    {
        [PreserveSig] int GetStaticObjectPosition(int type, out float x, out float y, out float z);
        [PreserveSig] int GetNativeStaticObjectTypeMask(out int mask);
        [PreserveSig] int GetMaxDynamicObjectCount(out uint count);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr group, int flags, out IntPtr control);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr group, int flags, out IntPtr volume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
    }

    [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName(out IntPtr name);
        [PreserveSig] int SetDisplayName(IntPtr name, IntPtr context);
        [PreserveSig] int GetIconPath(out IntPtr path);
        [PreserveSig] int SetIconPath(IntPtr path, IntPtr context);
        [PreserveSig] int GetGroupingParam(out Guid group);
        [PreserveSig] int SetGroupingParam(ref Guid group, IntPtr context);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr client);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr client);
        [PreserveSig] int GetSessionIdentifier(out IntPtr id);
        [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr id);
        [PreserveSig] int GetProcessId(out uint pid);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, uint streamFlags, long bufferDuration, long periodicity, IntPtr format, IntPtr sessionGuid);
        [PreserveSig] int GetBufferSize(out uint bufferFrames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint padding);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr eventHandle);
        [PreserveSig] int GetService([MarshalAs(UnmanagedType.LPStruct)] Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong devicePosition, out ulong qpcPosition);
        [PreserveSig] int ReleaseBuffer(uint frames);
        [PreserveSig] int GetNextPacketSize(out uint frames);
    }

    [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioRenderClient
    {
        [PreserveSig] int GetBuffer(uint frames, out IntPtr data);
        [PreserveSig] int ReleaseBuffer(uint frames, uint flags);
    }

    /// <summary>
    /// The recording devices the microphone's Default chooses among (<see cref="MicChoice"/>); null when Windows could not
    /// be asked. A device whose facts cannot be read is in neither list.
    /// </summary>
    public static MicFacts? Mics()
    {
        try
        {
            var facts = new MicFacts(DefaultCaptureId(), DefaultId(Capture, Multimedia), [], []);
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            try
            {
                if (enumerator.EnumAudioEndpoints(Capture, Active, out var devices) != 0)
                    return facts;
                devices.GetCount(out uint count);
                for (uint i = 0; i < count; i++)
                {
                    if (devices.Item(i, out var device) != 0)
                        continue;
                    try
                    {
                        if (device.GetId(out string id) != 0)
                            continue;
                        bool real = FormFactor(device) is 4 or 5 or 6, handsFree = IsHandsFree(device); // microphone, headset, handset
                        if (real)
                            facts.Real.Add(id);
                        if (handsFree)
                            facts.HandsFree.Add(id);
                    }
                    catch (Exception e) when (e is COMException or InvalidCastException)
                    {
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(device);
                    }
                }
                Marshal.ReleaseComObject(devices);
                return facts;
            }
            finally
            {
                Marshal.ReleaseComObject(enumerator);
            }
        }
        catch (COMException)
        {
            return null;
        }
    }

    /// <summary>PKEY_AudioEndpoint_FormFactor; -1 when it cannot be read.</summary>
    static int FormFactor(IMMDevice device) =>
        Property(device, new Guid("1da5d803-d492-4edd-8c23-e0c0ffee7f0e"), 0, v => v.Vt == 19 /* VT_UI4 */ ? (int)(uint)(long)v.Value : -1, -1);

    /// <summary>PKEY_Device_FriendlyName ("Headset Earphone (Arctis Nova 7 Chat)"); null when it cannot be read.</summary>
    static string? FriendlyName(IMMDevice device) =>
        Property(device, new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14, v => v.Vt == 31 /* VT_LPWSTR */ ? Marshal.PtrToStringUni(v.Value) : null, null);

    /// <summary>A device's property as <paramref name="read"/> takes it, before Windows' copy is freed; <paramref name="otherwise"/> when it cannot be read.</summary>
    static T Property<T>(IMMDevice device, Guid format, int id, Func<PropVariant, T> read, T otherwise)
    {
        if (device.OpenPropertyStore(0 /* STGM_READ */, out var store) != 0)
            return otherwise;
        try
        {
            var key = new PropertyKey(format, id);
            if (store.GetValue(ref key, out var value) != 0)
                return otherwise;
            T got = read(value);
            PropVariantClear(ref value);
            return got;
        }
        finally
        {
            Marshal.ReleaseComObject(store);
        }
    }

    /// <summary>
    /// A Bluetooth headset's call link (the Hands-Free profile, BTHHFENUM, which drops the headset's sound to call quality
    /// while open): its call microphone, and its call playback device alike; an LE Audio headset keeps its quality and is
    /// not one.
    /// </summary>
    static bool IsHandsFree(IMMDevice device) => ConnectedTo(device) is { } to && HandsFreeLink(to);

    /// <summary>Where the device's connector leads (its sound card's or link's device path); null when it cannot be read.</summary>
    static string? ConnectedTo(IMMDevice device)
    {
        Guid iid = typeof(IDeviceTopology).GUID;
        if (device.Activate(ref iid, ClsctxAll, IntPtr.Zero, out object activated) != 0)
            return null;
        var topology = (IDeviceTopology)activated;
        try
        {
            if (topology.GetConnector(0, out var connector) != 0)
                return null;
            try
            {
                return connector.GetDeviceIdConnectedTo(out string to) == 0 ? to : null;
            }
            finally
            {
                Marshal.ReleaseComObject(connector);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(topology);
        }
    }

    /// <summary>A device's connector leads to <paramref name="connectedTo"/>: a Bluetooth Hands-Free link (<see cref="IsHandsFree"/>).</summary>
    internal static bool HandsFreeLink(string connectedTo) => connectedTo.Contains("bthhfenum", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A device's connector leads to <paramref name="connectedTo"/>: a sound card Windows enumerates from its root, as virtual
    /// ones are (FxSound, VB-Cable, Voicemeeter), never hardware (HDAUDIO, USB, BTHENUM).
    /// shortcut: software devices enumerated as SWD count as real (Bluetooth LE Audio and ACX endpoints may lead there too);
    /// count them once a log shows no real one does.
    /// </summary>
    internal static bool SoftwareLink(string connectedTo) => connectedTo.Contains(@"\\?\root#", StringComparison.OrdinalIgnoreCase);

    /// <summary>The device <paramref name="id"/> is a software sound card (<see cref="SoftwareLink"/>); false when it cannot be read.</summary>
    public static bool Software(string id) => OnDevice(id, device => ConnectedTo(device) is { } to && SoftwareLink(to), false);

    /// <summary>
    /// Says when a recording device comes, goes or becomes Windows' default, as Windows tells it (no polling). The call
    /// comes on Windows' own thread: <paramref name="changed"/> only posts work elsewhere.
    /// </summary>
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class MicWatch : IMMNotificationClient, IDisposable
    {
        readonly Action _changed;
        IMMDeviceEnumerator? _enumerator;

        public MicWatch(Action changed)
        {
            _changed = changed;
            try
            {
                var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                if (enumerator.RegisterEndpointNotificationCallback(this) == 0)
                    _enumerator = enumerator;
                else
                    Marshal.ReleaseComObject(enumerator);
            }
            catch (COMException)
            {
            }
        }

        public void Dispose()
        {
            if (_enumerator is not { } enumerator)
                return;
            _enumerator = null;
            enumerator.UnregisterEndpointNotificationCallback(this);
            Marshal.ReleaseComObject(enumerator);
        }

        // A recording endpoint's id starts "{0.0.1." (a playback one "{0.0.0.").
        static bool IsCapture(string? id) => id?.StartsWith("{0.0.1.", StringComparison.Ordinal) == true;

        int IMMNotificationClient.OnDeviceStateChanged(string? id, int state) => Said(IsCapture(id));
        int IMMNotificationClient.OnDeviceAdded(string? id) => Said(IsCapture(id));
        int IMMNotificationClient.OnDeviceRemoved(string? id) => Said(IsCapture(id));
        int IMMNotificationClient.OnDefaultDeviceChanged(int flow, int role, string? id)
        {
            ObsLog.Info(App.LogLines.DefaultDevice(flow == Capture, role, id)); // a recording's sound that changed can come from here
            return Said(flow == Capture);
        }
        int IMMNotificationClient.OnPropertyValueChanged(string? id, PropertyKey key) => 0;

        int Said(bool capture)
        {
            if (capture)
                _changed();
            return 0;
        }
    }

    [ComImport, Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMNotificationClient
    {
        [PreserveSig] int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string? id, int state);
        [PreserveSig] int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string? id);
        [PreserveSig] int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string? id);
        [PreserveSig] int OnDefaultDeviceChanged(int flow, int role, [MarshalAs(UnmanagedType.LPWStr)] string? id);
        [PreserveSig] int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string? id, PropertyKey key);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PropertyKey(Guid format, int id)
    {
        public Guid Format = format;
        public int Id = id;
    }

    /// <summary>PROPVARIANT (24 bytes in 64 bits): the type, then its value (a number in the low bytes, or a pointer).</summary>
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    internal struct PropVariant
    {
        [FieldOffset(0)] public ushort Vt;
        [FieldOffset(8)] public IntPtr Value;
    }

    [DllImport("ole32.dll")]
    static extern int PropVariantClear(ref PropVariant value);

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
        [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant value);
        [PreserveSig] int Commit();
    }

    [ComImport, Guid("2A07407E-6497-4A18-9787-32F79BD0D98F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IDeviceTopology
    {
        [PreserveSig] int GetConnectorCount(out uint count);
        [PreserveSig] int GetConnector(uint index, out IConnector connector);
    }

    [ComImport, Guid("9c2c4058-23f5-41de-877a-df3af236a09e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IConnector
    {
        [PreserveSig] int GetConnectorType(out int type);
        [PreserveSig] int GetDataFlow(out int flow);
        [PreserveSig] int ConnectTo(IntPtr connectTo);
        [PreserveSig] int Disconnect();
        [PreserveSig] int IsConnected(out int connected);
        [PreserveSig] int GetConnectedTo(out IntPtr connectedTo);
        [PreserveSig] int GetConnectorIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetDeviceIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }
}
