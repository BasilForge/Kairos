using System.Text.Json;
using Kairos.Engine;

namespace Kairos.App;

/// <summary>
/// What the engine learnt about this PC's encoders (kept in hardware.json beside the settings, the engine's own file):
/// the encoders that could not start, those that could not start in HDR, the games recording falls behind (and how much
/// lighter each records), and the NVIDIA driver that NVENC called outdated. All of it is forgotten when the hardware, the
/// driver or the screen changes (<see cref="HardwareProfile.Fingerprint"/>), but for the fingerprint before (<see cref="Before"/>).
/// An older Kairos's "NoBFrames" (NVIDIA's start without B-frames, kept after one passing failure) is no field any more:
/// left unread, and gone from the file at the next save.
/// </summary>
public sealed class HardwareState
{
    public string Fingerprint { get; set; } = "";
    /// <summary>Encoders that failed in two runs: left out from the start, for a week (<see cref="RetryFailedIfOld"/>).</summary>
    public List<string> Failed { get; set; } = [];
    /// <summary>When each of <see cref="Failed"/> was left out (a file of an older Kairos has none: dated at its first look).</summary>
    public Dictionary<string, DateTime> FailedAt { get; set; } = [];
    /// <summary>The graphics drivers <see cref="Failed"/> is known for (<see cref="RetryFailedIfNewDrivers"/>); "" in an older file.</summary>
    public string Drivers { get; set; } = "";
    /// <summary>The Windows boot <see cref="Failed"/> was last tried in (<see cref="RetryFailedIfNewBoot"/>); null in an older file.</summary>
    public DateTime? Boot { get; set; }
    /// <summary>Encoders that failed once (a driver reset or a full GPU passes): tried again at the next start.</summary>
    public List<string> Suspect { get; set; } = [];
    /// <summary>
    /// Encoders that could not start in HDR (a card without 10-bit encoding): HDR clips skip them (<see cref="HdrVideo.TenBit"/>),
    /// so a launch no longer fails before it records SDR. Tried again on a new driver, a Windows restart or a format picked.
    /// </summary>
    public List<string> NoHdr { get; set; } = [];
    public string? NvidiaOutdatedDriver { get; set; }
    /// <summary>The Windows boot "restart the PC" was first said in (<see cref="NvidiaNote"/>); null while it is not said.</summary>
    public DateTime? NvidiaRestartBoot { get; set; }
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
    /// Recording lighter for each game (its exe name without ".exe", lower case) it fell behind, and for the desktop
    /// (<see cref="Engine.LagRelief.Desktop"/>); any other game records as chosen. Game names are no personal data (the log
    /// names them too).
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

