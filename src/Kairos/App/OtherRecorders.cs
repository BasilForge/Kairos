using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Kairos.App;

/// <summary>
/// Another app recording in the background beside Kairos (both encode all the time, so games stutter): Windows's own
/// background recording, SteelSeries Moments, Medal, or an app holding an NVIDIA encoder (NVIDIA's Instant Replay among
/// them). Read only: two registry values, one process snapshot and NVIDIA's own counters. OBS never counts: people run it
/// on purpose.
/// </summary>
public static class OtherRecorders
{
    /// <summary>The first recorder running now that is not in <paramref name="told"/> (its key); null when none is.</summary>
    public static (string Key, string Name)? Find(IReadOnlySet<string> told, bool nvidia) => FirstUntold(Running(nvidia), told);

    /// <summary>The first of <paramref name="running"/> not told yet (each recorder is told once).</summary>
    public static (string Key, string Name)? FirstUntold(IEnumerable<(string Key, string Name)> running, IReadOnlySet<string> told)
    {
        foreach (var r in running)
            if (!told.Contains(r.Key))
                return r;
        return null;
    }

    /// <summary>Windows records in the background: its captures on (absent: on, Windows's default) and "Record what happened" on.</summary>
    public static bool BackgroundRecording(object? appCapture, object? history) => appCapture is not 0 && history is 1;

    /// <summary>
    /// The recorder behind an NVIDIA encoder session of process <paramref name="exe"/> (without ".exe"; its file and product
    /// name when they could be read), or null: Kairos, OBS, and the browsers, call and player apps (a call or a stream,
    /// no background recording; Steam's own recording aside), and Windows's other parts (casting a screen).
    /// </summary>
    public static (string Key, string Name)? FromEncoder(string exe, string? path, string? product)
    {
        string key = exe.ToLowerInvariant();
        if (key.StartsWith("bcastdvr", StringComparison.Ordinal))
            return ("gamebar", "Xbox Game Bar"); // Windows's background recording, on an NVIDIA card
        foreach (var (knownExe, knownKey, name) in Known)
            if (exe.Equals(knownExe, StringComparison.OrdinalIgnoreCase))
                return (knownKey, name); // the process list's key, so one recorder is told once
        if (key == ProcessList.SelfName.ToLowerInvariant() || key is "kairos" or "obs64" or "obs32"
            || Engine.GameDetect.Kind(exe, null) == Engine.AppKind.NotGame && key != "steam"
            || path != null && path.StartsWith(Environment.SystemDirectory + "\\", StringComparison.OrdinalIgnoreCase))
            return null;
        if (key.StartsWith("nv", StringComparison.Ordinal))
            return ("nvidia", "NVIDIA app"); // nvcontainer, NVIDIA Share: Instant Replay
        return (key, string.IsNullOrWhiteSpace(product) ? exe : product.Trim());
    }

    /// <summary>The recorders running now, the cheapest looks first (NVIDIA's only when the others are told).</summary>
    static IEnumerable<(string Key, string Name)> Running(bool nvidia)
    {
        using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\GameDVR"))
            if (BackgroundRecording(key?.GetValue("AppCaptureEnabled"), key?.GetValue("HistoricalCaptureEnabled")))
                yield return ("gamebar", "Xbox Game Bar");

        var names = new Dictionary<uint, string>();
        ProcessList.Any((pid, name) =>
        {
            names[pid] = name;
            return false;
        });
        var running = new HashSet<string>(names.Values, StringComparer.OrdinalIgnoreCase);
        foreach (var (exe, key, name) in Known)
            if (running.Contains(exe))
                yield return (key, name);

        if (!nvidia)
            yield break;
        foreach (uint pid in EncoderPids())
        {
            if (pid == Environment.ProcessId || !names.TryGetValue(pid, out string? exe))
                continue;
            string? path = ForegroundApp.ImagePath((int)pid);
            if (FromEncoder(exe, path, path != null ? ProductName(path) : null) is { } r)
                yield return r;
        }
    }

    /// <summary>Recorders known by their process (without ".exe").</summary>
    static readonly (string Exe, string Key, string Name)[] Known =
    [
        ("SteelSeriesCaptureSvc", "moments", "SteelSeries Moments"),
        ("Medal", "medal", "Medal"),
        ("MedalEncoder", "medal", "Medal"),
    ];

    static string? ProductName(string path)
    {
        try
        {
            return FileVersionInfo.GetVersionInfo(path).ProductName;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The processes holding an NVIDIA encoder now (NVML, installed with NVIDIA's driver); none without it.</summary>
    static List<uint> EncoderPids()
    {
        var pids = new List<uint>();
        try
        {
            if (nvmlInit_v2() != 0)
                return pids;
            try
            {
                if (nvmlDeviceGetCount_v2(out uint devices) != 0)
                    return pids;
                var sessions = new uint[MaxSessions * 8]; // nvmlEncoderSessionInfo_t: 8 uints, the pid second
                for (uint i = 0; i < devices; i++)
                {
                    uint count = MaxSessions;
                    if (nvmlDeviceGetHandleByIndex_v2(i, out IntPtr device) != 0 || nvmlDeviceGetEncoderSessions(device, ref count, sessions) != 0)
                        continue;
                    for (int s = 0; s < Math.Min(count, MaxSessions); s++)
                        if (sessions[s * 8 + 1] is var pid and > 0)
                            pids.Add(pid);
                }
            }
            finally
            {
                nvmlShutdown();
            }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            // An old driver without NVML, or none: no tip.
        }
        return pids;
    }

    const uint MaxSessions = 64;

    [DllImport("nvml.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlInit_v2();
    [DllImport("nvml.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlShutdown();
    [DllImport("nvml.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlDeviceGetCount_v2(out uint count);
    [DllImport("nvml.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
    [DllImport("nvml.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlDeviceGetEncoderSessions(IntPtr device, ref uint count, [Out] uint[] sessions);
}
