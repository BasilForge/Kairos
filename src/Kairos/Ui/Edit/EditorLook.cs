namespace Kairos.Ui.Edit;

/// <summary>How the editor is laid out: tiles and a sheet (Simple), or tools, layers and properties (Advanced). One model under both.</summary>
public enum EditorLook { Simple, Advanced }

/// <summary>
/// Simple's tiles (Item: the small sheet of a line, shape, image or several kinds chosen, which have no tile of their own).
/// Trim is Cut (قص): it cuts at the playhead at once, with no sheet.
/// </summary>
public enum SimpleTool { Trim, Speed, Text, Captions, Zoom, Frame, Colors, Blur, Sound, Transitions, Crop, Draw, Shapes, Item }

/// <summary>Simple's rules: which tiles show, the mode each starts, the sections its sheet shows, and the tile a choice opens.</summary>
public static class SimpleSheet
{
    static readonly SimpleTool[] ClipTiles =
        [SimpleTool.Trim, SimpleTool.Speed, SimpleTool.Text, SimpleTool.Captions, SimpleTool.Zoom, SimpleTool.Frame, SimpleTool.Colors, SimpleTool.Blur, SimpleTool.Sound, SimpleTool.Transitions];

    // A screenshot has no timeline: Draw and Shapes are Simple tiles there.
    static readonly SimpleTool[] PictureTiles = [SimpleTool.Crop, SimpleTool.Text, SimpleTool.Draw, SimpleTool.Shapes, SimpleTool.Blur, SimpleTool.Colors];

    public static IReadOnlyList<SimpleTool> Tiles(bool picture) => picture ? PictureTiles : ClipTiles;

    public static EditMode ModeOf(SimpleTool t) => t switch
    {
        SimpleTool.Zoom => EditMode.Zoom,
        SimpleTool.Blur => EditMode.Blur,
        SimpleTool.Transitions => EditMode.Transitions,
        SimpleTool.Crop => EditMode.Crop,
        SimpleTool.Draw => EditMode.Draw,
        SimpleTool.Shapes => EditMode.Shapes,
        _ => EditMode.None,
    };

    /// <summary>The section templates the sheet of <paramref name="t"/> shows for what the inspector is on.</summary>
    public static IReadOnlyList<string> Sections(SimpleTool t, InspectorPage page) => t switch
    {
        SimpleTool.Trim => [], // no sheet: Cut cuts at once (EditorViewModel.OpenTool)
        SimpleTool.Speed => page == InspectorPage.Part ? ["PartHoldSection", "PartSpeedSection"] : ["ClipSpeedSection"],
        SimpleTool.Text or SimpleTool.Captions => page == InspectorPage.Text ? ["TextWordsSection", "TextMotionSection", "TextPlaceSection"] : [],
        SimpleTool.Zoom => page == InspectorPage.Part ? ["ZoomLevelsSection", "PartZoomSection"] : ["ZoomLevelsSection", "ZoomHintSection"],
        SimpleTool.Frame => ["FrameSection"],
        SimpleTool.Colors => page == InspectorPage.Part ? ["PartLookSection"] : ["ClipLookSection", "ClipColourSection"],
        SimpleTool.Blur => page == InspectorPage.Blur ? ["BlurSection"] : [],
        SimpleTool.Sound => page switch
        {
            InspectorPage.Track => ["TrackSection"],
            InspectorPage.Part => ["PartSoundSection", "AddedSoundsSection"],
            _ => ["ClipSoundSection", "AddedSoundsSection"],
        },
        SimpleTool.Transitions => ["TransitionSection"],
        SimpleTool.Crop => ["CropSection"],
        SimpleTool.Draw => ["LineSection"],
        SimpleTool.Shapes => ["ShapeSection"],
        _ => page switch
        {
            InspectorPage.Line => ["LineSection"],
            InspectorPage.Shape => ["ShapeSection"],
            InspectorPage.Image => ["ImageSection"],
            InspectorPage.Mixed => ["MixedSection"],
            _ => [],
        },
    };

    /// <summary>Whether the sheet of <paramref name="t"/> changes the whole clip on <paramref name="page"/> (nothing chosen): its speed, colours or sound.</summary>
    public static bool ActsOnWholeClip(SimpleTool t, InspectorPage page) =>
        page == InspectorPage.Clip && t is SimpleTool.Speed or SimpleTool.Colors or SimpleTool.Sound;

    /// <summary>
    /// The text key of the sheet's own line of help (null: none), only ever what is true now: a part's Zoom says how to draw
    /// its area (its section shows only a zoom already made), Blur's drag only while its mode runs, Captions what they are
    /// while none are made yet. A sheet left with nothing to show closes instead (EditorViewModel.FollowChoice).
    /// </summary>
    public static string? Hint(SimpleTool t, InspectorPage page, EditMode mode) => t switch
    {
        SimpleTool.Zoom when page == InspectorPage.Part => "editor.hint.zoom",
        SimpleTool.Blur when mode == EditMode.Blur => "editor.note.dragBlur",
        SimpleTool.Captions when Sections(t, page).Count == 0 => "editor.captionsTip",
        _ => null,
    };

