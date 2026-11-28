using System.IO;
using System.Windows.Input;
using System.Windows.Threading;
using Kairos.App;
using Kairos.Engine.Audio;
using Kairos.Engine.Edit;
using Kairos.Engine.Share;

namespace Kairos.Ui.Edit;

public sealed partial class EditorViewModel
{
    // ---------------------------------------------------------------- voice-over (Advanced: Record in the tool row and the Sound tab)

    /// <summary>The count before the microphone records, and how much of the edit's own sound is heard meanwhile.</summary>
    public const int RecordCountFrom = 3;
    public const double RecordListening = 0.2;

    readonly IMicRecorder? _mic;
    DispatcherTimer? _recordTimer;
    int _recordCount;
    bool _recording;
    double _recordFrom;
    /// <summary>How much the microphone had recorded when the picture began to move (under 0: it has not yet).</summary>
    double _recordLead = -1;
    /// <summary>The microphone is being opened; the count's last number shows until it answers.</summary>
    bool _opening;
    ICommand? _recordVoice, _addTake;

    /// <summary>
    /// Opens the microphone off the window's thread (Windows takes seconds over a Bluetooth one, and a window that waits
    /// that long is "Not responding"); what follows runs back on the window's thread. Tests: at once, or when they say.
    /// </summary>
    internal Func<Action, Task> MicOpens { get; init; } = Task.Run;

    /// <summary>The count on show before recording starts (3, 2, 1; 0: not counting).</summary>
    public int RecordCount => _recordCount;
    public bool IsCountingIn => _recordCount > 0;
    /// <summary>The microphone records while the edit plays.</summary>
    public bool IsRecordingVoice => _recording;
    /// <summary>Where on the edit's time the take being recorded began (its bar grows from there to the playhead).</summary>
    public double RecordFrom => _recordFrom;
    /// <summary>Record's icon: pressed again while it counts or records, it stops.</summary>
    public string RecordGlyph => IsCountingIn || IsRecordingVoice ? "stop" : "microphone";
    /// <summary>How long the take is so far, and how loud the microphone is (0..1).</summary>
    public string RecordTime => TimeText.Clock(_mic?.Seconds ?? 0, tenths: true);
    public double RecordLevel => _recording ? _mic!.Level : 0;

    /// <summary>
    /// Record voice-over: a count of three, then the microphone records while the edit plays from the playhead with its own
    /// sound turned down; pressed again (or at the edit's end) it stops and the take lands where it began.
    /// </summary>
    public ICommand RecordVoiceCommand => _recordVoice ??= new RelayCommand(_ =>
    {
        if (IsCountingIn || IsRecordingVoice)
        {
            StopRecording();
            return;
        }
        PlayRequested?.Invoke(false); // it starts from where the playhead stands
        _recordCount = RecordCountFrom;
        if (_recordTimer == null)
        {
            _recordTimer = new DispatcherTimer(DispatcherPriority.Normal);
            _recordTimer.Tick += (_, _) => RecordTick();
        }
        _recordTimer.Interval = TimeSpan.FromSeconds(1);
        _recordTimer.Start();
        RaiseRecording();
    }, _ => _mic != null && HasTimeline && !_saving && !_captionsBusy && (!_opening || IsCountingIn) // called off while it opens: again once it has answered
           && _draft == null); // a take made while "Continue your last edit?" waits would land in the folder Start over deletes

    /// <summary>
    /// A second of the count went by (after 1 the microphone opens, the 1 on show until it has; then the edit plays), or a
    /// moment of the recording (its time and level show; a microphone gone ends it).
    /// </summary>
    internal void RecordTick()
    {
        if (_recordCount > 1)
        {
            _recordCount--;
            RaiseRecording();
        }
        else if (_recordCount == 1)
        {
            if (!_opening)
                StartTake();
        }
        else if (_recording)
        {
            if (_mic!.Ended)
            {
                // Unplugged, its headset switched off: what it recorded lands, and the note says the microphone is gone.
                StopRecording();
                CaptionsStatus = Text.Get("editor.voice.noMic");
                return;
            }
            Raise(nameof(RecordTime));
            Raise(nameof(RecordLevel));
        }
    }

    async void StartTake()
    {
        try
        {
            string folder = EditDraft.TakesFolder(_draftFolder, OriginalSource);
            Directory.CreateDirectory(folder);
            int last = Takes.Select(TakeNumber).DefaultIfEmpty(0).Max();
            string file = Path.Combine(folder, FormattableString.Invariant($"{last + 1}.wav"));
            _opening = true;
            _recordTimer?.Stop(); // no tick while it opens
            try
            {
                await MicOpens(() => _mic!.Start(file));
            }
            finally
            {
                _opening = false;
            }
        }
        catch (MicException e)
        {
            NoTake(Text.Get(e.Blocked ? "editor.voice.blocked" : "editor.voice.noMic"));
            return;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            NoTake(UserErrors.Line(e, "error.generic", "voice-over"));
            return;
        }
        if (_recordCount == 0)
        {
            // Called off while it opened (pressed again, the editor closed): nothing is recorded, its file goes.
            if (_mic!.Stop() is { } unused)
                ClipTranscoder.TryDelete(unused);
            CommandManager.InvalidateRequerySuggested();
            return;
        }
        _recordCount = 0;
        _recordFrom = PlayheadOutput >= Project.OutputDuration - 0.05 ? 0 : PlayheadOutput; // at the end, playing starts over (EditorPlayback)
        (_recording, _recordLead) = (true, -1);
        _recordTimer!.Interval = TimeSpan.FromMilliseconds(100);
        _recordTimer.Start();
        RaiseRecording(); // the preview turns the edit's sound down before it plays
        PlayRequested?.Invoke(true);
    }

