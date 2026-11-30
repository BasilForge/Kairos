using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Kairos.Engine;

/// <summary>
/// How often a game capture may try to hook a game. libobs tries every 2 s for as long as it has a target, and each try
/// a game refuses starts one more inject-helper: a user's League of Legends got 438 in 15 minutes and they piled up until
/// the PC had to be restarted, another's Roblox 9,861 in a day. Here a game process gets <see cref="MaxTries"/> at most,
/// one at a time: libobs has the target only for the moment it starts a helper, and again once the hook is in (then it
/// starts none). A game that took none of them is left to the screen, as one Kairos cannot open.
/// </summary>
public sealed class HookAttempts
{
    /// <summary>The wait before the second try and the third: a game still loading may not have been listening yet.</summary>
    static readonly TimeSpan[] Gaps = [TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30)];

    internal const int MaxTries = 3; // Gaps.Length + 1

    /// <summary>libobs starts a helper on its next tick, a frame or so after it got the target.</summary>
    static readonly TimeSpan StartingHelper = TimeSpan.FromSeconds(0.9);

    /// <summary>A helper's life (it asks for 4 s, then ends), the time the last try has to bring the hook in.</summary>
    static readonly TimeSpan HelperLife = TimeSpan.FromSeconds(6);

    /// <summary>A helper still there after this has hung: it is ended; and one that cannot be means no more tries.</summary>
    static readonly TimeSpan HelperHung = TimeSpan.FromSeconds(15), HelperStays = TimeSpan.FromSeconds(60);

    /// <summary>
    /// The hook in with no picture for this long, looked at once a second: the game stops each capture (a user's EA SPORTS
    /// FC 27, 1,665 tries in 95 minutes, never a picture). A look missing for longer than <see cref="InGap"/> starts it over.
    /// </summary>
    static readonly TimeSpan InNoPicture = TimeSpan.FromSeconds(60), InGap = TimeSpan.FromSeconds(3);

    sealed class Tried
    {
        public int Count;
        public DateTime Last;
        public bool GaveUp;
        public DateTime InSince, InLast;
    }

    readonly Dictionary<uint, Tried> _games = [];
    DateTime? _helperSince;

    /// <summary>What this look decides.</summary>
    /// <param name="Target">libobs may have the game as its target now.</param>
    /// <param name="EndHelper">A helper has hung: end it.</param>
    public readonly record struct Step(bool Target, bool EndHelper = false);

    /// <summary>The process id was reused by another game: it starts anew.</summary>
    public void Forget(uint pid) => _games.Remove(pid);

    /// <summary>The program each process id was seen running (one engine's, across its rebuilds).</summary>
    readonly Dictionary<uint, string> _exes = [];

    /// <summary>
    /// Process <paramref name="pid"/> runs <paramref name="exe"/>: an id Windows gave another game before starts anew. True
    /// then, so what else the engine learnt about that id (a black hook) goes too.
    /// </summary>
    public bool Seen(uint pid, string exe)
    {
        bool reused = _exes.TryGetValue(pid, out string? was) && !was.Equals(exe, StringComparison.OrdinalIgnoreCase);
        if (reused)
            Forget(pid);
        _exes[pid] = exe;
        return reused;
    }

    /// <summary>The tries at this game process are over: the screen records it.</summary>
    public bool GaveUpOn(uint pid) => _games.TryGetValue(pid, out var game) && game.GaveUp;

    /// <summary>A helper was started for <paramref name="pid"/> and has had its life (whether its hook came in, the caller looks).</summary>
    public bool Failed(uint pid, DateTime now) => _games.TryGetValue(pid, out var game) && game.Count > 0 && now - game.Last >= HelperLife;

    /// <param name="pid">The game's process.</param>
    /// <param name="hookIn">The hook is in the game: libobs takes it without a helper.</param>
    /// <param name="helperRunning">One of Kairos's helpers is running, for any game.</param>
    /// <param name="mayTry">A helper may start now (the game is where the capture looks at it).</param>
    /// <param name="maxTries">The tries this game gets (<see cref="GameDetect.HookTries"/>): one for an app not known as a game.</param>
    /// <param name="inFront">The game is in front: only then does a hook with no picture count against it (alt-tabbed out, none is drawn).</param>
    public Step Update(uint pid, bool hookIn, bool helperRunning, bool mayTry, DateTime now, int maxTries = MaxTries, bool inFront = true)
    {
        _helperSince = helperRunning ? _helperSince ?? now : null;
        if (!_games.TryGetValue(pid, out var game))
            _games[pid] = game = new Tried();
        if (hookIn)
        {
            // Looks come only while the capture has no picture: one missing for a while means the hook gave one meanwhile.
            if (!inFront || now - game.InLast > InGap)
                game.InSince = now;
            game.InLast = now;
            game.GaveUp = now - game.InSince >= InNoPicture;
            return new Step(!game.GaveUp);
        }
        if (game.Count > 0 && now - game.Last < StartingHelper)
            return new Step(true);
        if (helperRunning)
        {
            var running = now - _helperSince!.Value;
            game.GaveUp |= running >= HelperStays;
            return new Step(false, running >= HelperHung);
        }
        if (game.Count >= Math.Min(maxTries, MaxTries))
        {
            game.GaveUp |= now - game.Last >= HelperLife;
            return default;
        }
        if (!mayTry || game.GaveUp || (game.Count > 0 && now - game.Last < Gaps[game.Count - 1]))
            return default;
        game.Count++;
        game.Last = now;
        return new Step(true);
    }
}

