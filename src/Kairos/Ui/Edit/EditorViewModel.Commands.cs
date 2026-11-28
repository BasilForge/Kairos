using System.Windows;
using System.Windows.Input;
using Kairos.App;
using Kairos.Engine.Edit;

namespace Kairos.Ui.Edit;

public sealed partial class EditorViewModel
{
    // ---------------------------------------------------------------- adding things

    /// <summary>A text in the middle of the picture at the playhead, chosen and open for typing.</summary>
    void AddText()
    {
        // A new text left empty (still chosen) goes first: choosing this one would drop it mid-way and let go of this one too.
        DropEmptyTexts(chosenToo: true);
        EditMode = EditMode.None;
        var (start, end) = EditGeometry.NewItemTime(Project, _playhead);
        var size = MeasureText(Text.Get("editor.newText"));
        var text = new TextItem(Guid.NewGuid(), start, end, "", new Rect((1 - size.Width) / 2, (1 - size.Height) / 2, size.Width, size.Height),
            _textColor, _textSize, _textEffect, _textFont);
        // Making it, typing it and (left empty) removing it are one step to undo (chosen first: choosing starts a new step).
        _tabs.Remove(InspectorPage.Text); // a new text opens on its words, not on the tab last used for another
        Select(text);
        Amend("text:" + text.Id, Project.With(text));
        TypeRequested?.Invoke(text);
    }

    /// <summary>A line drawn in the Draw mode: its own item with the brush's colour and thickness, a step to undo.</summary>
    public StrokeItem AddStroke(IReadOnlyList<Point> points)
    {
        var (start, end) = EditGeometry.NewItemTime(Project, _playhead);
        var made = new StrokeItem(Guid.NewGuid(), start, end, [points], _penColor, _penThickness);
        Apply(Project.With(made));
        return made;
    }

    /// <summary>A shape or blur box dragged on the picture: added, its mode ends, and it is chosen.</summary>
    public void AddMade(EditItem item)
    {
        Apply(Project.With(item));
        _mode = EditMode.None;
        Select(item);
    }

    // ---------------------------------------------------------------- commands

    public ICommand UndoCommand { get; }
    public ICommand RedoCommand { get; }
    /// <summary>Save (Library) or Done (Share).</summary>
    public ICommand PrimaryCommand { get; }
    public ICommand CloseCommand { get; }
    public ICommand DiscardCommand { get; }
    public ICommand KeepEditingCommand { get; }
    /// <summary>Reset: asks, then the clip is as it was (every edit gone, one step to undo).</summary>
    public ICommand ResetCommand { get; }
    public ICommand ConfirmResetCommand { get; }
    public ICommand CancelResetCommand { get; }
    public ICommand SplitCommand { get; }
    public ICommand DeleteCommand { get; }
    public ICommand LookCommand { get; }
    public ICommand CropRatioCommand { get; }
    public ICommand AddTextCommand { get; }
    public ICommand DrawCommand { get; }
    public ICommand ShapesCommand { get; }
    public ICommand BlurCommand { get; }
    public ICommand CropCommand { get; }
    public ICommand ZoomCommand { get; }
    public ICommand RemoveZoomCommand { get; }
    public ICommand ModeDoneCommand { get; }
    public ICommand PlaceCommand { get; }

    ICommand? _allParts;

    /// <summary>The Video page's "All parts" link: every part of the clip chosen.</summary>
    public ICommand AllPartsCommand => _allParts ??= new RelayCommand(_ => SelectRow(TimelineRow.Video));

    bool _askingDiscard;

    /// <summary>Back was pressed with changes: "discard them?" is showing.</summary>
    public bool AskingDiscard { get => _askingDiscard; private set { _askingDiscard = value; Raise(); } }

    bool _askingReset;

    /// <summary>Reset was pressed: "reset the clip?" is showing.</summary>
    public bool AskingReset { get => _askingReset; private set { _askingReset = value; Raise(); } }

    bool _showingShortcuts;

    /// <summary>The sheet of every shortcut is showing (the keyboard button, or ?).</summary>
    public bool ShowingShortcuts { get => _showingShortcuts; private set { _showingShortcuts = value; Raise(); } }

    public ICommand ShortcutsCommand { get; }
    public ICommand CloseShortcutsCommand { get; }

