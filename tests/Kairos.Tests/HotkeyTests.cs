using System.Windows.Forms;
using Kairos.App;

namespace Kairos.Tests;

public static class HotkeyTests
{
    [Test]
    public static void Parses_lowercase_and_formats_canonically()
    {
        Assert.True(HotkeyParser.TryParse("ctrl+f8", out var h), "should parse");
        Assert.Equal(Keys.F8, h.Key, "key");
        Assert.Equal(true, h.Ctrl, "ctrl");
        Assert.Equal("Ctrl+F8", HotkeyParser.Format(h), "format");
    }

    [Test]
    public static void Multi_modifier_round_trips()
    {
        Assert.True(HotkeyParser.TryParse("Ctrl+Shift+F8", out var h), "should parse");
        Assert.Equal("Ctrl+Shift+F8", HotkeyParser.Format(h), "format");
        Assert.True(HotkeyParser.TryParse("shift+alt+win+ctrl+S", out var h2), "should parse");
        Assert.Equal("Ctrl+Alt+Shift+Win+S", HotkeyParser.Format(h2), "canonical order");
    }

    [Test]
    public static void Digits_format_without_d_prefix()
    {
        Assert.True(HotkeyParser.TryParse("Alt+1", out var h), "should parse");
        Assert.Equal(Keys.D1, h.Key, "key");
        Assert.Equal("Alt+1", HotkeyParser.Format(h), "format");
    }

    [Test]
    public static void Invalid_strings_are_rejected()
    {
        foreach (string s in new[] { "", "   ", "Ctrl+", "Foo", "Ctrl+Shift", "Ctrl+ControlKey", "Ctrl+F8+F9" })
            Assert.True(!HotkeyParser.TryParse(s, out _), $"'{s}' should not parse");
    }

    static App.Hotkey Hk(string s)
    {
        HotkeyParser.TryParse(s, out var h);
        return h;
    }

    /// <summary>The mouse's middle and side buttons are hotkeys too, alone or with keys held; never left or right.</summary>
    [Test]
    public static void Mouse_side_and_middle_buttons_round_trip()
    {
        Assert.True(HotkeyParser.TryParse("Mouse4", out var back) && back.Key == Keys.XButton1, "Mouse4: the back side button");
        Assert.True(HotkeyParser.TryParse("mouse5", out var forward) && forward.Key == Keys.XButton2, "Mouse5: the forward side button");
        Assert.True(HotkeyParser.TryParse("Ctrl+MouseMiddle", out var middle) && middle is { Key: Keys.MButton, Ctrl: true }, "the middle button with Ctrl");
        Assert.Equal("Mouse4", HotkeyParser.Format(back), "said as Mouse4");
        Assert.Equal("Shift+Mouse5", HotkeyParser.Format(forward with { Shift = true }), "with Shift");
        Assert.Equal("Ctrl+MouseMiddle", HotkeyParser.Format(middle), "the middle button");
        Assert.True(HotkeyParser.TryParse("XButton1", out var old) && old.Key == Keys.XButton1, "Windows's own name too");
        foreach (string s in new[] { "LButton", "RButton", "Ctrl+LButton", "MouseLeft" })
            Assert.True(!HotkeyParser.TryParse(s, out _), $"'{s}': left and right are pressed all through a game");
    }

    /// <summary>One look at the keys, as the watcher takes it: these keys down now.</summary>
    static byte[] Held(params Keys[] down) => Look(down, []);

    /// <summary>One look: <paramref name="down"/> held now, <paramref name="tapped"/> pressed and let go since the last look.</summary>
    static byte[] Look(Keys[] down, Keys[] tapped)
    {
        var states = new byte[256];
        foreach (var k in down)
            states[(int)k] |= HotkeyMatcher.Down;
        foreach (var k in tapped)
            states[(int)k] |= HotkeyMatcher.Tapped;
        return states;
    }

    static HotkeyMatcher Matcher(params (string Id, string Key)[] keys)
    {
        var m = new HotkeyMatcher();
        m.Set(keys.ToDictionary(k => k.Id, k => Hk(k.Key)));
        return m;
    }

