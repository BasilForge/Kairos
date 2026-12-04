using System.Text.RegularExpressions;
using Kairos.Engine;
using Kairos.Settings;

namespace Kairos.App;

/// <summary>
/// The log's own lines, so a log someone sends shows the root of a problem: the settings and what changed, the hotkeys
/// and whether Kairos holds them, health every few minutes, and the session's story. Nothing personal: apps by their
/// exe name only (never a window's title), folders by their kind (OneDrive, a drive letter), never a path.
/// </summary>
public static class LogLines
{
    static string OnOff(bool on) => on ? "on" : "off";

    /// <summary>
    /// What shapes Kairos, as key=value in a fixed order (the hotkeys as key.*); <paramref name="folderKind"/> names the
    /// clips folder's place (OneDrive, Dropbox, Google Drive, or its drive).
    /// </summary>
    public static IReadOnlyList<(string Key, string Value)> Pairs(AppSettings s, Func<string, string> folderKind)
    {
        var c = s.Capture;
        var v = s.Video;
        var r = s.Replay;
        var list = new List<(string, string)>
        {
            ("mode", c.Mode.ToString()),
            ("apps", c.Mode == CaptureMode.Window ? string.Join(",", c.Apps.Select(a => WindowTarget.ExeName(a) ?? "?")) : "-"),
            ("cursor", OnOff(c.CaptureCursor)),
            ("only-gaming", OnOff(s.General.OnlyWhenGaming)),
            ("quality", v.Auto ? "auto"
                : $"{EncoderCatalog.CodecName(v.Codec)} {v.Resolution} {v.Fps}fps {v.Quality}"
                  + (v.Quality == QualityPreset.Custom ? $" cq{v.CustomCq} {v.CustomMbps}Mbps" : "") + (v.Hdr ? " hdr" : "")),
            ("replay", OnOff(r.Enabled)),
            ("length", $"{r.Seconds}s"),
            ("replay-store", r.OnDisk ? $"disk {r.DiskDrive ?? "auto"}" : "ram"),
            ("quick", r.QuickEnabled ? $"{r.QuickSeconds}s" : "off"),
            ("fresh", OnOff(r.FreshAfterSave)),
            ("audio", s.Audio.Layout.ToString().ToLowerInvariant()),
            // Each row, in track order: an app by its exe, a device row by its kind only (its name can be a person's).
            ("sources", s.Audio.Layout == AudioLayout.Separate
                ? string.Join(",", s.Audio.Sources.Select(r => r.Kind switch
                {
                    AudioSourceKind.App => r.Target,
                    AudioSourceKind.Microphone => "mic",
                    AudioSourceKind.OtherSounds => "other",
                    _ => r.Kind.ToString().ToLowerInvariant(),
                }))
                : "-"),
            ("system", OnOff(s.Audio.System)),
            ("mic", OnOff(s.Audio.Mic)),
            ("app-sound-only", OnOff(s.Audio.SourceAudioOnly)),
            ("camera", s.Camera.Enabled ? $"{s.Camera.Layout}{(s.Camera.SeparateFile ? "+file" : "")}".ToLowerInvariant() : "off"),
            ("folder", folderKind(s.Output.Folder)),
            ("per-game", OnOff(s.Output.PerAppFolders)),
            ("limit", s.Output.MaxFolderGb > 0 ? $"{s.Output.MaxFolderGb}GB" : "none"),
            ("free-local", OnOff(s.Output.FreeLocalCopies)),
            ("lang", s.General.Language),
            ("startup", OnOff(s.General.StartWithWindows)),
            ("updates", OnOff(s.General.CheckUpdates)),
            ("smart-save", s.Voice.Enabled ? s.Voice.Sensitivity.ToString().ToLowerInvariant() : "off"),
        };
        foreach (var (id, key) in s.Hotkeys.ByAction())
            list.Add(("key." + id, string.IsNullOrWhiteSpace(key) ? "none" : key));
        return list;
    }

    /// <summary>The settings line at a start (the hotkeys have their own line).</summary>
    public static string Settings(AppSettings s, Func<string, string> folderKind) =>
        "settings: " + string.Join(" · ", Pairs(s, folderKind).Where(p => !p.Key.StartsWith("key.", StringComparison.Ordinal))
            .Select(p => $"{p.Key}={p.Value}"));