    /// <summary>
    /// A key from the window (see the shortcuts sheet): Space, S or Ctrl+B, Delete, arrows (Shift: finely; Alt: move the
    /// chosen), Up/Down, Home/End, Q/W, M (a marker; a chosen sound track: mute), Ctrl+A/C/V/D, Enter, Ctrl+Plus/Minus, Backslash, ?, Escape, Ctrl+Z or Ctrl+Y, the
    /// tool keys V, T, U, P, B, C, Z, and Ctrl+Tab / Ctrl+Shift+Tab (NextTab, PrevTab) through Advanced's panel tabs.
    /// True when it was used.
    /// </summary>
    /// <param name="repeat">The key is held (Windows repeats it): the playhead moves, the player waits for <see cref="KeyReleased"/>.</param>
    public bool KeyCommand(string key, bool repeat = false)
    {
        if (_saving)
            return false; // nothing changes while the edit is being written
        _keyRepeat = repeat;
        if (_showingShortcuts && key is "Escape" or "?")
        {
            ShowingShortcuts = false;
            return true;
        }
        switch (key)
        {
            case "?":
                ShowingShortcuts = true;
                return true;
            case "Ctrl+B" when HasTimeline:
                Split();
                return true;
            case "Ctrl+A":
                SelectAll();
                return true;
            case "Q" or "W" when HasTimeline:
                TrimToPlayhead(start: key == "Q");
                return true;
            case "Alt+Left" or "Alt+Right" or "Alt+Shift+Left" or "Alt+Shift+Right" when HasTimeline:
                Nudge((key.EndsWith("Right", StringComparison.Ordinal) ? 1 : -1) * (key.Contains("Shift", StringComparison.Ordinal) ? SeekStep : FineStep));
                return true;
            case "Up" or "Down" when HasTimeline:
                Jump(key == "Down");
                return true;
            case "Home" or "End" when HasTimeline:
                BeginSeek();
                PlayheadOutput = key == "End" ? Project.OutputDuration : 0;
                EndSeek();
                return true;
            case "Ctrl+C":
                if (SelectedItems.Count > 0)
                    _clipboard = SelectedItems;
                return true;
            case "Ctrl+V":
                Paste();
                return true;
            case "Ctrl+D":
                Duplicate();
                return true;
            case "Enter":
                return TypeChosen();
            case "Ctrl+Plus" when HasTimeline:
                TimelineZoom *= 1.25;
                return true;
            case "Ctrl+Minus" when HasTimeline:
                TimelineZoom /= 1.25;
                return true;
            case "Backslash" when HasTimeline:
                TimelineZoom = 1;
                return true;
            case "Space":
                PlayToggleRequested?.Invoke();
                return true;
            case "S" when ChosenTrack >= 0:
                if (Project.ToSource(PlayheadOutput) is { } here)
                {
                    Apply(Project.SplitTrack(ChosenTrack, here));
                    ChooseTrack(ChosenTrack, here);
                }
                return true;
            case "S" when HasTimeline:
                Split();
                return true;
            case "M" when ChosenTrack >= 0:
            case "Delete" when ChosenTrack >= 0 && ChosenPiece != null:
                ChosenTrackMuted = !ChosenTrackMuted;
                return true;
            case "M" when CanMark:
                AddMarker();
                return true;
            case "Delete":
                DeleteChosen();
                return true;
            case "FrameBack" or "FrameNext" when HasTimeline:
                BeginSeek();
                PlayheadOutput += (key == "FrameNext" ? 1 : -1) * FrameStep(_sourceFps);
                EndKeySeek();
                return true;
            case "Left" or "Right" or "Shift+Left" or "Shift+Right" when HasTimeline:
                BeginSeek();
                double step = key.StartsWith("Shift", StringComparison.Ordinal) ? FineStep : SeekStep;
                PlayheadOutput += key.EndsWith("Right", StringComparison.Ordinal) ? step : -step;
                EndKeySeek();
                return true;
            case "V" or "T" or "U" or "P" or "B" or "C" or "Z":
                return ToolKey(key);
            case "NextTab" or "PrevTab" when IsAdvanced && PageTabs.Count > 0:
                var tabs = PageTabs.ToList();
                Tab = tabs[(tabs.IndexOf(Tab) + (key == "NextTab" ? 1 : tabs.Count - 1)) % tabs.Count];
                return true;
            case "Escape":
                // The shortcuts sheet first (above), then Simple's sheet, then out of a mode, then nothing chosen. Esc never leaves
                // the editor (spec §2.2): with nothing left to step back from it does nothing; Back leaves.
                if (IsSimple && CloseSheet())
                    return true;
                if (PicksChroma)
                    PicksChroma = false; // the colour picker is put down first
                else if (_mode != EditMode.None)
                    EditMode = EditMode.None;
                else
                    ClearChoice();
                return true;
            case "Ctrl+Z":
                UndoCommand.Execute(null);
                return true;
            case "Ctrl+Y" or "Ctrl+Shift+Z":
                RedoCommand.Execute(null);
                return true;
            case "Ctrl+S":
                // Like the Export button: only with changes (it opens the page that asks how to save).
                if (PrimaryCommand.CanExecute(null))
                    PrimaryCommand.Execute(null);
                return true;
            case "J" when HasTimeline:
                return KeyCommand("Left", repeat); // the preview cannot play backwards: a second back
            case "K" or "L" when HasTimeline:
                PlayRequested?.Invoke(key == "L");
                return true;
        }
        return false;
    }