    /// <summary>A hotkey fires once as its keys go down, never again while they stay down, and again after a release.</summary>
    [Test]
    public static void A_hotkey_fires_once_a_press()
    {
        var m = Matcher(("save", "Alt+F8"));
        Assert.True(m.Look(Held()).Count == 0, "nothing held");
        Assert.True(m.Look(Held(Keys.Menu)).Count == 0, "Alt alone");
        Assert.True(m.Look(Held(Keys.Menu, Keys.F8)).SequenceEqual(["save"]), "Alt+F8: save");
        Assert.True(m.Look(Held(Keys.Menu, Keys.F8)).Count == 0, "still held: once");
        Assert.True(m.Look(Held(Keys.Menu)).Count == 0, "F8 let go");
        Assert.True(m.Look(Held(Keys.Menu, Keys.F8)).SequenceEqual(["save"]), "pressed again: again");
    }

    /// <summary>Exactly its modifiers: Ctrl+Alt+F8 is not Alt+F8 (another app's, or another Kairos key).</summary>
    [Test]
    public static void A_hotkey_needs_exactly_its_modifiers()
    {
        var m = Matcher(("save", "Alt+F8"), ("shot", "Ctrl+Alt+F8"));
        Assert.True(m.Look(Held(Keys.F8)).Count == 0, "F8 alone");
        Assert.True(m.Look(Held(Keys.ControlKey, Keys.Menu, Keys.F8)).SequenceEqual(["shot"]), "Ctrl+Alt+F8: the other key only");
        Assert.True(Matcher(("save", "Alt+F8")).Look(Held(Keys.LWin, Keys.Menu, Keys.F8)).Count == 0, "with Win held: not it");
    }

    /// <summary>
    /// F13-F24 come from mouse and keyboard software for a side button, often with the game's run (Shift) or crouch
    /// (Ctrl) held: they fire with those held too. Never other keys (Shift+F10 opens menus).
    /// </summary>
    [Test]
    public static void Side_button_keys_fire_with_shift_or_ctrl_held()
    {
        Assert.True(Matcher(("save", "F17")).Look(Held(Keys.ShiftKey, Keys.ControlKey, Keys.F17)).SequenceEqual(["save"]), "F17 while running and crouching");
        Assert.True(Matcher(("save", "F17")).Look(Held(Keys.Menu, Keys.F17)).Count == 0, "not with Alt");
        Assert.True(Matcher(("save", "F8")).Look(Held(Keys.ShiftKey, Keys.F8)).Count == 0, "F8: exactly");
    }

    /// <summary>The mouse's side buttons: Mouse4 alone, or with Shift held; the left button never takes part.</summary>
    [Test]
    public static void Mouse_buttons_fire_like_keys()
    {
        var m = Matcher(("save", "Mouse4"), ("shot", "Shift+Mouse5"));
        Assert.True(m.Look(Held(Keys.LButton, Keys.XButton1)).SequenceEqual(["save"]), "Mouse4 while shooting");
        Assert.True(m.Look(Held(Keys.ShiftKey, Keys.XButton2)).SequenceEqual(["shot"]), "Shift+Mouse5");
        Assert.True(Matcher(("save", "Mouse4")).Look(Held(Keys.ShiftKey, Keys.XButton1)).Count == 0, "Mouse4 alone means alone");
    }

    /// <summary>
    /// A press shorter than one look is caught: the key says it was pressed since the last look. A Stream Deck or a macro
    /// sends a whole Alt+F8 within a few milliseconds, the modifier let go too by the next look.
    /// </summary>
    [Test]
    public static void A_quick_tap_between_looks_still_fires()
    {
        var m = Matcher(("save", "Alt+F8"));
        Assert.True(m.Look(Look([Keys.Menu], [Keys.F8])).SequenceEqual(["save"]), "F8 tapped while Alt is held");
        Assert.True(m.Look(Held(Keys.Menu)).Count == 0, "and once");
        Assert.True(m.Look(Look([], [Keys.Menu, Keys.F8])).SequenceEqual(["save"]), "the whole Alt+F8 sent between two looks");
        Assert.True(m.Look(Look([Keys.ShiftKey], [Keys.Menu, Keys.F8])).Count == 0, "with another modifier held: not Alt+F8");
    }

