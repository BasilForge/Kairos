using System.Windows;
using System.Windows.Media;
using Kairos.Settings;
using Kairos.Ui;

namespace Kairos.Tests;

public static class DiscordPaletteTests
{
    static void Close(uint expected, uint actual, string what)
    {
        for (int shift = 16; shift >= 0; shift -= 8)
        {
            int e = (int)(expected >> shift & 0xFF), a = (int)(actual >> shift & 0xFF);
            Assert.True(Math.Abs(e - a) <= 1, $"{what}: expected #{expected & 0xFFFFFF:X6} but was #{actual & 0xFFFFFF:X6}");
        }
    }

    static uint Over(uint argb, uint bg) => ThemeColors.Mix(bg, argb & 0xFFFFFF, (argb >> 24) / 255.0);

    static IEnumerable<uint> Ends(ThemePalette p) => p.BgEnd is uint e ? [p["Bg"] & 0xFFFFFF, e & 0xFFFFFF] : [p["Bg"] & 0xFFFFFF];

    static readonly string[] VideoKeys =
    [
        "Player", "Hero", "HeroFade", "HeroClear", "Scrim", "ScrimSaving", "ScrimShare", "ScrimDeep",
        "Strip", "StripShade", "TileFill", "RingDisc", "SeekTip", "FloatingBar", "OnVideoText",
    ];

    static IEnumerable<(uint First, uint? Second)> Sweep()
    {
        uint[] grid = [0, 51, 102, 153, 204, 255];
        foreach (uint r in grid)
            foreach (uint g in grid)
                foreach (uint b in grid)
                    foreach (uint? second in new uint?[] { null, 0xFFFFFF, 0x000000, 0x3366FF })
                        yield return (r << 16 | g << 8 | b, second);
    }

    /// <summary>Beta 76's Theme.xaml brushes (commit 30a7969), frozen here: Kairos must never drift from them.</summary>
    static readonly Dictionary<string, uint> Beta76 = new()
    {
        ["Bg"] = 0xFF2E2726, ["NavBg"] = 0xFF282120, ["Surface"] = 0xFF3A3130, ["CardHover"] = 0xFF443A39, ["FlyoutRaised"] = 0xFF443A39,
        ["HoverFill"] = 0x14FFFFFF, ["PressFill"] = 0x0FFFFFFF, ["Stroke"] = 0xFF4E4241, ["StrokeStrong"] = 0xFF625453,
        ["ControlStroke"] = 0xFF8A7875, ["TextPrimary"] = 0xFFF5ECEA, ["TextSecondary"] = 0xFFBBAAA7, ["Accent"] = 0xFFF48BA4,
        ["AccentHover"] = 0xFFF69CB2, ["AccentSoft"] = 0xFF483436, ["OnAccent"] = 0xFF221C1B, ["AccentPressed"] = 0xFFDC7F95,
        ["AccentChosen"] = 0xFF5B4145, ["Success"] = 0xFF2ED47A, ["SuccessSoft"] = 0xFF2F3A2E, ["Warning"] = 0xFFFFB020,
        ["WarningSoft"] = 0xFF41352A, ["Danger"] = 0xFFFF7A7A, ["DangerSoft"] = 0xFF4A2B2B, ["FieldFill"] = 0xFF2A2322,
        ["Hero"] = 0xFF221C1B, ["FloatingBar"] = 0xE8221C1B, ["Player"] = 0xFF171211, ["Idle"] = 0xFFAD9C99,
        ["Scrim"] = 0xB01A1514, ["ScrimSaving"] = 0xC01A1514, ["ScrimShare"] = 0xC81A1514, ["ScrimDeep"] = 0xD81A1514,
        ["HeroFade"] = 0x99221C1B, ["HeroClear"] = 0x00221C1B, ["Strip"] = 0xFF231D1C,
        ["StripShade"] = 0xC0201A19, ["TileFill"] = 0xFF201A19, ["RingDisc"] = 0xEE231D1C, ["SeekTip"] = 0xD0221C1B,
        ["TimelineChosen"] = 0xFF564A52, ["ComboBoxBorderBrushPointerOver"] = 0xFF8A7875,
        ["TextControlBorderBrushPointerOver"] = 0xFF8A7875, ["ComboBoxBackgroundPointerOver"] = 0xFF302827,
        ["ComboBoxBackgroundFocused"] = 0xFF2A2322, ["ComboBoxBorderBrushFocused"] = 0xFF625453,
        ["TextControlBackgroundPointerOver"] = 0xFF302827, ["TextControlBackgroundFocused"] = 0xFF2A2322,
        ["ComboBoxBackgroundDisabled"] = 0xFF3A3130, ["ComboBoxBorderBrushDisabled"] = 0xFF4E4241,
        ["TextControlBackgroundDisabled"] = 0xFF3A3130, ["TextControlBorderBrushDisabled"] = 0xFF4E4241,
        ["ComboBoxDropDownBackground"] = 0xFF3A3130, ["ComboBoxDropDownBorderBrush"] = 0xFF4E4241,
        ["ComboBoxItemBackgroundSelected"] = 0xFF4A3F3E, ["ContextMenuBackground"] = 0xFF3A3130, ["ContextMenuBorderBrush"] = 0xFF4E4241,
        ["FlyoutBackground"] = 0xFF3A3130, ["FlyoutBorderBrush"] = 0xFF4E4241, ["ToolTipBackground"] = 0xFF3A3130,
        ["ToolTipBorderBrush"] = 0xFF4E4241,
    };

