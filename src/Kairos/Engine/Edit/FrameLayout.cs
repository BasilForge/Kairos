using System.Windows;

namespace Kairos.Engine.Edit;

/// <summary>How a wide clip fills a 9:16 frame: a window cut out of it, the whole picture over a blurred copy, or the camera on top.</summary>
public enum FrameKind { Fill, Blur, Camera }

/// <summary>
/// The 9:16 picture an edit is written as. Everything the editor draws (texts, drawings, blur boxes, zoom) is in 0..1 of
/// this frame; the clip's own picture sits in its <see cref="GameBox"/>, showing its <see cref="SourceWindow"/>.
/// </summary>
/// <param name="Position">Where the window sits across the clip (0 left, 1 right): Fill and Camera.</param>
/// <param name="Camera">The clip's camera file (Camera only).</param>
/// <param name="CameraOffset">Seconds the camera file is ahead of the clip: camera time = clip time + this.</param>
public sealed record FrameLayout(FrameKind Kind, double Position = 0.5, string? Camera = null, double CameraOffset = 0)
{
    /// <summary>Width / height of the frame.</summary>
    public const double Aspect = 9 / 16.0;

    /// <summary>The recorder's own camera band: an edited and a recorded 9:16 clip look alike.</summary>
    public const double CameraShare = CameraMath.CameraBand;

    /// <summary>The frame in pixels for a short side (the share sites' 1080x1920 by default), even.</summary>
    public static (int W, int H) Size(int shortSide = Share.SharePlanner.VerticalWidth)
    {
        int w = Math.Max(2, shortSide) & ~1;
        return (w, (int)Math.Round(w * 16 / 9.0) & ~1);
    }

    /// <summary>Where the clip's picture is in the frame (0..1 of it).</summary>
    public Rect GameBox(double sourceAspect) => Kind switch
    {
        FrameKind.Blur => Middle(Math.Min(1, Aspect / Math.Max(0.01, sourceAspect))),
        FrameKind.Camera => new Rect(0, CameraShare, 1, 1 - CameraShare),
        _ => new Rect(0, 0, 1, 1),
    };

    static Rect Middle(double height) => new(0, (1 - height) / 2, 1, height);

    /// <summary>The part of the clip (0..1 of it) its box shows: all of it on Blur; else the box's shape slid by <see cref="Position"/>.</summary>
    public Rect SourceWindow(double sourceAspect)
    {
        if (Kind == FrameKind.Blur)
            return new Rect(0, 0, 1, 1);
        var box = GameBox(sourceAspect);
        double boxAspect = box.Width / box.Height * Aspect, a = Math.Max(0.01, sourceAspect);
        if (boxAspect <= a)
        {
            double w = boxAspect / a;
            return new Rect((1 - w) * Math.Clamp(Position, 0, 1), 0, w, 1);
        }
        double h = a / boxAspect; // a clip taller than its box: the middle of it
        return new Rect(0, (1 - h) / 2, 1, h);
    }

    /// <summary>A point of the frame as a point of the clip (kept inside the clip's box first).</summary>
    public Point ToSource(Point frame, double sourceAspect)
    {
        var (box, window) = (GameBox(sourceAspect), SourceWindow(sourceAspect));
        double x = Math.Clamp(frame.X, box.Left, box.Right), y = Math.Clamp(frame.Y, box.Top, box.Bottom);
        return new Point(window.X + (x - box.X) / box.Width * window.Width, window.Y + (y - box.Y) / box.Height * window.Height);
    }

    /// <summary>A point of the clip as a point of the frame (outside it when the window does not show it).</summary>
    public Point ToFrame(Point source, double sourceAspect)
    {
        var (box, window) = (GameBox(sourceAspect), SourceWindow(sourceAspect));
        return new Point(box.X + (source.X - window.X) / window.Width * box.Width, box.Y + (source.Y - window.Y) / window.Height * box.Height);
    }

    /// <summary>The part of a box of the frame over the clip, in the clip's coordinates; null when it is not over it.</summary>
    public Rect? SourceBox(Rect frameBox, double sourceAspect)
    {
        var over = Rect.Intersect(frameBox, GameBox(sourceAspect));
        if (over.IsEmpty || over.Width <= 1e-9 || over.Height <= 1e-9)
            return null;
        return new Rect(ToSource(over.TopLeft, sourceAspect), ToSource(over.BottomRight, sourceAspect));
    }
}
