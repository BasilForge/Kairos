namespace Kairos.Settings;

/// <summary>
/// The few colours a theme is made of (RGB). <see cref="ThemePalette.From"/> derives every Theme.xaml key from them;
/// <see cref="Overrides"/> (ARGB) pins a key to an exact value instead.
/// </summary>
public sealed record ThemeSeed(string Id, uint Base, uint Surface, uint SurfaceHover, uint Stroke, uint Text, uint Subtext,
    uint Accent, uint Success, uint Warning, uint Danger)
{
    /// <summary>Missing means 8% of the way from Base to black.</summary>
    public uint? Mantle { get; init; }
    /// <summary>Missing means 16% of the way from Base to black.</summary>
    public uint? Crust { get; init; }
    public uint? BgEnd { get; init; }
    public IReadOnlyDictionary<string, uint> Overrides { get; init; } = new Dictionary<string, uint>();
}

/// <summary>Every colour key of Theme.xaml (ARGB) for one theme.</summary>
public sealed partial class ThemePalette
{
    readonly Dictionary<string, uint> _colours;

    ThemePalette(string id, Dictionary<string, uint> colours, uint? bgEnd)
    {
        Id = id;
        _colours = colours;
        BgEnd = bgEnd;
    }

    public string Id { get; }
    public uint? BgEnd { get; }
    /// <summary>A light Discord palette (dark text on veils of white).</summary>
    public bool IsLight { get; private set; }
    /// <summary>How far down the window the first colour holds before the gradient starts (0 to 1).</summary>
    public double BgHold { get; private set; }
    public IReadOnlyCollection<string> Keys => _colours.Keys;
    public uint this[string key] => _colours[key];