    [Test]
    public static void Fluent_fields_follow_the_field_fill_and_stay_see_through()
    {
        var kairos = ThemePalette.From(ThemePalette.KairosSeed);
        Assert.Equal(kairos["FieldFill"], kairos["TextControlBackgroundFocused"], "Kairos TextControl focused");
        Assert.Equal(kairos["FieldFill"], kairos["ComboBoxBackgroundFocused"], "Kairos ComboBox focused");
        var menus = new[] { "FlyoutBackground", "ContextMenuBackground", "ToolTipBackground", "ComboBoxDropDownBackground" };
        foreach (var p in new[] { ThemePalette.Discord(0x3366FF, 0xFF66AA), ThemePalette.Discord(0xFFFFFF, 0xFF69B4), kairos })
        {
            Assert.Equal(p["FieldFill"], p["TextControlBackgroundFocused"], p.Id + " TextControl focused");
            Assert.Equal(p["FieldFill"], p["ComboBoxBackgroundFocused"], p.Id + " ComboBox focused");
            if (p.Id == "kairos") continue;
            foreach (string key in p.Keys.Where(k => k.Contains("Background") && !menus.Contains(k)))
                Assert.True(p[key] >> 24 < 0xFF, $"{key} is opaque (#{p[key]:X8})");
            Assert.Equal(p["CardHover"], p["ComboBoxItemBackgroundSelected"], "the chosen row");
        }
    }

    [Test]
    public static void The_keys_Task_7_added_follow_a_pick_light_or_dark()
    {
        foreach (var (first, second, light) in new (uint, uint?, bool)[] { (0xFFFFFF, null, true), (0xFFFFFF, 0xFF69B4, true), (0x202225, null, false) })
        {
            var p = ThemePalette.Discord(first, second);
            string who = $"#{first:X6}" + (second is uint s ? $",#{s:X6}" : "");
            // White tints on a dark page, the same alphas in black on a light one.
            uint tint = light ? 0x000000u : 0xFFFFFFu;
            Assert.Equal(0x0D000000u | tint, p["ChoiceFill"], who + ": ChoiceFill");
            Assert.Equal(0x0A000000u | tint, p["ChoicePress"], who + ": ChoicePress");
            Assert.Equal(0x26000000u | tint, p["GhostHover"], who + ": GhostHover");
            Assert.Equal(0x1F000000u | tint, p["IconHover"], who + ": IconHover");
            Assert.Equal(0xFF000000u | tint, p["FocusRing"], who + ": FocusRing is the text's colour, solid");
            Assert.Equal(p["TextPrimary"], p["OnStrokeStrong"], who + ": OnStrokeStrong follows the text");
            Assert.Equal(p["FieldFill"], p["NumberFill"], who + ": NumberFill is a field's fill");
        }
    }

