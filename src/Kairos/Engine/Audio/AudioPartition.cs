using Kairos.Settings;

namespace Kairos.Engine.Audio;

/// <summary>A running process: its id, its parent's, and its name (no ".exe").</summary>
public readonly record struct ProcInfo(uint Pid, uint Parent, string Name);

/// <summary>
/// What the partition needs: the game's process (0: none yet), the rows, Kairos's own process name, and the processes
/// playing on a playback device added as a row, with that device's id (heard from that device, so from no process row).
/// </summary>
public sealed record PartitionInput(uint GamePid, IReadOnlyList<AudioSource> Rows, string SelfName, IReadOnlyDictionary<uint, string>? OnOutputs = null,
    Func<string, bool>? LeavesOut = null);

/// <summary>
/// Which processes each Separate-sources row captures. A capture takes a process and its children, so each row gets the
/// top process of its app (the game, Discord, an added app); "other" gets every other process with sound, except one
/// inside a captured tree (it is already heard), one above a named row's process (a launcher such as Steam holds its
/// game: capturing it would record the game twice; one that plays sound itself is heard in the Game row, <see cref="WithLauncher"/>),
/// a sound mixer app (SteelSeries Sonar plays every app's sound again:
/// each is heard from itself) and Kairos itself. No sound is captured twice: an app named outright
/// (Discord, an added app) claims its tree before the Game row, so a game that is really Discord's stream viewer, or
/// an added app gone full screen, stays in its own row; an app's second root process is heard as Other sounds.
/// </summary>
public static class AudioPartition
{
    static readonly Dictionary<uint, string> NoOutputs = [];

