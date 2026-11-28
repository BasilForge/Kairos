using System.Runtime.InteropServices;
using Kairos.Engine;
using Kairos.Settings;

namespace Kairos.App;

/// <summary>A screen's colour level as its graphics driver gives it: now, the screen's own (50 %) and the most (100 %).</summary>
public readonly record struct ColourLevel(int Current, int Default, int Max);

/// <summary>The graphics driver's colour setting for each screen (by its device, "\\.\DISPLAY1").</summary>
public interface IDisplayColours
{
    /// <summary>The screen's level now; null when it has none Kairos can set (Intel, an NVIDIA laptop's own panel, no driver).</summary>
    ColourLevel? Read(string device);
    bool Write(string device, int level);
    /// <summary>The screens changed (one plugged in or out, a wake): they are looked up again.</summary>
    void Forget();
}

/// <summary>
/// Game colours (vibranceGUI's idea, never its code): while a listed game is in front, its screen's colour level goes up;
/// the level read before goes back when another window comes to the front on that screen (one on another screen keeps
/// it), when the game ends, when the list changes and when Kairos ends. The game itself is never touched: only the window
/// in front (one foreground hook, out of context, while a game is listed) and its process's name. A file holds each changed
/// screen's own level until it is back, so a crash is put right at the next start. vibranceGUI running: Kairos does nothing.
/// </summary>
public sealed class GameColours : IDisposable
{
    public const string MarkerName = "colours-restore.txt";
    const string OtherTool = "vibranceGUI";