    [Test]
    public static void Kairos_keeps_every_key_of_beta_76()
    {
        var p = ThemePalette.From(ThemePalette.KairosSeed);
        foreach (var (key, argb) in Beta76)
            Assert.Equal(argb, p[key], key);
        Assert.Equal(Beta76.Count + 15, p.Keys.Count, "no key added or lost besides the seven new ones, Task 7's seven (ChoiceFill, ChoicePress, GhostHover, IconHover, FocusRing, OnStrokeStrong, NumberFill) and BoxFill");
        foreach (var (key, argb) in new (string, uint)[] { ("ChoiceFill", 0x0DFFFFFF), ("ChoicePress", 0x0AFFFFFF), ("GhostHover", 0x26FFFFFF),
                     ("IconHover", 0x1FFFFFFF), ("FocusRing", 0xFFFFFFFF), ("OnStrokeStrong", 0xFFFFFFFF), ("NumberFill", 0xFF221C1B) })
            Assert.Equal(argb, p[key], key + ": the literal it replaced");
        Assert.Equal(0xFF2E2726u, p["TimelineCard"], "TimelineCard: Simple's timeline card stays Bg's colour");
        Assert.Equal(0xFF2E2726u, p["BoxFill"], "BoxFill: a box in the page's colour stays Bg's colour");
        Assert.Equal(0xFF221C1Bu, p["Panel"], "Panel: Kairos's cards stay Hero's colour");
        Assert.Equal(0xFF221C1Bu, p["PanelSolid"], "PanelSolid");
        Assert.Equal(0xFFF48BA4u, p["AccentText"], "AccentText");
        Assert.Equal(0xFFF5ECEAu, p["OnVideoText"], "OnVideoText");
        Assert.Equal(0xFFF48BA4u, p["OnVideoAccent"], "OnVideoAccent");
        Assert.Equal(0xFF2E2726u, p["EditorFrame"], "EditorFrame: the pages' colour, as every other theme's");
        Assert.True(!p.IsLight, "Kairos is dark");
        Assert.Equal(0.0, p.BgHold, "BgHold");
    }

    [Test]
    public static void Simples_timeline_card_stands_out_from_the_editor_frame()
    {
        // A solid card on the frame: one colour (a gradient squeezed into the card showed an edge), and seen even on white.
        foreach (var (first, second) in new (uint, uint?)[] { (0xFFFFFF, null), (0xFFFFFF, 0xFF69B4), (0x202225, null), (0x3366FF, 0xFF66AA) })
        {
            var p = ThemePalette.Discord(first, second);
            uint card = p["TimelineCard"];
            Assert.True(card >> 24 == 0xFF, $"#{first:X6}: opaque");
            double c = ThemeColors.Contrast(card & 0xFFFFFF, p["EditorFrame"] & 0xFFFFFF);
            Assert.True(c >= 1.15, $"#{first:X6}: the card stands out from the frame ({c:F2})");
        }
    }

