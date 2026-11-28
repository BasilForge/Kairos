using System.Globalization;
using System.Windows.Input;
using Kairos.App;
using Kairos.Engine.Edit;

namespace Kairos.Ui.Edit;

public sealed partial class EditorViewModel
{
    // ---------------------------------------------------------------- effects on the picture

    /// <summary>The key of an effect's name (a glow is the word the text style of that name already has).</summary>
    public static string EffectKey(EffectKind kind) => kind == EffectKind.Glow ? "editor.effect.glow" : "editor.fx." + kind.ToString().ToLowerInvariant();

    /// <summary>How long a new effect lasts: a hit is short, a look on the picture stays a while.</summary>
    internal static double NewEffectSeconds(EffectKind kind) => kind switch
    {
        EffectKind.Flash => 0.5,
        EffectKind.ZoomPunch => 0.8,
        EffectKind.Shake or EffectKind.Glitch => 1,
        _ => EditGeometry.NewItemSeconds,
    };

    /// <summary>
    /// An effect that changes nothing on the still picture at its first moment (a shake and a punch start still, a glitch is
    /// often calm, a motion blur needs pictures that move, a flash fades): put on, it plays once. The others show at once.
    /// </summary>
    internal static bool PlaysToShow(EffectKind kind) => kind is EffectKind.Shake or EffectKind.ZoomPunch or EffectKind.Glitch or EffectKind.MotionBlur or EffectKind.Flash;

    /// <summary>
    /// Something put on that shows only as it plays: that stretch of the edit (output seconds) played once by the preview,
    /// then the playhead back where it stood.
    /// </summary>
    public event Action<double, double>? ShowAsked;

    /// <summary>A moment before and after what is shown, so it is seen coming and going; no more than this is played for one.</summary>
    const double ShowLead = 0.5, ShowMost = 2;

    void Show(double from, double to) => ShowAsked?.Invoke(Math.Max(0, from), Math.Min(Project.OutputDuration, to));

    ICommand? _addEffect, _slowMo;

    /// <summary>An effect's tile: that effect from the playhead (parameter: the <see cref="EffectKind"/>), chosen, on an effects track.</summary>
    public ICommand AddEffectCommand => _addEffect ??= new RelayCommand(p =>
    {
        var kind = (EffectKind)p!;
        EditMode = EditMode.None;
        var (start, end) = EditGeometry.NewItemTime(Project, _playhead, NewEffectSeconds(kind));
        var effect = new EffectItem(Guid.NewGuid(), start, end, kind);
        Apply(Project.With(effect));
        Select(effect);
        if (PlaysToShow(kind))
            Show(Project.ToOutput(start), Project.ToOutput(Math.Min(end, start + ShowMost)));
    }, _ => HasTimeline);

    /// <summary>The Slow-mo tile: the chosen parts, or the part under the playhead, at half speed (what the part's Speed does).</summary>
    public ICommand SlowMoCommand => _slowMo ??= new RelayCommand(_ =>
    {
        if (_parts.Count == 0)
            SelectPart(Project.PartAt(PlayheadOutput));
        PartSpeed = 0.5;
    }, _ => HasTimeline);

    IEnumerable<EffectItem> ChosenEffects => SelectedItems.OfType<EffectItem>();

    /// <summary>The chosen effects' strength, 0..2 (1: as made); a slider's drag is one step to undo.</summary>
    public double EffectStrength
    {
        get => ChosenEffects.FirstOrDefault()?.Strength ?? 1;
        set => ChangeEffects("strength", e => e with { Strength = Math.Round(Math.Clamp(value, 0, Effects.MaxStrength), 2) });
    }

    public string EffectStrengthLabel => Percent(EffectStrength);

    /// <summary>A shake and a glitch move at a speed of their own.</summary>
    public bool HasEffectSpeed => ChosenEffects.Any() && ChosenEffects.All(e => e.Kind is EffectKind.Shake or EffectKind.Glitch);

    /// <summary>The speed slider, 0..1 for 0.25×..4× with 1× in the middle (as a part's).</summary>
    public double EffectSpeedSlider
    {
        get => (Math.Log2(ChosenEffects.FirstOrDefault()?.Speed ?? 1) + 2) / 4;
        set => ChangeEffects("speed", e => e with { Speed = Math.Round(Math.Pow(2, Math.Clamp(value, 0, 1) * 4 - 2), 2) });
    }

    public string EffectSpeedLabel => (ChosenEffects.FirstOrDefault()?.Speed ?? 1).ToString("0.0#", CultureInfo.InvariantCulture) + "×";

    void ChangeEffects(string what, Func<EffectItem, EffectItem> change)
    {
        var chosen = ChosenEffects.Where(e => !Tracks.Locked(Project, e)).ToList();
        if (chosen.Count == 0)
            return;
        Amend($"effect:{what}:{string.Join(",", chosen.Select(e => e.Id))}", chosen.Aggregate(Project, (p, e) => p.With(change(e))));
        RaiseEffect();
    }

    void RaiseEffect()
    {
        foreach (string name in new[] { nameof(EffectStrength), nameof(EffectStrengthLabel), nameof(HasEffectSpeed), nameof(EffectSpeedSlider), nameof(EffectSpeedLabel) })
            Raise(name);
    }
}