    /// <summary>What a save from the settings window changed ("only-gaming off→on, key.save Alt+F10→Ctrl+F8"); null: nothing.</summary>
    public static string? Changes(AppSettings before, AppSettings after, Func<string, string> folderKind)
    {
        var was = Pairs(before, folderKind).ToDictionary(p => p.Key, p => p.Value);
        // A save length added since has no key before it ("none").
        var changed = Pairs(after, folderKind).Where(p => was.GetValueOrDefault(p.Key, "none") != p.Value)
            .Select(p => $"{p.Key} {was.GetValueOrDefault(p.Key, "none")}→{p.Value}").ToList();
        return changed.Count == 0 ? null : string.Join(", ", changed);
    }

    /// <summary>Each hotkey Kairos watches (<see cref="HotkeyWatcher"/>), "none" for an action without one.</summary>
    public static string Hotkeys(IEnumerable<(string Id, string Key)> keys) =>
        "hotkeys watched: " + string.Join(" · ", keys.Select(k => $"{k.Id}={(string.IsNullOrWhiteSpace(k.Key) ? "none" : k.Key)}"));

    /// <summary>
    /// How it ran since the last health line: frames skipped by the encoder out of those it was given (a rebuild's fresh
    /// counters count from zero), pictures lagged out of those rendered (libobs counts them for the whole session: a
    /// rebuild once made it "lagged 885 %"), and Kairos's own CPU (of one core: a share of all of them rounded every
    /// line to 0 %), memory, what it wrote to the disk since the last line, the clips drive's room and libobs's sound
    /// buffering once there is some (<see cref="Engine.AudioBuffering"/>).
    /// </summary>
    public static string Health(EngineStatus? now, EngineStatus? before, double cpuOfOneCore, long ramMb, string drive, long freeGb, long writtenBytes = 0,
        int soundBufferMs = 0)
    {
        string rest = FormattableString.Invariant($"cpu {cpuOfOneCore:F1}% of one core · ram {ramMb} MB · wrote {writtenBytes / (double)(1L << 30):F2} GB · {drive} {freeGb} GB free")
                      + (soundBufferMs > 0 ? $" · sound buffer {soundBufferMs} ms" : "");
        if (now == null)
            return $"health: replay not built · {rest}";
        var was = before?.Frames ?? default;
        return $"health: replay {OnOff(now.BufferActive)} · {now.Fps:F1} fps · skipped {now.Frames.SkippedSince(was):P2} · lagged {now.Frames.LaggedSince(was):P2} · {rest}"
            .Replace(" %", "%");
    }

    /// <summary>
    /// A clip from the replay on the disk: how full its picture was, and how far the picture was behind the sound. An
    /// encoder a game starved left a few pictures from long before in a clip of the "last minutes" (a user's report).
    /// </summary>
    public static string RingClip(int pictures, double pictureShare, double pictureBehind) =>
        FormattableString.Invariant($"clip from the disk: {pictures} pictures, {pictureShare * 100:F0}% of the frame rate")
        + (pictureBehind >= 1 ? FormattableString.Invariant($" · the newest picture {pictureBehind:F0} s behind the sound: the encoder fell behind") : "");

    /// <summary>
    /// Kairos's share of the graphics card's memory (<see cref="Engine.GpuMemory"/>): over its budget Windows pages it out
    /// and frames wait (a game filling the card); what is in system memory was paged out already.
    /// </summary>
    public static string GpuMemory(ulong used, ulong budget, ulong inSystem)
    {
        const double Mb = 1 << 20;
        return FormattableString.Invariant($"gpu memory: Kairos uses {used / Mb:F0} MB of its {budget / Mb:F0} MB budget on the card · {inSystem / Mb:F0} MB in system memory")
               + (used > budget ? " · over budget: Windows pages it out" : "");
    }

    /// <summary>The session at its end: how long, what was saved or not, and how many hotkey presses reached Kairos.</summary>
    public static string Session(TimeSpan up, int saved, int notSaved, int shots, int presses) =>
        $"session: {(int)up.TotalHours}h{up.Minutes:00}m · clips saved {saved} · not saved {notSaved} · screenshots {shots} · hotkey presses {presses}";

    /// <summary>Why Windows took the graphics card's device away (ID3D11Device::GetDeviceRemovedReason), by its DXGI name.</summary>
    public static string RemovedReason(int hr) => unchecked((uint)hr) switch
    {
        0 => "not removed",
        0x887A0006 => "DXGI_ERROR_DEVICE_HUNG",
        0x887A0005 => "DXGI_ERROR_DEVICE_REMOVED",
        0x887A0007 => "DXGI_ERROR_DEVICE_RESET",
        0x887A0020 => "DXGI_ERROR_DRIVER_INTERNAL_ERROR",
        0x887A0001 => "DXGI_ERROR_INVALID_CALL",
        var other => FormattableString.Invariant($"0x{other:X8}"),
    };