    readonly IDisplayColours _displays;
    readonly string _marker;
    readonly Func<bool> _otherToolRuns;
    readonly Func<uint, string?> _nameOf;
    readonly Action<bool> _hook;
    Dictionary<string, int> _games = new(StringComparer.OrdinalIgnoreCase);
    bool _onRecording, _hooked;
    /// <summary>Each screen whose level is up: its own level (what goes back) and the game it is up for.</summary>
    readonly Dictionary<string, (int Original, uint Pid, string Exe)> _up = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The screens without a colour setting, told once each (an NVIDIA laptop's own panel).</summary>
    readonly HashSet<string> _noControl = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="otherToolRuns">vibranceGUI runs: Kairos steps aside.</param>
    /// <param name="nameOf">A process's exe name (without ".exe"), null when it is gone.</param>
    /// <param name="hook">Turns the foreground hook on or off.</param>
    public GameColours(IDisplayColours displays, string marker, Func<bool> otherToolRuns, Func<uint, string?> nameOf, Action<bool> hook)
    {
        _displays = displays;
        _marker = marker;
        _otherToolRuns = otherToolRuns;
        _nameOf = nameOf;
        _hook = hook;
        RestoreLeftovers();
    }

    /// <summary>The look clips get while a game's colours are up: libobs's colour filter's saturation (0: none).</summary>
    public event Action<double>? LookChanged;

    public double RecordingSaturation => _onRecording && _up.Values.FirstOrDefault() is { Exe: { } exe } && _games.TryGetValue(exe, out int level)
        ? Saturation(level)
        : 0;

    /// <summary>
    /// libobs's colour filter's saturation for a level (it scales colour by 1 + this): none at 50 %, double at 100 %.
    /// shortcut: a straight line, near the drivers' vibrance by eye; measure it against a capture card if clips look off.
    /// </summary>
    public static double Saturation(int percent) => Math.Clamp(percent - ColourSettings.Off, 0, ColourSettings.Max - ColourSettings.Off) / 50.0;

    /// <summary>The driver's level for <paramref name="percent"/>: 50 % the screen's own, 100 % its most.</summary>
    public static int LevelFor(ColourLevel range, int percent) =>
        range.Default + (int)Math.Round((range.Max - range.Default) * Saturation(percent));

    /// <summary>The settings: the games and their levels. The hook runs only while one is listed.</summary>
    public void Configure(ColourSettings settings)
    {
        _games = settings.Games.Where(g => g.Level > ColourSettings.Off)
            .ToDictionary(g => g.Exe, g => g.Level, StringComparer.OrdinalIgnoreCase);
        _onRecording = settings.OnRecording;
        foreach (var (device, up) in _up.ToList())
            if (!_games.ContainsKey(up.Exe))
                Restore(device, "its game is no longer listed");
        bool hook = _games.Count > 0;
        if (hook != _hooked)
        {
            _hooked = hook;
            _hook(hook); // on: it looks at the window in front at once
        }
        TellLook();
    }

    /// <summary>A window came to the front (the hook): process <paramref name="pid"/> named <paramref name="exe"/>, on screen <paramref name="device"/>.</summary>
    public void Front(uint pid, string? exe, string device)
    {
        // Nothing up and no listed game in front: nothing to do (no look at the process list for vibranceGUI either).
        if (_games.Count == 0 || device.Length == 0 || _up.Count == 0 && (exe == null || !_games.ContainsKey(exe)))
            return;
        if (_otherToolRuns())
        {
            // vibranceGUI sets the colours itself: Kairos's own go back and it does nothing more, so the two never fight.
            foreach (string up in _up.Keys.ToList())
                Restore(up, "vibranceGUI runs");
            return;
        }
        foreach (var (screen, up) in _up.ToList())
        {
            bool game = string.Equals(up.Exe, exe, StringComparison.OrdinalIgnoreCase);
            if (game && screen.Equals(device, StringComparison.OrdinalIgnoreCase))
                _up[screen] = up with { Pid = pid }; // the game again (its pid after a restart)
            else if (game || screen.Equals(device, StringComparison.OrdinalIgnoreCase))
                Restore(screen, game ? "its game moved to another screen" : "another window is in front");
        }
        if (exe != null && _games.TryGetValue(exe, out int percent) && !_up.ContainsKey(device))
            Raise(device, pid, exe, percent);
    }

    /// <summary>On the engine's tick, work only while a screen's level is up: a game that ended gives it back.</summary>
    public void Tick()
    {
        if (_up.Count == 0)
            return;
        foreach (var (screen, up) in _up.ToList())
            if (!string.Equals(_nameOf(up.Pid), up.Exe, StringComparison.OrdinalIgnoreCase))
                Restore(screen, "its game ended");
    }

    /// <summary>
    /// The screens changed or the PC woke: they are looked up again, and a screen whose level is up gets it again (a
    /// driver may have put its own back); one that is gone is let go (nothing to give back).
    /// </summary>
    public void DisplaysChanged()
    {
        _displays.Forget();
        _noControl.Clear();
        int before = _up.Count;
        foreach (var (screen, up) in _up.ToList())
            if (_displays.Read(screen) is { } level && _games.TryGetValue(up.Exe, out int percent))
                _displays.Write(screen, LevelFor(level, percent));
            else
                _up.Remove(screen);
        if (_up.Count != before)
        {
            SaveMarker();
            TellLook();
        }
    }

    public void Dispose()
    {
        foreach (string screen in _up.Keys.ToList())
            Restore(screen, "Kairos ends");
        if (_hooked)
            _hook(false);
        _hooked = false;
    }

    void Raise(string device, uint pid, string exe, int percent)
    {
        if (_displays.Read(device) is not { } level)
        {
            if (_noControl.Add(device))
                ObsLog.Info($"game colours: {device} has no colour setting Kairos can change: left as it is");
            return;
        }
        _up[device] = (level.Current, pid, exe);
        SaveMarker(); // before the change: a crash right after it still gives the level back
        if (!_displays.Write(device, LevelFor(level, percent)))
        {
            _up.Remove(device);
            SaveMarker();
            ObsLog.Warn($"game colours: {device} refused a new level");
            return;
        }
        ObsLog.Info($"game colours: {exe} in front, {device} at {percent} %");
        TellLook();
    }

    void Restore(string device, string why)
    {
        if (!_up.Remove(device, out var up))
            return;
        bool back = _displays.Write(device, up.Original);
        SaveMarker();
        ObsLog.Info($"game colours: {device} back to its own level ({why}){(back ? "" : ": the screen refused it")}");
        TellLook();
    }

    double _toldLook;

    /// <summary>The clips' look, told when it changed.</summary>
    void TellLook()
    {
        if (RecordingSaturation == _toldLook)
            return;
        _toldLook = RecordingSaturation;
        LookChanged?.Invoke(_toldLook);
    }

    /// <summary>The screens whose level is up and their own levels, one "device|level" a line; no file when none is.</summary>
    void SaveMarker()
    {
        try
        {
            if (_up.Count == 0)
                File.Delete(_marker);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_marker)!);
                File.WriteAllLines(_marker, _up.Select(u => $"{u.Key}|{u.Value.Original}"));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ObsLog.Warn($"game colours: the restore note could not be written ({e.GetType().Name})");
        }
    }

    /// <summary>The last run ended with a screen's level up (a crash, a kill): its own level goes back now.</summary>
    void RestoreLeftovers()
    {
        if (!File.Exists(_marker))
            return;
        try
        {
            foreach (string line in File.ReadAllLines(_marker))
                if (line.Split('|') is [var device, var text] && int.TryParse(text, out int level) && device.Length > 0)
                {
                    bool back = _displays.Read(device) != null && _displays.Write(device, level);
                    ObsLog.Info($"game colours: {device} given its own level back after the last run{(back ? "" : ": not there now")}");
                }
            File.Delete(_marker);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ObsLog.Warn($"game colours: the restore note could not be read ({e.GetType().Name})");
        }
    }

    /// <summary>The real pieces: the drivers' settings, the process list and the foreground hook (on the calling thread, which pumps messages).</summary>
    public static GameColours ForThisPc(string marker)
    {
        GameColours? colours = null;
        var hook = new ForegroundHook((pid, device) => colours?.Front(pid, ProcessList.NameOf(pid), device));
        colours = new GameColours(new DisplayColours(), marker, () => ProcessList.IdOf(OtherTool) != 0, ProcessList.NameOf, on => hook.On = on);
        return colours;
    }
}

/// <summary>
/// One out-of-context WinEvent hook for "a window came to the front" (no code in any other process); it tells the window's
/// process and screen. Turned on, it also tells the window in front now.
/// </summary>
sealed class ForegroundHook
{
    readonly Action<uint, string> _front;
    readonly WinEventProc _proc; // kept: Windows calls it for as long as the hook lives
    IntPtr _hook;

    public ForegroundHook(Action<uint, string> front)
    {
        _front = front;
        _proc = (_, _, _, _, _, _, _) => Tell();
    }

    public bool On
    {
        set
        {
            if (value == (_hook != IntPtr.Zero))
                return;
            if (!value)
            {
                UnhookWinEvent(_hook);
                _hook = IntPtr.Zero;
                return;
            }
            _hook = SetWinEventHook(EventSystemForeground, EventSystemForeground, IntPtr.Zero, _proc, 0, 0, WineventOutOfContext);
            Tell();
        }
    }

    void Tell()
    {
        var front = GameWatcher.Front();
        if (front.Hwnd != IntPtr.Zero)
            _front(front.Pid, front.Device);
    }

    const uint EventSystemForeground = 0x0003, WineventOutOfContext = 0x0000;

    delegate void WinEventProc(IntPtr hook, uint e, IntPtr hwnd, int obj, int child, uint thread, uint time);

    [DllImport("user32.dll")]
    static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint pid, uint thread, uint flags);

    [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
}
