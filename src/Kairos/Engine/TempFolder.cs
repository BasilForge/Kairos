namespace Kairos.Engine;

/// <summary>
/// %TEMP%\Kairos: an edit's word pictures and a captions answer while they are made. A window ended mid-way (a crash, the
/// PC turned off) left them there for good: what is a day old is removed when the window opens.
/// </summary>
public static class TempFolder
{
    public static string Default => Path.Combine(Path.GetTempPath(), AppInfo.Name);

    /// <summary>Removes what in <paramref name="folder"/> was last written a day or more before <paramref name="nowUtc"/>; how many went.</summary>
    public static int ClearOld(string folder, DateTime nowUtc)
    {
        if (!Directory.Exists(folder))
            return 0;
        int gone = 0;
        foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos())
        {
            if (nowUtc - entry.LastWriteTimeUtc < TimeSpan.FromDays(1))
                continue; // being made now (by this window or a helper)
            try
            {
                if (entry is DirectoryInfo dir)
                    dir.Delete(recursive: true);
                else
                    entry.Delete();
                gone++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // held: next time
            }
        }
        return gone;
    }
}