    public static ThemePalette From(ThemeSeed s)
    {
        static uint Mix(uint a, uint b, double amount) => ThemeColors.Mix(a, b, amount);
        uint mantle = s.Mantle ?? Mix(s.Base, 0, 0.08), crust = s.Crust ?? Mix(s.Base, 0, 0.16);
        uint fieldFill = Mix(s.Base, crust, 0.5);
        uint controlStroke = Mix(s.Stroke, s.Text, 0.35), strokeStrong = Mix(s.Stroke, s.Text, 0.12);
        uint onAccent = ThemeColors.Contrast(s.Accent, crust) >= ThemeColors.Contrast(s.Accent, s.Text) ? crust : s.Text;
        uint pointerOver = Mix(fieldFill, s.Surface, 0.5);
        uint Soft(uint x) => Mix(s.Base, x, 0.15);

        var c = new Dictionary<string, uint>
        {
            ["Bg"] = s.Base, ["NavBg"] = mantle, ["Surface"] = s.Surface, ["CardHover"] = s.SurfaceHover, ["FlyoutRaised"] = s.SurfaceHover,
            ["Stroke"] = s.Stroke, ["StrokeStrong"] = strokeStrong, ["ControlStroke"] = controlStroke,
            ["TextPrimary"] = s.Text, ["TextSecondary"] = s.Subtext, ["Idle"] = Mix(s.Subtext, s.Base, 0.15),
            // The video area never follows the theme: a clip's colours are judged on Kairos's near black.
            ["FieldFill"] = fieldFill, ["Hero"] = crust, ["Player"] = 0x171211,
            ["FloatingBar"] = crust | 0xE8000000u,
            ["Accent"] = s.Accent, ["AccentHover"] = Mix(s.Accent, 0xFFFFFF, 0.15), ["AccentSoft"] = Mix(s.Base, s.Accent, 0.13),
            ["AccentPressed"] = Mix(s.Accent, s.Base, 0.12), ["AccentChosen"] = Mix(s.Surface, s.Accent, 0.18),
            ["OnAccent"] = onAccent,
            ["Success"] = s.Success, ["SuccessSoft"] = Soft(s.Success),
            ["Warning"] = s.Warning, ["WarningSoft"] = Soft(s.Warning),
            ["Danger"] = s.Danger, ["DangerSoft"] = Soft(s.Danger),
            ["HoverFill"] = 0x14FFFFFF, ["PressFill"] = 0x0FFFFFFF,
            // White tints a dark page needs (a choice card at rest and held, a ghost button and an icon button hovered), the
            // keyboard focus ring, and the icon on a StrokeStrong disc: a light theme turns them to black.
            ["ChoiceFill"] = 0x0DFFFFFF, ["ChoicePress"] = 0x0AFFFFFF, ["GhostHover"] = 0x26FFFFFF, ["IconHover"] = 0x1FFFFFFF,
            ["FocusRing"] = 0xFFFFFFFF, ["OnStrokeStrong"] = 0xFFFFFFFF, ["NumberFill"] = crust,
            ["AccentText"] = s.Accent, ["OnVideoText"] = 0xF5ECEA, ["OnVideoAccent"] = s.Accent, ["EditorFrame"] = s.Base,
            ["Panel"] = crust, ["PanelSolid"] = crust, ["TimelineCard"] = s.Base, ["BoxFill"] = s.Base,
            // Fluent's own keys, by role.
            ["ComboBoxBorderBrushPointerOver"] = controlStroke, ["TextControlBorderBrushPointerOver"] = controlStroke,
            ["ComboBoxBackgroundPointerOver"] = pointerOver, ["TextControlBackgroundPointerOver"] = pointerOver,
            ["ComboBoxBackgroundFocused"] = fieldFill, ["TextControlBackgroundFocused"] = fieldFill,
            ["ComboBoxBorderBrushFocused"] = strokeStrong,
            ["ComboBoxBackgroundDisabled"] = fieldFill, ["TextControlBackgroundDisabled"] = fieldFill,
            ["ComboBoxBorderBrushDisabled"] = s.Stroke, ["TextControlBorderBrushDisabled"] = s.Stroke,
            ["ComboBoxDropDownBackground"] = s.Surface, ["ContextMenuBackground"] = s.Surface,
            ["FlyoutBackground"] = s.Surface, ["ToolTipBackground"] = s.Surface,
            ["ComboBoxDropDownBorderBrush"] = s.Stroke, ["ContextMenuBorderBrush"] = s.Stroke,
            ["FlyoutBorderBrush"] = s.Stroke, ["ToolTipBorderBrush"] = s.Stroke,
            ["ComboBoxItemBackgroundSelected"] = s.SurfaceHover,
        };
        foreach (var key in c.Keys.ToList())
            if ((c[key] >> 24) == 0) c[key] |= 0xFF000000u;
        // Veils and fades keep their own alpha (HeroClear is see-through), so they are added after the opaque fix.
        foreach (var (key, alpha, rgb) in new (string, uint, uint)[]
        {
            ("Scrim", 0xB0, crust), ("ScrimSaving", 0xC0, crust), ("ScrimShare", 0xC8, crust), ("ScrimDeep", 0xD8, crust),
            ("HeroFade", 0x99, crust), ("HeroClear", 0x00, crust),
            ("Strip", 0xFF, crust), ("StripShade", 0xC0, crust), ("TileFill", 0xFF, crust), ("RingDisc", 0xEE, crust), ("SeekTip", 0xD0, crust),
        })
            c[key] = alpha << 24 | (rgb & 0xFFFFFF);
        c["TimelineChosen"] = 0xFF000000u | Mix(s.Stroke, s.Subtext, 0.1);
        foreach (var (key, argb) in s.Overrides) c[key] = argb;
        return new ThemePalette(s.Id, c, s.BgEnd);
    }

