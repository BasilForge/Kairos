using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace Kairos.Engine.Replay;

/// <summary>
/// Where the replay's ring file goes and how big it is. Never inside the clips folder: that may be a OneDrive or Google
/// Drive folder, which would upload gigabytes again and again.
/// </summary>
public static class DiskReplayPlace
{
    public const string FileName = "replay.ring";
    public const string CameraFile = "camera.ring";

    /// <summary>
    /// The folder <paramref name="name"/> of Kairos's working files on <paramref name="drive"/> ("D:"; null: the drive of
    /// <paramref name="folder"/>): the Windows drive keeps it in the user's own local folder, any other drive in
    /// X:\.kairos-&lt;name&gt;\&lt;user&gt; (<see cref="UserFolder"/>: one per Windows account, each its own).
    /// </summary>
    internal static string Folder(string? drive, string folder, string name, string systemDrive, string localAppData, string user)
    {
        string d = (drive ?? Path.GetPathRoot(folder) ?? systemDrive).TrimEnd('\\').ToUpperInvariant();
        return d.Equals(systemDrive.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(localAppData, "Kairos", name)
            : Path.Combine(d + @"\", SharedPrefix + name.ToLowerInvariant(), user);
    }

    /// <summary>A drive's shared folder of Kairos's working files: .kairos-replay, each account's own folder inside.</summary>
    const string SharedPrefix = ".kairos-";

    /// <summary>Windows's drive ("C:").</summary>
    static string SystemDrive => (Path.GetPathRoot(Environment.SystemDirectory) ?? "C:").TrimEnd('\\');

    /// <summary>What the main ring holds: the quick clip comes from it too, so the longer of the two.</summary>
    public static int RingSeconds(Settings.ReplaySettings replay) => Math.Max(replay.Seconds, replay.QuickEnabled ? replay.QuickSeconds : 0);

    /// <summary>The ring's size: the RAM budget's worst case and room (<see cref="BufferBudget"/>), without its RAM cap.</summary>
    public static long RingBytes(int maxKbps, int seconds) =>
        (EncoderPresets.EstimateBufferMb(maxKbps, seconds) * 5L / 4 + 64) * 1024 * 1024;

    /// <summary>
    /// The folder <paramref name="name"/> of Kairos's working files on this PC (the replay's rings: "Replay") for
    /// <paramref name="drive"/> (null: the drive of <paramref name="folder"/>, the clips folder, or Windows's own when that
    /// is a USB stick or the network). Whatever writes there calls <see cref="EnsurePrivate"/> first.
    /// </summary>
    public static string Folder(string? drive, string folder, string name = "Replay")
    {
        // Self-tests and measures run with a data folder of their own: their files stay in it, never the real one's.
        if (Environment.GetEnvironmentVariable("KAIROS_DATA") is { Length: > 0 } data)
            return Path.Combine(data, name);
        string systemDrive = SystemDrive;
        return Folder(drive ?? (IsFixed(folder) ? null : systemDrive), folder, name, systemDrive,
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), UserFolder);
    }

    /// <summary>
    /// This Windows account's subfolder on a shared drive: 8 hex characters of its SID's SHA-256 (stable; no name or SID
    /// in paths or logs).
    /// </summary>
    public static string UserFolder => _userFolder ??= Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
        Account()?.Value ?? Environment.UserName)))[..8];

    static string? _userFolder; // asked when first needed: the settings window's drive list never opens the account's token

    static SecurityIdentifier? Account()
    {
        using var me = WindowsIdentity.GetCurrent();
        return me.User;
    }

    /// <summary>
    /// Makes <paramref name="folder"/> (from <see cref="Folder(string?, string, string)"/>) ready for clip content: made,
    /// and when it is a user's own on a shared drive (X:\.kairos-*\&lt;user&gt;) open to this account and Windows only, so
    /// no other account can read what is in it; its parent hidden. The Windows drive's folder is the user's already.
    /// </summary>
    public static void EnsurePrivate(string folder)
    {
        var dir = Directory.CreateDirectory(folder);
        if (SharedParent(folder) is not { } parent)
            return;
        var rules = new DirectorySecurity();
        rules.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var who in new[] { Account()!, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null) })
            rules.AddAccessRule(new FileSystemAccessRule(who, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        try
        {
            dir.SetAccessControl(rules); // each time: a few ms, and a folder changed meanwhile is the user's own again
        }
        catch (Exception e) when (e is NotSupportedException or InvalidOperationException)
        {
            // A drive without access rights (FAT, exFAT): nothing more can be done there (a ring's bytes are encrypted anyway).
            ObsLog.Info($"working files: {dir.Root.Name.TrimEnd('\\')} keeps no access rights ({e.Message})");
        }
        try
        {
            parent.Attributes |= FileAttributes.Hidden; // the one at the drive's root (other accounts keep theirs in it)
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Another account made it and keeps it as it is: it only stays visible.
        }
    }

    /// <summary>Whether <paramref name="path"/> is on a fixed drive (not a USB stick, a card or the network).</summary>
    public static bool IsFixed(string path)
    {
        try
        {
            return Path.GetPathRoot(path) is { Length: > 0 } root && new DriveInfo(root).DriveType == DriveType.Fixed;
        }
        catch (ArgumentException)
        {
            return false; // a network path (\\server\share)
        }
    }

    /// <summary>The free space a ring needs: itself and 1 GB more, so the drive never fills up because of it.</summary>
    public static long NeededBytes(long ringBytes) => ringBytes + 1024L * 1024 * 1024;

    /// <summary>The ring files a folder holds (the main replay's with its key, meta and journal, and the camera file's).</summary>
    public static readonly string[] Files = [FileName, CameraFile, .. RingRecovery.Leftovers(FileName)];

    /// <summary>The subfolder the last run's ring is moved into while a recovery reads it (<see cref="RingRecovery"/>).</summary>
    public const string RecoverFolder = "recover";

    /// <summary>
    /// Removes Kairos's ring files from <paramref name="folder"/>, and the folder when nothing else is in it (then its
    /// drive's shared .kairos-* folder too when no other account keeps one there). They are Kairos's own working files
    /// (no clip is ever in them), so they go for good: the space is what they are for.
    /// </summary>
    public static void Remove(string folder)
    {
        if (!Directory.Exists(folder))
            return; // none made there
        try
        {
            foreach (string file in Files.Select(f => Path.Combine(folder, f)))
                File.Delete(file); // none there: nothing happens
            if (Directory.Exists(Path.Combine(folder, RecoverFolder)))
                Directory.Delete(Path.Combine(folder, RecoverFolder), recursive: true);
            if (!Directory.EnumerateFileSystemEntries(folder).Any())
            {
                Directory.Delete(folder);
                if (SharedParent(folder) is { } parent && !parent.EnumerateFileSystemInfos().Any())
                    parent.Delete();
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ObsLog.Warn($"replay on the disk: {folder} not removed: {e.Message}");
        }
    }

    /// <summary>Removes the camera file's ring only (its file turned off, the replay still on the disk).</summary>
    public static void RemoveCamera(string folder)
    {
        try
        {
            File.Delete(Path.Combine(folder, CameraFile));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ObsLog.Warn($"replay on the disk: the camera's ring not removed: {e.Message}");
        }
    }

    /// <summary>Every folder a ring may be in on this PC (the uninstall's clean-up): the account's own, and 1.1's shared one.</summary>
    public static IEnumerable<string> AllFolders(string localAppData) =>
        new[] { Path.Combine(localAppData, "Kairos", "Replay") }
            .Concat(UserFolders("Replay").SelectMany(mine => new[] { mine, Path.GetDirectoryName(mine)! }));

    /// <summary>This account's own folder <paramref name="name"/> on each fixed drive (X:\.kairos-&lt;name&gt;\&lt;user&gt;): the uninstall's list.</summary>
    public static IEnumerable<string> UserFolders(string name) =>
        DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
            .Select(d => Path.Combine(d.Name, SharedPrefix + name.ToLowerInvariant(), UserFolder));

    /// <summary>
    /// An account's whole working folder on a shared drive (the editor's joined clips: Kairos's own files), and the
    /// drive's shared .kairos-* folder when no other account keeps one there.
    /// </summary>
    public static void RemoveUserFolder(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
            if (SharedParent(folder) is { Exists: true } parent && !parent.EnumerateFileSystemInfos().Any())
                parent.Delete();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ObsLog.Warn($"working files: {Path.GetPathRoot(folder)?.TrimEnd('\\')} not all removed: {e.Message}");
        }
    }

    /// <summary>
    /// Whether a ring is already kept in <paramref name="folder"/>, or in the drive's shared folder around it (1.1 kept
    /// every account's there), or taken aside for the black box this start (<see cref="RecoverFolder"/>): its user has one
    /// there, and it stays.
    /// </summary>
    public static bool HasRing(string folder) => File.Exists(Path.Combine(folder, FileName))
        || File.Exists(Path.Combine(folder, RecoverFolder, FileName))
        || SharedParent(folder) is { } parent && File.Exists(Path.Combine(parent.FullName, FileName));

    /// <summary>
    /// 1.1 kept every Windows account's rings in X:\.kairos-replay itself, open to all: they go, once a run, before the
    /// account's own folder inside it (<paramref name="folder"/>) is measured for room. One another account's Kairos still
    /// holds stays (said in the log).
    /// </summary>
    public static void RemoveShared(string folder)
    {
        if (SharedParent(folder) is not { } parent)
            return;
        lock (SharedSeen)
            if (!SharedSeen.Add(parent.FullName))
                return;
        Remove(parent.FullName);
    }

    static readonly HashSet<string> SharedSeen = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The drive's shared folder around an account's own <paramref name="folder"/> (X:\.kairos-*), else null.</summary>
    static DirectoryInfo? SharedParent(string folder) =>
        Directory.GetParent(folder) is { } parent && parent.Name.StartsWith(SharedPrefix, StringComparison.OrdinalIgnoreCase) ? parent : null;

    /// <summary>
    /// The drive a new ring goes to instead of a hard disk: when the replay is on the disk, no drive is chosen, no ring
    /// is there yet (<paramref name="ringThere"/>) and <paramref name="clipsDrive"/> (where it would go) is a hard disk,
    /// an SSD with <paramref name="needed"/> free, Windows's own first, else the one with the most room; otherwise null.
    /// Asked in that order: the drive list comes last (a drive scan can wake a sleeping disk).
    /// </summary>
    public static string? AutoDrive(bool onDisk, string? chosen, Func<bool> ringThere, string clipsDrive, Func<string, bool?> isHdd,
        Func<IReadOnlyList<App.DriveKinds.Drive>> drives, long needed, string systemDrive)
    {
        if (!onDisk || chosen != null || ringThere() || isHdd(clipsDrive) != true)
            return null;
        var ssds = drives().Where(d => d.Hdd == false && d.FreeBytes >= needed).ToList();
        return (ssds.Find(d => d.Name.Equals(systemDrive, StringComparison.OrdinalIgnoreCase)) ?? ssds.MaxBy(d => d.FreeBytes))?.Name;
    }

    /// <summary>
    /// <see cref="AutoDrive(bool, string?, Func{bool}, string, Func{string, bool?}, Func{IReadOnlyList{App.DriveKinds.Drive}}, long, string)"/>
    /// on this PC for <paramref name="replay"/> with its clips in <paramref name="clipsFolder"/> (<paramref name="diskOff"/>:
    /// the ring failed this run, the replay is in RAM).
    /// </summary>
    public static string? AutoDrive(Settings.ReplaySettings replay, string clipsFolder, bool diskOff)
    {
        string folder = Folder(null, clipsFolder);
        int seconds = RingSeconds(replay);
        // A generous bitrate's ring, and the drive never short enough for the low-disk note because of it.
        long needed = NeededBytes(RingBytes(150_000, seconds)) + SaveWatch.LowDiskBytes;
        return AutoDrive(replay.OnDisk && !diskOff, replay.DiskDrive, () => HasRing(folder), Path.GetPathRoot(folder)!.TrimEnd('\\'),
            App.DriveKinds.IsHdd, App.DriveKinds.Fixed, needed, SystemDrive);
    }
}
