using System.Diagnostics;

namespace Kairos.App;

public static class ShellPaths
{
    static readonly Guid DownloadsFolder = new("374DE290-123F-4565-9164-39C4925E467B");

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int SHGetKnownFolderPath(in Guid id, uint flags, IntPtr token, out string path);

    /// <summary>The Downloads folder where this user keeps it (it can be moved to another drive).</summary>
    public static string Downloads => SHGetKnownFolderPath(DownloadsFolder, 0, IntPtr.Zero, out string path) == 0
        ? path
        : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

    /// <summary>Explorer from the Windows folder, never an explorer.exe found earlier on the search path (e.g. next to Kairos.exe).</summary>
    public static string Explorer => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

    /// <summary>winget from the folder Windows installs it in, never a winget.exe found earlier on the search path.</summary>
    public static string Winget =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe");

    /// <summary>A file or web page in its usual app (nothing when Windows has none for it).</summary>
    public static void Open(string target)
    {
        if (SideEffects.Held($"open {target}"))
            return;
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception)
        {
        }
    }

    /// <summary>File Explorer with <paramref name="path"/> selected (nothing when the file is gone).</summary>
    public static void ShowInExplorer(string? path)
    {
        if (path != null && File.Exists(path) && !SideEffects.Held($"show in File Explorer {path}"))
            Process.Start(new ProcessStartInfo(Explorer, $"/select,\"{path}\"") { UseShellExecute = true });
    }

    /// <summary>A folder in File Explorer, made first when it is not there yet.</summary>
    public static void OpenFolder(string folder)
    {
        Directory.CreateDirectory(folder);
        if (!SideEffects.Held($"open folder {folder}"))
            Process.Start(new ProcessStartInfo(Explorer, $"\"{folder}\"") { UseShellExecute = true });
    }
}
