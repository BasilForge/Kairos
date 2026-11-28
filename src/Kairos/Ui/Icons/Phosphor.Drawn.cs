using System.Windows;
using System.Windows.Media;

namespace Kairos.Ui;

/// <summary>
/// Icons the app's Phosphor set lacks (the Windows-style picker's places and views), drawn here as centre lines in
/// Phosphor's own 256 square and widened with its 16-unit round stroke when first drawn, so they sit with the rest and
/// nothing is downloaded. A real Phosphor icon of the same name can take one's place: add it to phosphor-icons.txt, run
/// tools/phosphor-icons.ps1, and delete it here.
/// </summary>
internal static partial class Phosphor
{
    static readonly Dictionary<string, Func<Geometry>> Drawn = new()
    {
        // A track's eye: open, and struck through when its track is hidden.
        ["eye"] = () => Lines(Eye),
        ["eye-slash"] = () => Lines(Eye + " M56,40 L200,216"),
        // A track's lock: shut, and with its shackle swung open.
        ["lock"] = () => Lines(LockBody + " M88,96 V72 A40,40 0 0 1 168,72 V96"),
        ["lock-open"] = () => Lines(LockBody + " M88,96 V72 A40,40 0 0 1 164,52"),
        // Steam achievements: a cup with its two handles, on a stem and a foot.
        ["trophy"] = () => Lines("M72,40 H184 V96 A56,56 0 0 1 72,96 Z M72,64 H40 V76 A32,32 0 0 0 72,108 M184,64 H216 V76 A32,32 0 0 1 184,108 M128,152 V184 M96,184 H160 M88,216 H168"),
        // Snap: a horseshoe magnet, its two poles marked off.
        ["magnet"] = () => Lines("M56,40 H104 V136 A24,24 0 0 0 152,136 V40 H200 V136 A72,72 0 0 1 56,136 Z M56,88 H104 M152,88 H200"),
        // Freeze: a snowflake, three lines through the middle with a tip at top and bottom.
        ["snowflake"] = () => Lines("M128,32 V224 M45,80 L211,176 M45,176 L211,80 M104,48 L128,72 L152,48 M104,208 L128,184 L152,208"),
        // A marker: a flag on its pole, its free end notched.
        ["flag"] = () => Lines("M56,224 V40 M56,56 H208 L168,104 L208,152 H56"),
        // Flip: the line it is mirrored in, and a wing on each side of it (across; turned a quarter for top to bottom).
        ["flip-horizontal"] = () => Lines(Flip),
        ["flip-vertical"] = () => Turned(Lines(Flip), 90),
        // Trim to the playhead: the playhead's line, and a bracket on the side that is cut away.
        ["trim-start"] = () => Lines("M152,40 V216 M104,72 H56 V184 H104 M208,128 H184"),
        ["trim-end"] = () => Lines("M104,40 V216 M152,72 H200 V184 H152 M48,128 H72"),
        // Pick a colour from the picture: a dropper, its tip down to the left, a collar, its bulb up to the right.
        ["eyedropper"] = () => Lines("M40,216 V192 L136,96 L160,120 L64,216 Z M112,72 L184,144 M148,108 L176,80 M220,56 A24,24 0 1 1 172,56 A24,24 0 1 1 220,56 Z"),
        // Random theme colours: a die showing five.
        ["dice-five"] = () => Lines("M64,40 H192 A24,24 0 0 1 216,64 V192 A24,24 0 0 1 192,216 H64 A24,24 0 0 1 40,192 V64 A24,24 0 0 1 64,40 Z"
            + " M92,92 A4,4 0 1 1 91.9,92 Z M164,92 A4,4 0 1 1 163.9,92 Z M128,128 A4,4 0 1 1 127.9,128 Z M92,164 A4,4 0 1 1 91.9,164 Z M164,164 A4,4 0 1 1 163.9,164 Z"),
        // Donate: a heart, its two lobes meeting in a dip above and a point below (Phosphor's own outline).
        ["heart"] = () => Lines("M128,224 C128,224 24,168 24,102 A54,54 0 0 1 78,48 C100.59,48 119.94,60.31 128,80 C136.06,60.31 155.41,48 178,48 A54,54 0 0 1 232,102 C232,168 128,224 128,224 Z"),
        // Home: the roof, the walls, the door cut into the floor line.
        ["house"] = () => Lines("M40,216 V116 L128,40 L216,116 V216 H152 V160 H104 V216 Z"),
        // More about a line (its tooltip): an i in a circle.
        ["info"] = () => Lines("M224,128 A96,96 0 1 1 32,128 A96,96 0 1 1 224,128 Z M120,120 H128 V176 H136 M128,80 A4,4 0 1 1 127.9,80 Z"),
        // Documents: a page with its corner folded, two lines of text.
        ["file-text"] = () => Lines("M152,32 H56 A8,8 0 0 0 48,40 V216 A8,8 0 0 0 56,224 H200 A8,8 0 0 0 208,216 V88 Z M152,32 V88 H208 M96,136 H160 M96,172 H160"),
        // Desktop (the folder): a screen with its taskbar; This PC keeps Phosphor's desktop (a screen on a stand).
        ["monitor"] = () => Lines("M48,56 H208 A16,16 0 0 1 224,72 V168 A16,16 0 0 1 208,184 H48 A16,16 0 0 1 32,168 V72 A16,16 0 0 1 48,56 Z M32,152 H224"),
        // Pinned: a pin leaning like Windows' (its head up to the right).
        ["push-pin"] = () => Turned(Lines("M88,40 H168 M104,40 V112 L72,144 H184 L152,112 V40 M128,144 V224"), 45),
        // Large icons: four squares.
        ["squares-four"] = () => Lines("M48,48 H104 V104 H48 Z M152,48 H208 V104 H152 Z M48,152 H104 V208 H48 Z M152,152 H208 V208 H152 Z"),
        // OneDrive: a cloud's outline, three round puffs on a flat floor.
        ["cloud"] = () => Union(
            new EllipseGeometry(new Point(84, 156), 36, 36),
            new EllipseGeometry(new Point(124, 112), 52, 52),
            new EllipseGeometry(new Point(180, 148), 44, 44),
            new RectangleGeometry(new Rect(84, 140, 96, 52))),
    };

