using System.ComponentModel;
using Kairos.Engine.Captions;
using Kairos.Engine.Edit;

namespace Kairos.Ui.Edit;

/// <summary>
/// One of the clip's sound tracks in the captions panel: named and drawn as the Sound section shows it, with how many
/// caption lines were heard in it. Before the first run it says whether the run will hear the track; after it, whether
/// the track's lines show, or that the track was not heard yet. One more chip holds the game's lines taken for its own
/// characters (<see cref="CaptionSource.Characters"/>): heard with the game's track, shown once there are such lines.
/// </summary>
public sealed class CaptionSourceChip : INotifyPropertyChanged
{
    readonly EditorViewModel _vm;

    readonly bool _characters;

    /// <param name="characters">The game's characters: <paramref name="source"/> is the game's track they are heard in.</param>
    internal CaptionSourceChip(EditorViewModel vm, CaptionSource source, bool characters = false)
    {
        _vm = vm;
        _characters = characters;
        Source = characters ? source with { On = false } : source; // a character's line is shown only when asked for
        Name = characters ? Kairos.App.Text.Get("editor.captions.source.characters") : SoundNames.Name(source.Role, source.Label);
        Glyph = SoundNames.Glyph(source.Role);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    internal CaptionSource Source { get; }
    public string Key => _characters ? CaptionSource.Characters : Source.Key;

    /// <summary>A track's chip always shows; the characters' once the game was heard and some of its lines were taken for them.</summary>
    public bool Shown => !_characters || (Heard && Count > 0);
    public string Name { get; }
    /// <summary>Its Phosphor icon's name.</summary>
    public string Glyph { get; }

    /// <summary>Its lines, shown or turned off.</summary>
    public int Count => _vm.Project.Items.Concat(_vm.Project.OffCaptions).Count(i => i is TextItem { Group: not null } line && line.Source == Key);

    /// <summary>A captions run listened to it.</summary>
    public bool Heard => _vm.Project.HeardSources.Contains(Key);

    public bool IsOn => _vm.SourceOn(Key, Source.On);

    /// <summary>Its name alone before anything was heard; then its count, or that it was not heard yet.</summary>
    public string Text => _vm.Project.HeardSources.Count == 0 ? Name
        : Heard ? Kairos.App.Text.Format("editor.captions.sourceCount", Name, Count)
        : Kairos.App.Text.Format("editor.captions.notHeard", Name);

    /// <summary>The edit changed, or the choice before a run.</summary>
    internal void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
}
