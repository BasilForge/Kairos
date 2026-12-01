using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Kairos.Engine;
using Kairos.Settings;

namespace Kairos.Ui;

/// <summary>
/// "Save a report": the newest logs, the settings, what the engine learnt about the PC and what it says now (its encoder,
/// size, dropped frames, what it could not capture), in one zip on the Desktop. It is sent to us, so nothing in it names
/// the user: their folder (C:\Users\name), window titles and device names are taken out, older logs included.
/// </summary>
public static class Report
{
    /// <summary>Writes the zip and returns its path.</summary>
    /// <param name="status">The engine's last status and what it found on the PC, as JSON (status.json), or null.</param>
    /// <param name="profile">The user's folder (tests name one).</param>
    /// <param name="clips">The clips folder, written %CLIPS% as the logs do (tests name one); the window's own by default.</param>
    public static string Save(string dataDir, string desktop, DateTime now, string? status = null, string? profile = null, string? clips = null)
    {
        profile ??= Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        clips ??= ObsLog.ClipsFolder;
        string path = Path.Combine(desktop, $"Kairos report {now.ToString("yyyy-MM-dd HH-mm-ss", System.Globalization.CultureInfo.InvariantCulture)}.zip");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        string logs = Path.Combine(dataDir, "logs");
        // No clips folder (it may hold a name: D:\Sara\Clips), then no user's folder (which may hold the clips folder).
        string Hide(string text) => ObsLog.Redact(clips is { Length: > 0 } c ? ObsLog.Redact(text, c.TrimEnd('\\', '/'), "%CLIPS%") : text, profile);
        // Each kind's newest that say something: the engine's six, the window's two (the editor and the share panel run
        // there) and the last three things .NET said as it ended a process (a stack overflow's calls): a user's window
        // closed four times saving an edit and their report held the engine's logs only (2026-12-01). A running engine's
        // log is listed as empty until it is closed, so its size is read from the file itself.
        string CleanLog(string text) => Hide(HideDevices(text));
        var all = Directory.Exists(logs) ? new DirectoryInfo(logs).GetFiles("*.log") : [];
        foreach (var (kind, most) in new[] { ("kairos-", 6), ("settings-", 2), ("runtime-", 3) })
        {
            int added = 0;
            foreach (var log in all.Where(f => f.Name.StartsWith(kind, StringComparison.OrdinalIgnoreCase)).OrderByDescending(f => f.LastWriteTimeUtc))
                if (added < most && Add(zip, Read(log.FullName), "logs/" + log.Name, CleanLog))
                {
                    added++;
                    // A run's black box read-out (blackbox-<time>.log) goes with that run's log, never in its place.
                    if (kind == "kairos-")
                        Add(zip, Read(Path.Combine(logs, "blackbox-" + log.Name[kind.Length..])), "logs/blackbox-" + log.Name[kind.Length..], CleanLog);
                }
        }
        // The newest box as it is now (the running engine's, read without marking it read out).
        if (Directory.Exists(logs) && new DirectoryInfo(logs).GetFiles("box-*.bin").OrderByDescending(f => f.Name, StringComparer.Ordinal).FirstOrDefault() is { } box)
            Add(zip, BoxLog.Lines(BlackBox.Read(box.FullName, markReadOut: false, whole: true)), "logs/blackbox-running.log", CleanLog);
        foreach (string name in new[] { Path.GetFileName(SettingsStore.DefaultPath), App.HardwareState.FileName })
            Add(zip, Read(Path.Combine(dataDir, name)), name, text => CleanJson(text, Hide));
        Add(zip, status, "status.json", text => CleanJson(text, Hide));
        // This PC's crashes belong with its own Kairos's folder (a report of another folder, as the tests make, has none).
        if (Path.GetFullPath(dataDir).Equals(Path.GetFullPath(SettingsStore.AppDataDir), StringComparison.OrdinalIgnoreCase))
        {
            var nowUtc = now.ToUniversalTime();
            string?[] parts = [CrashEvents(nowUtc, profile), SystemRecords(nowUtc, profile) is { } system ? "--- Windows: graphics driver, power and sleep ---" + Environment.NewLine + system : null];
            Add(zip, string.Join(Environment.NewLine + Environment.NewLine, parts.OfType<string>()), "events.txt", text => text);
        }
        return path;
    }

