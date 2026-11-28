using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Kairos.App;

/// <summary>
/// Sends files to the Recycle Bin through the shell with explicit control over its dialogs.
/// (Microsoft.VisualBasic's DeleteFile passes FOF_NOCONFIRMATION without FOF_WANTNUKEWARNING, so a file
/// too big for the Recycle Bin was destroyed without a word even when the user chose "Move to Recycle Bin".)
/// </summary>
public static class RecycleBin
{
    [Flags]
    public enum Op : ushort
    {
        Silent = 0x0004,           // FOF_SILENT: no progress window
        NoConfirmation = 0x0010,   // FOF_NOCONFIRMATION: "Yes to all"
        AllowUndo = 0x0040,        // FOF_ALLOWUNDO: recycle instead of delete
        NoErrorUi = 0x0400,        // FOF_NOERRORUI
        WantNukeWarning = 0x4000,  // FOF_WANTNUKEWARNING: ask before destroying a file that cannot be recycled
    }

    /// <summary>The user chose "Move to Recycle Bin": no extra questions, but Windows asks before destroying a file it cannot recycle.</summary>
    public static Op UserFlags => Op.AllowUndo | Op.NoConfirmation | Op.Silent | Op.WantNukeWarning;

    /// <summary>The folder size limit runs while the user may be playing: never any window.</summary>
    public static Op BackgroundFlags => Op.AllowUndo | Op.NoConfirmation | Op.Silent | Op.NoErrorUi;

    /// <exception cref="OperationCanceledException">The user declined the permanent-delete warning.</exception>
    /// <exception cref="IOException">The shell could not delete the file.</exception>
    public static void Send(string path, Op flags) => Send([path], flags);

    /// <summary>Several files in one shell call (one question for those too big for the bin, which can answer for all).</summary>
    /// <exception cref="OperationCanceledException">The user declined the permanent-delete warning: the files left stay.</exception>
    public static void Send(IReadOnlyList<string> paths, Op flags)
    {
        if (paths.Count == 0)
            return;
        var op = new ShFileOpStruct { wFunc = FoDelete, pFrom = string.Join("\0", paths.Select(Path.GetFullPath)) + "\0", fFlags = (ushort)flags };
        int result = SHFileOperation(ref op);
        if (op.fAnyOperationsAborted)
            throw new OperationCanceledException("the user kept the files");
        if (result != 0)
            throw new IOException($"SHFileOperation failed (0x{result:X}) for {paths.Count} file(s)");
    }

    const uint FoDelete = 3;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ShFileOpStruct
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;           // must end in two nulls: the "\0" here plus the one the marshaller adds
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHFileOperation(ref ShFileOpStruct op);

    /// <summary>
    /// Whether the Recycle Bin keeps a file of <paramref name="bytes"/> rather than Windows deleting it for good: a fixed
    /// drive, no policy against recycling, the bin on for that drive and at least as big as the file (and as the policy's
    /// size, when one is set). Anything not known counts as no: the folder limit then keeps the clip.
    /// </summary>
    public static bool Fits(long bytes, bool fixedDrive, bool noRecyclePolicy, int? nukeOnDelete, int? maxCapacityMb, long? policyCapBytes) =>
        fixedDrive && !noRecyclePolicy && nukeOnDelete != 1 && maxCapacityMb is { } mb && bytes <= (long)mb << 20
        && (policyCapBytes is not { } cap || bytes <= cap);

    /// <summary><see cref="Fits"/> for <paramref name="path"/> on this PC: the user's bin settings for its drive, read only.</summary>
    public static bool Recycles(string path)
    {
        try
        {
            long bytes = new FileInfo(path).Length;
            var buffer = new char[300];
            if (!GetVolumePathNameW(Path.GetFullPath(path), buffer, buffer.Length))
                return false;
            string mount = Chars(buffer);
            if (!GetVolumeNameForVolumeMountPointW(mount, buffer, buffer.Length))
                return false;
            string volume = Chars(buffer); // \\?\Volume{GUID}\
            int open = volume.IndexOf('{'), close = volume.IndexOf('}');
            if (open < 0 || close < open)
                return false;
            const string policies = @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";
            string bin = @"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\" + volume[open..(close + 1)];
            int? percent = Dword(Registry.CurrentUser, policies, "RecycleBinSize") ?? Dword(Registry.LocalMachine, policies, "RecycleBinSize");
            return Fits(bytes, Engine.Replay.DiskReplayPlace.IsFixed(path),
                Dword(Registry.CurrentUser, policies, "NoRecycleFiles") == 1 || Dword(Registry.LocalMachine, policies, "NoRecycleFiles") == 1,
                Dword(Registry.CurrentUser, bin, "NukeOnDelete"), Dword(Registry.CurrentUser, bin, "MaxCapacity"),
                percent is { } p ? new DriveInfo(mount).TotalSize / 100 * p : null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        {
            return false;
        }
    }

    static string Chars(char[] buffer) => new(buffer, 0, Math.Max(0, Array.IndexOf(buffer, '\0')));

    static int? Dword(RegistryKey hive, string key, string name)
    {
        using var k = hive.OpenSubKey(key);
        return k?.GetValue(name) is int value ? value : null;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool GetVolumePathNameW(string fileName, char[] volumePath, int length);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool GetVolumeNameForVolumeMountPointW(string mountPoint, char[] volumeName, int length);

    /// <summary>The bytes the Recycle Bin holds on the drive <paramref name="root"/> ("C:\"), or -1 when Windows does not say.</summary>
    public static long BytesOn(string root)
    {
        var info = new QueryInfo { Size = Marshal.SizeOf<QueryInfo>() };
        return SHQueryRecycleBinW(root, ref info) == 0 ? info.Bytes : -1;
    }

    /// <summary>SHQUERYRBINFO (x64 layout).</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct QueryInfo
    {
        public int Size;
        public long Bytes, Items;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHQueryRecycleBinW(string root, ref QueryInfo info);
}
