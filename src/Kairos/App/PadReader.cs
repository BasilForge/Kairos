using System.Runtime.InteropServices;

namespace Kairos.App;

/// <summary>
/// Game pads' buttons through XInput: Xbox pads, pads in their Xbox mode (GameSir's, 8BitDo's) and PlayStation pads that an
/// app like DS4Windows or Steam shows as one. Read only while a pad hotkey is set (<see cref="HotkeyWatcher"/>) or a hotkey box has
/// focus. Asking XInput about an empty slot is the slow part, so the four slots are looked for every 2 s and only the
/// pads found are read in between.
/// </summary>
public sealed class PadReader
{
    public const int Slots = 4;
    /// <summary>The triggers pressed past half way, as two buttons above XInput's own.</summary>
    public const uint LeftTrigger = 0x10000, RightTrigger = 0x20000;
    const int FindEveryMs = 2000;
    const byte TriggerDown = 128;
    /// <summary>XInput's buttons (no Guide or Share: Windows keeps those for itself).</summary>
    const uint KnownButtons = 0xF3FF;

    readonly Func<int, uint?> _read;
    readonly uint[] _buttons = new uint[Slots];
    readonly bool[] _found = new bool[Slots];
    /// <summary>When the slots were last looked for (Environment.TickCount); null: never yet.</summary>
    int? _lastFind;

    public PadReader() : this(ReadXInput)
    {
    }

    /// <summary>Tests: <paramref name="read"/> gives a slot's buttons, or null when no pad is there.</summary>
    internal PadReader(Func<int, uint?> read) => _read = read;

    /// <summary>Each slot's buttons now (0: no pad there, or nothing pressed), in a buffer kept for the next look.</summary>
    /// <param name="now">Environment.TickCount.</param>
    public uint[] Look(int now)
    {
        bool find = _lastFind is not { } last || HotkeyWatcher.Gap(now, last) >= FindEveryMs;
        if (find)
            _lastFind = now;
        for (int slot = 0; slot < Slots; slot++)
        {
            uint? buttons = find || _found[slot] ? _read(slot) : null;
            _found[slot] = buttons != null;
            _buttons[slot] = buttons ?? 0;
        }
        return _buttons;
    }

    /// <summary>How many pads the last look found (for measuring).</summary>
    internal int Found => _found.Count(f => f);

    static bool _missing;

    static uint? ReadXInput(int slot)
    {
        if (_missing)
            return null;
        try
        {
            if (XInputGetState(slot, out var state) != 0)
                return null;
            return (state.Buttons & KnownButtons) | (state.LeftTrigger > TriggerDown ? LeftTrigger : 0) | (state.RightTrigger > TriggerDown ? RightTrigger : 0);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            _missing = true; // a Windows without XInput 1.4 (before 8): no pads
            return null;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct XInputState
    {
        public uint PacketNumber;
        public ushort Buttons;
        public byte LeftTrigger, RightTrigger;
        public short ThumbLX, ThumbLY, ThumbRX, ThumbRY;
    }

    [DllImport("xinput1_4.dll")]
    static extern int XInputGetState(int userIndex, out XInputState state);
}