    /// <summary>
    /// A player lets go of Shift (running) just before pressing Alt+F7, within one look: only Alt+F7 (record) fires, not
    /// Alt+Shift+F7 (pause the recording) as well: a key held now wants its modifiers held now.
    /// </summary>
    [Test]
    public static void A_shift_let_go_just_before_a_hotkey_does_not_fire_its_shift_neighbour()
    {
        var m = Matcher(("record", "Alt+F7"), ("pauseRecord", "Alt+Shift+F7"));
        Assert.True(m.Look(Look([Keys.Menu, Keys.F7], [Keys.ShiftKey])).SequenceEqual(["record"]), "the recording's key only");
    }

    /// <summary>
    /// The watcher itself: no look without hotkeys; keys held as it starts, or still held from a hotkey box as it resumes,
    /// do not fire; while a key is typed into a hotkey box nothing is looked at.
    /// </summary>
    [Test]
    public static void The_watcher_primes_and_pauses()
    {
        var down = new HashSet<int>();
        var fired = new List<string>();
        using var w = new HotkeyWatcher(action => action(), vk => (short)(down.Contains(vk) ? 0x8000 : 0), start: false);
        w.Pressed += (id, _) => fired.Add(id);
        Assert.True(!w.LookOnce(), "no hotkeys: nothing to look at");
        down.UnionWith([(int)Keys.Menu, (int)Keys.F8]);
        w.Set(new Dictionary<string, App.Hotkey> { ["save"] = Hk("Alt+F8") });
        Assert.True(w.LookOnce() && fired.Count == 0, "held as watching starts: no save");
        down.Remove((int)Keys.F8);
        w.LookOnce();
        down.Add((int)Keys.F8);
        w.LookOnce();
        Assert.True(fired.SequenceEqual(["save"]), "pressed anew: save");
        w.Suspend();
        down.Remove((int)Keys.F8);
        Assert.True(!w.LookOnce(), "a key typed into a hotkey box: no look");
        down.Add((int)Keys.F8);
        w.Resume();
        w.LookOnce();
        Assert.True(fired.Count == 1, "the key typed into the box, still held as watching resumes: no save");
    }

    /// <summary>
    /// A press Windows and the looks both hear (a normal game) runs once, whichever hears it first; a press only one way
    /// hears (a game run as administrator: Windows only; a game that turns Windows' hotkeys off: the looks only) runs
    /// every time, two quick presses too.
    /// </summary>
    [Test]
    public static void A_press_heard_both_ways_runs_once()
    {
        var fired = new List<string>();
        using var w = new HotkeyWatcher(action => action(), _ => 0, start: false);
        w.Pressed += (id, _) => fired.Add(id);
        w.Set(new Dictionary<string, App.Hotkey> { ["save"] = Hk("Alt+F8"), ["screenshot"] = Hk("Alt+F12") });
        w.Heard("save", 1000, byWindows: true);
        w.Heard("save", 1020, byWindows: false);
        Assert.True(fired.SequenceEqual(["save"]), "Windows first, then the looks: one save");
        w.Heard("save", 1320, byWindows: false);
        w.Heard("save", 1300, byWindows: true);
        Assert.True(fired.SequenceEqual(["save", "save"]), "the next press, the looks first: one more save");
        w.Heard("screenshot", 1301, byWindows: false);
        Assert.True(fired.Count == 3, "another hotkey at the same moment is its own press");

        fired.Clear();
        w.Heard("save", 5000, byWindows: true);
        w.Heard("save", 5150, byWindows: true);
        Assert.True(fired.Count == 2, "a game run as administrator (Windows only): both quick presses save");
        w.Heard("save", 6000, byWindows: false);
        w.Heard("save", 6150, byWindows: false);
        Assert.True(fired.Count == 4, "a game that turns Windows' hotkeys off (the looks only): both quick presses save");

        fired.Clear();
        w.Heard("save", 7010, byWindows: false);
        w.Heard("save", 7160, byWindows: false);
        w.Heard("save", 7000, byWindows: true);
        w.Heard("save", 7150, byWindows: true);
        Assert.True(fired.Count == 2, "two quick presses, Windows' heard late (Kairos busy): two saves, each paired with its own");

        fired.Clear();
        w.Heard("save", int.MaxValue - 10, byWindows: true);
        w.Heard("save", int.MinValue + 5, byWindows: false);
        Assert.True(fired.Count == 1, "the same press as Windows' clock wraps (every 49 days): one save");
    }

