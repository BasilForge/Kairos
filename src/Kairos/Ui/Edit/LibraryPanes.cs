using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Kairos.Engine.Edit;
using TextEffect = Kairos.Engine.Edit.TextEffect;

namespace Kairos.Ui.Edit;

/// <summary>
/// The library's panes that need only what the editor already does: each tab's tiles from the model's own commands. The
/// tabs whose things are made elsewhere replace theirs (<see cref="EditorLibrary.SetPane"/>).
/// </summary>
public static class LibraryPanes
{
    public static LibraryPane For(EditorViewModel vm, LibraryTab tab) => tab switch
    {
        // Many of them: found by name, or narrowed to a kind.
        LibraryTab.Effects => new(App.Text.Get(LibraryTabs.WordKey(tab)), App.Text.Get(LibraryTabs.HintKey(tab)), Tiles(vm, tab), search: true, chips:
            [("motion", App.Text.Get("editor.tab.motion")), ("light", App.Text.Get("editor.fx.group.light")), ("glitch", App.Text.Get("editor.fx.glitch")), ("retro", App.Text.Get("editor.fx.group.retro"))]),
        // Three places a sound comes from, one shown at a time: Kairos's own first.
        LibraryTab.Sound => new(App.Text.Get(LibraryTabs.WordKey(tab)), App.Text.Get(LibraryTabs.HintKey(tab)), Tiles(vm, tab), search: true, chips:
            [("kairos", App.Text.Get("app")), ("pc", App.Text.Get("picker.thisPc")), ("recorded", App.Text.Get("editor.lib.recorded"))], all: false, empty: App.Text.Get("editor.lib.none"), top: RecordButton(vm)),
        LibraryTab.Stickers => StickerPane(vm),
        LibraryTab.Transitions => new(App.Text.Get(LibraryTabs.WordKey(tab)), App.Text.Get(LibraryTabs.HintKey(tab)), Tiles(vm, tab), top: NoCutsNote(vm)),
        _ => new(App.Text.Get(LibraryTabs.WordKey(tab)), App.Text.Get(LibraryTabs.HintKey(tab)), Tiles(vm, tab)),
    };

    public static IReadOnlyList<LibraryTile> Tiles(EditorViewModel vm, LibraryTab tab) => tab switch
    {
        LibraryTab.Media => [Tile("film-strip", "editor.add.video", vm.PickCommand, PickKind.Video), Tile("music-notes", "editor.add.sound", vm.PickCommand, PickKind.Sound),
            Tile("image", "editor.add.image", vm.PickCommand, PickKind.Image), Tile("monitor-play", "editor.add.over", vm.PickCommand, PickKind.Over)],
        LibraryTab.Sound => [.. KairosSounds.All.Select(sound => new LibraryTile("waveform", App.Text.Get(sound.Key), vm.AddKairosSoundCommand, sound.Name, Group: "kairos")),
            Tile("music-notes", "picker.addSound", vm.PickCommand, PickKind.Sound) with { Group = "pc" },
            .. vm.Takes.Select(take => new LibraryTile("microphone", Layers.TakeName(take), vm.AddTakeCommand, take, Group: "recorded"))],
        // Each style as it draws on the picture; pressed, a new text in it.
        LibraryTab.Text => [.. Enum.GetValues<TextEffect>().Select(effect => new LibraryTile("text-t", App.Text.Get("editor.effect." + effect.ToString().ToLowerInvariant()),
            vm.AddStyledTextCommand, effect, TextSample(effect)))],
        LibraryTab.Captions => [Tile("closed-captioning", "editor.captions", vm.CaptionsCommand)],
        LibraryTab.Stickers => StickerTiles(vm, pictures: false),
        LibraryTab.Effects => EffectTiles(vm),
        LibraryTab.Transitions => [.. vm.Transitions.Select(t => new LibraryTile(t.Glyph, t.Label, vm.TransitionHereCommand, t.Value))],
        LibraryTab.Colour => [.. vm.Looks.Select(look => new LibraryTile("palette", look.Label, vm.LookHereCommand, look.Look, look.Thumb))],
        LibraryTab.Draw => [.. Draw(vm)],
        _ => [],
    };

    static LibraryTile Tile(string icon, string key, ICommand command, object? parameter = null) => new(icon, App.Text.Get(key), command, parameter);

