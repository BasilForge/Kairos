using System.Collections.ObjectModel;
using System.Windows.Input;
using Kairos.App;
using Kairos.Engine.Audio;
using Kairos.Settings;

namespace Kairos.Ui;

/// <summary>The Audio page's two layouts and, with separate sources, its rows.</summary>
public sealed partial class SettingsViewModel
{
    public AudioLayout AudioLayout
    {
        get => _s.Audio.Layout;
        set => Set(() =>
        {
            _s.Audio.Layout = value;
            _s.Normalize(); // the built-in rows, the first time
            RebuildAudioRows();
        });
    }

    public bool AudioSeparate => _s.Audio.Layout == AudioLayout.Separate;

    /// <summary>
    /// All PC sound together, recorded from a mixer app's chat or media device: the game is not on it. Says which device
    /// the game plays to, or to use separate sources (the game from its own process). Any one device of a mixer that
    /// splits the sound by kind has only that kind: SteelSeries Sonar (Default too, which Sonar makes its Gaming) plays
    /// all of it on the headphones you listen on, so those are named (when there is one real device to name); GoXLR mixes
    /// it in the hardware and gives it back only as a recording device, so separate sources (not that device as the
    /// microphone: Smart Save would hear the game, and the voice track would hold everything). With "Only the app or game
    /// sound" no device is recorded: nothing to say.
    /// </summary>
    public string SystemDeviceWarning
    {
        get
        {
            // the together layout's one-app sound is what CapturePipeline.BuildAudio records instead of the device
            if (AudioSeparate || !_s.Audio.System || ProcessAudioSupport.OneAppsSound(_s, Engine.SceneRules.BuildMode(_s.Capture))
                || _caps?.Speakers is not { } speakers
                || VirtualAudio.Chosen(speakers, _s.Audio.SystemDevice, _caps.DefaultSpeaker)?.Name is not { } name)
                return "";
            // A headset with its own Chat device (SteelSeries Arctis, ASTRO): Discord plays there, not on this one, unless that
            // Chat device is Windows' communications device, which All PC sound records beside it (ProcessAudioSupport.CallsToRecord),
            // and not Windows' default device too (never added then).
            if (VirtualAudio.ChatApartBrand(name, speakers.Select(d => d.Name)) is { } headset)
                return !string.Equals(_caps.DefaultCalls, _caps.DefaultSpeaker, StringComparison.OrdinalIgnoreCase)
                       && speakers.FirstOrDefault(d => d.Value == _caps.DefaultCalls)?.Name is { } calls
                       && VirtualAudio.Classify(calls) is { ChatApart: true, Role: VirtualRole.Chat } chat && chat.Brand == headset
                    ? "" : Text.Format("audio.mixSplit", Shown(name), Text.Ltr(headset));
            if (VirtualAudio.Classify(name) is not { } device)
                return "";
            if (device.MixOnYourDevice)
                return VirtualAudio.OnlyRealDevice(speakers.Where(d => d.Value != "default").Select(d => d.Name)) is { } real
                    ? Text.Format("audio.mixPartPick", Shown(name), Text.Ltr(device.Brand), Shown(real))
                    : Text.Format("audio.mixPart", Shown(name), Text.Ltr(device.Brand));
            if (device.MissesTheGame) // GoXLR's or RØDECaster's Chat too: chat is all it has, the game is what is missing
                return VirtualAudio.GameDevice(speakers.Select(d => d.Name)) is { } game
                    ? Text.Format("audio.virtualChatPick", Shown(name), Shown(game)) : Text.Format("audio.virtualChat", Shown(name));
            return device.MixOnARecordingDevice && !ChatRecordedBeside(speakers, device.Brand)
                ? Text.Format("audio.mixSplit", Shown(name), Text.Ltr(device.Brand)) : "";
        }
    }

    /// <summary>
    /// A hardware mixer's device recorded (GoXLR, RØDECaster): Windows' communications device is the brand's only other
    /// playback device, which All PC sound records beside it (<see cref="ProcessAudioSupport.CallsToRecord"/>), so chat is in.
    /// </summary>
    bool ChatRecordedBeside(IReadOnlyList<NameValue> speakers, string brand)
    {
        string? NameOf(string id) => speakers.FirstOrDefault(d => d.Value == id)?.Name;
        // The engine's own rule. What only Windows knows is taken as it is once chat plays there: a device's own capture (every
        // app's sound but Kairos's would hold chat anyway), a mixer's device (no Bluetooth call link, virtual like the one recorded).
        return ProcessAudioSupport.CallsToRecord(fromDevice: true, _s.Audio.SystemDevice, () => _caps?.DefaultSpeaker, () => _caps?.DefaultCalls,
                   handsFree: _ => false, NameOf, software: _ => false, othersPlayOn: _ => true) is { } calls
               && NameOf(calls) is { } callsName && VirtualAudio.Classify(callsName)?.Brand == brand
               && speakers.Count(d => VirtualAudio.Classify(d.Name)?.Brand == brand) == 2;
    }