    /// <summary>A press Windows heard is not run again by the look that sees its keys down a moment later.</summary>
    [Test]
    public static void A_look_after_windows_heard_the_press_does_not_run_it_again()
    {
        var down = new HashSet<int>();
        var fired = new List<string>();
        using var w = new HotkeyWatcher(action => action(), vk => (short)(down.Contains(vk) ? 0x8000 : 0), start: false);
        w.Pressed += (id, _) => fired.Add(id);
        w.Set(new Dictionary<string, App.Hotkey> { ["save"] = Hk("Alt+F8") });
        w.LookOnce();
        down.UnionWith([(int)Keys.Menu, (int)Keys.F8]);
        w.Heard("save", Environment.TickCount, byWindows: true);
        w.LookOnce();
        Assert.True(fired.SequenceEqual(["save"]), "one save");
    }

    /// <summary>The mouse buttons are for the looks only: Windows' own hotkeys take keyboard keys.</summary>
    [Test]
    public static void Mouse_buttons_are_told_apart_from_keys()
    {
        Assert.True(HotkeyParser.IsMouse(Keys.XButton1) && HotkeyParser.IsMouse(Keys.XButton2) && HotkeyParser.IsMouse(Keys.MButton), "the middle and side buttons");
        Assert.True(!HotkeyParser.IsMouse(Keys.F8) && !HotkeyParser.IsMouse(Keys.F13), "keys");
    }

    /// <summary>
    /// Keys held as the watcher starts again (a key just typed into a hotkey box, still down) do not fire: only a new
    /// press does.
    /// </summary>
    [Test]
    public static void Keys_held_as_watching_starts_do_not_fire()
    {
        var m = Matcher(("save", "Alt+F8"));
        m.Prime(Held(Keys.Menu, Keys.F8));
        Assert.True(m.Look(Held(Keys.Menu, Keys.F8)).Count == 0, "still held from the box");
        Assert.True(m.Look(Held()).Count == 0 && m.Look(Held(Keys.Menu, Keys.F8)).SequenceEqual(["save"]), "let go and pressed: saves");
    }

    /// <summary>Only the keys the hotkeys use are looked at, with the modifiers: a key costs one Windows call a look.</summary>
    [Test]
    public static void Only_the_hotkeys_keys_are_looked_at()
    {
        var m = Matcher(("save", "Alt+F8"), ("shot", "Mouse4"));
        Assert.True(m.Watched.ToHashSet().SetEquals([Keys.F8, Keys.XButton1]), "the hotkeys' own two keys (and the modifiers)");
        Assert.True(new HotkeyMatcher().Watched.Length == 0, "no hotkeys: nothing at all");
    }

    /// <summary>
    /// New installs take keys NVIDIA and OBS do not use (a key another app holds still works in Kairos by its looks, so a
    /// shared key would make both save): Alt+F8 and its neighbours.
    /// </summary>
    [Test]
    public static void The_default_keys_are_none_of_nvidias_or_obss()
    {
        var keys = new Kairos.Settings.HotkeySettings();
        Assert.Equal("Alt+F8 | Alt+F6 | Alt+F7 | Alt+F12", $"{keys.Save} | {keys.ToggleBuffer} | {keys.Record} | {keys.Screenshot}", "the defaults");
    }

    [Test]
    public static void Kairos_own_window_is_told_apart_from_a_game()
    {
        Assert.True(ForegroundApp.IsSameApp(@"D:\Kairos\bin\64bit\Kairos.exe", @"d:\kairos\BIN\64bit\kairos.exe"), "the settings window: same exe");
        Assert.True(!ForegroundApp.IsSameApp(@"C:\Games\Game.exe", @"D:\Kairos\bin\64bit\Kairos.exe"), "a game");
        Assert.True(!ForegroundApp.IsSameApp(null, @"D:\Kairos\bin\64bit\Kairos.exe"), "unknown");
    }

    [Test]
    public static void A_bare_letter_space_or_f_key_is_a_game_key()
    {
        foreach (string key in new[] { "W", "Shift+W", "Space", "F5", "Shift+F1", "Enter", "Tab", "1", "NumPad5", "Add", "Oemcomma", "Up", "Insert", "PageDown" })
            Assert.True(HotkeyParser.UsedInGames(Hk(key)), key + ": games use it");
    }