    /// <param name="startedAt">When a process started (any monotonic unit), or null when unknown: a parent that started
    /// after its child is a reused pid, not its launcher.</param>
    /// <param name="heardOn">Filled with the named rows whose app is heard on a device row instead: row id, device id (the
    /// Audio page says where their sound went).</param>
    /// <param name="pathOf">A process's program file, or null when unknown (<see cref="GameRoot"/>).</param>
    public static IReadOnlyDictionary<string, uint[]> Assign(IReadOnlyCollection<ProcInfo> processes, IReadOnlySet<uint> withSound,
        PartitionInput input, Func<uint, long?>? startedAt = null, IDictionary<string, string>? heardOn = null, Func<uint, string?>? pathOf = null)
    {
        var byPid = new Dictionary<uint, ProcInfo>();
        foreach (var p in processes)
            byPid.TryAdd(p.Pid, p);
        // A start time opens the process: asked only along the edges the rows walk, and once per process per call (never
        // every process on the PC every 2 s, the game's anti-cheat among them).
        var started = new Dictionary<uint, long?>();
        long? StartedAt(uint pid) => started.TryGetValue(pid, out var at) ? at : started[pid] = startedAt!(pid);
        bool Launched(ProcInfo p) => startedAt == null || StartedAt(p.Parent) is not { } parent || StartedAt(p.Pid) is not { } child || parent <= child;
        var children = processes.Where(p => p.Parent != p.Pid).ToLookup(p => p.Parent, p => p);

        // The top process of a run of same-named processes (an app's own helpers are its children).
        uint Top(uint pid)
        {
            for (int guard = 0; guard < 64 && byPid.TryGetValue(pid, out var p) && byPid.TryGetValue(p.Parent, out var parent)
                                && parent.Name.Equals(p.Name, StringComparison.OrdinalIgnoreCase) && p.Parent != pid && Launched(p); guard++)
                pid = p.Parent;
            return pid;
        }
        // A process's parents, the nearest first.
        IEnumerable<uint> Ancestors(uint pid)
        {
            for (int guard = 0; guard < 64 && byPid.TryGetValue(pid, out var p) && p.Parent != pid && Launched(p); guard++)
                yield return pid = p.Parent;
        }
        uint[] TopsNamed(Func<string, bool> name) =>
            processes.Where(p => name(p.Name)).Select(p => Top(p.Pid)).Distinct().ToArray();
        // What plays on a playback device added as a row is heard from that device: a tree holding such a process (the
        // process or one of its parents) is no row's.
        var onOutputs = input.OnOutputs ?? NoOutputs;
        var deviceOf = new Dictionary<uint, string>(); // a tree that plays on a device row: that device
        foreach (var (pid, device) in onOutputs)
            foreach (uint node in Ancestors(pid).Prepend(pid))
                deviceOf.TryAdd(node, device);

        // Each named row claims one tree, the apps named outright first; a root inside or above a claimed tree, or a
        // row's second root, is left for Other sounds.
        var result = new Dictionary<string, uint[]>();
        var named = new HashSet<uint>();
        var inside = new HashSet<uint>();
        var above = new HashSet<uint>();
        var spare = new List<uint>();
        void Claim(uint top)
        {
            named.Add(top);
            var stack = new Stack<uint>([top]);
            while (stack.TryPop(out uint pid))
                if (inside.Add(pid))
                    foreach (var child in children[pid])
                        if (Launched(child))
                            stack.Push(child.Pid);
            above.UnionWith(Ancestors(top));
        }
        // The game's root; the game itself when that tree also plays on a device row (a voice helper beside it or under it
        // there): the game's own sound stays in its row, never Other sounds' nor lost. A child of the game on that row is
        // then heard twice (a capture takes a process with its children): the game's sound first (owner's call, 2026-11-26).
        // The game itself playing on a device row is heard from that device.
        bool gameOwn = !onOutputs.ContainsKey(input.GamePid);
        uint GameTop()
        {
            uint root = GameRoot(processes, input.GamePid, startedAt == null ? null : StartedAt, pathOf);
            return deviceOf.ContainsKey(root) && gameOwn ? input.GamePid : root;
        }
        foreach (var row in input.Rows.OrderBy(r => r.Kind == AudioSourceKind.Game ? 1 : 0))
        {
            uint[] tops = row.Kind switch
            {
                AudioSourceKind.Game => input.GamePid != 0 && byPid.ContainsKey(input.GamePid) ? [GameTop()] : [],
                AudioSourceKind.Discord => TopsNamed(n => n is "Discord" or "DiscordPTB" or "DiscordCanary"),
                AudioSourceKind.App => TopsNamed(n => n.Equals(row.Target, StringComparison.OrdinalIgnoreCase)),
                _ => [],
            };
            var free = tops.Where(t => !inside.Contains(t) && !above.Contains(t)
                                       && (!deviceOf.ContainsKey(t) || row.Kind == AudioSourceKind.Game && gameOwn)).ToList();
            if (free.Count == 0)
            {
                if (heardOn != null && tops.Where(deviceOf.ContainsKey).Select(t => deviceOf[t]).FirstOrDefault() is { } device)
                    heardOn[row.Id] = device;
                continue;
            }
            if (row.Kind == AudioSourceKind.Game) // its launcher's own sound, unless that tree holds another row's sound
                free[0] = WithLauncher(processes, free[0], withSound, input.SelfName, startedAt == null ? null : StartedAt,
                    up => inside.Contains(up) || above.Contains(up) || deviceOf.ContainsKey(up));
            result[row.Id] = [free[0]];
            Claim(free[0]);
            spare.AddRange(free.Skip(1));
        }
        foreach (uint pid in spare.Where(pid => !inside.Contains(pid) && !above.Contains(pid)))
            Claim(pid); // its sound goes to Other sounds, as one tree
        var extraRoots = spare.Where(named.Contains).ToHashSet();

        // A parent of a process heard on a device row is left out as that process is: its tree's capture takes the
        // child's sound on every device, a second time (review 2026-11-14: Discord's voice twice through its parent).
        // A program above Kairos that stays (Steam, Playnite): its tree's capture would hold Kairos's own sounds, the chime
        var aboveKairos = processes.Where(p => p.Name.Equals(input.SelfName, StringComparison.OrdinalIgnoreCase)).SelectMany(p => Ancestors(p.Pid)).ToHashSet();
        var leavesOut = input.LeavesOut ?? VirtualAudio.IsMixerApp;
        bool Candidate(uint pid) => pid != 0 && !onOutputs.ContainsKey(pid) && !deviceOf.ContainsKey(pid) && !above.Contains(pid) && !aboveKairos.Contains(pid)
                                   && (!inside.Contains(pid) || extraRoots.Contains(pid))
                                   && !(byPid.TryGetValue(pid, out var p)
                                        && (p.Name.Equals(input.SelfName, StringComparison.OrdinalIgnoreCase) || leavesOut(p.Name)));
        var others = withSound.Select(pid => extraRoots.Contains(Top(pid)) ? Top(pid) : pid).Where(Candidate).ToHashSet();
        // One with an ancestor among the others is heard in that ancestor's tree.
        var other = others.Where(pid => !Ancestors(pid).Any(others.Contains)).Order().ToArray();
        if (input.Rows.FirstOrDefault(r => r.Kind == AudioSourceKind.OtherSounds) is { } otherRow && other.Length > 0)
            result[otherRow.Id] = other;
        return result;
    }

