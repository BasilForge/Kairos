using System.Diagnostics;

namespace Kairos.Engine.Trophies;

/// <summary>
/// The helper Kairos starts beside a running Steam game (<c>Kairos.exe --trophies &lt;appid&gt; &lt;pid&gt;</c>): it opens
/// the game's achievements through Steam (<see cref="SteamStats"/>), says how many there are, then writes a line for
/// each one the user unlocks, until the game (that process) ends. Its own process: Steam's library takes one app per
/// process, and anything going wrong in it never touches the engine.
/// </summary>
public static class TrophyHelper
{
    /// <summary>How often the achievements are read: Steam answers from its own memory.</summary>
    public const int PollMs = 500;

    /// <summary>Slack for an unlock's own time against this PC's clock: one older than the helper by more is an old one.</summary>
    const int ClockSlackSeconds = 60;

    public static int Run(string[] args, TextWriter output)
    {
        // Steam's library crashing in here ends this process only, never with Windows's error box over the game
        SetErrorMode(0x0001 | 0x0002); // SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX
        if (args.Length < 3 || !uint.TryParse(args[1], out uint appId) || !int.TryParse(args[2], out int pid))
        {
            output.WriteLine(new TrophyLine { Error = "usage: --trophies <appid> <pid>" }.ToJson());
            return 2;
        }
        using var steam = SteamStats.Open(appId, out string why);
        if (steam == null)
        {
            output.WriteLine(new TrophyLine { Error = why }.ToJson());
            output.Flush();
            return 3;
        }
        Watch(steam, SteamStats.SignedInUser(), () => Alive(pid), output, Thread.Sleep, () => DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        return 0;
    }

    /// <summary>
    /// Reads <paramref name="steam"/> while <paramref name="alive"/>: the ready line once Steam knows every achievement's
    /// state, then a line for each one unlocked since.
    /// </summary>
    /// <param name="user">The signed-in user's Steam id (0: unknown, the stats are never asked for).</param>
    /// <param name="sleep">Waits that many milliseconds (tests: the clock).</param>
    /// <param name="now">Unix seconds now.</param>
    internal static void Watch(IAchievementSource steam, ulong user, Func<bool> alive, TextWriter output, Action<int> sleep, Func<long> now)
    {
        long started = now();
        // Nothing is compared before Steam knows every achievement's state: one it had not loaded yet would look newly
        // unlocked, and every trophy the user already has would pop up at once.
        if (WaitForStats(steam, user, alive, sleep) is not { } names)
            return;
        if (names.Length == 0)
        {
            output.WriteLine(new TrophyLine { Total = 0 }.ToJson()); // a game with no achievements: nothing to watch
            output.Flush();
            return;
        }

        ulong shares = steam.RequestGlobalPercentages(); // every achievement's share of players, answered later
        bool sharesCame = false;
        var had = names.ToDictionary(n => n, n => steam.Achieved(n, out _) == true);
        output.WriteLine(new TrophyLine { Total = names.Length, Have = had.Count(h => h.Value) }.ToJson());
        output.Flush();

        while (alive())
        {
            sleep(PollMs);
            steam.Callbacks(); // Steam's queue for this process, kept empty
            sharesCame |= shares != 0 && steam.Done(shares);
            foreach (string name in names)
            {
                if (had[name] || steam.Achieved(name, out uint when) != true)
                    continue;
                had[name] = true;
                if (when != 0 && when < started - ClockSlackSeconds)
                    continue; // unlocked before this helper looked (Steam's own time): no card for an old one
                // Its share of players and icon may still be on their way: a moment more, never long
                var icon = steam.Icon(name);
                for (int tries = 0; tries < 20 && (icon == null || (!sharesCame && shares != 0)); tries++)
                {
                    sleep(100);
                    steam.Callbacks();
                    sharesCame |= shares != 0 && steam.Done(shares);
                    icon ??= steam.Icon(name);
                }
                output.WriteLine(new TrophyLine
                {
                    Api = name,
                    Name = steam.Attribute(name, "name"),
                    Description = steam.Attribute(name, "desc"),
                    Percent = steam.Percent(name) ?? -1,
                    Total = names.Length,
                    Have = had.Count(h => h.Value),
                    IconWidth = icon?.Width ?? 0,
                    IconHeight = icon?.Height ?? 0,
                    Icon = icon is { } i ? Convert.ToBase64String(i.Rgba) : null,
                }.ToJson());
                output.Flush();
            }
        }
    }

    /// <summary>
    /// The game's achievements once Steam knows every one's state (<c>[]</c> for a game without any, once its stats came),
    /// asking again, less and less often, while it does not (a game's first seconds, a slow connection); null when
    /// <paramref name="alive"/> turned false first.
    /// </summary>
    internal static string[]? WaitForStats(IAchievementSource steam, ulong user, Func<bool> alive, Action<int> sleep)
    {
        bool asked = false, received = false;
        int wait = 10_000, sinceAsked = 0;
        while (true)
        {
            if (!alive())
                return null;
            if (user != 0 && (!asked || sinceAsked >= wait))
            {
                if (asked)
                    wait = Math.Min(wait * 2, 60_000);
                steam.RequestUserStats(user);
                (asked, sinceAsked) = (true, 0);
            }
            received |= steam.Callbacks().Contains(SteamStats.StatsReceived);
            string[] names = [.. Enumerable.Range(0, steam.Count).Select(steam.Name).OfType<string>()];
            if (names.Length > 0 && names.All(n => steam.Achieved(n, out _) != null))
                return names;
            if (received && names.Length == 0)
                return [];
            sleep(250);
            sinceAsked += 250;
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    internal static extern uint SetErrorMode(uint mode);

    internal static bool Alive(int pid)
    {
        try
        {
            using var game = Process.GetProcessById(pid);
            return !game.HasExited;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
