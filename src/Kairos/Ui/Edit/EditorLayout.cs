namespace Kairos.Ui.Edit;

/// <summary>The editor's three sizes (spec §11.4), from the smaller of its width and height tests.</summary>
public enum SizeLevel { Full, Compact, Small }

/// <summary>
/// One look's room at one size level (DIPs). Advanced sets TopBar to Transport and its library; Simple sets TopBar, Timeline,
/// the tool row and its tiles, and the sheet (no transport: its play bar floats over the picture). The picture fills what is left.
/// Advanced's are its cards' own sizes: the gaps between the cards (<see cref="EditorLayout.Gap"/>) come on top.
/// </summary>
/// <param name="Library">Advanced's library card, its rail and the open tab's pane (0: no room for the pane beside the rail, it flies out over the picture).</param>
/// <param name="LibraryRail">The library's rail of tabs (Simple: 0, its tools are tiles); icons alone under 76.</param>
public sealed record LookSizes(double TopBar, double Properties, double LayersList, double Timeline, double Transport, double ToolRow,
    double TileW, double TileH, bool TileWords, double SheetWidth, double Library = 0, double LibraryRail = 0);

/// <summary>
/// Where the editor host's pieces go for a look (spec §6.1, §6.6). Rows: 0 the top bar, 1 the picture (the rest), 2 Simple's
/// transport, 3 Simple's tile row, 4 the timeline panel. Columns: 0 Advanced's library, 1 a picture's layers list, 2 the picture
/// (the rest), 3 the properties panel (Simple's open sheet). The timeline panel sits in <see cref="TimelineColumn"/> of
/// <see cref="TimelineRow"/>; the properties panel in row 1, column 3.
/// </summary>
/// <param name="TimelineRow">Row 4, or row 1 for a picture's layers list beside it (Advanced).</param>
/// <param name="TimelineColumns">How many columns the timeline panel spans from <paramref name="TimelineColumn"/>.</param>
/// <param name="PropertiesRows">How many rows the properties panel spans from row 1.</param>
/// <param name="Transport">The timeline panel's own tool strip shows (Advanced, a clip).</param>
/// <param name="Timeline">The timeline panel shows at all (a picture in Simple has none).</param>
/// <param name="TimelineColumn">Column 1, or 0 for Advanced's timeline card, under all three cards above it.</param>
public sealed record HostCells(double TopBar, double SimpleTransport, double ToolRow, double TimelinePanel, double ListColumn, double PropertiesColumn,
    int TimelineRow, int TimelineColumns, int PropertiesRows, TimelineShape Shape, bool Transport, bool Timeline, int TimelineColumn = 1);

/// <summary>
/// How the editor shares its room at a size; the window itself never grows for it. The picture takes what the look's
/// panels leave, and the timeline's video row grows into what its rows leave unused.
/// </summary>
internal static class EditorLayout
{
    public const double MaxVideoRow = 80;

    /// <summary>Advanced's cards are this far from each other and from the window's edges.</summary>
    public const double Gap = 8;

    /// <summary>A card's corners (its edge is 1 DIP inside them).</summary>
    public const double CardRadius = 12;

    /// <summary>The pane of the library's open tab when it flies out over the picture (the Full size's pane: 404 less the rail).</summary>
    public const double LibraryFlyout = 328;

    /// <summary>The play row at the bottom of Advanced's picture card.</summary>
    public const double PlayRow = 52;

    /// <summary>The video row grows into the height its rows leave unused, up to <see cref="MaxVideoRow"/> (bigger frames, no empty band under one row).</summary>
    public static double VideoRow(double timelineHeight, double rowsHeight) =>
        Math.Clamp(TimelineLayout.VideoRowHeight + (timelineHeight - rowsHeight), TimelineLayout.VideoRowHeight, MaxVideoRow);

    /// <summary>The properties panel's tabs show their words from this width; narrower, their icons alone (tooltips name them).</summary>
    internal static bool TabWords(double panelWidth) => panelWidth >= 300;

    public static SizeLevel Level(double width, double height) =>
        width >= 1600 && height >= 900 ? SizeLevel.Full : width >= 1280 && height >= 720 ? SizeLevel.Compact : SizeLevel.Small;

    public static LookSizes Sizes(EditorLook look, SizeLevel level) => (look, level) switch
    {
        // Four cards (owner, 2026-11-21): the library 404, 340, or its rail alone; the properties 348, 300, 280; the timeline
        // card (its tool strip and its layers) 322, 280, 240.
        (EditorLook.Advanced, SizeLevel.Full) => Advanced(52, 348, 220, 278, 44, library: 404, rail: 76),
        (EditorLook.Advanced, SizeLevel.Compact) => Advanced(52, 300, 190, 236, 44, library: 340, rail: 76),
        (EditorLook.Advanced, _) => Advanced(48, 280, 190, 200, 40, library: 0, rail: 56), // 190: a track's name beside its eye and lock
        // The sheet docks beside the picture (spec D.1); the play bar floats over the picture, so it takes no row of its own.
        (_, SizeLevel.Full) => Simple(60, 90, 84, 70, words: true, 214, 440),
        (_, SizeLevel.Compact) => Simple(60, 82, 72, 62, words: true, 190, 380),
        _ => Simple(52, 64, 56, 52, words: false, 170, 300),
    };

