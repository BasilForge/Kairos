using System.Numerics;

namespace Kairos.App;

/// <summary>
/// Which pad combos fire, from one look at the pads (<see cref="PadReader"/>, ~40 looks a second, so a look allocates
/// nothing): a combo fires once when all its buttons are down on one pad and one of them just went down, whatever else is
/// held (a game's buttons and sticks are), never again until one of them is let go.
/// </summary>
public sealed class PadMatcher
{
    struct Entry(string id, uint buttons)
    {
        public readonly string Id = id;
        public readonly uint Buttons = buttons;
        public bool IsDown;
    }

    Entry[] _entries = [];
    readonly uint[] _before = new uint[PadReader.Slots];
    readonly List<string> _fired = [];

    /// <summary>How many combos are watched (none: the pads are never read).</summary>
    public int Count => _entries.Length;

    public void Set(IReadOnlyDictionary<string, uint> combos) =>
        _entries = [.. combos.Where(c => c.Value != 0).Select(c => new Entry(c.Key, c.Value))];

    /// <summary>One look (each slot's buttons); the combos that fire now, in a list kept for the next look.</summary>
    public IReadOnlyList<string> Look(uint[] pads)
    {
        _fired.Clear();
        for (int i = 0; i < _entries.Length; i++)
        {
            ref var e = ref _entries[i];
            bool held = false, fresh = false;
            for (int p = 0; p < PadReader.Slots; p++)
                if ((pads[p] & e.Buttons) == e.Buttons)
                {
                    held = true;
                    fresh |= (pads[p] & ~_before[p] & e.Buttons) != 0;
                }
            if (held && fresh && !e.IsDown)
                _fired.Add(e.Id);
            e.IsDown = held;
        }
        Array.Copy(pads, _before, PadReader.Slots);
        return _fired;
    }

    /// <summary>The combos held as watching starts (a combo just pressed into a hotkey box) count as down: no fire until pressed anew.</summary>
    public void Prime(uint[] pads)
    {
        Array.Copy(pads, _before, PadReader.Slots); // nothing just went down: held combos are marked down, none fires
        Look(pads);
    }
}

/// <summary>
/// A pad combo pressed into a hotkey box: the most buttons held together on one pad, taken once they are all let go.
/// Buttons already held as the box got focus count only after they are let go.
/// </summary>
public sealed class PadCapture(uint[] atStart)
{
    readonly uint[] _ignored = (uint[])atStart.Clone();
    int _pad = -1;
    uint _most;

    /// <summary>One look; the combo once its buttons are all let go, else 0.</summary>
    public uint Look(uint[] pads)
    {
        for (int p = 0; p < _ignored.Length; p++)
            _ignored[p] &= pads[p]; // a button held from before counts once it was let go
        for (int p = 0; p < pads.Length && _pad < 0; p++)
            if ((pads[p] & ~_ignored[p]) != 0)
                _pad = p;
        if (_pad < 0)
            return 0;
        uint now = pads[_pad] & ~_ignored[_pad];
        if (BitOperations.PopCount(now) > BitOperations.PopCount(_most))
            _most = now;
        if (now != 0)
            return 0;
        uint combo = _most;
        _pad = -1;
        _most = 0;
        return combo;
    }
}
