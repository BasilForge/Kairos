using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Kairos.Engine;

/// <summary>One copied frame of the canvas: 32-bit BGRA rows, <see cref="Width"/> × 4 bytes each.</summary>
public sealed record ScreenshotFrame(byte[] Bgra, int Width, int Height);

/// <summary>Saves a screenshot as a PNG: opaque, at the frame's own size, never over another file.</summary>
public static class ScreenshotWriter
{
    /// <summary>A part file this old was left by a crash (a write takes well under a second).</summary>
    static readonly TimeSpan Stale = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Writes <paramref name="frame"/> to <paramref name="path"/>, or to "name (2).png" and so on when that is taken.
    /// The file appears whole (written beside it, then renamed). Returns where it went.
    /// </summary>
    public static string Write(string path, ScreenshotFrame frame)
    {
        string folder = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(folder);
        ClearLeftovers(folder);
        // A dot file: the Clips page never lists it, even for the moment it exists.
        string temp = Path.Combine(folder, "." + Path.GetFileName(path) + ".part");
        var pin = GCHandle.Alloc(frame.Bgra, GCHandleType.Pinned);
        try
        {
            // 32bppRgb ignores the fourth byte: the canvas is see-through where nothing is drawn, the picture is not.
            using var bitmap = new Bitmap(frame.Width, frame.Height, frame.Width * 4, PixelFormat.Format32bppRgb, pin.AddrOfPinnedObject());
            bitmap.Save(temp, ImageFormat.Png);
        }
        finally
        {
            pin.Free();
        }
        try
        {
            return ClipOrganizer.Move(temp, path);
        }
        catch
        {
            Share.ClipTranscoder.TryDelete(temp);
            throw;
        }
    }

    /// <summary>
    /// The picture at <paramref name="seconds"/> of <paramref name="clip"/>, at its full size, saved as a screenshot is: in
    /// <paramref name="root"/> (its game's folder with <paramref name="perAppFolders"/>), named after the game of
    /// <paramref name="nameFrom"/> (the clip itself, or the clip a joined edit was opened on) and <paramref name="now"/>.
    /// </summary>
    public static string FromClip(string clip, double seconds, string root, bool perAppFolders, DateTime now, string? nameFrom = null)
    {
        var frame = PictureAt(clip, seconds);
        string app = AppOf(root, nameFrom ?? clip);
        return Write(ClipOrganizer.TargetPath(root, app, now, perAppFolders, ".png"), frame);
    }

    /// <summary>
    /// A saved edit's cover: its own picture at <paramref name="seconds"/> (the edit as it was written: turned, coloured, with
    /// what is drawn on it), beside it as "name cover.png", or "name cover (2).png" and so on when that is taken.
    /// </summary>
    public static string Cover(string clip, double seconds) =>
        Write(Path.Combine(Path.GetDirectoryName(clip)!, Path.GetFileNameWithoutExtension(clip) + " cover.png"), PictureAt(clip, seconds));

    static ScreenshotFrame PictureAt(string clip, double seconds)
    {
        int width = Share.ClipTranscoder.Probe(clip).Width;
        using var grabber = new Share.FrameGrabber(clip);
        var frame = grabber.Grab(seconds, width, exact: true) ?? throw new Share.ShareException("No picture could be read there.");
        return new ScreenshotFrame(frame.Bgra, frame.Width, frame.Height);
    }

    /// <summary>The game a clip is of: its folder under the clips folder (or its name's), else what its name says, else the desktop.</summary>
    internal static string AppOf(string root, string clip)
    {
        string relative = root.Length > 0 ? Path.GetRelativePath(root, clip) : clip;
        bool inside = root.Length > 0 && !Path.IsPathRooted(relative) && !relative.StartsWith("..", StringComparison.Ordinal);
        return inside ? ClipLibrary.GroupOf(root, clip)
            : ClipLibrary.TitleOf(Path.GetFileNameWithoutExtension(clip)) ?? ClipOrganizer.AppFolderName(null, null, null);
    }

    /// <summary>
    /// Part files a crash left in <paramref name="folder"/>; one being written right now is left alone. Kairos's own only
    /// (dot files): a cover goes into any folder the user picked, where a "picture.png.part" is another program's download.
    /// </summary>
    static void ClearLeftovers(string folder)
    {
        foreach (var part in new DirectoryInfo(folder).EnumerateFiles(".*.png.part"))
            if (DateTime.Now - part.LastWriteTime > Stale)
                try
                {
                    part.Delete();
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                }
    }
}
