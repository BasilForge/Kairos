using System.Windows.Input;
using Kairos.Engine.Edit;
using Tool = Kairos.Ui.Edit.SimpleTool;

namespace Kairos.Ui.Edit;

public sealed partial class EditorViewModel
{
    // ---------------------------------------------------------------- the look: Simple or Advanced, on the same edit

    EditorLook _layout = EditorLook.Advanced;
    Tool? _tool;
    ICommand? _setLayout, _openTool, _pick, _chooseLayer;

    /// <summary>
    /// How the editor is laid out (the window gives the remembered look). A switch keeps the edit, the choice, the playhead and
    /// undo: it ends the step in progress (no change merges across it), leaves a mode the new look has no tool for, and
    /// Advanced has no sheet. Simple opens on what was going on: the running mode's tile, else the sheet of what is chosen (a
    /// part has none).
    /// </summary>
    public EditorLook EditorLayout
    {
        get => _layout;
        set
        {
            if (_layout == value)
                return;
            LookChanging?.Invoke();
            EndAmend();
            _layout = value;
            if (value == EditorLook.Simple)
            {
                // Advanced had no sheet open: the running mode's tile, if Simple has one.
                SimpleTool = _mode == EditMode.None ? null
                    : SimpleSheet.Tiles(IsPicture).Where(t => SimpleSheet.ModeOf(t) == _mode).Select(t => (Tool?)t).FirstOrDefault();
                if (_tool == null)
                {
                    EditMode = EditMode.None; // Draw or Shapes on a clip: nothing invisible is left drawing
                    FollowChoice();
                }
            }
            else
                SimpleTool = null;
            Raise();
            Raise(nameof(IsSimple));
            Raise(nameof(IsAdvanced));
            RaisePage(); // nothing chosen is the Add page in Advanced only, and the hint names the rows' names, which only Advanced has
        }
    }

    /// <summary>Raised as the look is about to change, while the old one still shows: the view notes where the picture is, to glide it from there.</summary>
    public event Action? LookChanging;

    public bool IsSimple => _layout == EditorLook.Simple;
    public bool IsAdvanced => _layout == EditorLook.Advanced;

    /// <summary>The look, by its value or by its name (as XAML gives it).</summary>
    public ICommand SetLayoutCommand => _setLayout ??= new RelayCommand(p => EditorLayout = p is string name ? Enum.Parse<EditorLook>(name) : (EditorLook)p!);

    /// <summary>Simple's open tile (null: no sheet).</summary>
    public Tool? SimpleTool
    {
        get => _tool;
        set
        {
            if (_tool == value)
                return;
            _tool = value;
            Raise();
            Raise(nameof(SheetSections));
            Raise(nameof(WholeClipShown));
            Raise(nameof(ShowsAllParts));
        }
    }

    /// <summary>The section templates the open sheet shows.</summary>
    public IReadOnlyList<string> SheetSections => _tool is { } t ? SimpleSheet.Sections(t, Page) : [];

    /// <summary>A tile pressed: its sheet opens (the same tile again closes it); Cut has none, it cuts at the playhead at once.</summary>
    public ICommand OpenToolCommand => _openTool ??= new RelayCommand(p => OpenTool((Tool)p!));

    void OpenTool(Tool t)
    {
        if (t == Tool.Trim)
        {
            // As the timeline's scissors: the open sheet and what is chosen stay ("cut means cut, right here", owner, 2026-11-20).
            if (SplitCommand.CanExecute(null))
                SplitCommand.Execute(null);
            return;
        }
        if (_tool == t)
        {
            CloseSheet();
            return;
        }
        EditMode = EditMode.None; // the same whatever ran before: a mode's own page (Crop) would hide what is chosen
        if (SimpleSheet.ForChoice(Page, CaptionsChosen, t) != t)
            ClearChoice(); // the tile cannot act on what is chosen
        SimpleTool = t;
        // What is still chosen is the tile's own (a blur for Blur): the sheet edits it, so a mode that would let it go does not start.
        EditMode = _ids.Count > 0 ? EditMode.None : SimpleSheet.ModeOf(t);
        if (t == Tool.Text && !SelectedItems.OfType<TextItem>().Any())
            AddTextCommand.Execute(null);
        else if (t == Tool.Captions && !CaptionsChosen)
        {
            // Captions made already: they are chosen and their sheet shows them; none yet: today's captions flow.
            var captions = Project.Items.Where(i => i is TextItem { Group: not null }).ToList();
            if (captions.Count > 0)
                SetChoice(captions);
            else if (CaptionsCommand.CanExecute(null))
                CaptionsCommand.Execute(null);
        }
    }