    public static string Power(Microsoft.Win32.PowerModes mode) => mode switch
    {
        Microsoft.Win32.PowerModes.Suspend => "pc: going to sleep",
        Microsoft.Win32.PowerModes.Resume => "pc: woke from sleep",
        _ => "pc: power status changed",
    };

    /// <summary>Windows's console display state: 0 off, 1 on, 2 dimmed.</summary>
    public static string ScreensPower(int state) => state switch
    {
        0 => "screens: off",
        1 => "screens: on",
        2 => "screens: dimmed",
        _ => FormattableString.Invariant($"screens: state {state}"),
    };

    /// <summary>The screens after Windows said they changed: sizes and refresh rates, never their names.</summary>
    public static string Screens(IEnumerable<(int Width, int Height, int Hz, bool Primary)> screens)
    {
        var list = screens.ToList();
        return FormattableString.Invariant($"screens changed: {list.Count}")
               + string.Concat(list.Select(s => FormattableString.Invariant($" · {s.Width}x{s.Height}@{s.Hz}") + (s.Primary ? " (primary)" : "")));
    }

    public static string Session(Microsoft.Win32.SessionSwitchReason reason) => reason switch
    {
        Microsoft.Win32.SessionSwitchReason.SessionLock => "session: locked",
        Microsoft.Win32.SessionSwitchReason.SessionUnlock => "session: unlocked",
        _ => $"session: {reason}",
    };

    /// <summary>Windows's default sound device changed (its role: 0 console, 1 multimedia, 2 communications), by its tag.</summary>
    public static string DefaultDevice(bool capture, int role, string? id) =>
        $"audio: the default {(capture ? "recording" : "playback")} device changed ({role switch { 0 => "console", 1 => "multimedia", 2 => "communications", _ => role.ToString(System.Globalization.CultureInfo.InvariantCulture) }}): "
        + (id is { Length: > 0 } ? Engine.ObsLog.Hidden(id) : "none");

    /// <summary>
    /// The black box's stats record (every 5 s, off the window thread): libobs's frames and lagged frames since the last one,
    /// the CPU (% of one core), memory, the card's memory, how long the game's hook gave no picture, the window thread's
    /// tick age and its step: "stats: frames +150 · lagged +0 · cpu 1.2% · ram 310 MB · gpu 260/15229 MB · window tick 0.4 s".
    /// </summary>
    public static string Stats(uint frames, uint lagged, double cpuOfOneCore, long workingSetMb, (ulong Used, ulong Budget, ulong InSystem)? gpu,
        TimeSpan? hookSilent, TimeSpan windowTickAge, string? windowStep)
    {
        const double Mb = 1 << 20;
        return FormattableString.Invariant($"stats: frames +{frames} · lagged +{lagged} · cpu {cpuOfOneCore:F1}% · ram {workingSetMb} MB · ")
               + (gpu is { } g ? FormattableString.Invariant($"gpu {g.Used / Mb:F0}/{g.Budget / Mb:F0} MB") : "gpu ?")
               + (hookSilent is { } h ? FormattableString.Invariant($" · hook silent {h.TotalSeconds:F0} s") : "")
               + FormattableString.Invariant($" · window tick {windowTickAge.TotalSeconds:F1} s")
               + (windowStep is { } step ? " · step " + step : "");
    }

    /// <summary>
    /// The window thread did not tick for <paramref name="stuck"/>: the step it is in (<see cref="Engine.ObsLog.Step"/>) and
    /// since when (local), before Kairos starts again.
    /// </summary>
    public static string WindowStuck(TimeSpan stuck, string? step, DateTime? since) =>
        FormattableString.Invariant($"window thread stuck for {stuck.TotalSeconds:F0} s at: {step ?? "no step said"}")
        + (since is { } t ? $" (since {t.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)})" : "");

    /// <summary>
    /// The last engine left no clean exit (<see cref="Sentinel"/>): a crash just ends its log, so the next one says so,
    /// with how many ended early in a row (before ten minutes) for <paramref name="version"/>.
    /// </summary>
    public static string UncleanEnd(int early, string version) =>
        "session: the last one ended without a clean exit (a crash, a power cut or the process was ended)"
        + (early > 0 ? $" — {early} early in a row for {version}" : "");

    /// <summary>
    /// The clips folder for the log: which one (the chosen one, the fallback, or the fallback because a security app
    /// refused the chosen one) and its drive, never the path ("D:\Sam\Clips" names its owner, and logs are sent to us).
    /// </summary>
    public static string ClipsFolder(string folder, bool fellBack, bool blocked = false) =>
        $"{(blocked ? "protected" : fellBack ? "fallback" : "chosen")} on {Drive(folder)}";