    /// <summary>
    /// The microphone is a mixer's whole mix (GoXLR's Broadcast Stream Mix: the game, chat, music and the voice), beside
    /// what is in it already (the other rows, or the System sound): says to pick the voice alone, or, when another row has
    /// that device already (the Microphone row cannot pick it then), that the voice is there. Or the microphone that
    /// opens is a Bluetooth headset's call microphone (the only one, or chosen by hand): says what it does to the headset.
    /// When Kairos opens another microphone instead of Default's Bluetooth one, nothing is said.
    /// </summary>
    public string MicDeviceWarning
    {
        get
        {
            if (_caps?.Mics is not { } mics)
                return "";
            if (MicBesideOtherSound && VirtualAudio.MicOnAWholeMix(mics, _s.Audio.MicDevice, _caps.DefaultMic) is { } whole)
                return AudioRows.FirstOrDefault(v => !v.IsMicrophone && v.Device == whole.Voice?.Value) is { } voiceRow
                    ? Text.Format("audio.micWholeMixRow", Shown(whole.Mic.Name), Text.Ltr(whole.Mixer), voiceRow.Name)
                    : whole.Voice is { } voice
                    ? Text.Format("audio.micWholeMixPick", Shown(whole.Mic.Name), Text.Ltr(whole.Mixer), Shown(voice.Name))
                    : Text.Format("audio.micWholeMix", Shown(whole.Mic.Name), Text.Ltr(whole.Mixer));
            if (MicOpens && MicChoice.HandsFreeOpened(_s.Audio.MicDevice, _caps.MicFacts, mics) is { } id && mics.FirstOrDefault(m => m.Value == id) is { } mic)
                return Text.Format("audio.micBluetooth", Shown(mic.Name));
            return "";
        }
    }

    /// <summary>The engine opens a microphone: recorded, heard by Smart Save, or a row of separate sources (even muted).</summary>
    bool MicOpens => AudioSeparate || _s.Audio.Mic || _s.Voice.Enabled;

    /// <summary>
    /// The microphone is recorded beside other sound: together, with the System sound; separate, its row unmuted beside
    /// another unmuted row (with no Microphone row it only listens for Smart Save, on no track).
    /// </summary>
    bool MicBesideOtherSound => AudioSeparate
        ? _s.Audio.Sources.FirstOrDefault(r => r.Kind == AudioSourceKind.Microphone) is { Muted: false } mic && _s.Audio.Sources.Any(r => r != mic && !r.Muted)
        : _s.Audio.Mic && _s.Audio.System;

    /// <summary>
    /// A device's name in a line of text: short, left to right inside an Arabic line (its brackets stay where they are), and
    /// there kept on one line ("Chat Mic (TC-" / "Helicon GoXLR)" was shown on two).
    /// </summary>
    static string Shown(string device) => Text.IsRightToLeft
        ? Text.Ltr(VirtualAudio.ShortName(device).Replace('-', '‑').Replace(' ', ' '))
        : VirtualAudio.ShortName(device);

    public bool AudioTogether => !AudioSeparate;

    /// <summary>Separate sources: one row per source (none in the together layout).</summary>
    public ObservableCollection<AudioRowView> AudioRows { get; } = [];

    /// <summary>What "+ Add source" offers first: the built-in rows that were removed (Discord too, running or not), each back in its place.</summary>
    public IReadOnlyList<Option> AddBuiltIns =>
        [.. AudioSettings.BuiltInSources().Where(b => _s.Audio.Sources.All(r => r.Kind != b.Kind))
            .Select(b => new Option(AudioRowView.NameOf(b), b, AudioRowView.GlyphOf(b)))];

    /// <summary>The apps open when "+ Add source" is pressed, minus the rows already there (<see cref="OpenApps"/> leaves Discord out: a built-in row).</summary>
    public IReadOnlyList<Option> AddAudioApps =>
        [.. OpenApps().Where(a => _s.Audio.Sources.All(r => !string.Equals(r.Target, a.Value, StringComparison.OrdinalIgnoreCase)))
            .Select(a => new Option(a.Name, a))];