/// <summary>
/// Other programs that load into a game as it starts: OBS's hook going in at the same moment can collide with them (a
/// crash, or a black picture), so its first try waits a few seconds after the game started; the screen records meanwhile.
/// </summary>
static class HookNeighbours
{
    /// <summary>RTSS (Afterburner's overlay) and Discord's overlay hook every game they see start.</summary>
    static readonly string[] Hookers = ["RTSS", "Discord", "DiscordPTB", "DiscordCanary"];

    /// <summary>A graphics DLL beside a game's program is a wrapper the game loads instead of Windows's (ReShade, ENB, Special K).</summary>
    static readonly string[] Wrappers = ["dxgi.dll", "d3d11.dll", "d3d12.dll", "d3d9.dll", "opengl32.dll"];

    /// <summary>How long after its start a game's first hook may come: at once, a few seconds with RTSS or Discord, longer with a wrapper.</summary>
    public static TimeSpan FirstTryAfter(bool otherHooks, bool wrapper) =>
        wrapper ? TimeSpan.FromSeconds(15) : otherHooks ? TimeSpan.FromSeconds(6) : TimeSpan.Zero;

    /// <summary>RTSS or Discord runs now (one snapshot; no process opened).</summary>
    public static bool OtherHooksRunning() =>
        App.ProcessList.Any((_, name) => Hookers.Any(h => h.Equals(name, StringComparison.OrdinalIgnoreCase)));

    /// <summary>The wrapper DLL beside <paramref name="exePath"/> (its file name), or null.</summary>
    public static string? Wrapper(string exePath, Func<string, bool>? exists = null)
    {
        string? folder = Path.GetDirectoryName(exePath);
        return folder == null ? null : Wrappers.FirstOrDefault(dll => (exists ?? File.Exists)(Path.Combine(folder, dll)));
    }
}

/// <summary>The graphics hook and its helpers, seen from outside: no game process is opened.</summary>
static class GameHook
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr OpenEventW(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, string name);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool CloseHandle(IntPtr handle);

    const uint Synchronize = 0x00100000;

    /// <summary>
    /// The hook is in process <paramref name="pid"/>: the event it makes on loading, which libobs looks for before it
    /// starts a helper. A Store app's sandbox has its own names, so one is never seen here: it is left to the screen.
    /// </summary>
    public static bool In(uint pid)
    {
        IntPtr found = OpenEventW(Synchronize, false, $"CaptureHook_Restart{pid}");
        if (found == IntPtr.Zero)
            return false;
        CloseHandle(found);
        return true;
    }

    /// <summary>A helper of this Kairos is running (OBS's are its own).</summary>
    public static bool HelperRunning() => EachHelper(_ => { }) > 0;

    /// <summary>Ends this Kairos's helpers; how many there were.</summary>
    public static int EndHelpers() => EachHelper(helper => helper.Kill());

    static int EachHelper(Action<Process> act)
    {
        if (!App.ProcessList.Any((_, name) => name.StartsWith("inject-helper", StringComparison.OrdinalIgnoreCase)))
            return 0; // nearly every look: one snapshot, no process object
        int count = 0;
        foreach (string name in (string[])["inject-helper64", "inject-helper32"])
            foreach (Process helper in Process.GetProcessesByName(name))
                using (helper)
                    try
                    {
                        if (helper.MainModule?.FileName.StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase) != true)
                            continue;
                        count++;
                        act(helper);
                    }
                    catch (Exception e) when (e is Win32Exception or InvalidOperationException or NotSupportedException)
                    {
                        // gone since the list, or out of reach: not one to wait for
                    }
        return count;
    }
}
