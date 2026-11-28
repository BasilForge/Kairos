using System.Windows.Input;
using Kairos.App;
using Kairos.Engine.Edit;

namespace Kairos.Ui.Edit;

public sealed partial class EditorViewModel
{
    // ---------------------------------------------------------------- transitions

    public bool IsTransitionsMode => _mode == EditMode.Transitions;

    ICommand? _allTransitions, _reverse, _freeze, _resetColours;

    /// <summary>The cut nearest the playhead (the one the page sets); -1: the clip has no cuts.</summary>
    public int ChosenCut => Project.Meetings().OrderBy(m => Math.Abs(m.At - PlayheadOutput)).Select(m => m.Part).DefaultIfEmpty(-1).First();

    public bool HasCuts => Project.Kept.Count > 1;

    public IReadOnlyList<TransitionChoice> Transitions => _transitionChoices ??= [.. new[]
    {
        (TransitionKind.None, "editor.transition.none", "x"),
        (TransitionKind.Fade, "editor.transition.fade", "circle-half"),
        (TransitionKind.FadeBlack, "editor.transition.black", "moon"),
        (TransitionKind.Wipe, "editor.transition.wipe", "square-half"),
        (TransitionKind.Slide, "editor.transition.slide", "arrow-right"),
    }.Select(t => new TransitionChoice(t.Item1, Text.Get(t.Item2), t.Item3, PutTransition))];

    IReadOnlyList<TransitionChoice>? _transitionChoices;

    /// <summary>
    /// That kind on the cut nearest the playhead, then the moments around the cut played once: a transition shows only as it
    /// plays, and the playhead is seldom on its cut.
    /// </summary>
    void PutTransition(TransitionKind kind)
    {
        int cut = ChosenCut;
        if (cut < 0)
            return;
        Apply(Project.WithTransition(cut, kind));
        if (kind != TransitionKind.None && Project.Meetings().FirstOrDefault(m => m.Part == cut) is { } meeting)
            Show(meeting.At - meeting.Seconds / 2 - ShowLead, meeting.At + meeting.Seconds / 2 + ShowLead);
    }

    public ICommand AllTransitionsCommand => _allTransitions ??= new RelayCommand(_ =>
    {
        if (ChosenCut >= 0)
            Apply(Project.WithTransition(null, Project.Kept[ChosenCut].Transition));
    });

    /// <summary>How long the chosen cut's parts take to meet.</summary>
    public double TransitionSeconds
    {
        get => ChosenCut >= 0 ? Project.Kept[ChosenCut].TransitionSeconds : ClipSpan.DefaultTransition;
        set
        {
            if (ChosenCut >= 0)
                Amend("transition:" + ChosenCut, Project with { Kept = [.. Project.Kept.Select((k, i) => i == ChosenCut ? k with { TransitionSeconds = Math.Clamp(value, 0.2, 2) } : k)] });
        }
    }

    public string TransitionSecondsLabel => TransitionSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s";

    /// <summary>A press on a cut's mark: the playhead there, and this page.</summary>
    public void ChooseCut(int cut)
    {
        var meeting = Project.Meetings().FirstOrDefault(m => m.Part == cut);
        if (meeting == null)
            return;
        BeginSeek();
        PlayheadOutput = meeting.At;
        EndKeySeek();
        EditMode = EditMode.Transitions;
        RaiseMotion();
    }

    // ---------------------------------------------------------------- a part backwards, or standing still

    /// <summary>Every chosen part is short enough to hold in memory backwards.</summary>
    bool CanReverseChosen => _parts.Count > 0 && _parts.All(i => i < Project.Kept.Count && Project.Kept[i].Hold == 0
        && Project.Kept[i].Length <= MaxReverseSeconds);

    /// <summary>The longest part that can play backwards (all its frames are held in memory): reversing and dragging its edges.</summary>
    internal double MaxReverseSeconds => ExportRules.MaxReverseSeconds(SourceWidth, (int)(SourceWidth / Math.Max(0.1, _aspect)), _sourceFps);

