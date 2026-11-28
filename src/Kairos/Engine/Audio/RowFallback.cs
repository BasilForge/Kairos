namespace Kairos.Engine.Audio;

/// <summary>An app row (or Other sounds) as <see cref="RowFallback.Plan"/> sees it.</summary>
/// <param name="Failing">Its process's sound cannot be captured now.</param>
/// <param name="Muted">The user muted it.</param>
/// <param name="OffDefaultDevice">Its app plays on another device than Windows' default one, and not on that.</param>
public sealed record FallbackRow(string Id, bool Failing, bool Muted, bool OffDefaultDevice);

/// <summary>What stands in for rows that fail.</summary>
/// <param name="Use">All the PC's sound (the default device's) is recorded in the covered rows' place.</param>
/// <param name="Covered">The failing rows that need a stand-in (with <see cref="Use"/> false: they get none).</param>
/// <param name="LeaveMix">The rows whose own capture leaves the mix meanwhile: their sound is in the stand-in already.</param>
public sealed record FallbackPlan(bool Use, IReadOnlyList<string> Covered, IReadOnlySet<string> LeaveMix)
{
    public static readonly FallbackPlan None = new(false, [], new HashSet<string>());

    public bool Same(FallbackPlan other) => Use == other.Use && Covered.SequenceEqual(other.Covered) && LeaveMix.SetEquals(other.LeaveMix);
}

/// <summary>
/// Separate sources: an app row whose own sound cannot be captured is heard as all the PC's sound meanwhile. The rules
/// that keep that stand-in honest:
/// a muted row that fails needs none (nothing of it is wanted);
/// while any app row is muted there is none at all, since all the PC's sound holds the muted app (a voice chat muted
/// for privacy would be recorded): the failing row then records nothing, and its row says so;
/// a row whose app plays on another device is not in the default device's sound, so it keeps its own place in the mix.
/// </summary>
public static class RowFallback
{
    /// <param name="rows">The app rows and Other sounds, in the settings' order: never a device row or the microphone.</param>
    public static FallbackPlan Plan(IReadOnlyList<FallbackRow> rows)
    {
        var covered = rows.Where(r => r.Failing && !r.Muted).Select(r => r.Id).ToList();
        if (covered.Count == 0)
            return FallbackPlan.None;
        if (rows.Any(r => r.Muted))
            return new FallbackPlan(false, covered, new HashSet<string>());
        return new FallbackPlan(true, covered, rows.Where(r => !r.OffDefaultDevice).Select(r => r.Id).ToHashSet());
    }

    /// <summary>
    /// The rows whose processes (each row's, with all under them) play on another device and not on the default one.
    /// </summary>
    /// <param name="assignment">Each row's processes (<see cref="AudioPartition.Assign"/>).</param>
    /// <param name="onDefault">The processes playing on Windows' default device now.</param>
    /// <param name="elsewhere">Those playing on any other device.</param>
    public static HashSet<string> OffDefault(IReadOnlyDictionary<string, uint[]> assignment, IReadOnlyCollection<ProcInfo> processes,
        IReadOnlySet<uint> onDefault, IReadOnlySet<uint> elsewhere)
    {
        var rows = new HashSet<string>();
        if (elsewhere.Count == 0)
            return rows;
        // shortcut: parent links as the snapshot gives them, a reused parent pid included; it only decides a stand-in's mix
        var children = processes.ToLookup(p => p.Parent, p => p.Pid);
        foreach (var (row, tops) in assignment)
        {
            bool on = false, off = false;
            var seen = new HashSet<uint>();
            var next = new Stack<uint>(tops);
            while (next.TryPop(out uint pid))
            {
                if (pid == 0 || !seen.Add(pid))
                    continue;
                on |= onDefault.Contains(pid);
                off |= elsewhere.Contains(pid);
                foreach (uint child in children[pid])
                    next.Push(child);
            }
            if (off && !on)
                rows.Add(row);
        }
        return rows;
    }
}