    /// <summary>
    /// Kairos's crashes as Windows wrote them down (a log just ends at one): the newest five of the two weeks before
    /// <paramref name="nowUtc"/>, each in Windows's own words without the user's folder, cut to 4 KB. Never the event's
    /// computer or user fields (they can name a person). Null when there are none or the log cannot be read.
    /// </summary>
    internal static string? CrashEvents(DateTime nowUtc, string profile) =>
        Records("Application", CrashQuery(nowUtc.AddDays(-14), nowUtc), 5, 4096, profile,
            (_, _, text) => text.Contains("Kairos.exe", StringComparison.OrdinalIgnoreCase) ? text : null);

    /// <summary>
    /// What Windows wrote down about the graphics driver, the power and sleep in the two weeks before <paramref name="nowUtc"/>
    /// (<see cref="SystemQuery"/>): a driver reset or a power cut explains a freeze the logs cannot. The newest 30, 1 KB each,
    /// without the user's folder or the event's computer and user fields.
    /// </summary>
    internal static string? SystemRecords(DateTime nowUtc, string profile)
    {
        int sleeps = 0;
        return Records("System", SystemQuery(nowUtc.AddDays(-14), nowUtc), 30, 1024, profile,
            (provider, id, text) => SleepOrWake(provider, id) && ++sleeps > 10 ? null : WakeSourceHidden(text));
    }

    /// <summary>Sleep, wake and its source: at most ten of them, so a PC that sleeps every night never pushes a driver reset out.</summary>
    internal static bool SleepOrWake(string provider, int id) =>
        provider == "Microsoft-Windows-Kernel-Power" && id is 42 or 107 || provider == "Microsoft-Windows-Power-Troubleshooter" && id == 1;

    /// <summary>A wake source that is a device ("Wake Source: Device -Sam's AirPods": a name its owner gave) by its tag.</summary>
    internal static string WakeSourceHidden(string text) =>
        Regex.Replace(text, @"(?<=Wake Source: Device -)[^\r\n]+", m => ObsLog.Hidden(m.Value.Trim()));

