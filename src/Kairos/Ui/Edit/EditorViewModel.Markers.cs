using System.Windows.Input;
using Kairos.Engine.Edit;

namespace Kairos.Ui.Edit;

/// <summary>
/// Markers (Advanced, a clip): M or the tool row's flag puts one at the playhead; the one whose flag was pressed on the
/// ruler is the chosen one, moved by a drag and removed by Delete. They are on the source's time and never in the saved
/// clip: an edit with markers alone is an unchanged one (nothing to export, no draft).
/// </summary>
public sealed partial class EditorViewModel
{
    double? _marker;
    ICommand? _addMarker;

    bool CanMark => IsAdvanced && HasTimeline && !_saving;

    /// <summary>A marker at the playhead (the tool row's flag, M); where one is already, nothing.</summary>
    public ICommand AddMarkerCommand => _addMarker ??= new RelayCommand(_ => AddMarker(), _ => CanMark);

    /// <summary>The markers the editor opened with: the recorder's marks.</summary>
    readonly IReadOnlyList<double> _openedMarkers;

    /// <summary>The marker whose flag was pressed (its moment in the source); null once another thing is chosen or it is gone.</summary>
    public double? ChosenMarker => _marker is { } chosen && Project.Markers.Contains(chosen) ? chosen : null;

    void AddMarker()
    {
        // Nearer than a frame to one that is there: the same place.
        if (CanMark && Project.ToSource(_playhead) is { } at && Project.Markers.All(m => Math.Abs(m - at) >= EditProject.MinPiece))
            Apply(Project with { Markers = [.. Project.Markers.Append(at).Order()] });
    }

    /// <summary>A flag pressed: it is the only thing chosen and the playhead goes to it.</summary>
    public void ChooseMarker(double marker)
    {
        ClearChoice();
        _marker = marker;
        BeginSeek();
        PlayheadOutput = Project.ToOutput(marker);
        EndSeek();
        Raise(nameof(ChosenMarker));
    }

    /// <summary>A press anywhere else on the timeline: no flag is chosen.</summary>
    public void ClearMarker()
    {
        if (_marker == null)
            return;
        _marker = null;
        Raise(nameof(ChosenMarker));
    }

    /// <summary>
    /// A flag dragged: the marker <paramref name="pressed"/> had at <paramref name="from"/> is at the edit's
    /// <paramref name="output"/> instead. Repeated ones are one step to undo.
    /// </summary>
    public void MoveMarker(EditProject pressed, double from, double output)
    {
        if (Project.ToSource(output) is not { } to)
            return;
        _marker = to;
        Amend("marker", Project with { Markers = [.. pressed.Markers.Where(m => m != from).Append(to).Distinct().Order()] });
        Raise(nameof(ChosenMarker));
    }

    /// <summary>Delete with a flag chosen: that marker goes. False: no flag is chosen.</summary>
    bool DeleteMarker()
    {
        if (ChosenMarker is not { } chosen)
            return false;
        _marker = null;
        Apply(Project with { Markers = [.. Project.Markers.Where(m => m != chosen)] });
        Raise(nameof(ChosenMarker));
        return true;
    }
}