    [Test]
    public static void Boxes_in_the_page_colour_are_a_veil_a_step_off_their_card()
    {
        // A two-colour Bg squeezed its whole gradient into each small box; one solid colour met the card somewhere down the
        // window. A veil over the card stays a step off it at both ends of the gradient.
        foreach (var (first, second) in new (uint, uint)[] { (0xFFFFFF, 0x000000), (0xFFFFFF, 0xFF69B4), (0x3366FF, 0xFF66AA) })
        {
            var p = ThemePalette.Discord(first, second);
            string who = $"#{first:X6},#{second:X6}";
            Assert.Equal(p.IsLight ? 0x14000000u : 0x14FFFFFFu, p["BoxFill"], who + ": BoxFill is black .08 on light, white .08 on dark");
            foreach (uint end in Ends(p))
            {
                uint card = Over(p["Surface"], end);
                double c = ThemeColors.Contrast(Over(p["BoxFill"], card), card);
                Assert.True(c >= 1.15, $"{who}: the box stands out from its card over #{end:X6} ({c:F2})");
            }
            // A chosen library chip (AccentSoft) against a resting one (BoxFill on the library's panel on the editor's frame),
            // with its words (AccentText) readable on it.
            uint panel = Over(p["Panel"], p["EditorFrame"]), resting = Over(p["BoxFill"], panel), chosen = p["AccentSoft"] & 0xFFFFFF;
            double apart = ThemeColors.Contrast(chosen, resting);
            Assert.True(apart >= 1.2, $"{who}: a chosen chip stands out from a resting one ({apart:F2})");
            double words = ThemeColors.Contrast(p["AccentText"] & 0xFFFFFF, chosen);
            Assert.True(words >= 4.5, $"{who}: AccentText reads on a chosen chip ({words:F2})");
        }
    }

    [Test]
    public static void White_and_pink_make_a_light_palette()
    {
        var p = ThemePalette.Discord(0xFFFFFF, 0xFF69B4);
        Assert.True(p.IsLight, "IsLight");
        Close(0xFFFFFF, p["Bg"], "Bg");
        Close(0xFFC3E1, p.BgEnd!.Value, "BgEnd");
        Assert.Equal(0xF5000000u, p["TextPrimary"], "TextPrimary");
        Assert.Equal(0x3DFFFFFFu, p["Surface"], "Surface");
        Close(0x424242, p["Accent"], "Accent");
        Close(0x555555, p["AccentHover"], "AccentHover");
        Close(0x686868, p["AccentPressed"], "AccentPressed");
        Assert.Equal(0xFFFFFFFFu, p["OnAccent"], "OnAccent");
        Close(0xFFB8D9, p["FlyoutBackground"], "FlyoutBackground");
        Assert.Equal(0.2, p.BgHold, "BgHold");
    }

    [Test]
    public static void Dark_grey_alone_is_flat_and_dark()
    {
        var p = ThemePalette.Discord(0x202225, null);
        Assert.True(!p.IsLight, "IsLight");
        Close(0x0D0E0F, p["Bg"], "Bg");
        Assert.True(p.BgEnd is null, "BgEnd");
        Assert.Equal(0xF5FFFFFFu, p["TextPrimary"], "TextPrimary");
        Assert.Equal(0x2997979Fu, p["Surface"], "Surface");
        Close(0x47494D, p["Accent"], "Accent");
        Close(0x404245, p["AccentHover"], "AccentHover");
        Close(0x393A3E, p["AccentPressed"], "AccentPressed");
        Close(0x18191B, p["FlyoutBackground"], "FlyoutBackground");
    }

    [Test]
    public static void Blue_and_pink_are_dark()
    {
        var p = ThemePalette.Discord(0x3366FF, 0xFF66AA);
        Assert.True(!p.IsLight, "IsLight");
        Close(0x142966, p["Bg"], "Bg");
        Close(0x662944, p.BgEnd!.Value, "BgEnd");
        Close(0x003DCB, p["Accent"], "Accent");
        Close(0x210B28, p["FlyoutBackground"], "FlyoutBackground");
    }

    [Test]
    public static void Pink_alone_is_light()
    {
        var p = ThemePalette.Discord(0xFFC0CB, null);
        Assert.True(p.IsLight, "IsLight");
        Close(0xFFE6EA, p["Bg"], "Bg");
        Close(0x693641, p["Accent"], "Accent");
    }

    [Test]
    public static void Video_keys_never_follow_the_picks()
    {
        var kairos = ThemePalette.From(ThemePalette.KairosSeed);
        foreach (var (first, second) in new (uint, uint?)[] { (0xFFFFFF, 0xFF69B4), (0x202225, null), (0x3366FF, 0xFF66AA), (0xFFC0CB, null) })
        {
            var p = ThemePalette.Discord(first, second);
            foreach (string key in VideoKeys)
                Assert.Equal(kairos[key], p[key], $"{first:X6}: {key}");
        }
    }

