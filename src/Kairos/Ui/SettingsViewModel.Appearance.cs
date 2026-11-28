using System.Windows.Input;
using Kairos.Settings;
using Kairos.Ui.Edit;

namespace Kairos.Ui;

/// <summary>General's Theme card: one colour or two, worn by Discord's profile-theme rules, or Kairos's own look.</summary>
public sealed partial class SettingsViewModel
{
    static string Hex(uint rgb) => $"#{rgb:X6}";

    /// <summary>What the first circle shows in Kairos's look: its window brown.</summary>
    static readonly string KairosFirst = Hex(ThemePalette.KairosSeed.Base);

    /// <summary>Kairos's own look (as <see cref="ThemeChoice.Resolve"/> reads it): nothing to reset and no second to add.</summary>
    public bool IsKairosTheme => !ThemeChoice.IsCustom(_s.Appearance);

    /// <summary>A change in the colours wears the custom theme, saved as every live change is.</summary>
    void EditTheme(Action change)
    {
        Set(() =>
        {
            change();
            _s.Appearance.Theme = "custom";
        });
        ApplyTheme();
    }

    /// <summary>"#RRGGBB"; Kairos's brown while the app wears Kairos.</summary>
    public string ThemeFirst
    {
        get => !IsKairosTheme && ThemeChoice.TryHex(_s.Appearance.First, out uint rgb) ? Hex(rgb) : KairosFirst;
        set => EditTheme(() =>
        {
            if (IsKairosTheme)
                _s.Appearance.Second = null; // a theme begun from Kairos's look has one colour
            _s.Appearance.First = value;
        });
    }

    /// <summary>"#RRGGBB", or null: one colour, flat.</summary>
    public string? ThemeSecond
    {
        get => !IsKairosTheme && ThemeChoice.TryHex(_s.Appearance.Second, out uint rgb) ? Hex(rgb) : null;
        set => EditTheme(() => _s.Appearance.Second = value);
    }

    public bool HasThemeSecond => ThemeSecond != null;

    ICommand? _resetThemeCommand, _removeThemeSecondCommand;

    /// <summary>Kairos's own look again: both colours gone.</summary>
    public ICommand ResetThemeCommand => _resetThemeCommand ??= new RelayCommand(_ =>
    {
        Set(() => _s.Appearance = new AppearanceSettings());
        ApplyTheme();
    });

    public ICommand RemoveThemeSecondCommand => _removeThemeSecondCommand ??= new RelayCommand(_ => ThemeSecond = null);

    ICommand? _randomThemeCommand;

    /// <summary>Two colours by chance, as Discord's dice: any hue, the second turned 40 to 160 degrees from it, rich, never grey.</summary>
    public ICommand RandomThemeCommand => _randomThemeCommand ??= new RelayCommand(_ =>
    {
        var chance = Random.Shared;
        double hue = chance.NextDouble() * 360, turn = (40 + chance.NextDouble() * 120) * (chance.Next(2) == 0 ? -1 : 1);
        string first = ColourMath.ToHex(hue, 0.55 + chance.NextDouble() * 0.35, 0.3 + chance.NextDouble() * 0.45);
        string second = ColourMath.ToHex(hue + turn, 0.55 + chance.NextDouble() * 0.35, 0.45 + chance.NextDouble() * 0.45);
        EditTheme(() =>
        {
            _s.Appearance.First = first;
            _s.Appearance.Second = second;
        });
    });
}