    /// <summary>
    /// <see cref="Assign"/> as the watcher looks, with what Other sounds captures kept while it runs
    /// (<paramref name="kept"/>, changed in place): Other sounds took a process only while it had a sound session, so a
    /// sound that began after its app's session had closed (a browser closes its own after a few silent seconds) was
    /// captured from the next look on, its start lost. A capture left on a silent process records nothing. One that has
    /// exited is dropped: its pid may be another program's next. Only what Other sounds took is kept: a process heard
    /// from a device row or in another row's tree was never its capture, and kept it was captured here as well the moment
    /// its session there closed, its next sound recorded twice (review 2026-11-25). <paramref name="seen"/> gets what it
    /// looked at: those kept that still run, and those with sound.
    /// shortcut: a program's very first sound still waits for the next look (2 s at most); session notifications from
    /// Windows would close that, if it is ever reported.
    /// </summary>
    public static IReadOnlyDictionary<string, uint[]> AssignKeeping(HashSet<uint> kept, IReadOnlyCollection<ProcInfo> processes,
        IReadOnlySet<uint> withSound, PartitionInput input, Func<uint, long?>? startedAt = null, IDictionary<string, string>? heardOn = null,
        Func<uint, string?>? pathOf = null, ISet<uint>? seen = null)
    {
        kept.IntersectWith(processes.Select(p => p.Pid));
        kept.UnionWith(withSound);
        var result = Assign(processes, kept, input, startedAt, heardOn, pathOf);
        seen?.UnionWith(kept);
        kept.Clear();
        if (input.Rows.FirstOrDefault(r => r.Kind == AudioSourceKind.OtherSounds) is { } other)
            kept.UnionWith(result.GetValueOrDefault(other.Id, []));
        return result;
    }

    /// <summary>
    /// Windows's own processes, and game libraries whose tree holds far more than the game (the store's pages and videos,
    /// overlays, friends' messages, other apps started from them: a Wallpaper Engine started from Steam): a game started
    /// from them is never captured with them (review 2026-11-14). Riot Client and Battle.net hold their games alone.
    /// </summary>
    static readonly HashSet<string> NeverLaunchers = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "svchost", "services", "wininit", "winlogon", "userinit", "sihost", "dwm", "csrss", "smss", "System", "RuntimeBroker",
        "steam", "steamwebhelper", "EpicGamesLauncher", "EpicWebHelper", "GalaxyClient", "GalaxyClientService", "upc", "UbisoftConnect",
        "EADesktop", "EABackgroundService", "Origin", "XboxPcApp", "gamelaunchhelper", "Playnite.DesktopApp", "Playnite.FullscreenApp",
    };

    /// <summary>
    /// The game's capture from <paramref name="root"/> (<see cref="GameRoot"/>), or from the nearest launcher above it
    /// (three parents at most) that plays sound itself: a launcher's own sound was heard nowhere (its tree holds the game,
    /// so Other sounds leaves it out), and Riot Client plays VALORANT's voice chat (OBS users found). Never through
    /// Windows's own processes, Kairos, a sound mixer app or one <paramref name="blocked"/> says holds another row's sound.
    /// </summary>
    public static uint WithLauncher(IReadOnlyCollection<ProcInfo> processes, uint root, IReadOnlySet<uint> withSound, string selfName,
        Func<uint, long?>? startedAt = null, Func<uint, bool>? blocked = null)
    {
        var byPid = new Dictionary<uint, ProcInfo>();
        foreach (var p in processes)
            byPid.TryAdd(p.Pid, p);
        uint pid = root;
        for (int hop = 0; hop < 3 && byPid.TryGetValue(pid, out var p) && p.Parent != pid && byPid.TryGetValue(p.Parent, out var up); hop++)
        {
            if (NeverLaunchers.Contains(up.Name) || up.Name.Equals(selfName, StringComparison.OrdinalIgnoreCase) || VirtualAudio.IsMixerApp(up.Name)
                || blocked?.Invoke(up.Pid) == true
                || startedAt != null && startedAt(up.Pid) is { } before && startedAt(pid) is { } after && before > after) // a reused pid
                return root;
            if (withSound.Contains(up.Pid))
                return up.Pid;
            pid = up.Pid;
        }
        return root;
    }

    /// <summary>
    /// The top of a game's own processes, whose capture takes them all (Windows adds the processes it starts later by
    /// itself): up through parents of the same name, or whose program is inside the game's install folder
    /// (<see cref="GameDetect.InstallFolder"/>), such as a bootstrapper or a launcher of its own that holds the game
    /// window's process and plays voice chat itself or from another helper it started. Never above that: Steam,
    /// Battle.net, Explorer and other launchers are outside the game's folder. A parent started after its child is a
    /// reused pid, not its launcher.
    /// </summary>
    /// <param name="pathOf">A process's program file (opened for that only, along this one line of parents).</param>
    public static uint GameRoot(IReadOnlyCollection<ProcInfo> processes, uint game, Func<uint, long?>? startedAt = null, Func<uint, string?>? pathOf = null)
    {
        var byPid = new Dictionary<uint, ProcInfo>();
        foreach (var p in processes)
            byPid.TryAdd(p.Pid, p);
        string? folder = pathOf?.Invoke(game) is { } path ? GameDetect.InstallFolder(path) : null;
        uint pid = game;
        for (int guard = 0; guard < 64 && byPid.TryGetValue(pid, out var p) && p.Parent != pid && byPid.TryGetValue(p.Parent, out var parent); guard++)
        {
            bool own = parent.Name.Equals(p.Name, StringComparison.OrdinalIgnoreCase)
                       || folder != null && pathOf!(parent.Pid) is { } up && up.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase);
            if (!own || startedAt != null && startedAt(parent.Pid) is { } before && startedAt(pid) is { } after && before > after)
                break;
            pid = parent.Pid;
        }
        return pid;
    }
}