    [Test]
    public static void Accent_text_and_status_colours_read_on_every_pick()
    {
        var picks = Sweep().Append((0xFFFFFFu, (uint?)0x000000u)).ToList();
        foreach (var (first, second) in picks)
        {
            var p = ThemePalette.Discord(first, second);
            foreach (uint bg in Ends(p))
            {
                uint surface = Over(p["Surface"], bg);
                double text = ThemeColors.Contrast(p["AccentText"] & 0xFFFFFF, surface);
                Assert.True(text >= 4.5, $"{first:X6}/{second:X}: AccentText is {text:0.00}:1 on Surface over #{bg:X6}");
                if (!p.IsLight) continue;
                foreach (string key in new[] { "Success", "Warning", "Danger" })
                {
                    double c = ThemeColors.Contrast(p[key] & 0xFFFFFF, surface);
                    Assert.True(c >= 4.5, $"{first:X6}/{second:X}: {key} is {c:0.00}:1 on Surface over #{bg:X6}");
                }
            }
        }
    }

    [Test]
    public static void Marks_on_video_read_on_black()
    {
        foreach (var (first, second) in Sweep())
        {
            var p = ThemePalette.Discord(first, second);
            double c = ThemeColors.Contrast(p["OnVideoAccent"] & 0xFFFFFF, 0x171211);
            Assert.True(c >= 4.5, $"{first:X6}/{second:X}: OnVideoAccent is {c:0.00}:1 on the player");
            Assert.Equal(0xFFF5ECEAu, p["OnVideoText"], "OnVideoText");
        }
    }

    [Test]
    public static void Control_stroke_is_the_faintest_that_reads_and_the_editor_frame_is_the_background()
    {
        foreach (var (first, second) in new (uint, uint?)[] { (0xFFFFFF, 0xFF69B4), (0x202225, null), (0x3366FF, 0xFF66AA), (0xFFC0CB, null) })
        {
            var p = ThemePalette.Discord(first, second);
            uint stroke = p["ControlStroke"];
            foreach (uint bg in Ends(p))
            {
                uint surface = Over(p["Surface"], bg);
                Assert.True(ThemeColors.Contrast(Over(stroke, surface), surface) >= 3.0, $"{first:X6}: ControlStroke reads on #{bg:X6}");
            }
            Assert.Equal(p["Bg"], p["EditorFrame"], "EditorFrame");
            uint strong = p["StrokeStrong"] >> 24, mid = ((p["Stroke"] >> 24) + (stroke >> 24)) / 2;
            Assert.True(Math.Abs((int)strong - (int)mid) <= 1, $"{first:X6}: StrokeStrong alpha {strong} is halfway ({mid})");
        }
    }

    [Test]
    public static void The_gradient_holds_the_first_colour_through_the_top_fifth() => TestKit.OnSta(() =>
    {
        var p = ThemePalette.Discord(0x3366FF, 0xFF66AA);
        var b = ThemeAccent.Gradient(p, p.BgEnd!.Value);
        Assert.Equal(new Point(0.5, 0), b.StartPoint, "start");
        Assert.Equal(new Point(0.5, 1), b.EndPoint, "end");
        Assert.Equal(3, b.GradientStops.Count, "stops");
        Color Rgb(uint c) => Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c);
        Assert.Equal(Rgb(p["Bg"]), b.GradientStops[0].Color, "first");
        Assert.Equal(0.0, b.GradientStops[0].Offset, "first at");
        Assert.Equal(Rgb(p["Bg"]), b.GradientStops[1].Color, "held");
        Assert.Equal(0.2, b.GradientStops[1].Offset, "held at");
        Assert.Equal(Rgb(p.BgEnd!.Value), b.GradientStops[2].Color, "end");
        Assert.Equal(1.0, b.GradientStops[2].Offset, "end at");
    });
}
