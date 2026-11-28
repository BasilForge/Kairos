using System.Windows;

namespace Kairos.Engine.Edit;

/// <summary>
/// The clip's picture mirrored and turned: mirrored first as it is stored (left to right, top to bottom), then turned
/// clockwise by <see cref="Turn"/> degrees (0, 90, 180 or 270; anything else is no turn). The one description of it: the
/// saved clip's filters, the processor's preview (the same text), the card's sampling and where a point of the stored
/// picture is shown all come from here.
/// </summary>
public readonly record struct ClipTurn(bool FlipH, bool FlipV, int Turn)
{
    /// <summary>A quarter turn: the picture's width and height change places.</summary>
    public bool Quarter => Turn is 90 or 270;

    /// <summary>Nothing is done to the picture (half round with both flips is the picture as it was).</summary>
    public bool IsPlain => Filter == null;

    /// <summary>FFmpeg's filters for it, the first of the picture's chain; null: none. Half round is both flips.</summary>
    public string? Filter
    {
        get
        {
            bool half = Turn == 180;
            string text = string.Join(",", new[] { FlipH != half ? "hflip" : null, FlipV != half ? "vflip" : null, Turn == 90 ? "transpose=1" : Turn == 270 ? "transpose=2" : null }.Where(f => f != null));
            return text.Length == 0 ? null : text;
        }
    }

    /// <summary>The shown picture's size for a stored one's.</summary>
    public (int W, int H) Size(int w, int h) => Quarter ? (h, w) : (w, h);

    /// <summary>Where a point of the shown picture is in the stored one (0..1 of each).</summary>
    public Point ToStored(Point shown)
    {
        var (x, y) = Turn switch { 90 => (shown.Y, 1 - shown.X), 180 => (1 - shown.X, 1 - shown.Y), 270 => (1 - shown.Y, shown.X), _ => (shown.X, shown.Y) };
        return new Point(FlipH ? 1 - x : x, FlipV ? 1 - y : y);
    }

    /// <summary>Where a point of the stored picture is shown.</summary>
    public Point ToShown(Point stored)
    {
        double x = FlipH ? 1 - stored.X : stored.X, y = FlipV ? 1 - stored.Y : stored.Y;
        return Turn switch { 90 => new Point(1 - y, x), 180 => new Point(1 - x, 1 - y), 270 => new Point(y, 1 - x), _ => new Point(x, y) };
    }

    /// <summary>
    /// The picture as it is shown, mirrored left to right (<paramref name="across"/>) or top to bottom: under a quarter turn
    /// that is the stored picture's other flip.
    /// </summary>
    public ClipTurn Mirrored(bool across) => across != Quarter ? this with { FlipH = !FlipH } : this with { FlipV = !FlipV };

    /// <summary>Turned further, clockwise by <paramref name="degrees"/> (a negative number: the other way).</summary>
    public ClipTurn By(int degrees) => this with { Turn = ((Turn + degrees) % 360 + 360) % 360 };
}
