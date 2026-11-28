using Kairos.Engine.Edit;

namespace Kairos.Ui.Edit;

/// <summary>Cleaning a sound (Advanced): less noise on a track of the clip or an added sound, and the clip's sound at an even loudness.</summary>
public sealed partial class EditorViewModel
{
    /// <summary>The chosen thing is an added sound or a whole track of the clip, in Advanced: its page has "Reduce noise".</summary>
    public bool ShowsClean => IsAdvanced && (ChosenSound != null || (ChosenTrack >= 0 && ChosenPiece == null));

    public SoundClean ChosenClean
    {
        get => ChosenSound is { } sound ? sound.Clean : ChosenTrack >= 0 ? Project.Sound.Clean[ChosenTrack] : SoundClean.Off;
        set
        {
            if (value == ChosenClean)
                return;
            if (ChosenSound is { } sound)
                Apply(Project.With(sound with { Clean = value }));
            else if (ChosenTrack >= 0)
                SetTrackClean(ChosenTrack, value);
            RaiseCleaning();
        }
    }

    /// <summary>A one-track clip's own sound (kept as the first track's).</summary>
    public SoundClean AllClean
    {
        get => Project.Sound.Clean[0];
        set
        {
            if (value != AllClean)
                SetTrackClean(0, value);
            RaiseCleaning();
        }
    }

    void SetTrackClean(int track, SoundClean clean) => Apply(Project with { Sound = Project.Sound with { Clean = Project.Sound.Clean.With(track, clean) } });

    /// <summary>The clip's own sound (each of its tracks) at an even loudness.</summary>
    public bool EvenLoudness
    {
        get => Project.EvenLoudness;
        set
        {
            if (value != EvenLoudness)
                Apply(Project with { EvenLoudness = value });
            RaiseCleaning();
        }
    }

    void RaiseCleaning()
    {
        Raise(nameof(ShowsClean));
        Raise(nameof(ChosenClean));
        Raise(nameof(AllClean));
        Raise(nameof(EvenLoudness));
    }
}