    /// <summary>The apps open now (<see cref="App.RunningApps.Now"/>), read each time; tests set their own.</summary>
    internal static Func<IReadOnlyList<NameValue>> OpenApps = App.RunningApps.Now;

    public IReadOnlyList<Option> AddAudioDevices =>
        [.. (_caps?.Mics ?? []).Where(m => m.Value != "default" && _s.Audio.Sources.All(r => DeviceOf(r) != m.Value))
            .Select(m => new Option(Text.Ltr(m.Name), m))];

    /// <summary>What "+ Add source" offers among the playback devices, each not already a row (the one every app plays on too: its row says it takes their sound).</summary>
    public IReadOnlyList<Option> AddAudioOutputs =>
        [.. (_caps?.Speakers ?? []).Where(d => d.Value != "default" && _s.Audio.Sources.All(r => r.Target != d.Value))
            .Select(d => new Option(Text.Ltr(d.Name), d))];

    ICommand? _addAppCommand, _addDeviceCommand, _addOutputCommand, _removeRowCommand, _addBuiltInCommand;
    public ICommand AddBuiltInCommand => _addBuiltInCommand ??= new RelayCommand(p => AddRow((AudioSource)p!));
    public ICommand AddAudioAppCommand => _addAppCommand ??= new RelayCommand(p => AddAudioApp((NameValue)p!));
    public ICommand AddAudioDeviceCommand => _addDeviceCommand ??= new RelayCommand(p => AddAudioDevice((NameValue)p!));
    public ICommand AddAudioOutputCommand => _addOutputCommand ??= new RelayCommand(p => AddAudioOutput((NameValue)p!));
    public ICommand RemoveAudioRowCommand => _removeRowCommand ??= new RelayCommand(p => RemoveAudioRow((AudioRowView)p!));

    public void AddAudioApp(NameValue app) =>
        AddRow(new AudioSource { Id = "app:" + app.Value.ToLowerInvariant(), Kind = AudioSourceKind.App, Target = app.Value, Label = app.Name });

    public void AddAudioDevice(NameValue device) => AddDeviceRow(device, AudioSourceKind.Input, "input:");

    public void AddAudioOutput(NameValue device) => AddDeviceRow(device, AudioSourceKind.Output, "output:");

    void AddDeviceRow(NameValue device, AudioSourceKind kind, string prefix) => AddRow(new AudioSource
    {
        Id = prefix + Guid.NewGuid().ToString("N")[..8], Kind = kind, Target = device.Value, Label = device.Name,
    });

    void AddRow(AudioSource row)
    {
        var rows = _s.Audio.Sources;
        if (rows.Any(r => r.Id == row.Id))
            return;
        int at = rows.FindIndex(r => AudioSettings.Place(r.Kind) > AudioSettings.Place(row.Kind)); // above Other sounds
        Set(() => rows.Insert(at < 0 ? rows.Count : at, row));
        RebuildAudioRows();
    }

    public void RemoveAudioRow(AudioRowView row)
    {
        if (_s.Audio.Sources.Count < 2) // the last row stays
            return;
        Set(() => _s.Audio.Sources.Remove(row.Row));
        RebuildAudioRows();
    }

    void RebuildAudioRows()
    {
        AudioRows.Clear();
        if (_s.Audio.Layout == AudioLayout.Separate)
            foreach (var row in _s.Audio.Sources)
                AudioRows.Add(new AudioRowView(row, ChangeRow, _s.Audio.Sources.Count > 1, DevicesFor, DeviceOf, SwitchDevice,
                    id => TrackPlanner.TrackOf(_s.Audio, id)));
        RefreshAudioRowStates();
        Raise(nameof(SystemDeviceWarning), nameof(MicDeviceWarning), nameof(CaptureWarning)); // the add menus are read as they open
    }

    /// <summary>
    /// A row's change. A volume, mute or delay is heard at once, saved with the live changes (the row shows it itself); the
    /// rest (name, device, track, filters, the game row's app) waits for Save.
    /// </summary>
    void ChangeRow(Action change, bool live)
    {
        if (live)
        {
            SetLive(change);
            RefreshAudioRowStates(); // a mute can end a row's note
            return;
        }
        Set(change);
        RefreshAudioRowStates(); // a new device or name can change a warning
        foreach (var row in AudioRows)
            row.Refresh(); // every automatic track may have shifted
    }

    /// <summary>The device a row records: the microphone's is the one microphone setting.</summary>
    string DeviceOf(AudioSource row) => row.Kind == AudioSourceKind.Microphone ? _s.Audio.MicDevice : row.Target;

