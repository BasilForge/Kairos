using System.ComponentModel;
using Kairos.App;
using Kairos.Engine.Audio;
using Kairos.Settings;

namespace Kairos.Ui;

/// <summary>
/// One row of the Audio page's separate sources: its name and state, a live meter (its id), the volume and mute. Its
/// track is its own by itself.
/// </summary>
public sealed class AudioRowView : INotifyPropertyChanged
{
    readonly AudioSource _row;
    readonly Action<Action, bool> _change;

    /// <param name="change">Runs a change on the settings: true when it is a live one (volume, mute).</param>
    internal AudioRowView(AudioSource row, Action<Action, bool> change)
    {
        _row = row;
        _change = change;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    internal AudioSource Row => _row;
    public string Id => _row.Id;

    /// <summary>Its name; an added device's reads left to right in an Arabic window ("(Speakers (RODECaster Duo Chat" was shown).</summary>
    public string Name => _row.Kind is AudioSourceKind.Input or AudioSourceKind.Output
        ? App.Text.Ltr(TrackPlanner.Name(_row))
        : SoundNames.Name(TrackPlanner.Role(_row.Kind), TrackPlanner.Name(_row));

    /// <summary>The icon of its track (an input device: a microphone's).</summary>
    public string Glyph => SoundNames.Glyph(_row.Kind switch
    {
        AudioSourceKind.Input => TrackRole.Microphone,
        AudioSourceKind.Output => TrackRole.Other,
        _ => TrackPlanner.Role(_row.Kind),
    });

    System.Windows.Media.ImageSource? _mark;
    bool _markRead;

    /// <summary>
    /// Its app's real mark in the icon's place (Discord's and Spotify's logos, an added app's own icon:
    /// <see cref="Edit.TrackLogos"/>), or null: its icon. Read once; an added app found neither running nor registered
    /// with Windows is asked again when the row's state changes (it may run now), and a mark found is kept.
    /// </summary>
    public System.Windows.Media.ImageSource? Mark
    {
        get
        {
            if (!_markRead)
            {
                _markRead = true;
                _mark = Edit.TrackLogos.Mark(_row);
            }
            return _mark;
        }
    }

    public bool HasMark => Mark != null;

    /// <summary>An added app or device, and Discord (there from the start, but it takes one of the five sources).</summary>
    public bool Removable => _row.Kind is AudioSourceKind.App or AudioSourceKind.Discord || _row.Kind.IsDevice() && _row.Kind != AudioSourceKind.Microphone;

    /// <summary>The microphone row also picks its device.</summary>
    public bool IsMicrophone => _row.Kind == AudioSourceKind.Microphone;

    public double Volume
    {
        get => Math.Round(_row.Volume * 100);
        set
        {
            _change(() => _row.Volume = Math.Clamp(value, 0, 200) / 100.0, true);
            Changed(nameof(Volume));
        }
    }

    public bool Muted
    {
        get => _row.Muted;
        set
        {
            _change(() => _row.Muted = value, true);
            Changed(nameof(Muted));
        }
    }

    /// <summary>What it hears now: "" when it hears something; why not, otherwise (no game yet, the app not running).</summary>
    public string State { get; private set; } = "";

    internal void SetState(string state)
    {
        if (State == state)
            return;
        State = state;
        Changed(nameof(State));
        if (_mark == null && _row.Kind == AudioSourceKind.App) // its app may run now: its icon can be read from it
        {
            _markRead = false;
            Changed(nameof(Mark));
            Changed(nameof(HasMark));
        }
    }

    internal void Refresh() => Changed(null);

    void Changed(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    /// <summary>The engine cannot capture its app's sound: its state is a warning, with the offer to record all PC sound together.</summary>
    public bool CaptureFailed { get; private set; }

    internal void SetCaptureFailed(bool failed)
    {
        if (CaptureFailed == failed)
            return;
        CaptureFailed = failed;
        Changed(nameof(CaptureFailed));
    }
}
