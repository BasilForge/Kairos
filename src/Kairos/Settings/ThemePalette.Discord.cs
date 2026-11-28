namespace Kairos.Settings;

public sealed partial class ThemePalette
{
    /// <summary>The keys the video area keeps from Kairos whatever the picks: a clip's colours are judged on its near black.</summary>
    static readonly string[] VideoKeys =
    [
        "Player", "Hero", "HeroFade", "HeroClear", "Scrim", "ScrimSaving", "ScrimShare", "ScrimDeep",
        "Strip", "StripShade", "TileFill", "RingDisc", "SeekTip", "FloatingBar",
    ];

    /// <summary>
    /// A palette from one or two picked colours by Discord's profile-theme rules (<see cref="DiscordTheme"/>): the picks under a
    /// 60% overlay are the window, cards are veils over it, the button and the menus follow Discord's own maths.
    /// </summary>
    public static ThemePalette Discord(uint first, uint? second)
    {
        bool dark = DiscordTheme.IsDark(first);
        uint bg = DiscordTheme.Overlaid(first, dark);
        uint? bgEnd = second is uint s2 ? DiscordTheme.Overlaid(s2, dark) : null;
        uint button = DiscordTheme.Button(first);
        var (hover, pressed) = DiscordTheme.ButtonStates(button, dark);
        uint modal = DiscordTheme.ModalBackground(first, second ?? first, dark);

        uint surface = dark ? 0x2997979Fu : 0x3DFFFFFFu, cardHover = dark ? 0x3397979Fu : 0x5CFFFFFFu;
        uint stroke = dark ? 0x14FFFFFFu : 0x14000000u, text = dark ? 0xF5FFFFFFu : 0xF5000000u;
        uint ink = text & 0xFFFFFF;
        uint field = dark ? 0x4D000000u : 0x4DFFFFFFu, fieldOver = dark ? 0x40000000u : 0x40FFFFFFu;
        var ends = bgEnd is uint e ? new[] { bg, e } : new[] { bg };
        uint[] surfaces = ends.Select(x => Over(surface, x)).ToArray();

        // The faintest alpha of the text colour that is 3:1 on the card over both ends.
        uint alpha = 1;
        while (alpha < 255 && surfaces.Any(c => ThemeColors.Contrast(Over(alpha << 24 | ink, c), c) < 3.0)) alpha++;
        uint controlStroke = alpha << 24 | ink;
        uint strokeStrong = (uint)Math.Round(((stroke >> 24) + alpha) / 2.0) << 24 | ink;

        // Lightness moved 0.01 at a time (away from the background when `up` is the way away) until every card reads.
        uint Walk(uint colour, double sign, Func<uint, bool> reads)
        {
            var (l, c, h) = Oklch.FromRgb(colour);
            uint now = colour;
            for (double x = l; !reads(now) && x >= 0 && x <= 1; x += sign * 0.01)
                now = Oklch.ToRgb(Math.Clamp(x, 0, 1), c, h);
            return now;
        }
        bool ReadsOnCards(uint c) => surfaces.All(s => ThemeColors.Contrast(c, s) >= 4.5);
        double away = dark ? 1 : -1;
        uint accentText = Walk(button, away, ReadsOnCards);
        uint onVideoAccent = Walk(button, 1, c => ThemeColors.Contrast(c, 0x171211) >= 4.5);
        uint Status(uint kairos) => dark ? kairos : Walk(kairos, -1, ReadsOnCards);
        uint success = Status(KairosSeed.Success), warning = Status(KairosSeed.Warning), danger = Status(KairosSeed.Danger);

        var o = new Dictionary<string, uint>();
        foreach (string key in VideoKeys) o[key] = KairosSeed.Overrides[key];
        foreach (var (key, argb) in new (string, uint)[]
        {
            ("Surface", surface), ("NavBg", surface), ("CardHover", cardHover),
            // Kairos's darker panels (the editor's cards, a floating bar) are its cards here: a veil on the page, solid over others.
            ("Panel", surface), ("PanelSolid", modal | 0xFF000000u),
            // Simple's timeline card on the editor's frame: one solid colour (Bg would squeeze two into it), a card's veil laid on
            // the frame, or on a light frame (where a white veil is lost) a hover's shade.
            ("TimelineCard", Over(dark ? surface : 0x14000000u, bg) | 0xFF000000u),
            // A box in the page's colour (a game row, a key cap, a tile at rest, a progress track): a veil, as Discord's section
            // boxes are, so a two-colour Bg never squeezes into it and it stays a step off whatever it sits on (any one solid
            // colour met the card somewhere down the gradient). A hover's shade on light, raised in white on dark.
            ("BoxFill", dark ? 0x14FFFFFFu : 0x14000000u),
            ("HoverFill", dark ? 0x0AFFFFFFu : 0x14000000u), ("PressFill", dark ? 0x0FFFFFFFu : 0x1F000000u),
            ("ChoiceFill", dark ? 0x0DFFFFFFu : 0x0D000000u), ("ChoicePress", dark ? 0x0AFFFFFFu : 0x0A000000u),
            ("GhostHover", dark ? 0x26FFFFFFu : 0x26000000u), ("IconHover", dark ? 0x1FFFFFFFu : 0x1F000000u),
            ("FocusRing", dark ? 0xFFFFFFFFu : 0xFF000000u), ("OnStrokeStrong", text),
            ("Stroke", stroke), ("StrokeStrong", strokeStrong), ("ControlStroke", controlStroke),
            ("TextPrimary", text), ("TextSecondary", dark ? 0xC2FFFFFFu : 0xC2000000u),
            ("FieldFill", field), ("NumberFill", field),
            ("Bg", bg | 0xFF000000u), ("EditorFrame", bg | 0xFF000000u),
            ("FlyoutBackground", modal | 0xFF000000u), ("ContextMenuBackground", modal | 0xFF000000u),
            ("ToolTipBackground", modal | 0xFF000000u), ("ComboBoxDropDownBackground", modal | 0xFF000000u),
            ("FlyoutRaised", modal | 0xFF000000u),
            ("Accent", button | 0xFF000000u), ("AccentHover", hover | 0xFF000000u), ("AccentPressed", pressed | 0xFF000000u),
            ("OnAccent", 0xFFFFFFFF), ("AccentText", accentText | 0xFF000000u),
            ("OnVideoText", 0xFFF5ECEA), ("OnVideoAccent", onVideoAccent | 0xFF000000u),
            // Fluent fields follow Discord's FieldFill, not the top colour: at rest, focused and disabled alike; mouse-over sits a
            // step toward the cards (the same ink at alpha 0x40, between FieldFill's 0x4D and nothing); a chosen row is CardHover.
            ("TextControlBackgroundFocused", field), ("ComboBoxBackgroundFocused", field),
            ("TextControlBackgroundDisabled", field), ("ComboBoxBackgroundDisabled", field),
            ("TextControlBackgroundPointerOver", fieldOver), ("ComboBoxBackgroundPointerOver", fieldOver),
            ("ComboBoxItemBackgroundSelected", cardHover),
            ("ComboBoxBorderBrushPointerOver", controlStroke), ("TextControlBorderBrushPointerOver", controlStroke),
            ("ComboBoxBorderBrushFocused", strokeStrong),
            ("ComboBoxBorderBrushDisabled", stroke), ("TextControlBorderBrushDisabled", stroke),
            ("ComboBoxDropDownBorderBrush", stroke), ("ContextMenuBorderBrush", stroke),
            ("FlyoutBorderBrush", stroke), ("ToolTipBorderBrush", stroke),
        })
            o[key] = argb;
        // Light: a chosen fill (a chip, a tab, a row) moved toward the button until it stands out (1.2) from a resting box on a
        // panel on the frame; From's 13% left a chosen chip a hair from BoxFill's shade on white.
        if (!dark)
        {
            uint resting = Over(o["BoxFill"], Over(surface, bg));
            double soft = 0.13;
            while (soft < 1 && ThemeColors.Contrast(ThemeColors.Mix(bg, button, soft), resting) < 1.2) soft += 0.01;
            o["AccentSoft"] = ThemeColors.Mix(bg, button, soft) | 0xFF000000u;
        }

        // The opaque stand-ins From derives the rest from (soft tints, the chosen shade, the selected row).
        uint lead = ends[0];
        var seed = KairosSeed with
        {
            Id = "custom", Base = bg, Surface = Over(surface, lead), SurfaceHover = Over(cardHover, lead), Stroke = Over(stroke, lead),
            Text = ink, Subtext = Over(dark ? 0xC2FFFFFFu : 0xC2000000u, lead), Accent = button,
            Success = success, Warning = warning, Danger = danger,
            Mantle = null, Crust = null, BgEnd = bgEnd, Overrides = o,
        };
        var p = From(seed);
        p.IsLight = !dark;
        p.BgHold = DiscordHold;
        return p;
    }

    /// <summary>Discord holds the first colour through the top fifth before the gradient starts.</summary>
    public const double DiscordHold = 0.2;

    static uint Over(uint argb, uint bg) => ThemeColors.Mix(bg, argb & 0xFFFFFF, (argb >> 24) / 255.0);
}
