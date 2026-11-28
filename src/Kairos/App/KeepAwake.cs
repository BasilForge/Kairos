using System.Runtime.InteropServices;

namespace Kairos.App;

/// <summary>
/// A recording the user started keeps the PC awake until it ends (a long recording was cut by the PC going to sleep on
/// its own). A paused one lets it sleep, and the replay alone never holds it awake. Windows keeps the request for the
/// thread that made it: <see cref="Set"/> is called from the engine's window thread only (its tick), and ends with it.
/// </summary>
public static class KeepAwake
{
    const uint Continuous = 0x80000000, SystemRequired = 0x00000001;
    static bool _held;

    /// <summary>Whether the PC is kept awake: a recording that runs.</summary>
    public static bool Wanted(bool recording, bool paused) => recording && !paused;

    /// <summary>Asks Windows only when <paramref name="hold"/> changed.</summary>
    public static void Set(bool hold)
    {
        if (hold == _held)
            return;
        _held = hold;
        SetThreadExecutionState(hold ? Continuous | SystemRequired : Continuous);
    }

    [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);
}

/// <summary>
/// Kairos's own sounds that play now with the recorded system sound muted: two save sounds close together, and the
/// first one's end un-muted the sound while the second still played (it landed in the next clip). The mute is let go
/// when the last one ends; sounds of a pipeline replaced since count for nothing.
/// </summary>
public sealed class MuteHolds
{
    object? _owner;
    int _count;

    /// <summary>A sound starts over <paramref name="owner"/> (the pipeline whose sound is muted for it).</summary>
    public void Begin(object owner)
    {
        if (!ReferenceEquals(owner, _owner))
            (_owner, _count) = (owner, 0);
        _count++;
    }

    /// <summary>A sound ended: true when it was the last over <paramref name="owner"/>, so its sound is heard again.</summary>
    public bool End(object owner) => ReferenceEquals(owner, _owner) && _count > 0 && --_count == 0;
}
