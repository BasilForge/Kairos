using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Kairos.App;
using Kairos.Engine.Edit;

namespace Kairos.Ui.Edit;

public enum EditorMode { Library, Share }

/// <summary>What a press on the picture does: choose and move things (None), or draw lines, a shape, a blur box, a crop.</summary>
public enum EditMode { None, Draw, Shapes, Blur, Crop, Zoom, Transitions }

/// <summary>What a whole-row choice takes (Shift-click ranges, Ctrl+A): the clip's parts, or the items of one kind (captions and
/// typed texts are all texts); each item still has a layer of its own (<see cref="Layers.Build"/>).</summary>
public enum TimelineRow { Video, Text, Draw, Shapes, Sound }

/// <summary>What the inspector shows: the edit's facts (Advanced, nothing chosen on a clip), the whole clip, the chosen parts or
/// items, or the brush of a mode.</summary>
public enum InspectorPage { Clip, Part, Track, Text, Line, Shape, Blur, Mixed, Crop, Transition, Image, Facts, Effect, VideoItem }

/// <summary>One line of the facts page: what it is and its value.</summary>
public sealed record Fact(string Label, string Value);

/// <summary>
/// The editor's state: the edit with its undo history, what is chosen (items, or parts of the clip), the mode a press on
/// the picture is in, and the playhead. The inspector shows the chosen things' own settings and a change applies to all
/// of them, only what was changed; with nothing chosen it shows the whole clip. The primary button saves: it asks how
/// (<see cref="SaveAsked"/>) and the editor stays, showing the progress, until the edit is written.
/// </summary>
public sealed partial class EditorViewModel : INotifyPropertyChanged
{
    readonly EditHistory _history;
    readonly double _aspect;
    readonly List<Guid> _ids = [];
    readonly List<int> _parts = [];
    /// <summary>Where a Shift-click's range starts: the item or part last chosen by itself.</summary>
    Guid? _anchor;
    int _partAnchor = -1;
    /// <summary>What Ctrl+C copied (pasted with Ctrl+V).</summary>
    IReadOnlyList<EditItem> _clipboard = [];
    EditMode _mode;
    double _playhead, _zoom = 1;
    string? _lastAmend;