    /// <summary>A Windows hotkey takes the press from the game in front: a key games use is heard by the looks alone, so F2 stays Minecraft's.</summary>
    [Test]
    public static void Only_keys_no_game_uses_are_given_to_windows()
    {
        foreach (string key in new[] { "F2", "Shift+F3", "W", "Space", "Mouse4" })
            Assert.True(!WindowsHotkeys.Registers(Hk(key)), key + ": the looks alone");
        foreach (string key in new[] { "Alt+F8", "Ctrl+Shift+S", "F13", "PrintScreen" })
            Assert.True(WindowsHotkeys.Registers(Hk(key)), key + ": Windows too (heard over a game run as administrator)");
    }

    [Test]
    public static void Kairos_default_keys_side_buttons_and_f13_get_no_warning()
    {
        foreach (string key in new[] { "Alt+F8", "Alt+F6", "Alt+F7", "Alt+Shift+F7", "Alt+F12", "Ctrl+W", "Win+G", "Mouse4", "Mouse5", "MouseMiddle", "F13", "Shift+F17",
                     "PrintScreen", "Pause", "Scroll" })
            Assert.True(!HotkeyParser.UsedInGames(Hk(key)), key + ": no warning");
        var vm = Window(new Kairos.Settings.AppSettings());
        Assert.Equal("", vm.HkSaveWarning + vm.HkQuickWarning + vm.HkToggleWarning + vm.HkRecordWarning + vm.HkPauseRecordWarning + vm.HkScreenshotWarning,
            "Kairos's own keys: no line under any box");
    }

    /// <summary>The settings window over <paramref name="s"/>, saving nowhere real and telling no engine.</summary>
    static Kairos.Ui.SettingsViewModel Window(Kairos.Settings.AppSettings s)
    {
        s.Normalize();
        var vm = new Kairos.Ui.SettingsViewModel
        {
            SettingsPath = Path.Combine(Path.GetTempPath(), "kairos-keys-" + Guid.NewGuid().ToString("N") + ".json"),
            Send = (_, _) => null,
        };
        vm.SeedSettings(s);
        return vm;
    }

    /// <summary>A key two actions share works for the first only (the engine's rule): the later box says which one has it.</summary>
    [Test]
    public static void A_key_two_actions_share_names_the_other_one() => LanguageTests.WithLanguage("en", () =>
    {
        var s = new Kairos.Settings.AppSettings();
        s.Hotkeys.Screenshot = "alt+f8";
        var vm = Window(s);
        Assert.Equal("Already used for “Save clip”", vm.HkScreenshotWarning, "the screenshot's box");
        Assert.Equal("", vm.HkSaveWarning, "Save keeps its key: nothing to say");
        vm.HkScreenshot = "Alt+Shift+F7";
        Assert.Equal("Already used for “Pause / resume recording”", vm.HkScreenshotWarning, "the derived pause key counts too");
        vm.HkScreenshot = "W";
        Assert.Equal("Games use this key too: add Alt or Ctrl", vm.HkScreenshotWarning, "a bare letter");
    });

    [Test]
    public static void The_quick_clip_key_counts_only_while_it_is_on() => LanguageTests.WithLanguage("en", () =>
    {
        var s = new Kairos.Settings.AppSettings();
        s.Hotkeys.Quick = "Alt+F12";
        var vm = Window(s);
        Assert.Equal("", vm.HkQuickWarning + vm.HkScreenshotWarning, "quick clip off: its key does nothing");
        vm.QuickEnabled = true;
        Assert.Equal("Already used for “Quick clip”", vm.HkScreenshotWarning, "on: the screenshot loses Alt+F12 to it");
        vm.HkQuick = "Alt+F8";
        Assert.Equal("Already used for “Save clip”", vm.HkQuickWarning, "and Save comes before it");
    });

    // ------------------------------------------------------------------ pads

    const uint View = 0x0020, RB = 0x0200, LB = 0x0100, A = 0x1000, B = 0x2000, Y = 0x8000, LT = PadReader.LeftTrigger;

    /// <summary>One look at the four pad slots: these buttons held on the first, the others on the second.</summary>
    static uint[] Pads(uint first, uint second = 0) => [first, second, 0, 0];

    static PadMatcher PadMatcherFor(params (string Id, string Combo)[] combos)
    {
        var m = new PadMatcher();
        m.Set(combos.ToDictionary(c => c.Id, c => HotkeyParser.TryParsePad(c.Combo, out uint b) ? b : 0));
        return m;
    }