    /// <summary>
    /// The newest events of <paramref name="log"/> matching <paramref name="query"/>, each through <paramref name="pick"/>
    /// (provider, id, text: the text to keep, or null to skip it), cleaned and cut.
    /// </summary>
    static string? Records(string log, string query, int max, int cut, string profile, Func<string, int, string, string?> pick)
    {
        try
        {
            var q = new System.Diagnostics.Eventing.Reader.EventLogQuery(log, System.Diagnostics.Eventing.Reader.PathType.LogName, query) { ReverseDirection = true };
            using var reader = new System.Diagnostics.Eventing.Reader.EventLogReader(q);
            var found = new List<string>();
            for (int looked = 0; found.Count < max && looked < 200 && reader.ReadEvent() is { } ev; looked++)
                using (ev)
                {
                    if (pick(ev.ProviderName ?? "", ev.Id, ev.FormatDescription() ?? "(no description)") is not { } text)
                        continue;
                    text = Clean(text, profile);
                    found.Add($"{ev.TimeCreated?.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)} {ev.ProviderName} {ev.Id}{Environment.NewLine}"
                              + (text.Length > cut ? text[..cut] : text));
                }
            return found.Count == 0 ? null : string.Join(Environment.NewLine + Environment.NewLine, found);
        }
        catch (Exception e) when (e is System.Diagnostics.Eventing.Reader.EventLogException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>An event's words without the user's folder: <paramref name="profile"/> (a test's made-up one) and this PC's own.</summary>
    internal static string Clean(string text, string profile) => ObsLog.Redact(ObsLog.Redact(text, profile), ObsLog.Profile);

    static string Stamp(DateTime t) => t.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// The Application log's crash events ("Application Error" 1000, ".NET Runtime" 1026) and "Application Hang" 1002 (a frozen
    /// app ended) between two times.
    /// </summary>
    internal static string CrashQuery(DateTime sinceUtc, DateTime untilUtc) =>
        "*[System[Provider[@Name='Application Error' or @Name='.NET Runtime' or @Name='Application Hang'] and (EventID=1000 or EventID=1026 or EventID=1002)"
        + $" and TimeCreated[@SystemTime>='{Stamp(sinceUtc)}' and @SystemTime<='{Stamp(untilUtc)}']]]";

    /// <summary>
    /// The System log's driver resets ("Display" 4101), graphics drivers' errors and warnings (NVIDIA, AMD, Intel), power
    /// cuts and hard resets (Kernel-Power 41), sleep (42), wake (107) and its source (Power-Troubleshooter 1), between two times.
    /// </summary>
    internal static string SystemQuery(DateTime sinceUtc, DateTime untilUtc) =>
        "*[System[((Provider[@Name='Display'] and EventID=4101)"
        + " or (Provider[@Name='nvlddmkm' or @Name='amdkmdag' or @Name='amdwddmg' or @Name='igfx' or @Name='igfxn'] and (Level=1 or Level=2 or Level=3))"
        + " or (Provider[@Name='Microsoft-Windows-Kernel-Power'] and (EventID=41 or EventID=42 or EventID=107))"
        + " or (Provider[@Name='Microsoft-Windows-Power-Troubleshooter'] and EventID=1))"
        + $" and TimeCreated[@SystemTime>='{Stamp(sinceUtc)}' and @SystemTime<='{Stamp(untilUtc)}']]]";

    /// <summary>The file's text, or null when it is missing. Shared reads: the engine may be writing its log right now.</summary>
    static string? Read(string file)
    {
        if (!File.Exists(file))
            return null;
        using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        return reader.ReadToEnd();
    }

    /// <summary>Adds the text, cleaned, unless there is none; whether it did.</summary>
    static bool Add(ZipArchive zip, string? text, string entry, Func<string, string> clean)
    {
        if (string.IsNullOrEmpty(text))
            return false;
        using var writer = new StreamWriter(zip.CreateEntry(entry, CompressionLevel.Optimal).Open());
        writer.Write(clean(text));
        return true;
    }

    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>A JSON file without the user's folders (<paramref name="hide"/>) or window titles (one that is not JSON loses the folders only).</summary>
    static string CleanJson(string json, Func<string, string> hide)
    {
        try
        {
            if (JsonNode.Parse(json) is { } node)
            {
                DropTitles(node);
                HideDevices(node, null);
                json = node.ToJsonString(Indented);
            }
        }
        catch (JsonException)
        {
        }
        return hide(json);
    }

    /// <summary>Every libobs window string ("title:class:exe") in <paramref name="node"/> keeps its class and exe only.</summary>
    static void DropTitles(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var (key, child) in o.ToList())
                    if (Untitled(child) is { } s)
                        o[key] = s;
                    else
                        DropTitles(child);
                break;
            case JsonArray a:
                for (int i = 0; i < a.Count; i++)
                    if (Untitled(a[i]) is { } s)
                        a[i] = s;
                    else
                        DropTitles(a[i]);
                break;
        }
    }

    static string? Untitled(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue(out string? s) && s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && App.WindowTarget.Title(s) != null
            ? s[s.IndexOf(':')..]
            : null;

    /// <summary>
    /// The name part of the log lines that carry a device's name: libobs's WASAPI ("Device '…'", "[WASAPISource::…]:[…]"),
    /// win-dshow's "video device:" / "video path:" (and audio), the monitoring device, and Kairos's "camera: … (Corner".
    /// Only these known shapes (pinned by a test): a shape it does not know keeps its name.
    /// </summary>
    static readonly Regex DeviceNames = new(
        @"(?<=Device ')[^\r\n]+?(?='(?: |\r?\n|$))" + // "Sam's AirPods": an apostrophe inside the name
        @"|(?<=\[WASAPISource::\w+\]:\[)[^\]\r\n]+(?=\])" +
        @"|(?<=\b(?:video|audio) (?:device|path): )[^\r\n]+" +
        @"|(?<=Audio monitoring device:[^\n]*\n[^\n]*?\bname: )[^\r\n]+" +
        @"|(?<=\] camera: )[^\r\n]+?(?= \((?:Corner|Vertical))", RegexOptions.CultureInvariant);

    static string HideDevices(string log) => DeviceNames.Replace(log, m => ObsLog.Hidden(m.Value.Trim()));

    /// <summary>
    /// Device names in the settings and the status: an added device's row label (Microphone, Input, Output rows), the
    /// camera's device, the PC's microphones and speakers, and the sound device Windows refused.
    /// </summary>
    static void HideDevices(JsonNode? node, string? key)
    {
        switch (node)
        {
            case JsonObject o:
                bool device = o["kind"] is JsonValue k && (k.TryGetValue(out string? kind) && kind is "Microphone" or "Input" or "Output"
                                                           || k.TryGetValue(out int n) && n is (int)AudioSourceKind.Microphone or (int)AudioSourceKind.Input or (int)AudioSourceKind.Output);
                foreach (var (name, child) in o.ToList())
                    if (child is JsonValue v && v.TryGetValue(out string? s) && s.Length > 0
                        && (device && name == "label" || key == "camera" && name == "device" || key is "mics" or "speakers" && name == "name"
                            || name == "audioDeviceTrouble"))
                        o[name] = ObsLog.Hidden(s);
                    else
                        HideDevices(child, name);
                break;
            case JsonArray a:
                foreach (var item in a)
                    HideDevices(item, key); // the array's own key: an item of "mics" is a microphone
                break;
        }
    }
}