    /// <summary>
    /// What was learnt under the fingerprint before this one: Apps sizes its canvas from the primary screen and Full screen
    /// from its own, so a player switching between them keeps what each learnt (one slot: an older one is forgotten).
    /// </summary>
    public HardwareState? Before { get; set; }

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
                // New hardware, driver or screen: what failed before may work now, unless it is the fingerprint before (the
                // other mode's canvas) back; an outdated driver stays known for the restart note.
                var back = kept.Before is { } before && before.Fingerprint == fingerprint ? before : new HardwareState { Fingerprint = fingerprint };
                kept.Before = null;
                (back.Before, back.NvidiaOutdatedDriver, back.NvidiaRestartBoot, back.RecordersTold) =
                    (kept, kept.NvidiaOutdatedDriver, kept.NvidiaRestartBoot, kept.RecordersTold);
                if (back.ReliefNumbering != Engine.LagRelief.Numbering)
                    back.Games.Clear();
                return back;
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
            WholeFile.Write(path, JsonSerializer.Serialize(this, Options));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ObsLog.Warn($"hardware state: {e.Message}");
        }
    }

    /// <summary>
    /// An encoder could not start: suspected the first time, left out for good the second (another run).
    /// <paramref name="thisRun"/>: what this run suspected, under each fingerprint (the engine's, kept for the run): a switch
    /// back to the other canvas brings this run's suspicion back with its state (<see cref="Before"/>), and failing again
    /// in the same run is no other run's.
    /// </summary>
    public void NoteFailure(string id, DateTime? now = null, HashSet<(string Fingerprint, string Id)>? thisRun = null)
    {
        if (Failed.Contains(id) || (Suspect.Contains(id) && thisRun?.Contains((Fingerprint, id)) == true))
            return;
        if (Suspect.Remove(id))
        {
            Failed.Add(id);
            FailedAt[id] = now ?? DateTime.UtcNow;
        }
        else
        {
            Suspect.Add(id);
            thisRun?.Add((Fingerprint, id));
        }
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
    /// A graphics driver changed (reinstalled or updated; or first seen, in an older file): the encoders left out are suspected
    /// again, so this start tries them, and one more failure leaves them out again. NVIDIA's driver is in the fingerprint too;
    /// AMD's and Intel's only here. Those that could not start in HDR are tried in HDR again too. True when one is tried again.
    /// </summary>
    public bool RetryFailedIfNewDrivers(string drivers)
    {
        if (drivers.Length == 0 || drivers == Drivers)
            return false; // unread (the registry refused), or the same
        Drivers = drivers;
        return SuspectFailedAgain();
    }

    /// <summary>
    /// Windows started again since the encoders were last tried (or first seen, in an older file): those left out are suspected
    /// again, so this start tries them. A driver reinstalled at the same version, as the Status note says to, changes no
    /// version (<see cref="RetryFailedIfNewDrivers"/>); one more failure leaves them out again. HDR is tried again too, so a
    /// start that failed only in HDR (a full graphics card memory) costs HDR for one boot at most. True when one is tried again.
    /// </summary>
    public bool RetryFailedIfNewBoot(DateTime bootedAt)
    {
        if (Boot is { } kept && SameBoot(kept, bootedAt))
            return false;
        Boot = bootedAt;
        return SuspectFailedAgain();
    }

    /// <summary>
    /// Every encoder left out is suspected instead, so the next start tries it, and each that could not start in HDR is
    /// tried in HDR again. True when one was left out, or kept from HDR.
    /// </summary>
    bool SuspectFailedAgain()
    {
        bool retried = Failed.Count > 0 || NoHdr.Count > 0;
        NoHdr.Clear();
        foreach (string id in Failed.Where(id => !Suspect.Contains(id)))
            Suspect.Add(id);
        Failed.Clear();
        FailedAt.Clear();
        return retried;
    }

    /// <summary>When Windows started: the same for every run until the next restart (sleep counts in the tick count).</summary>
    public static DateTime BootedAt() => Engine.Replay.RingRecovery.BootUtc();

    /// <summary>Two <see cref="BootedAt"/> read in different runs are one boot within 2 minutes (the clock drifts from the tick count).</summary>
    public static bool SameBoot(DateTime a, DateTime b) => (a - b).Duration() < TimeSpan.FromMinutes(2);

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

    /// <summary>
    /// The user chose new video settings: every game records as chosen again, under the canvas before too (<see cref="Before"/>
    /// comes back at the next switch). True when one did not.
    /// </summary>
    public bool ChoseVideo()
    {
        bool any = Games.Count > 0 || Before?.Games.Count > 0;
        Games.Clear();
        Before?.Games.Clear();
        return any;
    }

    /// <summary>
    /// The user picked <paramref name="codec"/>: its encoders that could not start before are tried again (a full card or a
    /// driver hiccup passes), and every encoder in HDR, under the canvas before too. True when that changed something to keep.
    /// </summary>
    public bool ChoseFormat(Kairos.Settings.VideoCodec codec)
    {
        bool kept = NoHdr.Count > 0 || Before?.NoHdr.Count > 0;
        NoHdr.Clear();
        Before?.NoHdr.Clear();
        foreach (string id in EncoderCatalog.IdsOf(codec))
            kept |= NoteWorked(id) | (Before?.NoteWorked(id) ?? false);
        return kept;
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
    /// (a driver update needs a restart before NVENC takes it), until Windows started again (<paramref name="bootedAt"/>,
    /// <see cref="BootedAt"/>): still too old after that restart, the new driver is itself (a GTX 700's newest is), so
    /// "update it" again, and this driver is the outdated one. NVENC loaded (not <paramref name="outdated"/>): no note, and the
    /// driver kept is forgotten, so a later Kairos that needs a newer driver says "update it", not a false "restart the PC".
    /// </summary>
    public string? NvidiaNote(bool outdated, string? driverNow, DateTime bootedAt)
    {
        if (!outdated)
        {
            (NvidiaOutdatedDriver, NvidiaRestartBoot) = (null, null);
            return null;
        }
        bool restart = NvidiaOutdatedDriver != null && driverNow != null && NvidiaOutdatedDriver != driverNow
                       && (NvidiaRestartBoot is not { } said || SameBoot(said, bootedAt));
        if (restart)
            NvidiaRestartBoot ??= bootedAt;
        else
            (NvidiaOutdatedDriver, NvidiaRestartBoot) = (driverNow, null);
        return restart ? "status.nvidiaRestart" : "status.nvidiaDriver";
    }
}