    [Test]
    public static void Pad_combos_round_trip_in_a_fixed_order()
    {
        Assert.True(HotkeyParser.TryParsePad("pad+rb+view", out uint b) && b == (View | RB), "any case and order");
        Assert.Equal("Pad+View+RB", HotkeyParser.FormatPad(b), "written in one order");
        Assert.True(HotkeyParser.TryParsePad("Pad + A + LT", out uint t) && t == (A | LT), "spaces and a trigger");
        Assert.Equal("Pad+LT+A", HotkeyParser.FormatPad(t), "the trigger before the face button");
        Assert.Equal("", HotkeyParser.FormatPad(0), "no buttons: no combo");
        foreach (string s in new[] { "", "Pad", "Pad+", "Pad+Q", "View+RB", "Pad+View+Guide", "Alt+F8" })
            Assert.True(!HotkeyParser.TryParsePad(s, out _), $"'{s}' is no pad combo");
    }

    /// <summary>A pad combo is never a keyboard key: Windows' hotkeys and the key looks leave it alone.</summary>
    [Test]
    public static void A_pad_combo_is_not_a_keyboard_hotkey()
    {
        foreach (string s in new[] { "Pad+View+RB", "Pad+A", "pad+x", "Pad+Menu", "Pad+Up" })
            Assert.True(!HotkeyParser.TryParse(s, out _), s);
    }

    [Test]
    public static void A_pad_combo_fires_once_when_its_last_button_goes_down()
    {
        var m = PadMatcherFor(("save", "Pad+View+RB"));
        Assert.True(m.Look(Pads(View)).Count == 0, "View alone (the game's map)");
        Assert.True(m.Look(Pads(View | RB)).SequenceEqual(["save"]), "RB with View held: save");
        Assert.True(m.Look(Pads(View | RB)).Count == 0, "still held: once");
        Assert.True(m.Look(Pads(View)).Count == 0, "RB let go");
        Assert.True(m.Look(Pads(View | RB)).SequenceEqual(["save"]), "pressed again: again");
        Assert.True(m.Look(Pads(0)).Count == 0 && m.Look(Pads(View | RB)).SequenceEqual(["save"]), "both at once between two looks");
    }

    /// <summary>A game holds buttons and triggers all the time (aiming, running): a combo still fires, on any one pad.</summary>
    [Test]
    public static void Other_held_buttons_do_not_stop_a_pad_combo()
    {
        var m = PadMatcherFor(("save", "Pad+View+RB"), ("shot", "Pad+View+Y"));
        m.Look(Pads(LT | A));
        Assert.True(m.Look(Pads(LT | A | View | RB)).SequenceEqual(["save"]), "while aiming and jumping");
        Assert.True(m.Look(Pads(0, View | Y)).SequenceEqual(["shot"]), "on the second pad");
        Assert.True(PadMatcherFor(("save", "Pad+View+RB")).Look(Pads(View, RB)).Count == 0, "half on each pad: no combo");
    }

    [Test]
    public static void Buttons_held_as_watching_starts_do_not_fire()
    {
        var m = PadMatcherFor(("save", "Pad+View+RB"));
        m.Prime(Pads(View | RB));
        Assert.True(m.Look(Pads(View | RB)).Count == 0, "still held from the box");
        Assert.True(m.Look(Pads(View)).Count == 0 && m.Look(Pads(View | RB)).SequenceEqual(["save"]), "let go and pressed: saves");

        // The watcher primes the pads as it primes the keys (a combo just pressed into a hotkey box).
        uint held = View | RB;
        var fired = new List<string>();
        using var w = new HotkeyWatcher(action => action(), _ => 0, start: false, new PadReader(slot => slot == 0 ? held : null));
        w.Pressed += (id, byWindows) => fired.Add(id + (byWindows ? " (Windows)" : ""));
        w.Set(new Dictionary<string, App.Hotkey>(), new Dictionary<string, uint> { ["save"] = View | RB });
        w.LookOnce();
        Assert.True(fired.Count == 0, "held as watching starts: no save");
        held = View;
        w.LookOnce();
        held = View | RB;
        w.LookOnce();
        Assert.True(fired.SequenceEqual(["save"]), "pressed anew: save, heard by the looks");
    }

