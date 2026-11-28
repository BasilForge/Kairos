using System.Collections.Concurrent;
using System.Text.Json;
using Kairos.Engine.Filters;

namespace Kairos.Engine.Trophies;

/// <summary>
/// One line the achievement helper writes (JSON, one per line): a row (an achievement as Steam has it now), ready (every
/// row sent), done (a command applied, with what Steam refused), or what went wrong.
/// </summary>
public sealed record AchievementLine
{
    public string? Error { get; init; }
    /// <summary>The command this answers.</summary>
    public int? Done { get; init; }
    /// <summary>Every row was sent: how many.</summary>
    public int? Ready { get; init; }
    public string? Api { get; init; }
    public string? Name { get; init; }
    public string? Description { get; init; }
    public bool Hidden { get; init; }
    public bool Achieved { get; init; }
    /// <summary>When it was unlocked, Unix seconds (0: locked, or Steam did not say).</summary>
    public uint Time { get; init; }
    /// <summary>The share of players who have it, 0..100; negative when Steam did not say.</summary>
    public float Percent { get; init; } = -1;
    /// <summary>Steam keeps it on its servers: no tool changes it.</summary>
    public bool Protected { get; init; }
    /// <summary>A stat unlocks it: locking it sets the stat back.</summary>
    public bool Linked { get; init; }
    /// <summary>Its stat cannot be set back: locked, the game may give it back.</summary>
    public bool Keeps { get; init; }
    public int IconWidth { get; init; }
    public int IconHeight { get; init; }
    /// <summary>Steam's icon for its state now (coloured unlocked, grey locked) as RGBA pixels, base 64.</summary>
    public string? Icon { get; init; }

    public string ToJson() => JsonSerializer.Serialize(this, TrophyLine.Options);

    /// <summary>A line read back; null for anything else the helper's output may hold.</summary>
    public static AchievementLine? Parse(string? line) => TrophyLine.ReadJson<AchievementLine>(line);
}

/// <summary>What the window asks: one achievement on or off, or (no <paramref name="Api"/>) every one that is not protected.</summary>
public sealed record AchievementCommand(int Id, bool On, string? Api)
{
    public string ToJson() => JsonSerializer.Serialize(this, TrophyLine.Options);
    public static AchievementCommand? Parse(string? line) => TrophyLine.ReadJson<AchievementCommand>(line);
}

/// <summary>
/// The achievement manager's helper (<c>Kairos.exe --achievements &lt;appid&gt; &lt;window pid&gt;</c>): connected to Steam
/// as the game (Steam shows the user playing it meanwhile), it writes every achievement, then unlocks and locks them as
/// the settings window asks on its input, setting back the stats that would unlock a locked one again. It ends when its
/// input closes or the window is gone; its own process, like the trophy helper's.
/// </summary>
public static class AchievementHelper
{
    public static int Run(string[] args, TextReader input, TextWriter output)
    {
        TrophyHelper.SetErrorMode(0x0001 | 0x0002); // SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX
        if (args.Length < 3 || !uint.TryParse(args[1], out uint appId) || !int.TryParse(args[2], out int window))
        {
            output.WriteLine(new AchievementLine { Error = "usage: --achievements <appid> <window pid>" }.ToJson());
            return 2;
        }
        using var steam = SteamStats.Open(appId, out string why);
        if (steam == null)
        {
            output.WriteLine(new AchievementLine { Error = why }.ToJson());
            output.Flush();
            return 3;
        }
        var commands = new BlockingCollection<string>();
        var ended = new CancellationTokenSource();
        new Thread(() =>
        {
            try
            {
                while (input.ReadLine() is { } line)
                    commands.Add(line);
            }
            catch (IOException)
            {
            }
            ended.Cancel();
        }) { IsBackground = true, Name = "achievement commands" }.Start();
        var schema = GameLibrary.SteamFolder() is { } folder ? AchievementSchema.Read(AchievementSchema.File(folder, appId)) : null;
        Serve(steam, schema, SteamStats.SignedInUser(), wait => commands.TryTake(out string? line, wait) ? line : null,
            () => !(ended.IsCancellationRequested && commands.Count == 0) && TrophyHelper.Alive(window), output, Thread.Sleep);
        return 0;
    }