    /// <summary>Today's look (beta 75): every key pinned to the value Theme.xaml has had.</summary>
    public static readonly ThemeSeed KairosSeed = new("kairos",
        Base: 0x2E2726, Surface: 0x3A3130, SurfaceHover: 0x443A39, Stroke: 0x4E4241, Text: 0xF5ECEA, Subtext: 0xBBAAA7,
        Accent: 0xF48BA4, Success: 0x2ED47A, Warning: 0xFFB020, Danger: 0xFF7A7A)
    {
        Mantle = 0x282120,
        Crust = 0x221C1B,
        Overrides = new Dictionary<string, uint>
        {
            ["Bg"] = 0xFF2E2726, ["NavBg"] = 0xFF282120, ["Surface"] = 0xFF3A3130, ["CardHover"] = 0xFF443A39,
            ["HoverFill"] = 0x14FFFFFF, ["PressFill"] = 0x0FFFFFFF,
            ["Stroke"] = 0xFF4E4241, ["StrokeStrong"] = 0xFF625453, ["ControlStroke"] = 0xFF8A7875,
            ["TextPrimary"] = 0xFFF5ECEA, ["TextSecondary"] = 0xFFBBAAA7,
            ["Accent"] = 0xFFF48BA4, ["AccentHover"] = 0xFFF69CB2, ["AccentSoft"] = 0xFF483436, ["OnAccent"] = 0xFF221C1B,
            ["AccentPressed"] = 0xFFDC7F95, ["AccentChosen"] = 0xFF5B4145,
            ["Success"] = 0xFF2ED47A, ["SuccessSoft"] = 0xFF2F3A2E, ["Warning"] = 0xFFFFB020, ["WarningSoft"] = 0xFF41352A,
            ["Danger"] = 0xFFFF7A7A, ["DangerSoft"] = 0xFF4A2B2B, ["FieldFill"] = 0xFF2A2322,
            ["Hero"] = 0xFF221C1B, ["FloatingBar"] = 0xE8221C1B, ["Player"] = 0xFF171211, ["Idle"] = 0xFFAD9C99,
            ["Scrim"] = 0xB01A1514, ["ScrimSaving"] = 0xC01A1514, ["ScrimShare"] = 0xC81A1514, ["ScrimDeep"] = 0xD81A1514,
            ["HeroFade"] = 0x99221C1B, ["HeroClear"] = 0x00221C1B,
            ["Strip"] = 0xFF231D1C, ["StripShade"] = 0xC0201A19, ["TileFill"] = 0xFF201A19, ["RingDisc"] = 0xEE231D1C,
            ["SeekTip"] = 0xD0221C1B, ["TimelineChosen"] = 0xFF564A52,
            ["AccentText"] = 0xFFF48BA4, ["OnVideoText"] = 0xFFF5ECEA, ["OnVideoAccent"] = 0xFFF48BA4, ["EditorFrame"] = 0xFF2E2726, // the pages' colour, as every other theme's (the player's black read as another theme: owner, 2026-11-28)
            ["Panel"] = 0xFF221C1B, ["PanelSolid"] = 0xFF221C1B, ["TimelineCard"] = 0xFF2E2726, ["BoxFill"] = 0xFF2E2726,
            ["ComboBoxBorderBrushPointerOver"] = 0xFF8A7875, ["TextControlBorderBrushPointerOver"] = 0xFF8A7875,
            ["ComboBoxBackgroundPointerOver"] = 0xFF302827, ["ComboBoxBackgroundFocused"] = 0xFF2A2322,
            ["ComboBoxBorderBrushFocused"] = 0xFF625453, ["TextControlBackgroundPointerOver"] = 0xFF302827,
            ["TextControlBackgroundFocused"] = 0xFF2A2322,
            ["ComboBoxBackgroundDisabled"] = 0xFF3A3130, ["ComboBoxBorderBrushDisabled"] = 0xFF4E4241,
            ["TextControlBackgroundDisabled"] = 0xFF3A3130, ["TextControlBorderBrushDisabled"] = 0xFF4E4241,
            ["ComboBoxDropDownBackground"] = 0xFF3A3130, ["ComboBoxDropDownBorderBrush"] = 0xFF4E4241,
            ["ComboBoxItemBackgroundSelected"] = 0xFF4A3F3E, ["ContextMenuBackground"] = 0xFF3A3130,
            ["ContextMenuBorderBrush"] = 0xFF4E4241, ["FlyoutBackground"] = 0xFF3A3130, ["FlyoutBorderBrush"] = 0xFF4E4241,
            ["ToolTipBackground"] = 0xFF3A3130, ["ToolTipBorderBrush"] = 0xFF4E4241,
        },
    };
}
