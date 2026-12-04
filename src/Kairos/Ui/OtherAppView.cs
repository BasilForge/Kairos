using System.Collections.Concurrent;
using System.ComponentModel;
using System.Windows.Input;
using System.Windows.Media;
using Kairos.Engine.Audio;
using Kairos.Settings;

namespace Kairos.Ui;

/// <summary>One app Other sounds hears now, or leaves out: its icon, a switch to leave it out or put it back, and "Own row".</summary>
public sealed class OtherAppView : INotifyPropertyChanged
{
    readonly Action<string, bool> _record;
    bool _recorded;
    readonly Lazy<ImageSource?> _mark;

    /// <summary>The icons found, by app: the Audio rows are made again on every add, remove, Revert and save.</summary>
    static readonly ConcurrentDictionary<string, ImageSource> s_marks = new();

    /// <param name="record">Leaves the app out (false) or puts it back (true): a live change, set on the running engine.</param>
    /// <param name="ownRow">Adds the app as a row of its own.</param>
    internal OtherAppView(string name, bool recorded, Action<string, bool> record, Action<string> ownRow)
    {
        Name = name;
        _recorded = recorded;
        _record = record;
        OwnRow = new RelayCommand(_ => ownRow(Name));
        _mark = new(() => MarkOf(name));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Its exe's name (no ".exe").</summary>
    public string Name { get; }

    /// <summary>Its own icon, or its place's glyph (<see cref="Edit.TrackLogos.Mark(TrackRole, string, IReadOnlyList{AudioSource})"/>; read once).</summary>
    public ImageSource? Mark => _mark.Value;

    /// <summary>An app's icon: one found is kept; none is asked again by the next view (the app may run by then).</summary>
    static ImageSource? MarkOf(string name)
    {
        if (s_marks.TryGetValue(name, out var kept))
            return kept;
        var mark = Edit.TrackLogos.Mark(TrackRole.App, name, []);
        if (mark != null)
            s_marks[name] = mark;
        return mark;
    }

    public bool HasMark => Mark != null;

    public string Glyph => SoundNames.Glyph(TrackRole.App);

    /// <summary>Recorded in Other sounds; false: left out.</summary>
    public bool Recorded
    {
        get => _recorded;
        set
        {
            if (_recorded == value)
                return;
            _record(Name, value);
            Show(value);
        }
    }

    /// <summary>The note on a mixer app that is left out, said only of one that plays every app's sound again (not GoXLR's).</summary>
    public bool ShowsMixerNote => !_recorded && VirtualAudio.PlaysEveryAppAgain(Name);

    public ICommand OwnRow { get; }

    /// <summary>What the engine says now; the switch moves without writing anything.</summary>
    internal void Show(bool recorded)
    {
        if (_recorded == recorded)
            return;
        _recorded = recorded;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }
}