    /// <summary>No pad hotkey, no pad read (Kairos stays light), and none while a key is typed into a hotkey box.</summary>
    [Test]
    public static void Pads_are_never_read_without_a_pad_hotkey()
    {
        int reads = 0;
        var pads = new PadReader(_ => { reads++; return null; });
        using var w = new HotkeyWatcher(action => action(), _ => 0, start: false, pads);
        w.Set(new Dictionary<string, App.Hotkey> { ["save"] = Hk("Alt+F8") });
        for (int i = 0; i < 5; i++)
            w.LookOnce();
        Assert.Equal(0, reads, "keyboard keys only: the pads are never asked");
        w.Set(new Dictionary<string, App.Hotkey>(), new Dictionary<string, uint>());
        Assert.True(!w.LookOnce() && reads == 0, "nothing at all: no look");
        w.Set(new Dictionary<string, App.Hotkey>(), new Dictionary<string, uint> { ["save"] = View | RB });
        Assert.True(w.LookOnce() && reads > 0, "a pad combo set: the pads are looked at");
        int before = reads;
        w.Suspend();
        Assert.True(!w.LookOnce() && reads == before, "typing into a hotkey box: no read");
    }

    [Test]
    public static void A_missing_pad_is_looked_for_only_every_two_seconds()
    {
        var asked = new int[PadReader.Slots];
        bool plugged = true;
        var reader = new PadReader(slot => { asked[slot]++; return slot == 0 && plugged ? A : null; });
        Assert.Equal(A, reader.Look(1000)[0], "the first look finds the pad");
        Assert.Equal("1,1,1,1", string.Join(",", asked), "every slot asked once");
        for (int t = 1025; t < 3000; t += 25)
            reader.Look(t);
        Assert.Equal(1, asked[1], "an empty slot: not asked again within two seconds");
        Assert.True(asked[0] > 70, "the pad found: read every look");
        reader.Look(3000);
        Assert.Equal(2, asked[1], "two seconds on: every slot looked for again");
        plugged = false;
        reader.Look(3025);
        int gone = asked[0];
        reader.Look(3050);
        Assert.True(asked[0] == gone && reader.Look(3075)[0] == 0, "unplugged: no longer read until the next look for pads");
    }

    [Test]
    public static void The_box_records_the_buttons_held_together()
    {
        var capture = new PadCapture(Pads(LT));
        Assert.Equal(0u, capture.Look(Pads(LT)), "the trigger held as the box got focus: nothing yet");
        Assert.Equal(0u, capture.Look(Pads(LT | View)), "View down");
        Assert.Equal(0u, capture.Look(Pads(LT | View | RB)), "RB down");
        Assert.Equal(0u, capture.Look(Pads(LT | RB)), "View let go first");
        Assert.Equal(View | RB, capture.Look(Pads(LT)), "all let go: the two held together, without the trigger held from before");

        var most = new PadCapture(Pads(0));
        most.Look(Pads(A));
        most.Look(Pads(A | B));
        most.Look(Pads(B));
        Assert.Equal(A | B, most.Look(Pads(0)), "the most buttons held at once");
        var second = new PadCapture(Pads(0));
        second.Look(Pads(0, Y));
        Assert.Equal(Y, second.Look(Pads(0, 0)), "a single button, on the second pad");
    }

    /// <summary>The pad box's lines: a combo another action has, and a single button (games use every button).</summary>
    [Test]
    public static void A_shared_pad_combo_or_a_single_button_is_said() => LanguageTests.WithLanguage("en", () =>
    {
        var s = new Kairos.Settings.AppSettings();
        s.Hotkeys.Save = "Pad+View+RB";
        s.Hotkeys.Screenshot = "Pad+RB+View";
        s.Hotkeys.ToggleBuffer = "Pad+Y";
        var vm = Window(s);
        Assert.Equal("", vm.HkSaveWarning, "Save keeps its combo");
        Assert.Equal("Already used for “Save clip”", vm.HkScreenshotWarning, "the same buttons written another way");
        Assert.Equal("Games use this button: press it with another one", vm.HkToggleWarning, "one button");
        vm.HkScreenshot = "Pad+View+LB";
        Assert.Equal("", vm.HkScreenshotWarning, "another combo: fine");
    });

    // ------------------------------------------------------------------ save lengths

