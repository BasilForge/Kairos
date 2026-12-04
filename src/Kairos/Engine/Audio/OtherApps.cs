using Kairos.Settings;

namespace Kairos.Engine.Audio;

/// <summary>An app Other sounds records (<paramref name="Recorded"/>), or one with sound that the leave-out rule keeps out of it.</summary>
public sealed record OtherApp(string Name, bool Recorded);

public static class OtherApps
{
    /// <summary>
    /// The processes Other sounds would take but for the leave-out rule: what the partition gives it with nothing left out,
    /// less what it gives it for real (<paramref name="real"/>, from the same <paramref name="withSound"/> and <paramref name="input"/>).
    /// </summary>
    public static IReadOnlyCollection<uint> LeftOut(IReadOnlyCollection<ProcInfo> processes, IReadOnlySet<uint> withSound, PartitionInput input,
        IReadOnlyDictionary<string, uint[]> real, Func<uint, long?>? startedAt = null, Func<uint, string?>? pathOf = null)
    {
        if (input.Rows.FirstOrDefault(r => r.Kind == AudioSourceKind.OtherSounds) is not { } row)
            return [];
        var all = AudioPartition.Assign(processes, withSound, input with { LeavesOut = _ => false }, startedAt, null, pathOf);
        return [.. all.GetValueOrDefault(row.Id, []).Except(real.GetValueOrDefault(row.Id, []))];
    }

    /// <summary>
    /// The apps of Other sounds by exe name (A-Z): those in a captured tree (<paramref name="otherTops"/> and the processes
    /// with sound below them), and <paramref name="leftOut"/>, the processes Other sounds would take but for the leave-out
    /// rule (the partition's own answer, so one it drops for another reason is never listed), so the user can put one back.
    /// Kairos itself is never listed.
    /// </summary>
    public static IReadOnlyList<OtherApp> List(IReadOnlyCollection<ProcInfo> processes, IReadOnlySet<uint> withSound,
        IReadOnlyCollection<uint> otherTops, IReadOnlyCollection<uint> leftOut, string selfName)
    {
        var byPid = new Dictionary<uint, ProcInfo>();
        foreach (var p in processes)
            byPid.TryAdd(p.Pid, p);
        var children = processes.Where(p => p.Parent != p.Pid).ToLookup(p => p.Parent);
        var recorded = new HashSet<uint>();
        var stack = new Stack<uint>(otherTops);
        while (stack.TryPop(out uint pid))
            if (byPid.ContainsKey(pid) && recorded.Add(pid))
                foreach (var child in children[pid])
                    stack.Push(child.Pid);
        // A captured top is named for itself; the processes below it only when they play.
        recorded.RemoveWhere(pid => !otherTops.Contains(pid) && !withSound.Contains(pid));

        var apps = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in processes.Where(p => !p.Name.Equals(selfName, StringComparison.OrdinalIgnoreCase)))
        {
            bool taken = recorded.Contains(p.Pid);
            if (taken || leftOut.Contains(p.Pid))
                apps[p.Name] = taken || apps.GetValueOrDefault(p.Name);
        }
        return [.. apps.OrderBy(a => a.Key, StringComparer.OrdinalIgnoreCase).Select(a => new OtherApp(a.Key, a.Value))];
    }
}
