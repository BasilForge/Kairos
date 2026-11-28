namespace Kairos.Engine.Share;

/// <summary>
/// The share copies made in this session, by clip and plan: posting the same cut again (Back, then Post; a site's row
/// tried again) takes the file already made instead of converting it once more. A copy counts only while it and its
/// clip are exactly as they were (the files are swept after 3 days, <see cref="ShareFiles"/>).
/// </summary>
public sealed class PreparedFiles
{
    readonly record struct Key(string Source, long Length, DateTime Written, SharePlan Plan);
    readonly record struct Made(ShareResult Result, DateTime Written);

    readonly Dictionary<Key, Made> _made = [];
    readonly object _lock = new();

    /// <summary>The copy of <paramref name="source"/> made for <paramref name="plan"/>, if it is still there unchanged and fits <paramref name="maxBytes"/>.</summary>
    public ShareResult? Find(string source, SharePlan plan, long maxBytes)
    {
        if (KeyOf(source, plan) is not { } key)
            return null;
        lock (_lock)
        {
            if (!_made.TryGetValue(key, out var made))
                return null;
            var file = new FileInfo(made.Result.Path);
            if (file.Exists && file.Length == made.Result.Bytes && file.LastWriteTimeUtc == made.Written && made.Result.Bytes <= maxBytes)
                return made.Result;
            _made.Remove(key);
            return null;
        }
    }

    public void Remember(string source, SharePlan plan, ShareResult result)
    {
        if (KeyOf(source, plan) is not { } key)
            return;
        var file = new FileInfo(result.Path);
        if (!file.Exists)
            return;
        lock (_lock)
            _made[key] = new Made(result, file.LastWriteTimeUtc);
    }

    static Key? KeyOf(string source, SharePlan plan)
    {
        var clip = new FileInfo(source);
        return clip.Exists ? new Key(clip.FullName.ToUpperInvariant(), clip.Length, clip.LastWriteTimeUtc, plan) : null;
    }
}