    /// <param name="captions">What the Captions button uses (none: no button).</param>
    /// <param name="layout">The clip's sound tracks (none: read from <paramref name="audioStreams"/> as a clip without names).</param>
    /// <param name="pictureWidth">A picture's own width in pixels (the transform fields' numbers); 0: a clip, or not known.</param>
    /// <param name="mic">What records a voice-over (none: Record is off).</param>
    public EditorViewModel(EditProject start, bool isPicture, EditorMode mode, double aspect, int audioStreams, ICaptionMaker? captions = null,
        Engine.Audio.TrackLayout? layout = null, int sourceWidth = 0, double sourceFps = 0, string? cameraFile = null, int pictureWidth = 0,
        Engine.Audio.IMicRecorder? mic = null)
    {
        _mic = mic;
        _openedMarkers = start.Markers;
        _pictureWidth = pictureWidth;
        CameraFile = cameraFile;
        _sourceFps = sourceFps;
        OriginalSource = start.Source;
        _originalDuration = start.Duration;
        SourceWidth = sourceWidth;
        Layout = layout ?? Engine.Audio.TrackLayout.Of([], audioStreams);
        _captions = captions;
        _history = new EditHistory(start);
        _history.Changed += () =>
        {
            Prune(); // after an undo, what is gone is no longer chosen
            DropUnreachableWorkFiles();
            DraftChanged();
            LoadStyle();
            RaiseAll();
            CommandManager.InvalidateRequerySuggested();
        };
        IsPicture = isPicture;
        Mode = mode;
        _aspect = aspect;
        HasSeparateTracks = Layout.PartitionTracks.Count > 0;
        // The clip's own tracks by name and mark, for the clip and for a part; a one-track clip's part: its whole sound. An
        // added app's track (or the shared one) finds its program among the Audio rows (read only for a clip that has one).
        IReadOnlyList<Kairos.Settings.AudioSource> sources = Layout.PartitionTracks.Any(t => Layout.Roles[t] is Engine.Audio.TrackRole.App or Engine.Audio.TrackRole.Shared)
            ? Kairos.Settings.SettingsStore.Load(Kairos.Settings.SettingsStore.DefaultPath).Audio.Sources : [];
        var own = HasSeparateTracks
            ? Layout.PartitionTracks.Select((t, j) => (j, Name: SoundNames.Name(Layout.Roles[t], Layout.Labels[t]), Icon: SoundNames.Glyph(Layout.Roles[t]),
                Mark: TrackLogos.Mark(Layout.Roles[t], Layout.Labels[t], sources))).ToList()
            : [];
        ClipTracks = [.. own.Select(t => new SoundTrackView(this, t.j, t.Name, t.Icon, t.Mark, part: false))];
        PartTracks = HasSeparateTracks ? [.. own.Select(t => new SoundTrackView(this, t.j, t.Name, t.Icon, t.Mark, part: true))]
            : [new SoundTrackView(this, 0, Text.Get("editor.allSound"), SoundNames.Glyph(Engine.Audio.TrackRole.Mix), null, part: true)];
        HasSound = audioStreams > 0;
        TextSwatches = Swatches(hex => TextColor = hex, _textColor);
        PenSwatches = Swatches(hex => PenColor = hex, _penColor);
        ShapeSwatches = Swatches(hex => ShapeColor = hex, _shapeColor);
        MixedSwatches = Swatches(hex => MixedColor = hex, "");
        Fonts = TextFonts.ForLanguage(Text.Language).Select(f => new FontChoice(f, key => TextFont = key)).ToList();
        Looks = Enum.GetValues<ColourLook>().Select(l => new LookChoice(l, Text.Get($"editor.look.{l.ToString().ToLowerInvariant()}"),
            look => LookCommand!.Execute(look))).ToList();
        PartLooks = Enum.GetValues<ColourLook>().Select(l => new LookChoice(l, Text.Get($"editor.look.{l.ToString().ToLowerInvariant()}"),
            look => Apply(Project.WithParts(_parts, k => k with { Look = look, LookStrength = 1 })))).ToList();
        Speeds = SpeedSteps.Select(s => new SpeedChoice(s, v => Apply(Project.WithParts(_parts, k => k with { Speed = v })))).ToList();
        ClipSpeeds = SpeedSteps.Select(s => new SpeedChoice(s, v => ClipSpeed = v)).ToList();
        RefreshChoices();

        UndoCommand = new RelayCommand(_ => Step(_history.Undo), _ => _history.CanUndo);
        RedoCommand = new RelayCommand(_ => Step(_history.Redo), _ => _history.CanRedo);
        // Save asks how (a new copy or in place of the original), from the Library and the share panel alike.
        // Not while auto captions are being made: they landed during the save, left out of the file, and the save deleted
        // the draft that held them (review 2026-11-14).
        PrimaryCommand = new RelayCommand(_ =>
        {
            DropEmptyTexts(chosenToo: true); // an empty text shows nothing: it is not saved
            if (!Project.IsUnchanged)
                SaveAsked?.Invoke();
        }, _ => !Project.IsUnchanged && !_saving && !_captionsBusy && !_recording && _recordCount == 0);
        CancelSaveCommand = new RelayCommand(_ => _cancelSave?.Invoke(), _ => _saving && !_saveDone && _saveError.Length == 0);
        BackToEditingCommand = new RelayCommand(_ => EndSaving());
        CloseCommand = new RelayCommand(_ =>
        {
            if (_saving)
                return; // the edit is being written: the editor stays until it is
            DropEmptyTexts(chosenToo: true); // an empty text is no change to keep
            // Back or Esc: changes are only thrown away when the user says so.
            if (Project.IsUnchanged)
                Closed?.Invoke();
            else
                AskingDiscard = true;
        });
        DiscardCommand = new RelayCommand(_ =>
        {
            AskingDiscard = false;
            Closed?.Invoke();
        });
        KeepEditingCommand = new RelayCommand(_ => AskingDiscard = false);
        ResetCommand = new RelayCommand(_ => AskingReset = true, _ => !Project.IsUnchanged && !_saving);
        ConfirmResetCommand = new RelayCommand(_ =>
        {
            AskingReset = false;
            // One step: Ctrl+Z brings every edit back. The markers stay: they are no edit of the clip.
            Apply(EditProject.For(OriginalSource, _originalDuration) with { Pointer = Project.Pointer, Markers = Project.Markers });
        });
        CancelResetCommand = new RelayCommand(_ => AskingReset = false);
        SplitCommand = new RelayCommand(_ => Split(), _ => HasTimeline);
        DeleteCommand = new RelayCommand(_ => DeleteChosen(), _ => ChosenMarker != null || _ids.Count > 0 || (_parts.Count > 0 && Project.Kept.Count > _parts.Count));
        LookCommand = new RelayCommand(p => Apply(Project.WithLook((ColourLook)p!))); // every part takes it
        ShortcutsCommand = new RelayCommand(_ => ShowingShortcuts = !ShowingShortcuts);
        CloseShortcutsCommand = new RelayCommand(_ => ShowingShortcuts = false);
        CropRatioCommand = new RelayCommand(p => Crop(p as string ?? "free"));
        AddTextCommand = new RelayCommand(_ => AddText());
        DrawCommand = new RelayCommand(_ => Toggle(EditMode.Draw));
        ShapesCommand = new RelayCommand(_ => Toggle(EditMode.Shapes));
        BlurCommand = new RelayCommand(_ => Toggle(EditMode.Blur));
        CropCommand = new RelayCommand(_ => Toggle(EditMode.Crop), _ => IsPicture);
        ZoomCommand = new RelayCommand(_ => Toggle(EditMode.Zoom), _ => CanZoom);
        RemoveZoomCommand = new RelayCommand(_ => Apply(Project.WithParts(_parts, k => k with { Zoom = null })), _ => PartZoomed);
        ModeDoneCommand = new RelayCommand(_ => EditMode = EditMode.None);
        PlaceCommand = new RelayCommand(p => TextPlace = p as string ?? "bottom");
        CaptionsCommand = new RelayCommand(_ =>
        {
            // Every press opens the one panel: what captions do, the language, the clip's tracks, and the download when
            // something is not here. With captions there it is where their tracks are turned off and on, and making them
            // again is asked about first (a press by mistake must not throw edits away).
            _remaking = false;
            ShowingIntro = true;
        }, _ => CanCaption && !CaptionsBusy);
        RecaptionCommand = new RelayCommand(_ =>
        {
            AskingRecaption = false;
            if (_captions!.Ready(CaptionLanguage))
                CaptionsTask = MakeCaptions(); // that was the question: no second one
            else
            {
                // The engine or a model is not here (removed since, or Arabic chosen): the panel asks for the download.
                _remaking = true;
                ShowingIntro = true;
            }
        });
        KeepCaptionsCommand = new RelayCommand(_ => AskingRecaption = false);
        IntroStartCommand = new RelayCommand(_ =>
        {
            ShowingIntro = false;
            CaptionsTask = MakeCaptions();
        });
        NotNowCommand = new RelayCommand(_ => ShowingIntro = false);
        CancelCaptionsCommand = new RelayCommand(_ => CancelCaptions());
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    /// <summary>Save was pressed; the window asks "new copy or replace", then saves with <see cref="BeginSaving"/>.</summary>
    public event Action? SaveAsked;
    public event Action? Closed;
    /// <summary>Space: the window plays or pauses the preview.</summary>
    public event Action? PlayToggleRequested;
    /// <summary>L plays (true), K pauses (false); nothing when it already does.</summary>
    public event Action<bool>? PlayRequested;
    /// <summary>The user started moving the playhead (timeline click or drag, arrow key); playing waits for <see cref="SeekEnded"/>.</summary>
    public event Action? SeekStarted;
    public event Action? SeekEnded;
    /// <summary>A new text was added: the picture opens it for typing.</summary>
    public event Action<TextItem>? TypeRequested;

    /// <summary>How far an arrow key moves the playhead (s), and with Shift.</summary>
    const double SeekStep = 1, FineStep = 0.1;

    readonly double _sourceFps;

    /// <summary>One picture of a clip in seconds (a clip with no known rate: 60 a second).</summary>
    internal static double FrameStep(double fps) => 1 / (fps > 0 ? fps : 60);

    public void BeginSeek() => SeekStarted?.Invoke();

    public void EndSeek() => SeekEnded?.Invoke();

    public bool IsPicture { get; }
    /// <summary>The picture's width / height (where the preview places things): the clip's as it is turned.</summary>
    public double Aspect => Project.Turned.Quarter ? 1 / _aspect : _aspect;
    /// <summary>The clip's own width / height, as it is stored and decoded.</summary>
    internal double StoredAspect => _aspect;
    /// <summary>The clip's own width (0: not known).</summary>
    public int SourceWidth { get; }
    public EditorMode Mode { get; }
    public bool HasTimeline => !IsPicture;
    public bool HasSound { get; }
    /// <summary>Kairos's clips: game (track 2) and mic (track 3) each with its own slider; else one slider for all.</summary>
    public bool HasSeparateTracks { get; }

    /// <summary>The clip's sound tracks: the mix, and those an edit can set apart.</summary>
    public Engine.Audio.TrackLayout Layout { get; }
    public bool HasOneTrack => HasSound && !HasSeparateTracks;
    /// <summary>Screenshots can be cropped (clips keep their shape).</summary>
    public bool CanCrop => IsPicture;
    public string PrimaryLabel => Text.Get(IsPicture ? "editor.save" : "export.button");
    public string Title => System.IO.Path.GetFileNameWithoutExtension(OriginalSource);

    /// <summary>
    /// Under the title: the clip's height and rate and the edit's length, as the transport shows it ("1440p · 60 fps · 0:24"),
    /// or a picture's size ("2560 × 1440"); what is not known is left out.
    /// </summary>
    public string TitleNote
    {
        get
        {
            if (IsPicture)
                return _pictureWidth > 0 ? FormattableString.Invariant($"{_pictureWidth} × {Math.Round(_pictureWidth / _aspect)}") : "";
            var facts = new List<string>();
            if (SourceWidth > 0)
                facts.Add(FormattableString.Invariant($"{Math.Round(SourceWidth / _aspect)}p"));
            if (_sourceFps > 0)
                facts.Add(FormattableString.Invariant($"{Math.Round(_sourceFps)} ") + Text.Get("unit.fps"));
            facts.Add(TimeText.Clock(Project.OutputDuration));
            return string.Join(" · ", facts);
        }
    }

    public EditProject Project => _history.Current;

    /// <summary>Where the preview is, in seconds of the edited clip.</summary>
    public double PlayheadOutput
    {
        get => _playhead;
        set
        {
            double clamped = Math.Clamp(value, 0, Math.Max(0, Project.OutputDuration));
            if (Math.Abs(clamped - _playhead) < 1e-9)
                return;
            _playhead = clamped;
            NoteRecordLead();
            Raise();
            if (_mode == EditMode.Transitions)
                RaiseMotion(); // the page sets the cut nearest the playhead
            if (Posed is { Keys.Count: > 0 })
                RaisePose(); // a keyed value is another at another moment
        }
    }

    /// <summary>How much of the clip the timeline shows: 1 the whole clip, up to <see cref="MaxZoom"/> times closer.</summary>
    public double TimelineZoom
    {
        get => Math.Min(_zoom, MaxZoom);
        set
        {
            _zoom = Math.Clamp(value, 1, MaxZoom);
            Raise();
            Raise(nameof(TimelineZoomStep));
        }
    }

    /// <summary>The zoom slider's place, 0..1: each step zooms by the same factor, so a long replay's frames are reachable.</summary>
    public double TimelineZoomStep
    {
        get => Math.Log(TimelineZoom) / Math.Log(MaxZoom);
        set => TimelineZoom = Math.Pow(MaxZoom, Math.Clamp(value, 0, 1));
    }

    /// <summary>How close the timeline zooms: about 8 px a frame on a 600 px lane (a 20 min replay at 60 fps: 960), at least 20.</summary>
    public double MaxZoom => Math.Max(20, Project.OutputDuration * (_sourceFps > 0 ? _sourceFps : 60) * PixelsPerFrame / ReferenceLaneWidth);

    const double PixelsPerFrame = 8, ReferenceLaneWidth = 600;

    /// <summary>The clip's frame rate (0: not known).</summary>
    public double SourceFps => _sourceFps;

    // ---------------------------------------------------------------- mode

    /// <summary>What a press on the picture does now; a mode starts with nothing chosen.</summary>
    public EditMode EditMode
    {
        get => _mode;
        set
        {
            if ((value == EditMode.Crop && !IsPicture) || (value == EditMode.Zoom && !CanZoom))
                value = EditMode.None;
            if (_mode == value)
                return;
            _mode = value;
            _lastAmend = null;
            if (value == EditMode.Zoom)
            {
                _tabs[InspectorPage.Part] = InspectorTab.Zoom; // the zoom tool's own tab on the Video page
                ChooseParts(); // the chosen parts, or the one playing
            }
            else if (value != EditMode.None)
                ClearChoice();
            Raise();
            Raise(nameof(IsDrawMode));
            Raise(nameof(IsShapesMode));
            Raise(nameof(IsBlurMode));
            Raise(nameof(IsCropMode));
            Raise(nameof(IsZoomMode));
            Raise(nameof(IsTransitionsMode));
            RaisePage(); // ZoomShown too
        }
    }

    /// <summary>Zoom: the chosen parts keep their choice; with none, the one playing is chosen.</summary>
    void ChooseParts()
    {
        _ids.Clear();
        if (_parts.Count == 0 && Project.PartAt(PlayheadOutput) is >= 0 and var playing)
            _parts.Add(playing);
        ChoiceChanged();
    }

    /// <summary>Zoom (videos; pictures crop): the chosen parts zoom into an area drawn on the picture.</summary>
    public bool CanZoom => HasTimeline;
    public bool IsZoomMode => _mode == EditMode.Zoom;

    /// <summary>
    /// The chosen parts zoom into <paramref name="drawn"/> (0..1 of the picture), made the video's shape; none chosen (a press
    /// elsewhere let it go), the one playing (an area drawn did nothing, owner 2026-11-26).
    /// </summary>
    public void ZoomTo(System.Windows.Rect drawn)
    {
        if (_parts.Count == 0)
            ChooseParts();
        Apply(Project.WithParts(_parts, k => k with { Zoom = VideoZoom.Fit(drawn) }));
    }

    /// <summary>
    /// How close, from the Zoom sheet (1.5, 2, 3 times): the chosen parts (or the one playing) zoom around the area they zoom
    /// to now, or the picture's middle; the tool comes on, so the box can be dragged or drawn again.
    /// </summary>
    public ICommand ZoomLevelCommand => _zoomLevel ??= new RelayCommand(p =>
    {
        double side = 1 / Convert.ToDouble(p, System.Globalization.CultureInfo.InvariantCulture);
        EditMode = EditMode.Zoom;
        var (x, y) = FirstPart?.Zoom is { } now ? (now.X + now.Width / 2, now.Y + now.Height / 2) : (0.5, 0.5);
        ZoomTo(new System.Windows.Rect(x - side / 2, y - side / 2, side, side));
    }, _ => CanZoom);
    ICommand? _zoomLevel;

    /// <summary>Some chosen part zooms: Remove zoom shows.</summary>
    public bool PartZoomed => _parts.Any(i => i < Project.Kept.Count && Project.Kept[i].Zoom != null);

    /// <summary>While the Zoom tool is on: the first chosen part's area, drawn over the whole picture; null otherwise.</summary>
    public System.Windows.Rect? ZoomShown => IsZoomMode ? FirstPart?.Zoom : null;

    public bool IsDrawMode => _mode == EditMode.Draw;
    public bool IsShapesMode => _mode == EditMode.Shapes;
    public bool IsBlurMode => _mode == EditMode.Blur;
    public bool IsCropMode => _mode == EditMode.Crop;

    void Toggle(EditMode mode) => EditMode = _mode == mode ? EditMode.None : mode;

    // ---------------------------------------------------------------- what is chosen

    /// <summary>The chosen items as they are now, in the order they were chosen.</summary>
    public IReadOnlyList<EditItem> SelectedItems =>
        _ids.Select(id => Project.Items.FirstOrDefault(i => i.Id == id)).OfType<EditItem>().ToList();

    /// <summary>The chosen parts (indices into the kept parts).</summary>
    public IReadOnlyList<int> SelectedParts => _parts;

    /// <summary>The one chosen item (the picture shows its corners), or null with none or several.</summary>
    public EditItem? SelectedItem
    {
        get => _ids.Count == 1 ? Project.Items.FirstOrDefault(i => i.Id == _ids[0]) : null;
        set
        {
            if (value == null)
                ClearChoice();
            else
                Select(value);
        }
    }

    public bool IsChosen(EditItem item) => _ids.Contains(item.Id);

    public bool IsPartChosen(int index) => _parts.Contains(index);

    /// <summary>Chooses an item; with <paramref name="add"/> (Shift or Ctrl) it joins the chosen ones, or leaves them.</summary>
    public void Select(EditItem item, bool add = false)
    {
        _parts.Clear();
        if (!add)
            _ids.Clear();
        if (add && _ids.Remove(item.Id))
        {
            // taken out again
        }
        else
        {
            _ids.Add(item.Id);
            _anchor = item.Id;
        }
        if (_mode != EditMode.Crop)
            _mode = EditMode.None;
        ChoiceChanged();
    }

    /// <summary>Chooses a part of the clip (its speed and sound show); with <paramref name="add"/> it joins the others.</summary>
    public void SelectPart(int index, bool add = false)
    {
        if (index < 0 || index >= Project.Kept.Count)
            return;
        _ids.Clear();
        if (!add)
            _parts.Clear();
        if (!(add && _parts.Remove(index)))
        {
            _parts.Add(index);
            _partAnchor = index;
        }
        if (_mode != EditMode.Zoom) // Zoom works on parts: choosing another keeps it
            _mode = EditMode.None;
        ChoiceChanged();
    }

    /// <summary>Shift-click: every item of the row from the one chosen before to this one (another row: this one alone).</summary>
    public void SelectRange(EditItem item)
    {
        if (_anchor is not { } anchorId || Project.Items.FirstOrDefault(i => i.Id == anchorId) is not { } anchor || RowOf(anchor) != RowOf(item))
        {
            Select(item);
            return;
        }
        double from = Math.Min(anchor.Start, item.Start), to = Math.Max(anchor.Start, item.Start);
        _parts.Clear();
        _ids.Clear();
        _ids.AddRange(Project.Items.Where(i => RowOf(i) == RowOf(item) && i.Start >= from - 1e-9 && i.Start <= to + 1e-9).OrderBy(i => i.Start)
            .Select(i => i.Id));
        _mode = EditMode.None;
        ChoiceChanged();
    }

    /// <summary>Shift-click on a part: every part from the one chosen before to this one.</summary>
    public void SelectPartRange(int index)
    {
        if (_partAnchor < 0 || _partAnchor >= Project.Kept.Count || index < 0 || index >= Project.Kept.Count)
        {
            SelectPart(index);
            return;
        }
        _ids.Clear();
        _parts.Clear();
        _parts.AddRange(Enumerable.Range(Math.Min(_partAnchor, index), Math.Abs(_partAnchor - index) + 1));
        _mode = EditMode.None;
        ChoiceChanged();
    }

    /// <summary>Exactly these items are chosen (a box dragged over the timeline, pasted copies).</summary>
    public void SetChoice(IEnumerable<EditItem> items)
    {
        _parts.Clear();
        _ids.Clear();
        _ids.AddRange(items.Select(i => i.Id).Distinct());
        _mode = EditMode.None;
        ChoiceChanged();
    }

    /// <summary>Ctrl+A: every item (with none, every part).</summary>
    public void SelectAll()
    {
        if (Project.Items.Count > 0)
            SetChoice(Project.Items);
        else if (HasTimeline)
            SelectRow(TimelineRow.Video);
    }

    /// <summary>Chooses all of a row: every part, or every item of its kind; with <paramref name="add"/> (Ctrl) the row joins what is chosen.</summary>
    public void SelectRow(TimelineRow row, bool add = false)
    {
        if (!add || row == TimelineRow.Video)
            _ids.Clear();
        if (!add || row != TimelineRow.Video)
            _parts.Clear();
        if (row == TimelineRow.Video)
            _parts.AddRange(Enumerable.Range(0, Project.Kept.Count).Where(i => !_parts.Contains(i)));
        else
            _ids.AddRange(Project.Items.Where(i => RowOf(i) == row && !_ids.Contains(i.Id)).OrderBy(i => i.Start).Select(i => i.Id));
        _mode = EditMode.None;
        ChoiceChanged();
    }

    public void ClearChoice()
    {
        if (_ids.Count == 0 && _parts.Count == 0 && ChosenTrack < 0 && _marker == null)
            return;
        _ids.Clear();
        _parts.Clear();
        ChoiceChanged();
    }

    /// <summary>Whether all of a row is chosen (its name shows it).</summary>
    public bool IsRowChosen(TimelineRow row)
    {
        if (row == TimelineRow.Video)
            return Project.Kept.Count > 0 && _parts.Count == Project.Kept.Count; // one part pressed is the whole video: its name shows it too
        var items = Project.Items.Where(i => RowOf(i) == row).ToList();
        return items.Count > 0 && _ids.Count == items.Count && items.All(i => _ids.Contains(i.Id));
    }

    public static TimelineRow RowOf(EditItem item) => item switch
    {
        TextItem => TimelineRow.Text,
        StrokeItem => TimelineRow.Draw,
        SoundItem => TimelineRow.Sound, // on the edit's time: a range never mixes it with the rest
        _ => TimelineRow.Shapes,
    };

    /// <summary>The video's sound tracks show under it in the timeline.</summary>
    public bool VideoOpen
    {
        get => _videoOpen;
        set
        {
            if (_videoOpen == value)
                return;
            _videoOpen = value;
            Raise(nameof(VideoOpen));
        }
    }

    bool _videoOpen;

    /// <summary>A layer's name pressed: the video's parts, or that layer's items (Ctrl: added to what is chosen).</summary>
    public void SelectLayer(LayerRow row, bool add = false)
    {
        if (row.IsVideo)
        {
            SelectRow(TimelineRow.Video, add);
            return;
        }
        if (row.Track >= 0)
        {
            ChooseTrack(row.Track, null);
            return;
        }
        var items = Project.Items.Where(i => row.Items.Contains(i.Id));
        SetChoice(add ? SelectedItems.Concat(items) : items);
    }

    /// <summary>The sound track being edited (-1: none), and which piece of it (null: all of it).</summary>
    public int ChosenTrack { get; private set; } = -1;

    public (double Start, double End)? ChosenPiece { get; private set; }

    /// <summary>A track's name or a piece of it pressed.</summary>
    public void ChooseTrack(int track, double? at)
    {
        _ids.Clear();
        _parts.Clear();
        _mode = EditMode.None;
        ChosenTrack = track;
        bool hasPieces = Project.TrackSplits.Any(s => s.Track == track);
        ChosenPiece = at is { } second && hasPieces ? Project.TrackPiece(track, second) : null;
        _keepTrack = true;
        ChoiceChanged();
        _keepTrack = false;
        RaiseTrack();
    }

    bool _keepTrack;

    void RaiseTrack()
    {
        Raise(nameof(ChosenTrack));
        Raise(nameof(ChosenPiece));
        Raise(nameof(ChosenTrackLevel));
        Raise(nameof(ChosenTrackMuted));
        Raise(nameof(ChosenTrackLabel));
        Raise(nameof(ChosenTrackName));
        RaisePage();
    }

    public bool CanNameTrack => ChosenSound == null && ChosenTrack >= 0;

    public string ChosenTrackName
    {
        get => ChosenSound is { } chosenSound ? Layers.NameOf(chosenSound) : ChosenTrack >= 0 && ChosenTrack < ClipTracks.Count ? ClipTracks[ChosenTrack].Name : "";
        set
        {
            if (!CanNameTrack || value == ChosenTrackName)
                return;
            int t = Layout.PartitionTracks[ChosenTrack];
            TrackNames.Set(Layout.Labels[t], value);
            string shown = SoundNames.Name(Layout.Roles[t], Layout.Labels[t]);
            ClipTracks[ChosenTrack].Name = shown;
            PartTracks[Math.Min(ChosenTrack, PartTracks.Count - 1)].Name = shown;
            Raise(nameof(PageTitle));
            Raise(nameof(Rows));
            RowsChanged?.Invoke();
        }
    }

    /// <summary>A layer's name changed (the timeline draws it).</summary>
    public event Action? RowsChanged;


    /// <summary>An added sound is chosen: the same page sets its level.</summary>
    SoundItem? ChosenSound => SelectedItems is [SoundItem sound] ? sound : null;

    public double ChosenTrackLevel
    {
        get => ChosenSound is { } sound ? sound.Level : ChosenPiece is { } piece ? Project.TrackLevelAt(ChosenTrack, piece.Start) : ChosenTrack >= 0 ? TrackLevel(ChosenTrack) : 1;
        set
        {
            if (ChosenSound is { } sound)
                Amend("sound:" + sound.Id, Project.With(sound with { Level = value }));
            else if (ChosenPiece is { } piece)
                Amend("track-piece", Project.WithTrackPieceLevel(ChosenTrack, piece.Start, piece.End, value));
            else if (ChosenTrack >= 0)
                SetTrackLevel(ChosenTrack, value);
            RaiseTrack();
        }
    }

    public bool ChosenTrackMuted
    {
        get => ChosenSound is { } sound ? sound.Level <= 0 : ChosenPiece is not null ? ChosenTrackLevel <= 0 : ChosenTrack >= 0 && TrackMuted(ChosenTrack);
        set
        {
            if (ChosenSound is { } sound)
                Apply(Project.With(sound with { Level = value ? 0 : 1 }));
            else if (ChosenPiece is { } piece)
                Apply(Project.WithTrackPieceLevel(ChosenTrack, piece.Start, piece.End, value ? 0 : 1));
            else if (ChosenTrack >= 0)
                SetTrackMuted(ChosenTrack, value);
            RaiseTrack();
        }
    }

    public string ChosenTrackLabel => Percent(ChosenTrackMuted ? 0 : ChosenTrackLevel);

    /// <summary>Everything about the chosen track or piece back as recorded.</summary>
    public ICommand ResetTrackCommand => _resetTrack ??= new RelayCommand(_ =>
    {
        if (ChosenSound is { } sound)
            Apply(Project.With(sound with { Level = 1, Clean = SoundClean.Off }));
        else if (ChosenPiece is { } piece)
            Apply(Project.WithTrackPieceLevel(ChosenTrack, piece.Start, piece.End, 1));
        else if (ChosenTrack >= 0)
        {
            SetTrackMuted(ChosenTrack, false);
            SetTrackLevel(ChosenTrack, 1);
            ChosenClean = SoundClean.Off;
        }
        RaiseTrack();
    });

    ICommand? _resetTrack;

    public bool IsLayerChosen(LayerRow row) => row.Track >= 0 ? ChosenTrack == row.Track && ChosenPiece == null
        : row.IsVideo ? IsRowChosen(TimelineRow.Video)
        : row.Items.Count > 0 && row.Items.All(_ids.Contains);

    /// <summary>The timeline's layers: each thing drawn over the video (the newest first), the video, its sound tracks when it is open, then the added sounds.</summary>
    public IReadOnlyList<LayerRow> Rows => Layers.Build(IsPicture ? Project : TrackedProject, _videoOpen, [.. ClipTracks.Select(t => (t.Name, t.Icon))]);

    /// <summary>
    /// The edit with every bar on a track, as the timeline's rows show it: the edit itself once it has tracks, else packed
    /// (the same tracks for as long as the edit is the same). A change made to a track is made to this.
    /// </summary>
    internal EditProject TrackedProject => ReferenceEquals(_packedFrom, Project) ? _packed! : _packed = Tracks.Packed(_packedFrom = Project);

    EditProject? _packedFrom, _packed;

    /// <summary>
    /// Undo or redo. A step that changes how many parts there are (a cut, a freeze, a delete) leaves the chosen part numbers
    /// naming other parts: the choice goes rather than edit a part nobody pressed; all of the video chosen stays all of it.
    /// </summary>
    void Step(Func<bool> step)
    {
        _lastAmend = null;
        int count = Project.Kept.Count;
        bool had = _parts.Count > 0, all = had && _parts.Count == count;
        step();
        if (Project.Kept.Count == count || !had)
            return;
        _parts.Clear();
        if (all)
            _parts.AddRange(Enumerable.Range(0, Project.Kept.Count));
        _partAnchor = -1;
        ChoiceChanged();
    }

    void Prune()
    {
        int chosen = _ids.Count + _parts.Count;
        _ids.RemoveAll(id => Project.Items.All(i => i.Id != id));
        _parts.RemoveAll(i => i >= Project.Kept.Count);
        if (_ids.Count + _parts.Count < chosen)
            FollowChoice(); // an undo took what was chosen: Simple's sheet follows (an emptied one closes)
        // An undo took the chosen piece's split: the whole track is chosen, never a level set on a piece no longer there.
        if (ChosenPiece is { } piece && (Project.TrackSplits.All(s => s.Track != ChosenTrack) || Project.TrackPiece(ChosenTrack, piece.Start) != piece))
        {
            ChosenPiece = null;
            RaiseTrack();
        }
    }

    void ChoiceChanged()
    {
        DropEmptyTexts(); // a new text let go without words leaves with the step that made it
        if (Project.Tracks.Any(t => t.Locked)) // a locked track's bars are never chosen: by a press, a box, Ctrl+A or a range
            _ids.RemoveAll(id => Project.Items.FirstOrDefault(i => i.Id == id) is { } item && Tracks.Locked(Project, item));
        if (!_keepTrack && ChosenTrack >= 0)
        {
            ChosenTrack = -1;
            ChosenPiece = null;
        }
        _lastAmend = null; // a change to other things is another step to undo
        _key = null; // a key is chosen on the bar that is chosen
        _marker = null; // a flag is chosen by itself
        _picksChroma = false; // the picker was for what was chosen: a press on the preview chooses and drags again
        LoadStyle();
        Raise(nameof(SelectedKey));
        Raise(nameof(ChosenMarker));
        Raise(nameof(SelectedItem));
        Raise(nameof(SelectedItems));
        Raise(nameof(SelectedParts));
        Raise(nameof(EditMode));
        Raise(nameof(IsDrawMode));
        Raise(nameof(IsShapesMode));
        Raise(nameof(IsBlurMode));
        Raise(nameof(IsCropMode));
        Raise(nameof(IsZoomMode));
        FollowChoice();
        RaisePage();
        CommandManager.InvalidateRequerySuggested();
    }


    void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