    /// <summary>The devices a row can switch to: recording devices (playback for an output row), none another row has, its own kept.</summary>
    IReadOnlyList<Option> DevicesFor(AudioSource row)
    {
        string own = DeviceOf(row);
        var taken = _s.Audio.Sources.Where(r => r != row).Select(DeviceOf).Where(d => d != own).ToHashSet();
        return [.. (row.Kind == AudioSourceKind.Output ? Speakers : Mics)
            .Where(o => (string)o.Value == own || (!taken.Contains((string)o.Value) && ((string)o.Value != "default" || row.Kind == AudioSourceKind.Microphone)))];
    }

    void SwitchDevice(AudioSource row, string id)
    {
        if (row.Kind == AudioSourceKind.Microphone)
            ChangeRow(() => _s.Audio.SelectMic(id), false);
        else if ((_caps?.Mics ?? []).Concat(_caps?.Speakers ?? []).FirstOrDefault(d => d.Value == id) is { } device)
            ChangeRow(() => { row.Target = id; row.Label = device.Name; }, false);
    }

    /// <summary>
    /// Each row the engine captures says why it hears nothing (no game yet, the app closed, nothing playing, or its app
    /// heard on a device row: which one), or that its app's sound cannot be captured. A row the engine does not have (not
    /// saved yet, sound recorded together, the engine off) says nothing. A row of the device Windows plays every app on
    /// says every app playing on it is recorded there instead of on its own row. A row that can record what another row records too (a mixer's whole mix
    /// as a recording device, or its app that plays every app again) says so in one line (<see cref="AudioRowView.Warning"/>), only while it and
    /// another row are unmuted: a muted row records nothing twice.
    /// </summary>
    void RefreshAudioRowStates()
    {
        var quiet = _status?.Engine?.QuietAudioRows;
        var heardOn = _status?.Engine?.AudioRowsHeardOn;
        var failed = _status?.Engine?.FailedAudioRows;
        var saved = SavedRowIds();
        string? DeviceRowName(string device) => _s.Audio.Sources.FirstOrDefault(r => r.Kind == AudioSourceKind.Output && r.Target == device)?.Label;
        // Default is the device Windows gives: a row on that device records the same voice
        string? Heard(AudioSource r) => r.Kind == AudioSourceKind.Microphone ? MicChoice.Heard(_s.Audio.MicDevice, _caps?.MicFacts, _caps?.Mics ?? [], _caps?.DefaultMic)
            : r.Kind == AudioSourceKind.Input ? r.Target : null;
        static bool On(AudioRowView v) => !v.Row.Muted;
        bool BesideAnother(AudioRowView view) => On(view) && AudioRows.Any(v => v != view && On(v));
        var onDevice = AudioRows.Where(On).Select(v => (View: v, Device: Heard(v.Row))).Where(x => !string.IsNullOrEmpty(x.Device) && x.Device != "default").ToLookup(x => x.Device!, x => x.View);
        AudioRowView? Twin(AudioRowView view) => On(view) && Heard(view.Row) is { } d ? onDevice[d].FirstOrDefault(v => v != view) : null;
        foreach (var view in AudioRows)
        {
            if (view.Row.Kind == AudioSourceKind.OtherSounds) // an app made a row of its own is no longer Other sounds'
                // the status says which apps are listed; the switch is the settings' (the engine reads a change on its next look)
                view.SetApps([.. (_status?.Engine?.OtherApps ?? []).Where(a => _s.Audio.Sources.All(r => !string.Equals(r.Target, a.Name, StringComparison.OrdinalIgnoreCase)))
                        .Select(a => a with { Recorded = !_s.Audio.LeavesOut(a.Name) })],
                    a => new OtherAppView(a.Name, a.Recorded, LeaveOut, name => AddAudioApp(new NameValue(name, name))));
            view.SetWarning(view.Row.Kind switch
            {
                AudioSourceKind.Microphone or AudioSourceKind.Input when Twin(view) is { } twin => Text.Format("audio.rowSameDevice", twin.Name),
                AudioSourceKind.Output when _caps?.DefaultSpeaker is { } main && view.Row.Target == main => Text.Get("audio.outputIsDefault"), // first: it holds more than a mix
                // a recording device only: a playback one of the same name ("Speakers (… Main Stereo)") holds what apps play there, not the voice
                AudioSourceKind.Input when VirtualAudio.WholeMixOf(view.Row.Label) != null && BesideAnother(view) => Text.Format("audio.rowWholeMix", view.Name),
                AudioSourceKind.App when VirtualAudio.PlaysEveryAppAgain(view.Row.Target) && BesideAnother(view) => Text.Format("audio.rowMixerApp", view.Name),
                _ => "",
            });
            view.SetCaptureFailed(saved.Contains(view.Id) && failed?.Contains(view.Id) == true);
            view.SetState(!saved.Contains(view.Id) ? Text.Get("audio.startsAfterSave") // the engine has no such source until Save
                : view.CaptureFailed ? Text.Get("audio.captureFailed")
                : quiet == null || !quiet.Contains(view.Id) ? ""
                : heardOn?.GetValueOrDefault(view.Id) is { } device && DeviceRowName(device) is { } name ? Text.Format("audio.heardOnRow", Shown(name))
                : view.Row.Kind switch
                {
                    AudioSourceKind.Game => Text.Get("audio.waitingGame"),
                    AudioSourceKind.OtherSounds => Text.Get("audio.nothingPlaying"),
                    _ when view.Row.Kind.IsDevice() => "",
                    _ => Text.Get("audio.notRunning"),
                });
        }
    }

