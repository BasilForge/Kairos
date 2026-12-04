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
    readonly Func<AudioSource, IReadOnlyList<Option>> _devices;
    readonly Func<AudioSource, string> _deviceOf;
    readonly Action<AudioSource, string> _pickDevice;
    readonly Func<string, int> _trackOf;

    /// <param name="change">Runs a change on the settings: true when it is a live one (volume, mute, delay).</param>
    /// <param name="removable">False for the only row left: a recording with no source has no sound to set up.</param>
    /// <param name="devices">The devices the row can switch to, <paramref name="deviceOf"/> the one it has and <paramref name="pickDevice"/> switches it; <paramref name="trackOf"/> says its file track.</param>
    internal AudioRowView(AudioSource row, Action<Action, bool> change, bool removable,
        Func<AudioSource, IReadOnlyList<Option>> devices, Func<AudioSource, string> deviceOf,
        Action<AudioSource, string> pickDevice, Func<string, int> trackOf)
    {
        _row = row;
        _change = change;
        Removable = removable;
        _devices = devices;
        _deviceOf = deviceOf;
        _pickDevice = pickDevice;
        _trackOf = trackOf;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    internal AudioSource Row => _row;
    public string Id => _row.Id;

    /// <summary>Its name; an added device's reads left to right in an Arabic window ("(Speakers (RODECaster Duo Chat" was shown).</summary>
    public string Name => NameOf(_row);

    /// <summary>The icon of its track (an input device: a microphone's).</summary>
    public string Glyph => GlyphOf(_row);

    /// <summary>A row's name as the Audio page shows it (<see cref="Name"/>).</summary>
    internal static string NameOf(AudioSource row) => !string.IsNullOrWhiteSpace(row.Name) ? row.Name // the user's own name wins on every row
        : row.Kind is AudioSourceKind.Input or AudioSourceKind.Output
        ? App.Text.Ltr(TrackPlanner.Name(row))
        : SoundNames.Name(TrackPlanner.Role(row.Kind), TrackPlanner.Name(row));

    /// <summary>A row's icon as the Audio page shows it (<see cref="Glyph"/>).</summary>
    internal static string GlyphOf(AudioSource row) => SoundNames.Glyph(row.Kind switch
    {
        AudioSourceKind.Input => TrackRole.Microphone,
        AudioSourceKind.Output => TrackRole.Other,
        _ => TrackPlanner.Role(row.Kind),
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

    /// <summary>Every row can go while another is left.</summary>
    public bool Removable { get; }

    /// <summary>"" or one line: this row can record sound another row records too (a mixer's whole mix or app).</summary>
    public string Warning { get; private set; } = "";

    internal void SetWarning(string warning)
    {
        if (Warning == warning)
            return;
        Warning = warning;
        Changed(nameof(Warning));
    }

    /// <summary>Other sounds: the apps it hears now and those left out of it (empty on every other row).</summary>
    public System.Collections.ObjectModel.ObservableCollection<OtherAppView> Apps { get; } = [];

    public bool HasApps => Apps.Count > 0;

    /// <summary>Shows <paramref name="list"/>, each app's view kept by its name so a switch under the mouse does not flicker.</summary>
    internal void SetApps(IReadOnlyList<OtherApp> list, Func<OtherApp, OtherAppView> make)
    {
        var old = Apps.ToDictionary(a => a.Name, StringComparer.OrdinalIgnoreCase);
        var next = list.Select(a =>
        {
            if (!old.TryGetValue(a.Name, out var view))
                return make(a);
            view.Show(a.Recorded);
            return view;
        }).ToList();
        if (Apps.SequenceEqual(next))
            return;
        Apps.Clear();
        foreach (var view in next)
            Apps.Add(view);
        Changed(nameof(HasApps));
    }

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

    /// <summary>Its own name for the row and its track; "" keeps the automatic one.</summary>
    public string CustomName
    {
        get => _row.Name;
        set
        {
            _change(() => _row.Name = value?.Trim() ?? "", false);
            Changed(nameof(CustomName));
        }
    }

    public bool CanSwitchDevice => _row.Kind.IsDevice();

    public IReadOnlyList<Option> Devices => _devices(_row);

    /// <summary>The device's id; the microphone's is the one microphone setting.</summary>
    public string Device
    {
        get => _deviceOf(_row);
        set
        {
            if (value != null && value != Device)
                _pickDevice(_row, value);
        }
    }

    public IReadOnlyList<Option> Tracks =>
    [
        new(Text.Get("audio.trackAuto"), 0), new(Text.Get("audio.trackMix"), 1),
        .. Enumerable.Range(2, AudioSettings.OwnTracks).Select(t => new Option(Text.Format("audio.trackN", t), t)),
    ];

    public int Track
    {
        get => _row.Track;
        set
        {
            if (value == _row.Track)
                return; // the list writing back what it shows
            _change(() => _row.Track = value, false);
            Changed(nameof(Track));
        }
    }

    /// <summary>The track it is on in the file now (automatic rows shift as others change).</summary>
    public string TrackNow => _trackOf(_row.Id) is var t and > 1 ? Text.Format("audio.trackN", t) : Text.Get("audio.trackMix");

    /// <summary>Only a microphone's sound has noise to filter.</summary>
    public bool HasFilters => RowAudio.HasFilters(_row.Kind);

    public bool NoiseSuppression
    {
        get => _row.NoiseSuppression;
        set
        {
            _change(() => _row.NoiseSuppression = value, false);
            Changed(nameof(NoiseSuppression));
        }
    }

    public bool NoiseGate
    {
        get => _row.NoiseGate;
        set
        {
            _change(() => _row.NoiseGate = value, false);
            Changed(nameof(NoiseGate));
        }
    }

    /// <summary>Its sound's delay in ms (negative: earlier); heard at once like the volume.</summary>
    public int OffsetMs
    {
        get => _row.OffsetMs;
        set
        {
            _change(() => _row.OffsetMs = AudioSource.ClampOffset(value), true);
            Changed(nameof(OffsetMs));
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