    /// <summary>
    /// The text key of the card header's hint, the next step: a part chosen with no sheet open, a tool now; else a part, then a
    /// tool (owner, 2026-11-20).
    /// </summary>
    public static string HintKey(bool partsChosen, SimpleTool? open) =>
        partsChosen && open == null ? "editor.simple.pickTool" : "editor.simple.tapPart";

    /// <summary>
    /// The tile whose sheet shows what is chosen (spec §11.1); <paramref name="open"/> is the tile open now. A part has no
    /// sheet of its own: pressed, it is only chosen (owner, 2026-11-20), and only a sheet open on parts shows it.
    /// </summary>
    /// <param name="captions">The chosen texts are captions.</param>
    public static SimpleTool? ForChoice(InspectorPage page, bool captions, SimpleTool? open) => page switch
    {
        InspectorPage.Text => captions ? SimpleTool.Captions : SimpleTool.Text,
        InspectorPage.Blur => SimpleTool.Blur,
        InspectorPage.Track => SimpleTool.Sound,
        // Sound too: its sheet sets the chosen part's own tracks (spec §6.2). Any other sheet closes: it cannot act on a part.
        InspectorPage.Part => open is SimpleTool.Speed or SimpleTool.Colors or SimpleTool.Transitions or SimpleTool.Zoom or SimpleTool.Sound ? open : null,
        // Draw and Shapes are tiles on a picture only: there they keep the lines and shapes they made.
        InspectorPage.Line when open == SimpleTool.Draw => SimpleTool.Draw,
        InspectorPage.Shape when open == SimpleTool.Shapes => SimpleTool.Shapes,
        InspectorPage.Line or InspectorPage.Shape or InspectorPage.Image or InspectorPage.Mixed => SimpleTool.Item,
        _ => open, // the whole clip (and a crop or transitions mode's own page)
    };
}

/// <summary>A tab of Advanced's properties panel: the Video page's (a part pressed) and the Text page's.</summary>
public enum InspectorTab { Speed, Colour, Sound, Zoom, Words, Motion, Place }

/// <summary>Advanced's properties panel: the tabs of what the inspector is on, and the sections of its tab one under another.</summary>
public static class InspectorSections
{
    static readonly InspectorTab[] PartTabs = [InspectorTab.Speed, InspectorTab.Colour, InspectorTab.Sound, InspectorTab.Zoom];
    static readonly InspectorTab[] TextTabs = [InspectorTab.Words, InspectorTab.Motion, InspectorTab.Place];

    /// <summary>The page's tabs (none: its sections all show, one under another).</summary>
    public static IReadOnlyList<InspectorTab> Tabs(InspectorPage page) => page switch
    {
        InspectorPage.Part => PartTabs,
        InspectorPage.Text => TextTabs,
        _ => [],
    };

    /// <param name="hasTransform">The choice has a box: its position and size come first.</param>
    /// <param name="tab">The page's tab (one it has not: its first).</param>
    /// <param name="partZoomed">Some chosen part zooms: its zoom shows, else how to make one.</param>
    /// <param name="keyed">The chosen item has keys: how its values go from one to the next shows under them.</param>
    public static IReadOnlyList<string> For(InspectorPage page, bool hasTransform, InspectorTab tab, bool partZoomed, bool keyed = false)
    {
        string[] place = keyed ? ["TransformSection", "KeyEaseSection"] : ["TransformSection"];
        var tabs = Tabs(page);
        if (tabs.Count > 0 && !tabs.Contains(tab))
            tab = tabs[0];
        return page switch
        {
            InspectorPage.Facts => ["FactsSection"],
            InspectorPage.Clip => ["ClipLookSection", "ClipColourSection"], // a picture's (a clip's Advanced shows Add)
            InspectorPage.Part => tab switch
            {
                InspectorTab.Speed => ["PartHoldSection", "PartSpeedSection"],
                InspectorTab.Colour => ["PartLookSection", "ClipColourSection"],
                InspectorTab.Sound => ["PartSoundSection", "SoundHintSection"],
                _ => [partZoomed ? "PartZoomSection" : "ZoomHintSection", "ClipPictureSection"], // the picture's shape: zoomed, flipped, turned
            },
            InspectorPage.Text => tab switch
            {
                InspectorTab.Words => ["TextWordsSection"],
                InspectorTab.Motion => ["TextMotionSection"],
                _ => [.. hasTransform ? place : [], "TextPlaceSection", "BlendSection"],
            },
            // A picture and a video over the picture: a colour removed from it and its mask, under its own section.
            // Everything drawn on the picture ends with how it mixes with what is under it.
            InspectorPage.Image or InspectorPage.VideoItem => [.. hasTransform ? place : [], page + "Section", "KeySection", "MaskSection", "BlendSection"],
            InspectorPage.Shape => [.. hasTransform ? place : [], "ShapeSection", "BlendSection"],
            InspectorPage.Line => ["LineSection", "BlendSection"],
            InspectorPage.Blur when hasTransform => [.. place, page + "Section"],
            _ => [page + "Section"],
        };
    }
}
