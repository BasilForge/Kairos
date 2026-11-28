using System.Windows.Forms;

namespace Kairos.App;

public readonly record struct Hotkey(Keys Key, bool Ctrl, bool Alt, bool Shift, bool Win);

public static class HotkeyParser
{
    static readonly HashSet<Keys> ModifierKeys =
    [
        Keys.ControlKey, Keys.LControlKey, Keys.RControlKey, Keys.Control,
        Keys.ShiftKey, Keys.LShiftKey, Keys.RShiftKey, Keys.Shift,
        Keys.Menu, Keys.LMenu, Keys.RMenu, Keys.Alt,
        Keys.LWin, Keys.RWin, Keys.None,
    ];

    public static bool TryParse(string? s, out Hotkey hotkey)
    {
        hotkey = default;
        if (string.IsNullOrWhiteSpace(s))
            return false;

        bool ctrl = false, alt = false, shift = false, win = false;
        Keys? key = null;
        foreach (string raw in s.Split('+'))
        {
            string part = raw.Trim();
            switch (part.ToLowerInvariant())
            {
                case "ctrl" or "control": ctrl = true; continue;
                case "alt": alt = true; continue;
                case "shift": shift = true; continue;
                case "win" or "windows": win = true; continue;
            }

            if (key != null || !TryParseKey(part, out Keys k))
                return false;
            key = k;
        }

        if (key == null)
            return false;
        hotkey = new Hotkey(key.Value, ctrl, alt, shift, win);
        return true;
    }

    /// <summary>The mouse buttons a hotkey may use, by the names the settings keep: the middle and the two side buttons.</summary>
    static readonly Dictionary<string, Keys> MouseButtons = new(StringComparer.OrdinalIgnoreCase)
    {
        ["MouseMiddle"] = Keys.MButton, ["Mouse4"] = Keys.XButton1, ["Mouse5"] = Keys.XButton2,
    };

    /// <summary>Whether <paramref name="key"/> is one of the mouse buttons a hotkey may use (Windows' own hotkeys take none).</summary>
    public static bool IsMouse(Keys key) => MouseButtons.ContainsValue(key);

    /// <summary>Never a hotkey: the left and right mouse buttons are pressed all through a game.</summary>
    static readonly HashSet<Keys> Refused = [Keys.LButton, Keys.RButton];

    static bool TryParseKey(string part, out Keys key)
    {
        if (MouseButtons.TryGetValue(part, out key))
            return true;
        key = Keys.None;
        if (part.Length == 1 && char.IsAsciiDigit(part[0]))
        {
            key = Keys.D0 + (part[0] - '0');
            return true;
        }
        if (part.Length == 0 || char.IsAsciiDigit(part[0]))
            return false;
        // A virtual key only: "KeyCode" or "Modifiers" are masks past the 256 keys a look reads
        return Enum.TryParse(part, ignoreCase: true, out key) && Enum.IsDefined(key) && key is > Keys.None and <= Keys.OemClear
               && !ModifierKeys.Contains(key) && !Refused.Contains(key);
    }

    /// <summary>
    /// F13-F24 (keys only mouse and keyboard software send, for a side button) also with Shift or Ctrl held that they do
    /// not name: a user's F17 never saved while a game's run (Shift) or crouch (Ctrl) was held. Never other keys: Shift+F10
    /// opens menus, Ctrl+F4 closes tabs, Shift+a letter types it.
    /// </summary>
    public static bool AllowsHeldKeys(Keys key) => key is >= Keys.F13 and <= Keys.F24;

    /// <summary>
    /// A key games use, alone or with Shift (letters, digits, the number pad, Space, Enter, Tab, Backspace, the arrows, F1-F12,
    /// punctuation, Insert to Page Down): pressed for the game, it saves too. Not F13-F24 (only mouse and keyboard software
    /// send them), the mouse's buttons, Print Screen, Pause or Scroll Lock.
    /// </summary>
    public static bool UsedInGames(Hotkey h) => !h.Ctrl && !h.Alt && !h.Win && h.Key is >= Keys.A and <= Keys.Z or >= Keys.D0 and <= Keys.D9
        or >= Keys.NumPad0 and <= Keys.Divide or >= Keys.F1 and <= Keys.F12 or Keys.Space or Keys.Enter or Keys.Tab or Keys.Back
        or >= Keys.PageUp and <= Keys.Down or Keys.Insert or Keys.Delete or >= Keys.Oem1 and <= Keys.Oem3 or >= Keys.OemOpenBrackets and <= Keys.Oem8
        or Keys.Oem102;

    /// <summary>The same keys plus Shift ("Ctrl+F7" -> "Ctrl+Shift+F7"); empty when there is none or it has Shift already.</summary>
    public static string WithShift(string hotkey) =>
        TryParse(hotkey, out var h) && !h.Shift ? Format(h with { Shift = true }) : "";

    public static string Format(Hotkey h)
    {
        var parts = new List<string>(5);
        if (h.Ctrl) parts.Add("Ctrl");
        if (h.Alt) parts.Add("Alt");
        if (h.Shift) parts.Add("Shift");
        if (h.Win) parts.Add("Win");
        parts.Add(h.Key is >= Keys.D0 and <= Keys.D9 ? ((char)('0' + (h.Key - Keys.D0))).ToString()
            : MouseButtons.FirstOrDefault(b => b.Value == h.Key).Key ?? h.Key.ToString());
        return string.Join("+", parts);
    }

    /// <summary>
    /// A pad's buttons by the names the settings keep ("Pad+View+RB"; never a keyboard hotkey), in the order they are written:
    /// XInput's own bits, and the triggers pressed past half way as two more (<see cref="PadReader"/>).
    /// </summary>
    static readonly (string Name, uint Bit)[] PadButtons =
    [
        ("View", 0x0020), ("Menu", 0x0010), ("LB", 0x0100), ("RB", 0x0200), ("LT", PadReader.LeftTrigger), ("RT", PadReader.RightTrigger),
        ("LS", 0x0040), ("RS", 0x0080), ("Up", 0x0001), ("Down", 0x0002), ("Left", 0x0004), ("Right", 0x0008),
        ("A", 0x1000), ("B", 0x2000), ("X", 0x4000), ("Y", 0x8000),
    ];

    /// <summary>A pad combo ("Pad+View+RB", any case and order): its buttons; false for anything else.</summary>
    public static bool TryParsePad(string? s, out uint buttons)
    {
        buttons = 0;
        string[] parts = (s ?? "").Split('+', StringSplitOptions.TrimEntries);
        if (parts.Length < 2 || !parts[0].Equals("Pad", StringComparison.OrdinalIgnoreCase))
            return false;
        foreach (string part in parts.Skip(1))
        {
            int i = Array.FindIndex(PadButtons, b => b.Name.Equals(part, StringComparison.OrdinalIgnoreCase));
            if (i < 0)
                return false;
            buttons |= PadButtons[i].Bit;
        }
        return true;
    }

    /// <summary>The settings' name of a pad combo ("Pad+View+RB"), its buttons always in one order; "" for none.</summary>
    public static string FormatPad(uint buttons) =>
        buttons == 0 ? "" : string.Join("+", PadButtons.Where(b => (buttons & b.Bit) != 0).Select(b => b.Name).Prepend("Pad"));

    /// <summary>What a hotkey is to the engine: its keys (a <see cref="Hotkey"/>), its pad buttons (a uint), or null for none.</summary>
    public static object? Binding(string? key) => TryParse(key, out var h) ? (object)h : TryParsePad(key, out uint pad) ? pad : null;
}