    const string Flip = "M128,32 V224 M96,72 L32,184 H96 Z M160,72 L224,184 H160 Z";

    const string Eye = "M32,128 C64,72 104,56 128,56 C152,56 192,72 224,128 C192,184 152,200 128,200 C104,200 64,184 32,128 Z M160,128 A32,32 0 1 1 96,128 A32,32 0 1 1 160,128 Z";

    const string LockBody = "M56,96 H200 A8,8 0 0 1 208,104 V208 A8,8 0 0 1 200,216 H56 A8,8 0 0 1 48,208 V104 A8,8 0 0 1 56,96 Z";

    /// <summary>The icons drawn here, beside the ones listed in phosphor-icons.txt.</summary>
    internal static IEnumerable<string> DrawnNames => Drawn.Keys;

    static Geometry Lines(string path) => Geometry.Parse(path);

    static Geometry Turned(Geometry geometry, double degrees)
    {
        var turned = geometry.Clone(); // a parsed geometry comes frozen
        turned.Transform = new RotateTransform(degrees, 128, 128);
        return turned;
    }

    static Geometry Union(params Geometry[] parts) =>
        parts.Skip(1).Aggregate(parts[0], (all, part) => new CombinedGeometry(GeometryCombineMode.Union, all, part)).GetOutlinedPathGeometry();

    /// <summary>A drawn icon's centre lines as Phosphor draws its own: a 16-unit stroke with round ends and joins, filled.</summary>
    static Geometry Widen(Geometry lines)
    {
        var pen = new Pen(Brushes.Black, 16) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        var shape = lines.GetWidenedPathGeometry(pen, 0.05, ToleranceType.Absolute).GetOutlinedPathGeometry(0.05, ToleranceType.Absolute);
        shape.Freeze();
        return shape;
    }
}
