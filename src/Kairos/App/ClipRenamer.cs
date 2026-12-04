using Kairos.Engine;
using Kairos.Engine.Edit;

namespace Kairos.App;

/// <summary>A clip renamed from its card: a new title before the same time, its camera file going with it.</summary>
public static class ClipRenamer
{
    /// <summary>
    /// "Valorant 2026-10-20 10-00-00.mp4" titled "Ace" becomes "Ace 2026-10-20 10-00-00.mp4" (" (2)" when that is taken,
    /// never over another file). Returns the clip's path after it: the same one when the title is empty or unchanged.
    /// </summary>
    /// <param name="drafts">The editor's drafts (<see cref="EditDraft.DefaultFolder"/>): the clip's draft and takes follow it.</param>
    public static string Rename(string path, string title, string? drafts = null)
    {
        string name = ClipOrganizer.Sanitize(title);
        string stem = Path.GetFileNameWithoutExtension(path);
        if (name.Length == 0 || name == ClipLibrary.TitleOf(stem))
            return path;
        string stamp = ClipLibrary.StampOf(stem)
            ?? File.GetLastWriteTime(path).ToString("yyyy-MM-dd HH-mm-ss", System.Globalization.CultureInfo.InvariantCulture);
        string target = Path.Combine(Path.GetDirectoryName(path)!, $"{name} {stamp}{Path.GetExtension(path)}");
        if (target == path)
            return path;
        string final = target;
        if (string.Equals(target, path, StringComparison.OrdinalIgnoreCase))
            HeldFile.Retry(() => File.Move(path, target)); // only its letters' case: the same file, renamed in place (never " (2)")
        else
            final = ClipOrganizer.Move(path, target);
        // The clip has its new name now: a camera file that stays held must not report the rename as failed (the card
        // would keep the old, gone path: review 2026-11-14).
        if (ClipLibrary.CameraFileOf(path) is { } camera)
            Follow(camera, ClipLibrary.CameraOf(final));
        EditDraft.Rename(drafts ?? EditDraft.DefaultFolder, path, final);
        return final;
    }

    static void Follow(string from, string to)
    {
        try
        {
            if (File.Exists(from))
                HeldFile.Retry(() => File.Move(from, to));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ObsLog.Warn($"rename: a clip's side file stayed behind: {e.Message}");
        }
    }
}
