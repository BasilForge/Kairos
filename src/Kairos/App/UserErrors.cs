using Kairos.Engine;
using Kairos.Engine.Share;

namespace Kairos.App;

/// <summary>
/// A failure as the user reads it: one translated line with the step that mends it. The exception's own words (English,
/// technical) go to the log only, so no English text reaches an Arabic window.
/// </summary>
public static class UserErrors
{
    /// <summary>
    /// The text key for <paramref name="e"/>: a share's or the captions' own; a write refused in a folder security apps guard
    /// (<paramref name="folder"/>, <see cref="ClipOrganizer.InProtectedPlace"/>); a full disk; a file that is gone; a site
    /// out of reach; else <paramref name="fallbackKey"/>. Its type and words go to the log under <paramref name="where"/>.
    /// </summary>
    public static string Key(Exception e, string fallbackKey, string where, string? folder = null, IEnumerable<string>? protectedRoots = null)
    {
        string key = e switch
        {
            ShareException { Key: not ShareException.Failed } share => share.Key,
            Engine.Captions.CaptionException { Key: not Engine.Captions.CaptionException.Failed } caption => caption.Key,
            UnauthorizedAccessException when folder != null && ClipOrganizer.InProtectedPlace(folder, protectedRoots) => "error.blocked",
            IOException when (e.HResult & 0xFFFF) is 0x70 or 0x27 => "error.diskFull", // ERROR_DISK_FULL, ERROR_HANDLE_DISK_FULL
            FileNotFoundException or DirectoryNotFoundException => "share.err.gone",
            System.Net.Http.HttpRequestException => "share.err.offline",
            _ => fallbackKey,
        };
        ObsLog.Warn($"{where}: {e.GetType().Name} {key}: {e.Message}"); // the user's folder is redacted by the log
        return key;
    }

    /// <summary>The translated line of <see cref="Key"/>.</summary>
    public static string Line(Exception e, string fallbackKey, string where, string? folder = null) =>
        Text.Get(Key(e, fallbackKey, where, folder));
}