/// <summary>
/// The processes heard on a playback device added as a row (<see cref="PartitionInput.OnOutputs"/>): one playing there,
/// and one only idle there (quiet: its sound comes back there, never twice) until it plays on another device. Windows
/// keeps an app's idle session on a device until the app closes: a user's Discord, heard once on Wave Link's Game device,
/// stayed out of its own row until it was started again, though it played on another device. One that plays on a row's
/// device AND on Windows' default playback device at once (a game whose voice chat goes to a mixer's Chat device, a
/// row) keeps its own row, which hears all of it: held by the device row alone, its own sound was recorded nowhere. A
/// stream kept open on any other device changes nothing (a game on a Game device row with a silent chat stream
/// elsewhere stays the device row's, recorded once).
/// </summary>
public sealed class DeviceRowPlayers
{
    readonly Dictionary<uint, string> _held = [];
    /// <summary>Heard playing on a device that is no row since: an idle session left on a row no longer counts.</summary>
    readonly HashSet<uint> _elsewhere = [];

    /// <param name="playing">Playing on a row's device now (process, device), or null: no device row.</param>
    /// <param name="idle">With an idle session on a row's device.</param>
    /// <param name="playingElsewhere">Playing on a device that is no row now.</param>
    /// <param name="onMain">Of those, playing on Windows' default playback device.</param>
    public IReadOnlyDictionary<uint, string>? Update(IReadOnlyDictionary<uint, string>? playing,
        IReadOnlyDictionary<uint, string>? idle = null, IReadOnlySet<uint>? playingElsewhere = null, IReadOnlySet<uint>? onMain = null)
    {
        if (playing == null)
        {
            _held.Clear();
            _elsewhere.Clear();
            return null;
        }
        idle ??= new Dictionary<uint, string>();
        playingElsewhere ??= new HashSet<uint>();
        onMain ??= new HashSet<uint>();
        foreach (uint pid in playingElsewhere.Where(pid => !playing.ContainsKey(pid) || onMain.Contains(pid)))
        {
            _held.Remove(pid);
            _elsewhere.Add(pid);
        }
        foreach (var (pid, device) in playing.Where(p => !onMain.Contains(p.Key)))
        {
            _held[pid] = device;
            _elsewhere.Remove(pid);
        }
        foreach (var (pid, device) in idle)
            if (!_elsewhere.Contains(pid))
                _held.TryAdd(pid, device);
        foreach (uint pid in _held.Keys.Where(pid => !playing.ContainsKey(pid) && !idle.ContainsKey(pid)).ToList())
            _held.Remove(pid); // its session there ended
        _elsewhere.RemoveWhere(pid => !idle.ContainsKey(pid) && !playingElsewhere.Contains(pid));
        return new Dictionary<uint, string>(_held);
    }
}