    public ICommand ReverseCommand => _reverse ??= new RelayCommand(_ =>
    {
        if (CanReverseChosen)
        {
            bool on = !PartReversed;
            Apply(Project.WithParts(_parts, k => k with { Reversed = on }));
        }
    });

    public bool PartReversed => _parts.Count > 0 && _parts.All(i => i < Project.Kept.Count && Project.Kept[i].Reversed);

    /// <summary>Why it cannot go backwards: a chosen part is too long.</summary>
    public string ReverseNote => _parts.Count == 0 || CanReverseChosen || _parts.Any(i => i >= Project.Kept.Count || Project.Kept[i].Hold > 0) ? ""
        : Text.Format("editor.part.reverseLong", (int)MaxReverseSeconds);

    public ICommand FreezeCommand => _freeze ??= new RelayCommand(_ =>
    {
        double piece = 2 * FrameStep(_sourceFps);
        int at = Project.PartAt(PlayheadOutput), count = Project.Kept.Count;
        var next = Project.FreezeAt(PlayheadOutput, 2, piece);
        if (ReferenceEquals(next, Project))
            return;
        Apply(next);
        ChoiceAfterCut(at, Project.Kept.Count - count + 1); // its still and the pieces around it
    });

    /// <summary>The one chosen part stands still.</summary>
    public bool IsHoldPart => _parts.Count == 1 && _parts[0] < Project.Kept.Count && Project.Kept[_parts[0]].Hold > 0;

    public bool IsPlayingPart => !IsHoldPart;

    /// <summary>Sound plays at the chosen speed (the whole clip's or a playing part's): the note that it keeps its pitch shows.</summary>
    public bool ShowsPitchNote => HasSound && IsPlayingPart;

    public double HoldSeconds
    {
        get => IsHoldPart ? Project.Kept[_parts[0]].Hold : 0;
        set
        {
            if (IsHoldPart)
                Amend("hold:" + _parts[0], Project.WithParts(_parts, k => k with { Hold = Math.Clamp(value, ClipSpan.MinHold, 10) }));
        }
    }

    public string HoldLabel => HoldSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s";

    // ---------------------------------------------------------------- colours by hand

    public double Brightness
    {
        get => Project.Adjust.Brightness;
        set => Amend("adjust", Project with { Adjust = Project.Adjust with { Brightness = Math.Clamp(value, -1, 1) } });
    }

    public double Contrast
    {
        get => Project.Adjust.Contrast;
        set => Amend("adjust", Project with { Adjust = Project.Adjust with { Contrast = Math.Clamp(value, -1, 1) } });
    }

    public double Saturation
    {
        get => Project.Adjust.Saturation;
        set => Amend("adjust", Project with { Adjust = Project.Adjust with { Saturation = Math.Clamp(value, -1, 1) } });
    }

    public double Temperature
    {
        get => Project.Adjust.Temperature;
        set => Amend("adjust", Project with { Adjust = Project.Adjust with { Temperature = Math.Clamp(value, -1, 1) } });
    }

    public double Tint
    {
        get => Project.Adjust.Tint;
        set => Amend("adjust", Project with { Adjust = Project.Adjust with { Tint = Math.Clamp(value, -1, 1) } });
    }

    public double Highlights
    {
        get => Project.Adjust.Highlights;
        set => Amend("adjust", Project with { Adjust = Project.Adjust with { Highlights = Math.Clamp(value, -1, 1) } });
    }

    public double Shadows
    {
        get => Project.Adjust.Shadows;
        set => Amend("adjust", Project with { Adjust = Project.Adjust with { Shadows = Math.Clamp(value, -1, 1) } });
    }

    public double Sharpness
    {
        get => Project.Adjust.Sharpness;
        set => Amend("adjust", Project with { Adjust = Project.Adjust with { Sharpness = Math.Clamp(value, -1, 1) } });
    }

