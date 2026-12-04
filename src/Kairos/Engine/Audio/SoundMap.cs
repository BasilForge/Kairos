using Kairos.Settings;

namespace Kairos.Engine.Audio;

/// <summary>
/// The log's "audio map" of a game, and so a report's: the game, its processes under it and up to three above it, each
/// with the devices it plays on and the row that records it; other programs named only when no row records them.
/// Devices are never named: default, calls (Windows' communications device), device row n, device n. Call of Duty's
/// voice chat is missing from players' clips (OBS's own app capture misses it too): the cause is to come from their
/// reports (owner, 2026-11-26).
/// </summary>
public sealed class SoundMap
{
    /// <summary>Lines a game at most: one at the start and one each time a sound comes or goes.</summary>
    public const int PerGame = 20;

    /// <summary>One app's audio session on a playback device (the device's id, never written).</summary>
    public readonly record struct Session(string Device, uint Pid, bool Playing);

    uint _game;
    string? _key;
    int _written;

    /// <summary>The line to log for this look, or null: the same sounds as last time (playing or quiet aside), the game gone, or its lines used up.</summary>
    /// <param name="recorded">Each row's captured processes (their trees), as <see cref="AudioPartition"/> gave them.</param>
    /// <param name="main">Windows' default playback device's id; <paramref name="calls"/>: its communications one.</param>
    public string? Note(uint game, IReadOnlyCollection<ProcInfo> processes, IReadOnlyCollection<Session> sessions,
        IReadOnlyDictionary<string, uint[]> recorded, IReadOnlyList<AudioSource> rows, string selfName, string? main, string? calls)
    {
        if (game != _game)
            (_game, _key, _written) = (game, null, 0);
        var byPid = new Dictionary<uint, ProcInfo>();
        foreach (var p in processes)
            byPid.TryAdd(p.Pid, p);
        if (_written >= PerGame || !byPid.TryGetValue(game, out var played))
            return null;

        IEnumerable<uint> Up(uint pid)
        {
            for (int guard = 0; guard < 64 && byPid.TryGetValue(pid, out var p) && p.Parent != pid && byPid.ContainsKey(p.Parent); guard++)
                yield return pid = p.Parent;
        }
        bool Self(ProcInfo p) => p.Name.Equals(selfName, StringComparison.OrdinalIgnoreCase);
        var children = processes.ToLookup(p => p.Parent);
        var under = new List<uint>();
        var stack = new Stack<uint>([game]);
        while (stack.TryPop(out uint pid))
            if (!under.Contains(pid))
            {
                under.Add(pid);
                foreach (var child in children[pid].Where(c => c.Pid != pid))
                    stack.Push(child.Pid);
            }
        var above = Up(game).Take(3).ToList();
        var aboveKairos = processes.Where(Self).SelectMany(p => Up(p.Pid)).ToHashSet();
        var deviceRows = rows.Where(r => r.Kind == AudioSourceKind.Output).Select(r => r.Target).ToList();
        var otherDevices = new List<string>();
        var ofPid = sessions.ToLookup(s => s.Pid);

        string Device(string id)
        {
            if (id == main)
                return "default";
            if (id == calls)
                return "calls";
            if (deviceRows.IndexOf(id) is >= 0 and var row)
                return $"device row {row + 1}";
            if (!otherDevices.Contains(id))
                otherDevices.Add(id);
            return $"device {otherDevices.IndexOf(id) + 1}";
        }
        string? RowOf(uint pid)
        {
            foreach (uint at in Up(pid).Prepend(pid))
                foreach (var (id, tops) in recorded)
                    if (tops.Contains(at))
                        return rows.FirstOrDefault(r => r.Id == id)?.Kind switch
                        {
                            AudioSourceKind.Game => "Game",
                            AudioSourceKind.Discord => "Discord",
                            AudioSourceKind.OtherSounds => "Other sounds",
                            _ => "an app row",
                        };
            return null;
        }
        // The entry as written, and as compared (playing or quiet left out: a flip alone writes nothing)
        (string Line, string Key, bool Recorded) Entry(ProcInfo p, string? role)
        {
            var own = ofPid[p.Pid].OrderBy(s => s.Device, StringComparer.Ordinal).ToList();
            string? onRow = own.Select(s => s.Device).FirstOrDefault(deviceRows.Contains);
            string? row = RowOf(p.Pid);
            string where = row ?? (onRow != null ? Device(onRow) : VirtualAudio.IsMixerApp(p.Name) ? "none (sound mixer)"
                : aboveKairos.Contains(p.Pid) ? "none (above Kairos)" : "none");
            string name = role == null ? p.Name : $"{p.Name} ({role})";
            var heard = own.Select(s => (Device(s.Device), s.Playing ? " playing" : " quiet")).ToList();
            string With(bool states) => heard.Count == 0 ? "no sound" : string.Join(", ", heard.Select(h => states ? h.Item1 + h.Item2 : h.Item1));
            return ($"{name} {With(true)} -> {where}", $"{name} {With(false)} -> {where}", row != null);
        }

        var entries = new List<(string Line, string Key, bool Recorded)> { Entry(played, "the game") };
        foreach (uint pid in under.Skip(1).Order().Concat(above))
            if (byPid[pid] is var p && !Self(p) && ofPid.Contains(pid))
                entries.Add(Entry(p, under.Contains(pid) ? "under the game" : "above the game"));
        var pids = sessions.Select(s => s.Pid).Distinct().Order()
            .Where(pid => !under.Contains(pid) && !above.Contains(pid) && byPid.TryGetValue(pid, out var p) && !Self(p)).ToList();
        var others = pids.Select(pid => (byPid[pid].Name, Entry: Entry(byPid[pid], null))).ToList();
        var named = others.Where(o => !o.Entry.Recorded).Select(o => o.Entry).DistinctBy(e => e.Line).ToList();
        entries.AddRange(named.Take(8));
        if (named.Count > 8)
            entries.Add(($"+{named.Count - 8} more", $"+{named.Count - 8} more", false));
        var inOther = pids.Where(pid => RowOf(pid) == "Other sounds").Select(pid => byPid[pid].Name)
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        if (inOther.Count > 0)
        {
            string names = string.Join(", ", inOther.Take(8)) + (inOther.Count > 8 ? $", +{inOther.Count - 8} more" : "");
            entries.Add(($"other sounds: {names}", $"other sounds: {names}", true));
        }

        string key = string.Join(" | ", entries.Select(e => e.Key));
        if (key == _key)
            return null;
        _key = key;
        string line = $"audio map: {played.Name}: " + string.Join(" | ", entries.Select(e => e.Line));
        return ++_written == PerGame ? line + " (no more for this game)" : line;
    }
}
