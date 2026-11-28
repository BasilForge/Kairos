using System.Text.Json;
using Kairos.Engine;

namespace Kairos.App;

/// <summary>
/// What the engine learnt about this PC's encoders (kept in hardware.json beside the settings, the engine's own file):
/// the encoders that could not start, those that failed with B-frames, the games recording falls behind (and how much
/// lighter each records), and the NVIDIA driver that NVENC called outdated. All of it is forgotten when the hardware, the
/// driver or the screen changes (<see cref="HardwareProfile.Fingerprint"/>).
/// </summary>
public sealed class HardwareState
{
    public string Fingerprint { get; set; } = "";
    /// <summary>Encoders that failed in two runs: left out from the start, for a week (<see cref="RetryFailedIfOld"/>).</summary>
    public List<string> Failed { get; set; } = [];
    /// <summary>When each of <see cref="Failed"/> was left out (a file of an older Kairos has none: dated at its first look).</summary>
    public Dictionary<string, DateTime> FailedAt { get; set; } = [];
    /// <summary>Encoders that failed once (a driver reset or a full GPU passes): tried again at the next start.</summary>
    public List<string> Suspect { get; set; } = [];
    public List<string> NoBFrames { get; set; } = [];
    public string? NvidiaOutdatedDriver { get; set; }
    /// <summary>The step numbers <see cref="Games"/> were kept under (<see cref="Engine.LagRelief.Numbering"/>).</summary>
    public int ReliefNumbering { get; set; }

    /// <summary>
    /// One game's lighter recording (<see cref="Engine.LagRelief"/>): its step, when it was taken or last eased (a quiet day
    /// eases it one step), and when it last eased (falling behind again soon after is no passing stall).
    /// </summary>
    public sealed class GameRelief
    {
        public int Relief { get; set; }
        public DateTime? At { get; set; }
        public DateTime? EasedAt { get; set; }
    }

    /// <summary>
    /// Recording lighter for each game (its exe name without ".exe", lower case) it fell behind; any other game and the
    /// desktop record as chosen. Game names are no personal data (the log names them too).
    /// </summary>
    public Dictionary<string, GameRelief> Games { get; set; } = [];

    /// <summary>
    /// When NVIDIA's encoder stopped giving pictures at the REALTIME GPU class here (<see cref="Engine.PictureWatch"/>; with
    /// hardware scheduling and a full graphics card memory, as Sunshine's notes say): libobs's own class instead, for a
    /// quiet week (<see cref="RetryRealtimeIfQuiet"/>); null: REALTIME.
    /// </summary>
    public DateTime? RealtimeFroze { get; set; }

    /// <summary>
    /// The other recorders the user was told of (<see cref="OtherRecorders"/>' keys): each once ever, so kept for new
    /// hardware too. Here, not in settings.json: the settings window saves its own copy of the settings back.
    /// </summary>
    public List<string> RecordersTold { get; set; } = [];

    static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    /// <summary>Its file, beside settings.json.</summary>
    public const string FileName = "hardware.json";