    /// <summary>
    /// Q / W: the chosen items start (or end) at the playhead; with no item chosen, the part there loses what is before
    /// (or after) it. One step to undo.
    /// </summary>
    void TrimToPlayhead(bool start)
    {
        if (Project.ToSource(_playhead) is not { } source)
            return;
        if (_ids.Count > 0)
        {
            var project = Project;
            foreach (var item in SelectedItems)
            {
                double at = item is SoundItem ? _playhead : source; // a sound is on the edit's time
                if (start && at < item.End - TimelineMath.MinItemSeconds)
                    project = project.With(item is SoundItem sound ? sound.StartingAt(at) : item is VideoItem video ? video.StartingAt(at) : item with { Start = at });
                else if (!start && at > item.Start + TimelineMath.MinItemSeconds)
                    project = project.With(item with { End = at });
            }
            Apply(project);
            return;
        }
        var next = Project.TrimPartAt(_playhead, start);
        if (ReferenceEquals(next, Project))
            return;
        _parts.Clear();
        Apply(next);
        ChoiceChanged();
        BeginSeek();
        PlayheadOutput = Project.ToOutput(source);
        EndSeek();
    }

    /// <summary>Alt+arrows: the chosen items a little earlier or later (one step to undo per press).</summary>
    void Nudge(double deltaOutput)
    {
        var project = Project;
        foreach (var item in SelectedItems)
            project = project.With(TimelineMath.MoveBar(Project, item, deltaOutput));
        Apply(Tracks.Settled(project, _ids)); // moved onto another bar of its track: where a new one would go
    }

    /// <summary>Up / Down: the playhead to the cut, item start or end before or after it (Home and End are the ends).</summary>
    void Jump(bool forward)
    {
        var points = new List<double> { 0, Project.OutputDuration };
        double at = 0;
        foreach (var (span, factor) in Project.Pieces())
            points.Add(at += span.Length / factor);
        foreach (var bar in TimelineMath.ItemBars(Project))
        {
            points.Add(bar.Start);
            points.Add(bar.End);
        }
        double? target = forward
            ? points.Where(p => p > _playhead + 1e-6).DefaultIfEmpty(double.NaN).Min()
            : points.Where(p => p < _playhead - 1e-6).DefaultIfEmpty(double.NaN).Max();
        if (target is not { } t || double.IsNaN(t))
            return;
        BeginSeek();
        PlayheadOutput = t;
        EndKeySeek();
    }

    bool _keyRepeat, _seekHeld;

    /// <summary>A key's seek ends at once, unless the key is held: then when it is let go (one restart, not one per repeat).</summary>
    void EndKeySeek()
    {
        if (_keyRepeat)
            _seekHeld = true;
        else
            EndSeek();
    }

    /// <summary>A key was let go: a seek held by a repeating arrow ends (the clip plays on from there if it was playing).</summary>
    public void KeyReleased()
    {
        if (!_seekHeld)
            return;
        _seekHeld = false;
        EndSeek();
    }

    /// <summary>Ctrl+V: what Ctrl+C copied, at the playhead (as far apart as before), chosen.</summary>
    void Paste()
    {
        if (_clipboard.Count == 0)
            return;
        double source = Project.ToSource(_playhead) ?? 0;
        var copied = _clipboard;
        AddCopies(copied, sounds => (sounds ? _playhead : source) - copied.Where(i => i is SoundItem == sounds).Min(i => i.Start));
    }