    /// <summary>
    /// Writes every achievement of <paramref name="steam"/> once Steam knows them, then applies each command
    /// <paramref name="take"/> gives (null: none came in that many milliseconds) while <paramref name="alive"/>.
    /// </summary>
    /// <param name="schema">The game's schema: what is protected, and the stats to set back (null: unknown).</param>
    internal static void Serve(IAchievementEditor steam, AchievementSchema? schema, ulong user, Func<int, string?> take, Func<bool> alive, TextWriter output, Action<int> sleep)
    {
        if (TrophyHelper.WaitForStats(steam, user, alive, sleep) is not { } names)
            return;
        ulong shares = steam.RequestGlobalPercentages(); // the shares of players: a moment, never long
        for (int waited = 0; shares != 0 && waited < 3000 && !steam.Done(shares); waited += 100)
        {
            sleep(100);
            steam.Callbacks();
        }
        var known = new Dictionary<string, SchemaAchievement>();
        foreach (var achievement in schema?.Achievements ?? [])
            known.TryAdd(achievement.Api, achievement);
        bool Protected(string api) => known.TryGetValue(api, out var a) && a.Protected;
        var withIcon = new Dictionary<string, bool>();

        void Row(string api)
        {
            bool achieved = steam.Achieved(api, out uint time) == true;
            var icon = steam.Icon(api);
            withIcon[api] = icon != null;
            output.WriteLine(new AchievementLine
            {
                Api = api,
                Name = steam.Attribute(api, "name"),
                Description = steam.Attribute(api, "desc"),
                Hidden = steam.Attribute(api, "hidden") == "1" || (known.TryGetValue(api, out var a) && a.Hidden),
                Achieved = achieved,
                Time = achieved ? time : 0,
                Percent = steam.Percent(api) ?? -1,
                Protected = Protected(api),
                Linked = known.TryGetValue(api, out var linked) && linked.Stat != null,
                Keeps = schema?.Keeps(api) == true,
                IconWidth = icon?.Width ?? 0,
                IconHeight = icon?.Height ?? 0,
                Icon = icon is { } i ? Convert.ToBase64String(i.Rgba) : null,
            }.ToJson());
        }

        foreach (string api in names)
            Row(api);
        output.WriteLine(new AchievementLine { Ready = names.Length }.ToJson());
        output.Flush();

        while (alive())
        {
            string? line = take(250);
            steam.Callbacks(); // Steam's queue for this process, kept empty
            if (AchievementCommand.Parse(line) is { } command)
                output.WriteLine(Apply(command));
            foreach (string api in names)
                if (!withIcon[api] && steam.Icon(api) != null)
                    Row(api); // an icon Steam had to fetch
            output.Flush();
        }

        string Apply(AchievementCommand command)
        {
            if (command.Api != null && !names.Contains(command.Api))
                return new AchievementLine { Done = command.Id, Error = $"no achievement {command.Api}" }.ToJson();
            if (command.Api != null && Protected(command.Api))
                return new AchievementLine { Done = command.Id, Error = $"{command.Api} is protected" }.ToJson();
            var targets = (command.Api != null ? [command.Api] : names)
                .Where(api => !Protected(api) && (steam.Achieved(api, out _) == true) != command.On).ToList();
            string? refused = null;
            foreach (string api in targets)
                if (!(command.On ? steam.Set(api) : steam.Clear(api)))
                    refused ??= api;
            if (!command.On && schema != null)
                foreach (var (stat, value) in schema.Resets(targets, api => steam.Achieved(api, out _) == true, s => steam.Stat(s, schema.Stats[s].IsFloat)))
                    if (!steam.SetStat(stat, schema.Stats[stat].IsFloat, value))
                        refused ??= stat;
            bool stored = targets.Count == 0 || steam.Store();
            foreach (string api in targets)
                Row(api);
            return new AchievementLine
            {
                Done = command.Id,
                Error = refused != null ? $"Steam refused {refused}" : stored ? null : "Steam did not save the change",
            }.ToJson();
        }
    }
}