    /// <summary>The state kept for <paramref name="fingerprint"/>; a fresh one for new hardware.</summary>
    public static HardwareState Load(string path, string fingerprint)
    {
        try
        {
            if (File.Exists(path) && JsonSerializer.Deserialize<HardwareState>(File.ReadAllText(path), Options) is { } kept)
            {
                if (kept.Fingerprint == fingerprint)
                {
                    // Steps kept under other numbers start again from none. An older Kairos's step for the whole PC (its
                    // "Relief", "AutoStep") is no field here any more: left unread, and gone from the file at the next save.
                    if (kept.ReliefNumbering != Engine.LagRelief.Numbering)
                        kept.Games.Clear();
                    return kept;
                }
                // New hardware or driver: what failed before may work now; an outdated driver stays known for the restart note.
                return new HardwareState { Fingerprint = fingerprint, NvidiaOutdatedDriver = kept.NvidiaOutdatedDriver, RecordersTold = kept.RecordersTold };
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            ObsLog.Warn($"hardware state: {e.Message}");
        }
        return new HardwareState { Fingerprint = fingerprint };
    }

    public void Save(string path)
    {
        try
        {
            // Through a .tmp file, as settings.json: a crash mid-write never leaves half a file.
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(this, Options));
            File.Move(path + ".tmp", path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ObsLog.Warn($"hardware state: {e.Message}");
        }
    }

    /// <summary>An encoder could not start: suspected the first time, left out for good the second (another run).</summary>
    public void NoteFailure(string id, DateTime? now = null)
    {
        if (Failed.Contains(id))
            return;
        if (Suspect.Remove(id))
        {
            Failed.Add(id);
            FailedAt[id] = now ?? DateTime.UtcNow;
        }
        else
            Suspect.Add(id);
    }

    /// <summary>
    /// A week after an encoder was left out for good it is suspected again, so the next start tries it (a driver update
    /// that kept the fingerprint, a card that was full for two runs): one more failure leaves it out for another week.
    /// True when anything changed to keep.
    /// </summary>
    public bool RetryFailedIfOld(DateTime now)
    {
        bool changed = false;
        foreach (string id in Failed.ToList())
        {
            if (!FailedAt.TryGetValue(id, out var at))
            {
                FailedAt[id] = now;
                changed = true;
            }
            else if (now - at >= TimeSpan.FromDays(7))
            {
                Failed.Remove(id);
                FailedAt.Remove(id);
                if (!Suspect.Contains(id))
                    Suspect.Add(id);
                changed = true;
            }
        }
        return changed;
    }

    /// <summary>
    /// An encoder started: no longer suspected, nor left out (one that failed in two runs and then worked on this run's
    /// later try). True when that changed something to keep.
    /// </summary>
    public bool NoteWorked(string id) => Suspect.Remove(id) | Failed.Remove(id) | FailedAt.Remove(id);

    /// <summary>The step <paramref name="game"/> records with (<see cref="Engine.LagRelief"/>): 0, as chosen, for any other.</summary>
    public int ReliefFor(string? game) => game != null && Games.TryGetValue(Key(game), out var g) ? g.Relief : 0;

    /// <summary>Recording fell behind <paramref name="game"/>: lighter for it, to step <paramref name="to"/> (<see cref="Engine.LagRelief.Next"/>).</summary>
    public void Relieve(string game, DateTime now, int to)
    {
        var g = Games.TryGetValue(Key(game), out var kept) ? kept : Games[Key(game)] = new GameRelief();
        (g.Relief, g.At) = (to, now);
        ReliefNumbering = Engine.LagRelief.Numbering;
    }

    /// <summary>
    /// For each game, a day without falling behind: one step closer to what the user chose (a user's one stall kept their
    /// 1440p at 1080p for a week); a week when it fell behind again within a week of its last easing: this PC really cannot
    /// keep up in that game. A game back as chosen is forgotten a week after. True when anything changed.
    /// </summary>
    public bool EaseQuiet(DateTime now)
    {
        bool changed = false;
        foreach (var (game, g) in Games.ToList())
        {
            if (g.Relief == 0 && (g.EasedAt is not { } back || now - back >= TimeSpan.FromDays(7)))
            {
                changed |= Games.Remove(game);
                continue;
            }
            bool again = g.EasedAt is { } last && g.At is { } stepAt && stepAt > last && stepAt - last < TimeSpan.FromDays(7);
            (int step, DateTime? at, bool eased) = BackIfQuiet(g.Relief, g.At, now, again ? TimeSpan.FromDays(7) : TimeSpan.FromDays(1));
            (g.Relief, g.At) = (step, at);
            if (eased)
                g.EasedAt = now;
            changed |= eased;
        }
        return changed;
    }

    /// <summary>A week after the encoder stopped at REALTIME: REALTIME again (one stop may have had another cause). True when it did.</summary>
    public bool RetryRealtimeIfQuiet(DateTime now)
    {
        if (RealtimeFroze is not { } at || now - at < TimeSpan.FromDays(7))
            return false;
        RealtimeFroze = null;
        return true;
    }

    /// <summary>The user chose new video settings: every game records as chosen again. True when one did not.</summary>
    public bool ChoseVideo()
    {
        bool any = Games.Count > 0;
        Games.Clear();
        return any;
    }

    static string Key(string game) => game.ToLowerInvariant();

    /// <summary>One step back after <paramref name="quiet"/> without a step (a step without a date starts its time now).</summary>
    static (int Step, DateTime? At, bool Eased) BackIfQuiet(int step, DateTime? at, DateTime now, TimeSpan quiet) =>
        step == 0 ? (step, at, false)
        : at is not { } since ? (step, now, false)
        : now - since < quiet ? (step, at, false)
        : (step - 1, now, true);

    /// <summary>
    /// NVENC said the NVIDIA driver is too old: "update it" the first time, "restart the PC" once the driver changed
    /// (a driver update needs a restart before NVENC takes it).
    /// </summary>
    public string NvidiaNote(string? driverNow)
    {
        bool updated = NvidiaOutdatedDriver != null && driverNow != null && NvidiaOutdatedDriver != driverNow;
        if (!updated)
            NvidiaOutdatedDriver = driverNow;
        return updated ? "status.nvidiaRestart" : "status.nvidiaDriver";
    }
}