    /// <summary>
    /// The encoder's quality numbers on the "pipeline built" line: AMD's with the level and the cap AMF gets (its scale runs
    /// the other way, <see cref="EncoderCatalog.AmfQvbrLevel"/>; <see cref="EncoderCatalog.AmfCapBps"/>) and, after the
    /// lighter retry, that the cap no longer reaches it.
    /// </summary>
    public static string EncoderNumbers(EncoderChoice c, EncoderPlan p) => c.Vendor == EncoderVendor.Amd
        ? $"cq={p.Cq} (AMF level {EncoderCatalog.AmfQvbrLevel(p.Cq, c.Codec)}) max={(c.NoBFrames ? "AMF's own (no cap)" : $"{EncoderCatalog.AmfCapBps(p, c.Codec) / 1000}kbps")}"
        : $"cq={p.Cq} max={p.MaxBitrateKbps}kbps";

    /// <summary>A path's drive only ("D:"; "network" for a share).</summary>
    public static string Drive(string path) => Path.GetPathRoot(path) is { Length: > 0 } root
        ? root.StartsWith(@"\\", StringComparison.Ordinal) ? "network" : root.TrimEnd('\\')
        : "?";

    /// <summary>
    /// A share conversion that finished: "share: converted to 1920x1080 at 60 fps, 12.0 Mb/s: 18.2 MB via h264_nvenc in 9.4 s"
    /// (", written twice to fit" after a size retry).
    /// </summary>
    public static string ShareConverted(int width, int height, double fps, long videoBitrate, long bytes, string encoder, TimeSpan took, int passes = 1) =>
        FormattableString.Invariant($"share: converted to {width}x{height} at {fps:0.##} fps, {videoBitrate / 1e6:F1} Mb/s: {bytes / 1e6:F1} MB via {encoder} in {took.TotalSeconds:F1} s")
        + (passes > 1 ? FormattableString.Invariant($", written {(passes == 2 ? "twice" : $"{passes} times")} to fit") : "");

    /// <summary>A post that took the copy made before for the same cut: "share: the copy made before taken again, 18.2 MB".</summary>
    public static string ShareKept(long bytes) => FormattableString.Invariant($"share: the copy made before taken again, {bytes / 1e6:F1} MB");

    /// <summary>A part handed on without converting: "share: a part copied as it is, 30.0 s, 41.3 MB".</summary>
    public static string ShareCut(double seconds, long bytes) =>
        FormattableString.Invariant($"share: a part copied as it is, {seconds:F1} s, {bytes / 1e6:F1} MB");

    /// <summary>
    /// A share conversion or cut that failed: "share: conversion failed after 3.1 s: The clip has no video." Kairos's own
    /// words with any path cut off (a folder can carry a name); any other error by its kind only.
    /// </summary>
    public static string ShareFailed(string what, Exception e, TimeSpan took) =>
        FormattableString.Invariant($"share: {what} failed after {took.TotalSeconds:F1} s: ")
        + (e is Engine.Share.ShareException ? Regex.Replace(e.Message, @"(?:[A-Za-z]:[\\/]|\\\\).*", "<path>", RegexOptions.Singleline) : e.GetType().Name);

    /// <summary>
    /// How a post ended, by the outcome's name (Posted, NeedsUser with the <paramref name="step"/> it stopped at, Cancelled):
    /// "publish: TikTok posted in 48 s", "publish: Instagram handed over at step 'next2' after 61 s", "publish: X cancelled
    /// after 12 s". It takes no link: a post's address can carry the account.
    /// </summary>
    public static string Published(string site, string result, string? step, TimeSpan took)
    {
        string seconds = FormattableString.Invariant($"{took.TotalSeconds:F0} s");
        return result switch
        {
            "Posted" => $"publish: {site} posted in {seconds}",
            "NeedsUser" => $"publish: {site} handed over{(step is { Length: > 0 } ? $" at step '{step}'" : "")} after {seconds}",
            _ => $"publish: {site} {result.ToLowerInvariant()} after {seconds}",
        };
    }

    /// <summary>A post that stopped on an error, by its kind only: "publish: TikTok failed after 5 s (COMException)".</summary>
    public static string PublishFailed(string site, Exception e, TimeSpan took) =>
        FormattableString.Invariant($"publish: {site} failed after {took.TotalSeconds:F0} s ({e.GetType().Name})");
}