    /// <summary>Ctrl+D: copies of the chosen items right after them, chosen.</summary>
    void Duplicate()
    {
        var items = SelectedItems;
        if (items.Count > 0)
            AddCopies(items, sounds => items.Where(i => i is SoundItem == sounds).Max(i => i.End) - items.Where(i => i is SoundItem == sounds).Min(i => i.Start));
    }

    /// <summary>
    /// New copies later by <paramref name="shift"/> seconds (asked for the sounds, on the edit's time, and for the rest, on the
    /// clip's), kept inside the clip. A screenshot has no time: the copies sit a little lower and to the right instead. A copied
    /// caption becomes a text of its own (making captions again keeps it).
    /// </summary>
    void AddCopies(IReadOnlyList<EditItem> items, Func<bool, double> shift)
    {
        var copies = new List<EditItem>();
        var project = Project;
        bool refused = false;
        foreach (var item in items)
        {
            double length = item.End - item.Start;
            bool sound = item is SoundItem;
            double start = Math.Clamp(item.Start + shift(sound), 0, Math.Max(0, (sound ? Project.OutputDuration : Project.Duration) - length));
            EditItem copy = item with { Id = Guid.NewGuid(), Start = start, End = start + length };
            if (copy is VideoItem && !project.CanAddVideoAt(copy.Start, copy.End))
            {
                CaptionsStatus = Text.Get("editor.over.max"); // a copy that would be the fifth at one time is left out
                refused = true;
                continue;
            }
            if (copy is TextItem text)
                copy = text with { Group = null };
            if (Project.Duration <= 0)
                copy = EditGeometry.Move(copy, new Vector(0.03, 0.03));
            copies.Add(copy);
            project = project.With(copy);
        }
        Apply(project);
        SetChoice(copies);
        if (!refused && copies.Count > 0)
            OverAdded();
    }

    /// <summary>Enter: types in the one chosen text (the playhead goes to it if it is not on screen).</summary>
    bool TypeChosen()
    {
        if (SelectedItems is not [TextItem text])
            return false;
        if (!EditGeometry.ShowsAt(Project, text, Project.ToSource(_playhead) ?? 0))
        {
            BeginSeek();
            PlayheadOutput = Project.ToOutput(text.Start);
            EndSeek();
        }
        TypeRequested?.Invoke(text);
        return true;
    }

    /// <summary>
    /// Splits the part at the playhead. What was chosen stays chosen (a chosen part as both its halves, the parts after it one on),
    /// so a cut never moves the panel to another part: a sound changed after it still goes where it went before (owner, 2026-11-20).
    /// </summary>
    void Split()
    {
        int cut = Project.PartAt(_playhead);
        var next = Project.SplitAt(_playhead);
        if (ReferenceEquals(next, Project))
            return;
        Apply(next);
        ChoiceAfterCut(cut, 2);
    }

    /// <summary>
    /// The choice once part <paramref name="at"/> became <paramref name="pieces"/> parts (a cut, a freeze): the parts before it keep
    /// their numbers, a chosen one is chosen as all its pieces, the parts after it move on, so the same video stays chosen.
    /// </summary>
    void ChoiceAfterCut(int at, int pieces)
    {
        if (_partAnchor > at)
            _partAnchor += pieces - 1;
        if (_parts.Count == 0)
            return;
        var parts = _parts.SelectMany(i => i < at ? new[] { i } : i == at ? Enumerable.Range(at, pieces) : new[] { i + pieces - 1 }).ToList();
        _parts.Clear();
        _parts.AddRange(parts);
        ChoiceChanged();
    }

    /// <summary>Deletes the chosen items, or the chosen parts (the last part stays).</summary>
    void DeleteChosen()
    {
        if (DeleteMarker() || DeleteKey())
            return; // a flag chosen on the ruler goes by itself; a key chosen on the timeline before the item it is on
        if (_ids.Count > 0)
        {
            var project = Project;
            foreach (var id in _ids)
                if (Project.Items.FirstOrDefault(i => i.Id == id) is not { } item || !Tracks.Locked(Project, item)) // a lock set by an undo meanwhile
                    project = project.Without(id);
            _ids.Clear();
            Apply(project);
            ChoiceChanged();
            return;
        }
        if (_parts.Count > 0 && _parts.Count < Project.Kept.Count)
        {
            var next = Project.WithoutParts(_parts);
            _parts.Clear();
            Apply(next);
            ChoiceChanged();
        }
    }
}
