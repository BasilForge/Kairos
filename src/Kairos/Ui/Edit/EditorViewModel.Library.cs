using System.Windows.Input;
using Kairos.Engine.Edit;

namespace Kairos.Ui.Edit;

public sealed partial class EditorViewModel
{
    // ---------------------------------------------------------------- Advanced's library

    /// <summary>The tab last open, for as long as Kairos runs: the next clip opens on it.</summary>
    static LibraryTab s_libraryTab = LibraryTab.Media;

    /// <summary>The library's open tab (one this edit has: a screenshot has no Media, so its first).</summary>
    public LibraryTab LibraryTab
    {
        get => LibraryTabs.For(IsPicture).Contains(s_libraryTab) ? s_libraryTab : LibraryTabs.For(IsPicture)[0];
        set
        {
            if (s_libraryTab == value)
                return;
            s_libraryTab = value;
            Raise();
        }
    }

    ICommand? _addStyledText, _transitionHere, _lookHere, _shapeTool, _addKairosSound, _addSticker;

    /// <summary>A sticker's tile: that sticker on the picture at the playhead, chosen (parameter: its name). Half a picture's width: it is a small drawing, 160 px.</summary>
    public ICommand AddStickerCommand => _addSticker ??= new RelayCommand(p => AddImages([Stickers.File((string)p!)], wide: 0.15));

    /// <summary>A tile of Kairos's own sounds: that sound from the playhead on, on a sound track (parameter: its name).</summary>
    public ICommand AddKairosSoundCommand => _addKairosSound ??= new RelayCommand(p => AddSounds([KairosSounds.File((string)p!)]));

    /// <summary>A text style's tile: a new text at the playhead in that style (parameter: the <see cref="TextEffect"/>), ready to type.</summary>
    public ICommand AddStyledTextCommand => _addStyledText ??= new RelayCommand(p =>
    {
        _textEffect = (TextEffect)p!;
        Raise(nameof(TextEffect));
        AddText();
    });

    /// <summary>A transition's tile: that kind on the cut nearest the playhead (parameter: the <see cref="TransitionKind"/>).</summary>
    public ICommand TransitionHereCommand => _transitionHere ??= new RelayCommand(p => PutTransition((TransitionKind)p!), _ => HasCuts);

    /// <summary>A look's tile: on the chosen parts, or on the whole clip when none is chosen (parameter: the <see cref="ColourLook"/>).</summary>
    public ICommand LookHereCommand => _lookHere ??= new RelayCommand(p =>
    {
        var look = (ColourLook)p!;
        Apply(_parts.Count > 0 ? Project.WithParts(_parts, k => k with { Look = look, LookStrength = 1 }) : Project.WithLook(look));
    });

    /// <summary>A shape's tile: the shapes tool on, drawing that shape (parameter: the <see cref="ShapeKind"/>); pressed again while on, off.</summary>
    public ICommand ShapeToolCommand => _shapeTool ??= new RelayCommand(p =>
    {
        var kind = (ShapeKind)p!;
        if (EditMode == EditMode.Shapes && _shapeKind == kind)
        {
            EditMode = EditMode.None;
            return;
        }
        _shapeKind = kind;
        Raise(nameof(ShapeKind));
        EditMode = EditMode.Shapes;
    });
}
