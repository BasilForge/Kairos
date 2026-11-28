using Kairos.Engine.Edit;

namespace Kairos.Ui.Edit;

/// <summary>Sound fades (Advanced): the chosen added sound's own (or the sound of a video over the picture), and the whole edit's.</summary>
public sealed partial class EditorViewModel
{
    /// <summary>The longest fade the sliders give, in seconds (a handle on the bar goes as far as the sound is long).</summary>
    public const double LongestFade = 10;

    /// <summary>An added sound's fade set (its handle dragged, its slider moved): the moves of one drag are one step to undo.</summary>
    public void SetFade(Guid sound, bool end, double seconds)
    {
        var now = Project.Items.FirstOrDefault(i => i.Id == sound);
        EditItem? next = now switch
        {
            SoundItem item => end ? item.Faded(item.FadeIn, seconds) : item.Faded(seconds, item.FadeOut),
            VideoItem item => end ? item.Faded(item.FadeIn, seconds) : item.Faded(seconds, item.FadeOut),
            _ => null,
        };
        if (next == null || next == now)
            return;
        Amend((end ? "fade-out:" : "fade-in:") + sound, Project.With(next));
        RaiseFades();
    }

    /// <summary>The chosen thing is an added sound in Advanced: its page has its fades.</summary>
    public bool ShowsFades => IsAdvanced && (ChosenSound != null || ChosenOver is { HasSound: true });

    /// <summary>The chosen thing whose sound fades: an added sound, or a video over the picture.</summary>
    EditItem? ChosenFaded => (EditItem?)ChosenSound ?? ChosenOver;

    public double ChosenFadeIn
    {
        get => ChosenSound?.FadeIn ?? ChosenOver?.FadeIn ?? 0;
        set
        {
            if (ChosenFaded is { } sound)
                SetFade(sound.Id, false, value);
        }
    }

    public double ChosenFadeOut
    {
        get => ChosenSound?.FadeOut ?? ChosenOver?.FadeOut ?? 0;
        set
        {
            if (ChosenFaded is { } sound)
                SetFade(sound.Id, true, value);
        }
    }

    public string ChosenFadeInLabel => FadeLabel(ChosenFadeIn);

    public string ChosenFadeOutLabel => FadeLabel(ChosenFadeOut);

    /// <summary>The whole edit's sound (every track and added sound) rising at its start and falling at its end.</summary>
    public double EditFadeIn
    {
        get => Project.FadeIn;
        set
        {
            Amend("edit-fade-in", Project with { FadeIn = Math.Clamp(value, 0, LongestFade) });
            RaiseFades();
        }
    }

    public double EditFadeOut
    {
        get => Project.FadeOut;
        set
        {
            Amend("edit-fade-out", Project with { FadeOut = Math.Clamp(value, 0, LongestFade) });
            RaiseFades();
        }
    }

    public string EditFadeInLabel => FadeLabel(EditFadeIn);

    public string EditFadeOutLabel => FadeLabel(EditFadeOut);

    static string FadeLabel(double seconds) => seconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s";

    void RaiseFades()
    {
        foreach (string name in new[] { nameof(ShowsFades), nameof(ChosenFadeIn), nameof(ChosenFadeOut), nameof(ChosenFadeInLabel), nameof(ChosenFadeOutLabel),
                     nameof(EditFadeIn), nameof(EditFadeOut), nameof(EditFadeInLabel), nameof(EditFadeOutLabel) })
            Raise(name);
    }
}