    [Test]
    public static void Save_lengths_are_none_until_added_and_three_at_most()
    {
        var keys = new Kairos.Settings.HotkeySettings();
        Assert.Equal(0, keys.Lengths.Count, "none on a new install");
        Assert.True(!keys.ByAction().Any(k => k.Id.StartsWith("length")), "nothing watched for them");
        var s = Kairos.Settings.SettingsStore.Deserialize("""
            { "hotkeys": { "lengths": [ { "seconds": 5, "key": "Alt+F1" }, { "seconds": 120 }, { "seconds": 9999, "key": null }, { "seconds": 60 } ] } }
            """);
        s.Normalize();
        Assert.Equal("15,120,1200", string.Join(",", s.Hotkeys.Lengths.Select(l => l.Seconds)), "three kept, each inside 15 s to 20 min");
        Assert.Equal("length1=Alt+F1,length2=,length3=", string.Join(",", s.Hotkeys.ByAction().Where(k => k.Id.StartsWith("length")).Select(k => $"{k.Id}={k.Key}")),
            "each on its own action, after the others; a missing key is none");
        Assert.Equal(120, s.Hotkeys.LengthFor("length2")?.Seconds ?? 0, "the engine finds the length by its action");
        Assert.True(s.Hotkeys.LengthFor("length4") == null && s.Hotkeys.LengthFor("save") == null, "no such length");
        var before = new Kairos.Settings.AppSettings();
        before.Normalize();
        Assert.True(LogLines.Changes(before, s, _ => "local")?.Contains("key.length1 none→Alt+F1") == true, "a length added is logged, not a crash");
    }

    [Test]
    public static void A_save_length_row_is_added_set_and_removed() => LanguageTests.WithLanguage("en", () =>
    {
        var vm = Window(new Kairos.Settings.AppSettings());
        Assert.Equal(0, vm.SaveLengths.Count, "no rows at first");
        vm.AddLengthCommand.Execute(null);
        vm.AddLengthCommand.Execute(null);
        Assert.Equal(2, vm.SaveLengths.Count, "two rows");
        var first = vm.SaveLengths[0];
        Assert.Equal(60, first.Seconds, "a minute, with no key");
        Assert.Equal("", first.Key, "no default key");
        first.Seconds = 120;
        first.Key = "Alt+F8";
        Assert.True(ReferenceEquals(first, vm.SaveLengths[0]), "the row stays while the count does: its key box keeps the focus");
        Assert.Equal("Already used for “Save clip”", first.Warning, "Save has that key");
        vm.SaveLengths[1].Key = "Alt+F8";
        Assert.Equal("Already used for “Save clip”", vm.SaveLengths[1].Warning, "the first action with it is named");
        first.Key = "Ctrl+F2";
        vm.SaveLengths[1].Key = "Ctrl+F2";
        Assert.Equal("Already used for “Save the last 2:00”", vm.SaveLengths[1].Warning, "an earlier length is named by its length");
        vm.AddLengthCommand.Execute(null);
        Assert.True(!vm.CanAddLength && !vm.AddLengthCommand.CanExecute(null), "three: no more");
        vm.SaveLengths[0].RemoveCommand.Execute(null);
        Assert.Equal("60,60", string.Join(",", vm.SaveLengths.Select(r => r.Seconds)), "the first one gone, the others move up");
    });

    /// <summary>Keys on buttons show one way: a key cap per key, left to right in every language (VIS-19).</summary>
    [Test]
    public static void A_hotkey_shows_one_cap_per_key() => TestKit.OnSta(() =>
    {
        static string[] Caps(Kairos.Ui.KeyCaps caps) => caps.Children.OfType<System.Windows.Controls.Border>()
            .Select(b => ((System.Windows.Controls.TextBlock)b.Child).Text).ToArray();
        var caps = new Kairos.Ui.KeyCaps { Keys = "Ctrl+Alt+F8" };
        Assert.Equal("Ctrl|Alt|F8", string.Join("|", Caps(caps)), "three caps in order");
        Assert.Equal(System.Windows.FlowDirection.LeftToRight, caps.FlowDirection, "left to right, as typed");
        Assert.Equal(System.Windows.Visibility.Visible, caps.Visibility, "shown");
        caps.Keys = "Mouse4";
        Assert.Equal("Mouse4", string.Join("|", Caps(caps)), "one cap");
        caps.Keys = "";
        Assert.Equal(System.Windows.Visibility.Collapsed, caps.Visibility, "no key: nothing shows");
    });
}