    public string BrightnessLabel => Signed(Brightness);
    public string ContrastLabel => Signed(Contrast);
    public string SaturationLabel => Signed(Saturation);
    public string TemperatureLabel => Signed(Temperature);
    public string TintLabel => Signed(Tint);
    public string HighlightsLabel => Signed(Highlights);
    public string ShadowsLabel => Signed(Shadows);
    public string SharpnessLabel => Signed(Sharpness);

    static string Signed(double value) => ((int)Math.Round(value * 100)).ToString("+0;-0;0", System.Globalization.CultureInfo.InvariantCulture);

    public bool HasAdjust => !Project.Adjust.IsPlain;

    public ICommand ResetColoursCommand => _resetColours ??= new RelayCommand(_ => Apply(Project with { Adjust = default }));

    // ---------------------------------------------------------------- a text coming in and going out

    public IReadOnlyList<MotionChoice> Motions { get; } =
    [
        new(TextMotion.None, Text.Get("editor.motion.none")),
        new(TextMotion.Fade, Text.Get("editor.motion.fade")),
        new(TextMotion.Rise, Text.Get("editor.motion.rise")),
        new(TextMotion.Side, Text.Get("editor.motion.side")),
        new(TextMotion.Pop, Text.Get("editor.motion.pop")),
        new(TextMotion.Type, Text.Get("editor.motion.type")),
        new(TextMotion.Bounce, Text.Get("editor.motion.bounce")),
    ];

    public TextMotion TextIn
    {
        get => SelectedItems.OfType<TextItem>().FirstOrDefault()?.In ?? TextMotion.None;
        set => ChangeTexts(t => t with { In = value });
    }

    public TextMotion TextOut
    {
        get => SelectedItems.OfType<TextItem>().FirstOrDefault()?.Out ?? TextMotion.None;
        set => ChangeTexts(t => t with { Out = value });
    }

    void ChangeTexts(Func<TextItem, TextItem> change)
    {
        var next = Project;
        foreach (var text in SelectedItems.OfType<TextItem>())
            next = next.With(change(text));
        Apply(next);
    }

    /// <summary>Tells the pages what these show, as the edit changes.</summary>
    void RaiseMotion()
    {
        foreach (string name in new[]
        {
            nameof(IsTransitionsMode), nameof(ChosenCut), nameof(HasCuts), nameof(TransitionSeconds), nameof(TransitionSecondsLabel), nameof(PartReversed),
            nameof(ReverseNote), nameof(IsHoldPart), nameof(IsPlayingPart), nameof(ShowsPitchNote), nameof(HoldSeconds), nameof(HoldLabel), nameof(Brightness), nameof(Contrast),
            nameof(Saturation), nameof(BrightnessLabel), nameof(ContrastLabel), nameof(SaturationLabel), nameof(HasAdjust), nameof(TextIn), nameof(TextOut),
            nameof(Temperature), nameof(Tint), nameof(Highlights), nameof(Shadows), nameof(Sharpness), nameof(TemperatureLabel), nameof(TintLabel), nameof(HighlightsLabel),
            nameof(ShadowsLabel), nameof(SharpnessLabel),
        })
            Raise(name);
        int cut = ChosenCut;
        foreach (var choice in Transitions)
            choice.Refresh(cut >= 0 ? Project.Kept[cut].Transition : TransitionKind.None);
    }
}

/// <summary>A way for two parts to meet, with its Phosphor icon and name.</summary>
public sealed class TransitionChoice(TransitionKind kind, string label, string glyph, Action<TransitionKind> choose) : Choice<TransitionKind>(kind, choose)
{
    public string Label => label;
    public string Glyph => glyph;
}

/// <summary>A way for a text to come in or go out.</summary>
public sealed record MotionChoice(TextMotion Value, string Label);