    /// <summary>Closes Simple's sheet and ends the mode its tile started; false when no sheet was open.</summary>
    public bool CloseSheet()
    {
        if (_tool is not { } open)
            return false;
        if (_mode == SimpleSheet.ModeOf(open))
            EditMode = EditMode.None;
        SimpleTool = null;
        return true;
    }

    bool CaptionsChosen => SelectedItems is { Count: > 0 } items && items.All(i => i is TextItem { Group: not null });

    /// <summary>
    /// Simple follows the choice: what is chosen opens the sheet of its tile (a part has none: a sheet open on parts follows it,
    /// any other closes); a sheet whose choice went (deleted, undone, let go) and that has nothing left to show closes, never
    /// standing open as an empty card.
    /// </summary>
    void FollowChoice()
    {
        if (!IsSimple)
            return;
        if (_ids.Count > 0 || _parts.Count > 0 || ChosenTrack >= 0)
            SimpleTool = SimpleSheet.ForChoice(Page, CaptionsChosen, _tool);
        else if (_tool is { } open && SheetSections.Count == 0 && SimpleSheet.Hint(open, Page, _mode) == null)
            SimpleTool = null;
    }

    /// <summary>
    /// V, T, U, P, B, C, Z. Advanced: back to choosing (V), a new text, Shapes, Draw, Blur, Crop (a picture) or Zoom (a clip).
    /// Simple: that tool's tile, only where it shows (V closes the sheet and ends any mode). False where the tool is not there.
    /// A held key acts once (holding T adds one text).
    /// </summary>
    bool ToolKey(string key)
    {
        Tool? tile = TileOfKey(key);
        if (!KeyThere(key))
            return false;
        if (_keyRepeat)
            return true;
        if (IsSimple && tile is { } open)
            OpenToolCommand.Execute(open);
        else if (IsSimple)
        {
            CloseSheet();
            EditMode = EditMode.None; // also a mode with no sheet (one carried over from Advanced)
        }
        else if (tile == Tool.Text)
            AddTextCommand.Execute(null);
        else
            EditMode = tile is { } tool ? SimpleSheet.ModeOf(tool) : EditMode.None;
        return true;
    }

    static Tool? TileOfKey(string key) => key switch { "T" => Tool.Text, "U" => Tool.Shapes, "P" => Tool.Draw, "B" => Tool.Blur, "C" => Tool.Crop, "Z" => Tool.Zoom, _ => null };

    /// <summary>A key's tool is in this look: Simple, only where its tile shows; Advanced, Crop on a picture and Zoom where a clip can.</summary>
    bool KeyThere(string key) => IsSimple ? TileOfKey(key) is not { } shown || SimpleSheet.Tiles(IsPicture).Contains(shown)
        : !((key == "C" && !CanCrop) || (key == "Z" && !CanZoom));

    /// <summary>
    /// The shortcuts sheet lists only what this look has: no tool its tiles lack, and in Simple no row's name (it has no names
    /// column), no panel tabs and no markers.
    /// </summary>
    public bool Lists(ShortcutLine line) => line.Label is "keys.row" or "keys.nextTab" or "keys.prevTab" or "editor.marker.add" ? IsAdvanced : line.Command is not { } key || KeyThere(key);

    /// <summary>The picker is asked for (Add media's Add clip or Add sound): the view opens it.</summary>
    public event Action<PickKind>? PickAsked;

    public ICommand PickCommand => _pick ??= new RelayCommand(p => PickAsked?.Invoke((PickKind)p!));

    /// <summary>The added sounds' layers, as the Sound sheet lists them.</summary>
    public IReadOnlyList<LayerRow> AddedSounds => [.. Project.Items.OfType<SoundItem>().Select(s => new LayerRow(Layers.NameOf(s), "music-notes", [s.Id]))];

    /// <summary>A layer pressed in a list (an added sound in the Sound sheet): its items are chosen.</summary>
    public ICommand ChooseLayerCommand => _chooseLayer ??= new RelayCommand(p => SelectLayer((LayerRow)p!));
}