    /// <summary>Nothing records: the tool row's note says why for a moment, and nothing is added.</summary>
    void NoTake(string why)
    {
        _recordTimer?.Stop();
        _recordCount = 0;
        CaptionsStatus = why;
        RaiseRecording();
    }

    /// <summary>Stop, the edit's end, a move of the playhead, or the editor closing: the count is called off, or the take lands.</summary>
    public void StopRecording()
    {
        _recordTimer?.Stop();
        if (_recordCount > 0)
        {
            _recordCount = 0;
            RaiseRecording();
            return;
        }
        if (!_recording)
            return;
        string? file = _mic!.Stop();
        double seconds = _mic.Seconds;
        _recording = false;
        RaiseRecording();
        PlayRequested?.Invoke(false);
        if (file == null)
            return;
        AddTake(file, _recordFrom, seconds, Math.Max(0, _recordLead));
        Raise(nameof(Takes));
    }

    /// <summary>The playhead moved: the first time while recording, the picture has begun to play and the take begins here.</summary>
    void NoteRecordLead()
    {
        if (_recording && _recordLead < 0)
            _recordLead = _mic!.Seconds;
    }

    /// <summary>Shows a recording begun at <paramref name="from"/> with the playhead at <paramref name="now"/>; nothing records or plays (the render harness).</summary>
    internal void ShowRecording(double from, double now)
    {
        (_recordFrom, _recording) = (from, true);
        PlayheadOutput = now;
        RaiseRecording();
    }

    void RaiseRecording()
    {
        foreach (string name in new[] { nameof(RecordCount), nameof(IsCountingIn), nameof(IsRecordingVoice), nameof(RecordGlyph), nameof(RecordTime), nameof(RecordLevel) })
            Raise(name);
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>
    /// A take from <paramref name="at"/> on (the edit's time; past the edit's end it is cut there), one step to undo: on the
    /// Voice-over track when that is free then, else on another of that name under the sounds.
    /// </summary>
    /// <param name="from">Seconds into its file it starts at (what was recorded before the picture moved is skipped).</param>
    void AddTake(string file, double at, double seconds, double from = 0)
    {
        if (seconds - from <= 0 || at >= Project.OutputDuration)
            return;
        var take = new SoundItem(Guid.NewGuid(), at, Math.Min(at + seconds - from, Project.OutputDuration), file, from) { FileSeconds = seconds, Kind = SoundKind.Voice };
        string name = Text.Get("editor.voice.track");
        var p = TrackedProject;
        var track = p.Tracks.FirstOrDefault(t => t.Family == TrackFamily.Sound && t.Name == name && !t.Locked
            && !p.Items.Any(i => i.Track == t.Id && i.Start < take.End - 1e-9 && take.Start < i.End - 1e-9));
        if (track == null)
            p = p with { Tracks = [.. p.Tracks, track = new EditTrack(Guid.NewGuid(), TrackFamily.Sound) { Name = name }] };
        Apply(p.With(take with { Track = track.Id }));
    }

    /// <summary>This draft's takes, the first recorded first (the Sound tab's Recorded).</summary>
    public IReadOnlyList<string> Takes
    {
        get
        {
            try
            {
                string folder = EditDraft.TakesFolder(_draftFolder, OriginalSource);
                return Directory.Exists(folder) ? [.. Directory.GetFiles(folder, "*.wav").Where(f => TakeNumber(f) > 0).OrderBy(TakeNumber)] : [];
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return []; // the clip is gone or cannot be read: it has no draft, so no takes
            }
        }
    }

    /// <summary>A take's number, as its file is named (0: not one of ours).</summary>
    internal static int TakeNumber(string file) => int.TryParse(Path.GetFileNameWithoutExtension(file), out int n) && n > 0 ? n : 0;

    /// <summary>A take's tile: that take again from the playhead on (parameter: its file).</summary>
    public ICommand AddTakeCommand => _addTake ??= new RelayCommand(p =>
    {
        try
        {
            AddTake((string)p!, PlayheadOutput, ClipTranscoder.SoundSeconds((string)p!));
        }
        catch (ShareException)
        {
            // Not a sound we can read (its file is gone): nothing is added.
        }
    }, _ => _draft == null); // the takes listed then are the draft's on offer: Start over would delete the one added
}
