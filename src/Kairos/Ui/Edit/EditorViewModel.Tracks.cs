using System.Windows.Input;
using Kairos.Engine.Edit;

namespace Kairos.Ui.Edit;

public sealed partial class EditorViewModel
{
    // ---------------------------------------------------------------- the timeline's tracks

    ICommand? _trackHidden, _trackLocked, _trackMuted, _trimStart, _trimEnd;

    /// <summary>A track's eye: its bars are not drawn and not saved (parameter: the track's id). One step to undo.</summary>
    public ICommand ToggleTrackHiddenCommand => _trackHidden ??= new RelayCommand(id => ChangeTrack(id, t => t with { Hidden = !t.Hidden }));

    /// <summary>A track's lock: its bars cannot be chosen, moved or removed; the ones chosen are let go.</summary>
    public ICommand ToggleTrackLockedCommand => _trackLocked ??= new RelayCommand(id =>
    {
        ChangeTrack(id, t => t with { Locked = !t.Locked });
        ChoiceChanged();
    });

    /// <summary>A sound track's mute: its sounds are not heard, in the preview and in the saved clip.</summary>
    public ICommand ToggleTrackMutedCommand => _trackMuted ??= new RelayCommand(id => ChangeTrack(id, t => t with { Muted = !t.Muted }));

    /// <summary>A track named by hand (empty: its family's name again).</summary>
    public void RenameTrack(Guid track, string name) => ChangeTrack(track, t => t with { Name = name.Trim() is { Length: > 0 } given ? given : null });

    /// <summary>A track dragged to another place among the tracks (0: the top).</summary>
    public void ReorderTrack(Guid track, int to)
    {
        var p = TrackedProject;
        var next = Tracks.Reordered(p, track, to);
        if (!next.Tracks.SequenceEqual(p.Tracks))
            Apply(next);
    }

    /// <summary>The track a row is (null: the video, one of its own tracks, a picture's layer).</summary>
    internal EditTrack? TrackOf(LayerRow row) => row.TrackId == default ? null : TrackedProject.Tracks.FirstOrDefault(t => t.Id == row.TrackId);

    void ChangeTrack(object? id, Func<EditTrack, EditTrack> change)
    {
        var p = TrackedProject;
        if (id is Guid track && p.Tracks.FirstOrDefault(t => t.Id == track) is { } found && change(found) is var changed && changed != found)
            Apply(Tracks.WithTrack(p, changed));
    }

    /// <summary>Dragged bars and ends meet what is near (other bars' ends, the cuts, the playhead); Alt held turns it the other way for that drag.</summary>
    public bool Snap
    {
        get => _snap;
        set
        {
            if (_snap == value)
                return;
            _snap = value;
            Raise();
        }
    }

    bool _snap = true;

    /// <summary>The tool row's Trim start and Trim end (Q and W): what is chosen, or the part at the playhead, starts or ends there.</summary>
    public ICommand TrimStartCommand => _trimStart ??= new RelayCommand(_ => TrimToPlayhead(start: true), _ => HasTimeline);

    public ICommand TrimEndCommand => _trimEnd ??= new RelayCommand(_ => TrimToPlayhead(start: false), _ => HasTimeline);
}
