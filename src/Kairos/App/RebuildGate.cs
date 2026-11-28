namespace Kairos.App;

/// <summary>A pipeline rebuild that waits while a recording runs or a clip is written (it would end the one and drop the other).</summary>
public sealed class RebuildGate
{
    /// <summary>Why a rebuild waits (its first reason), or null.</summary>
    public string? Waiting { get; private set; }

    /// <summary>True: build now. False: kept (its first reason) until <see cref="Due"/>.</summary>
    public bool Ask(string why, bool busy)
    {
        if (!busy)
        {
            Waiting = null;
            return true;
        }
        Waiting ??= why;
        return false;
    }

    /// <summary>A waiting rebuild whose recording or save has ended: true once.</summary>
    public bool Due(bool busy)
    {
        if (Waiting == null || busy)
            return false;
        Waiting = null;
        return true;
    }
}