    /// <summary>
    /// The host grid for a look: Advanced has its library, the picture and the properties as cards side by side and the timeline
    /// card under all three (its tool strip, then the layers); a picture's layers list stands beside the picture with no time
    /// (spec §6.6); Simple keeps a row for its tiles, and its open sheet takes column 3 (Advanced has none).
    /// </summary>
    public static HostCells Host(EditorLook look, LookSizes s, bool picture, bool sheetOpen) => (look, picture) switch
    {
        (EditorLook.Advanced, true) => new(s.TopBar, 0, 0, 0, s.LayersList, s.Properties, 1, 1, 1, TimelineShape.NamesOnly, false, true),
        (EditorLook.Advanced, false) => new(s.TopBar, 0, 0, s.Transport + s.Timeline, 0, s.Properties, 4, 4, 1, TimelineShape.Layers, true, true, 0),
        // A picture in Simple has no transport and no timeline.
        (_, true) => new(s.TopBar, 0, s.ToolRow, 0, 0, sheetOpen ? s.SheetWidth : 0, 4, 3, 1, TimelineShape.Simple, false, false),
        _ => new(s.TopBar, s.Transport, s.ToolRow, s.Timeline, 0, sheetOpen ? s.SheetWidth : 0, 4, 3, 1, TimelineShape.Simple, false, true),
    };

    /// <summary>
    /// The library card's width in a host this wide: its rail and pane, or the rail alone (the pane then flies out over the
    /// picture) where the pane would leave the picture under <see cref="Dividers.MinPicture"/> beside the narrowest properties
    /// card and a picture's layers list.
    /// </summary>
    /// <param name="wished">The width last dragged (null: the size level's own), held inside what the picture leaves.</param>
    public static double LibraryWidth(LookSizes s, double hostWidth, double listColumn, double? wished = null)
    {
        double room = hostWidth - listColumn - Dividers.MinPanel - 4 * Gap - Dividers.MinPicture;
        return s.Library > s.LibraryRail && room >= s.Library ? Math.Clamp(wished ?? s.Library, Dividers.MinLibrary, Math.Min(Dividers.MaxLibrary, room)) : s.LibraryRail;
    }

    static LookSizes Advanced(double topBar, double properties, double layersList, double timeline, double transport, double library, double rail) =>
        new(topBar, properties, layersList, timeline, transport, 0, 0, 0, false, 0, library, rail);

    static LookSizes Simple(double topBar, double toolRow, double tileW, double tileH, bool words, double timeline, double sheetWidth) =>
        new(topBar, 0, 0, timeline, 0, toolRow, tileW, tileH, words, sheetWidth);
}

/// <summary>
/// Advanced's drag dividers (spec C): the library's and the properties card's widths and the timeline card's height. A size the
/// user dragged is a wish, held inside these limits on every layout pass, so the picture always keeps its room.
/// </summary>
public static class Dividers
{
    public const double MinPanel = 260, MaxPanel = 520, MinPicture = 560, MinTimeline = 200, MinPictureHeight = 220, Step = 16;

    /// <summary>The library card with its pane beside its rail: never narrower than three tiles need, never wider than the widest properties.</summary>
    public const double MinLibrary = 300, MaxLibrary = 520;

    /// <summary>The panel's width: 260 .. min(520, the host's width less the picture's 560); never below 260, however small the host.</summary>
    public static double PanelWidth(double wanted, double hostWidth) => Math.Max(MinPanel, Math.Min(wanted, Math.Min(MaxPanel, hostWidth - MinPicture)));

    /// <summary>The timeline panel's height: 200 .. the host's height less the top bar and the picture's 220; never below 200.</summary>
    public static double TimelineHeight(double wanted, double hostHeight, double topBar) =>
        Math.Max(MinTimeline, Math.Min(wanted, hostHeight - topBar - MinPictureHeight));

    /// <summary>
    /// A panel's size once its divider moves by <paramref name="change"/> in the divider's own coordinates, as a Thumb reports a
    /// drag: toward the picture (left, up; right in Arabic, where the host mirrors) is negative, so the panel grows.
    /// </summary>
    public static double Moved(double size, double change) => size - change;

    /// <summary>
    /// An arrow key's move of a focused divider in its own coordinates, Left still to the left in Arabic; <paramref name="sideways"/>
    /// for the panel's divider (Left, Right), else the timeline's (Up, Down). Null: not one of its arrows.
    /// </summary>
    public static double? KeyMove(System.Windows.Input.Key key, bool sideways, bool rightToLeft) => (key, sideways) switch
    {
        (System.Windows.Input.Key.Left, true) => rightToLeft ? Step : -Step,
        (System.Windows.Input.Key.Right, true) => rightToLeft ? -Step : Step,
        (System.Windows.Input.Key.Up, false) => -Step,
        (System.Windows.Input.Key.Down, false) => Step,
        _ => null,
    };
}