    /// <summary>The Sound pane's Record voice-over, above its tiles under every chip (pressed again while it records, it stops).</summary>
    static Button RecordButton(EditorViewModel vm)
    {
        string word = App.Text.Get("editor.voice.record");
        var label = new StackPanel { Orientation = Orientation.Horizontal };
        label.Children.Add(new PhIcon { Kind = "microphone", Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
        label.Children.Add(new TextBlock { Text = word, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        var button = new Button { Content = label, Command = vm.RecordVoiceCommand, Height = 32, Padding = new Thickness(12, 0, 12, 0), HorizontalAlignment = HorizontalAlignment.Left, ToolTip = word };
        button.SetResourceReference(FrameworkElement.StyleProperty, "Ghost");
        System.Windows.Automation.AutomationProperties.SetName(button, word);
        return button;
    }

    /// <summary>
    /// The Transitions pane's line while the clip is one part: its tiles can do nothing until there is a cut (the words of
    /// the Transitions page). The owner pressed them on a whole clip and nothing happened (2026-11-22).
    /// </summary>
    static TextBlock NoCutsNote(EditorViewModel vm)
    {
        var note = new TextBlock { Text = App.Text.Get("editor.transition.noCuts"), FontSize = 12, TextWrapping = TextWrapping.Wrap };
        note.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
        note.SetBinding(UIElement.VisibilityProperty, new System.Windows.Data.Binding(nameof(EditorViewModel.HasNoCuts)) { Source = vm, Converter = new BooleanToVisibilityConverter() });
        return note;
    }

    /// <summary>
    /// The Stickers pane: From this PC, and Kairos's own set when it is beside the program (found by any of a sticker's words,
    /// narrowed to a group). Without the set it is that one tile. The set's pictures are read when the tab first opens, not
    /// with the editor.
    /// </summary>
    static LibraryPane StickerPane(EditorViewModel vm)
    {
        bool own = Stickers.All.Count > 0, shown = !own || vm.LibraryTab == LibraryTab.Stickers;
        var pane = new LibraryPane(App.Text.Get(LibraryTabs.WordKey(LibraryTab.Stickers)), App.Text.Get(LibraryTabs.HintKey(LibraryTab.Stickers)), StickerTiles(vm, shown), search: own,
            chips: [.. Stickers.All.Select(s => s.Group).Distinct().Select(group => (group, App.Text.Get("editor.sticker." + group)))], empty: own ? App.Text.Get("editor.lib.none") : null);
        if (!shown)
            vm.PropertyChanged += Opened;
        return pane;

        void Opened(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(EditorViewModel.LibraryTab) || vm.LibraryTab != LibraryTab.Stickers)
                return;
            vm.PropertyChanged -= Opened;
            pane.Update(StickerTiles(vm, pictures: true));
        }
    }

    /// <summary>From this PC (under every chip), then a tile a sticker: its name in the user's language, found by all its words there.</summary>
    static IReadOnlyList<LibraryTile> StickerTiles(EditorViewModel vm, bool pictures)
    {
        string language = App.Text.Language;
        return [Tile("desktop", "picker.thisPc", vm.PickCommand, PickKind.Image),
            .. Stickers.All.Select(s => new LibraryTile("smiley", s.NameIn(language), vm.AddStickerCommand, s.Name, pictures ? StickerThumb(s.Name) : null, s.Group, s.WordsIn(language)))];
    }

    /// <summary>A sticker whole in the middle of its tile: a tile's picture fills the tile, which would cut a square one above and below.</summary>
    static ImageSource? StickerThumb(string name)
    {
        if (ImageCache.At(Stickers.File(name), 0) is not { } picture)
            return null; // its icon then
        var drawing = new DrawingGroup();
        drawing.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 168, 56))));
        drawing.Children.Add(new ImageDrawing(picture, new Rect(62, 6, 44, 44)));
        drawing.Freeze();
        return new DrawingImage(drawing);
    }

    /// <summary>The chip an effect shows under.</summary>
    static string EffectGroup(EffectKind kind) => kind switch
    {
        EffectKind.Shake or EffectKind.ZoomPunch or EffectKind.MotionBlur => "motion",
        EffectKind.Flash or EffectKind.Glow or EffectKind.Vignette => "light",
        EffectKind.Glitch or EffectKind.RgbSplit => "glitch",
        _ => "retro",
    };

    /// <summary>
    /// The Effects pane's tiles: each effect (with <paramref name="thumbs"/>, as it looks on the clip's picture at the
    /// playhead), then the two shortcuts to what a part's tools already do, Freeze and Slow-mo.
    /// </summary>
    public static IReadOnlyList<LibraryTile> EffectTiles(EditorViewModel vm, IReadOnlyDictionary<EffectKind, ImageSource?>? thumbs = null) =>
    [
        .. Enum.GetValues<EffectKind>().Select(kind => new LibraryTile("sparkle", App.Text.Get(EditorViewModel.EffectKey(kind)), vm.AddEffectCommand, kind,
            thumbs?.GetValueOrDefault(kind), EffectGroup(kind))),
        new LibraryTile("snowflake", App.Text.Get("editor.part.freeze"), vm.FreezeCommand, Group: "motion"),
        new LibraryTile("gauge", App.Text.Get("editor.fx.slowmo"), vm.SlowMoCommand, Group: "motion"),
    ];

    static IEnumerable<LibraryTile> Draw(EditorViewModel vm)
    {
        yield return Tile("pen-nib", "editor.tile.draw", vm.DrawCommand);
        yield return Tile("arrow-up-right", "editor.arrow", vm.ShapeToolCommand, ShapeKind.Arrow);
        yield return Tile("circle", "editor.ellipse", vm.ShapeToolCommand, ShapeKind.Ellipse);
        yield return Tile("square", "editor.rectangle", vm.ShapeToolCommand, ShapeKind.Rectangle);
        yield return Tile("drop-half", "editor.tile.blur", vm.BlurCommand);
        if (vm.CanZoom)
            yield return Tile("magnifying-glass-plus", "editor.tile.zoom", vm.ZoomCommand);
        if (vm.CanCrop)
            yield return Tile("crop", "editor.tile.crop", vm.CropCommand);
    }

    /// <summary>A text style as it draws on the picture, for its tile (16:10, twice the tile's size for a sharp scale).</summary>
    static ImageSource TextSample(TextEffect effect)
    {
        var frame = new Size(168, 105);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Application.Current?.TryFindResource("Bg") as Brush ?? Brushes.Black, null, new Rect(frame));
            ItemRenderer.Draw(dc, new TextItem(Guid.Empty, 0, 1, "Aa", new Rect(0.1, 0.15, 0.8, 0.7), "#FFFFFF", 0.4, effect), frame);
        }
        var sample = new RenderTargetBitmap(336, 210, 192, 192, PixelFormats.Pbgra32);
        sample.Render(visual);
        sample.Freeze();
        return sample;
    }
}