    /// <summary>
    /// An app left out of Other sounds or put back: heard at once like a volume. A mixer app starts left out, so putting
    /// one back is remembered (<see cref="AudioSettings.OtherKeptIn"/>), and leaving one out forgets that.
    /// </summary>
    void LeaveOut(string exe, bool recorded) => SetLive(() =>
    {
        var audio = _s.Audio;
        audio.OtherLeftOut = [.. audio.OtherLeftOut.Where(e => !string.Equals(e, exe, StringComparison.OrdinalIgnoreCase))];
        audio.OtherKeptIn = [.. audio.OtherKeptIn.Where(e => !string.Equals(e, exe, StringComparison.OrdinalIgnoreCase))];
        if (!recorded)
            audio.OtherLeftOut.Add(exe);
        else if (VirtualAudio.IsMixerApp(exe))
            audio.OtherKeptIn.Add(exe);
    });

    /// <summary>The rows of the saved settings (what the engine records), read again only when they were saved again.</summary>
    HashSet<string> SavedRowIds()
    {
        if (_savedRows is not { } known || !ReferenceEquals(known.Json, _savedJson))
            _savedRows = known = (_savedJson, _savedJson.Length == 0 ? [] : Settings.SettingsStore.Deserialize(_savedJson).Audio.Sources.Select(r => r.Id).ToHashSet());
        return known.Ids;
    }

    (string Json, HashSet<string> Ids)? _savedRows;

    /// <summary>These settings as if loaded from disk (tests and renders), the rows with them.</summary>
    internal void SeedSettings(AppSettings settings)
    {
        _s = settings;
        _savedJson = Settings.SettingsStore.Serialize(_s);
        IsDirty = false;
        RebuildAudioRows();
        RebuildColourRows();
        RaiseAll();
    }

    ICommand? _useTogetherCommand;

    /// <summary>A row whose app's sound cannot be captured offers all PC sound together (the layout card's own change).</summary>
    public ICommand UseTogetherCommand => _useTogetherCommand ??= new RelayCommand(_ => AudioLayout = AudioLayout.Together);

    /// <summary>
    /// The Smart Save page: the microphone it hears (<see cref="MicChoice.Opened"/>; Default named as the device Windows
    /// gives), so a wrong one does not look like Smart Save hearing badly. "" while the engine is off: the line hides.
    /// </summary>
    public string VoiceListensTo =>
        _caps?.Mics is { } mics && MicChoice.Heard(_s.Audio.MicDevice, _caps.MicFacts, mics, _caps.DefaultMic) is { } id
        && mics.FirstOrDefault(m => m.Value == id) is { } mic ? Text.Format("voice.listensTo", Shown(mic.Name)) : "";

    /// <summary>
    /// The microphone the editor records a voice-over from: the one the recorder opens (<see cref="MicChoice.Heard"/>), by its
    /// id; null: Default while the engine is off, so the one Windows gives.
    /// </summary>
    public string? VoiceOverMic => MicChoice.Heard(_s.Audio.MicDevice, _caps?.MicFacts, _caps?.Mics ?? [], _caps?.DefaultMic);

    ICommand? _showAudioCommand;

    /// <summary>The microphone line on the Smart Save page opens the Audio page, where it is chosen.</summary>
    public ICommand ShowAudioCommand => _showAudioCommand ??= new RelayCommand(_ => NavigateRequested?.Invoke("audio"));

    /// <summary>The recorded microphone without background noise (<see cref="AudioSettings.NoiseSuppression"/>).</summary>
    public bool NoiseSuppression { get => _s.Audio.NoiseSuppression; set => Set(() => _s.Audio.NoiseSuppression = value); }
}
