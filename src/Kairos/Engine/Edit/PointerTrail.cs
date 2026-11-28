using System.Windows;

namespace Kairos.Engine.Edit;

/// <summary>
/// Where the pointer was during a clip (its own seconds, shares of the picture; <see cref="CursorTrail"/> recorded it), for
/// a zoom that follows it: smoothed over a second, so the picture glides instead of shaking with every small move.
/// </summary>
/// <param name="SourceAspect">The clip's width / height (a 9:16 frame places the pointer through it).</param>
public sealed record PointerTrail(IReadOnlyList<(double T, double X, double Y)> Points, double SourceAspect)
{
    /// <summary>Half the second the pointer is smoothed over.</summary>
    const double Half = 0.5;

    /// <summary>The smoothed pointer at a clip second; null when it was hidden all around it (the zoom then stays where it was set).</summary>
    public Point? At(double t)
    {
        double x = 0, y = 0;
        int n = 0;
        for (double s = t - Half; s <= t + Half + 1e-9; s += Half / 5)
            if (Raw(s) is { } p)
            {
                x += p.X;
                y += p.Y;
                n++;
            }
        return n == 0 ? null : new Point(x / n, y / n);
    }

    /// <summary>The pointer at a moment, between its two nearest points; null more than half a second from any.</summary>
    Point? Raw(double t)
    {
        int lo = 0, hi = Points.Count - 1;
        if (hi < 0)
            return null;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (Points[mid].T <= t)
                lo = mid;
            else
                hi = mid - 1;
        }
        var a = Points[lo];
        if (a.T > t)
            return t >= a.T - Half ? new Point(a.X, a.Y) : null;
        if (lo + 1 < Points.Count && Points[lo + 1] is var b && b.T - a.T <= 2 * Half)
        {
            double k = (t - a.T) / Math.Max(1e-9, b.T - a.T);
            return new Point(a.X + (b.X - a.X) * k, a.Y + (b.Y - a.Y) * k);
        }
        return t - a.T <= Half ? new Point(a.X, a.Y) : null;
    }

    /// <summary>
    /// A zoom area of the same size centred on the pointer (where the clip's flips and turn show it; on the frame when there
    /// is one), kept inside the picture.
    /// </summary>
    public Rect Follow(Rect zoom, double t, FrameLayout? frame, ClipTurn turn = default)
    {
        if (At(t) is not { } p)
            return zoom;
        p = turn.ToShown(p);
        if (frame != null)
            p = frame.ToFrame(p, turn.Quarter ? 1 / SourceAspect : SourceAspect);
        double x = Math.Clamp(p.X - zoom.Width / 2, 0, Math.Max(0, 1 - zoom.Width));
        double y = Math.Clamp(p.Y - zoom.Height / 2, 0, Math.Max(0, 1 - zoom.Height));
        return new Rect(x, y, zoom.Width, zoom.Height);
    }
}
