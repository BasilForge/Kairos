using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Kairos.Engine;

namespace Kairos.App;

/// <summary>Names the app a clip belongs to.</summary>
public static class ForegroundApp
{
    const uint ProcessQueryLimitedInformation = 0x1000;

    /// <summary>The clip folder for the window in front: see <see cref="Folder"/>.</summary>
    public static string CurrentFolder()
    {
        IntPtr hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
            return ClipOrganizer.Desktop;
        GetWindowThreadProcessId(hwnd, out uint pid);
        var title = new StringBuilder(256);
        GetWindowText(hwnd, title, title.Capacity);
        var windowClass = new StringBuilder(256);
        GetClassName(hwnd, windowClass, windowClass.Capacity);
        return Folder(pid, title.ToString(), windowClass.ToString());
    }

    /// <summary>
    /// The clip folder for a running process: a sure game's name (<see cref="GameDetect.NamesFolder"/>; an emulator's
    /// game by its ROM), and Desktop for every other app (a browser, Discord, an emulator's menu, Kairos).
    /// </summary>
    public static string Folder(uint pid, string? title, string? windowClass = null)
    {
        string? path = ImagePath((int)pid);
        string? exe = path != null ? Path.GetFileNameWithoutExtension(path) : ProcessList.NameOf(pid);
        return exe != null && GameDetect.NamesFolder(exe, path, windowClass) ? GameName(pid, exe, path, title) : ClipOrganizer.Desktop;
    }

    /// <summary>The clip folder for the chosen window's app (Apps mode): <see cref="Folder"/>; when it is not running, a known game's name, else Desktop.</summary>
    public static string FolderForExe(string exeName, string? title = null) =>
        Process.GetProcessesByName(exeName).FirstOrDefault() is { } proc ? Folder((uint)proc.Id, title)
        : GameDetect.Kind(exeName, null) == AppKind.Game ? ClipOrganizer.AppFolderName(exeName, null, title) : ClipOrganizer.Desktop;

    /// <summary>A game's folder name: an emulator's ROM, else its file's product name, its install folder, its exe, its title.</summary>
    static string GameName(uint pid, string exe, string? path, string? title)
    {
        if (path == null)
            return Unopened(exe, title);
        if (GameDetect.IsEmulator(exe) && Arguments((int)pid) is { } args && ClipOrganizer.RomName(args, File.Exists) is { } rom)
            return rom;
        return ClipOrganizer.AppFolderName(exe, Product(path), title, ClipOrganizer.InstallName(path));
    }

    /// <summary>The product name in a program file (its description when it has none), or null.</summary>
    static string? Product(string path)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            string? product = string.IsNullOrWhiteSpace(info.ProductName) ? info.FileDescription : info.ProductName;
            return string.IsNullOrWhiteSpace(product) ? null : product;
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    /// <summary>Whether the window in front is Kairos's own (its settings window runs the same exe).</summary>
    public static bool IsKairos()
    {
        IntPtr hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
            return false;
        GetWindowThreadProcessId(hwnd, out uint pid);
        return pid == Environment.ProcessId || IsSameApp(ImagePath((int)pid), Environment.ProcessPath);
    }

    public static bool IsSameApp(string? path, string? ownPath) =>
        path != null && ownPath != null && string.Equals(Path.GetFullPath(path), Path.GetFullPath(ownPath), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Folder name for a process seen earlier (a snapshot, the last game in front, its window then titled
    /// <paramref name="title"/>): its exe name when it is gone, or when its pid is another process's by now.
    /// </summary>
    public static string ForProcess(uint pid, string exeName) => ForProcess(pid, exeName, null);

    /// <inheritdoc cref="ForProcess(uint, string)"/>
    public static string ForProcess(uint pid, string exeName, string? title) =>
        ImagePath((int)pid) is { } path && Path.GetFileNameWithoutExtension(path).Equals(exeName, StringComparison.OrdinalIgnoreCase)
            ? FromProcessId((int)pid, title)
            : ClipOrganizer.AppFolderName(exeName, null, title);

    static string FromProcessId(int pid, string? title)
    {
        string? path = ImagePath(pid);
        return path == null ? Unopened(ProcessList.NameOf((uint)pid), title)
            : ClipOrganizer.AppFolderName(Path.GetFileNameWithoutExtension(path), Product(path), title);
    }

    /// <summary>
    /// A process Kairos cannot open (a game whose anti-cheat guards it): its name from a snapshot, and its window's title
    /// in place of the name its file would give (a user's Genshin Impact clips all went to "Desktop").
    /// </summary>
    internal static string Unopened(string? snapshotName, string? title) =>
        ClipOrganizer.AppFolderName(snapshotName, string.IsNullOrWhiteSpace(title) ? null : title, title);

    /// <summary>
    /// The command line process <paramref name="pid"/> was started with, split as Windows splits it, or null when it
    /// cannot be read (it is gone, or guarded). Needs no more rights than its program file.
    /// </summary>
    internal static string[]? Arguments(int pid)
    {
        IntPtr h = OpenProcess(ProcessQueryLimitedInformation, false, (uint)pid);
        if (h == IntPtr.Zero)
            return null;
        try
        {
            // ProcessCommandLineInformation (60): a UNICODE_STRING and its text, in one buffer.
            NtQueryInformationProcess(h, 60, IntPtr.Zero, 0, out int size);
            if (size <= 0)
                return null;
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                if (NtQueryInformationProcess(h, 60, buffer, size, out _) != 0)
                    return null;
                int bytes = (ushort)Marshal.ReadInt16(buffer);
                string line = Marshal.PtrToStringUni(Marshal.ReadIntPtr(buffer, IntPtr.Size), bytes / 2); // the text after Length, MaximumLength
                if (line.Length == 0)
                    return null; // CommandLineToArgvW would give Kairos's own program
                IntPtr argv = CommandLineToArgvW(line, out int count);
                if (argv == IntPtr.Zero)
                    return null;
                try
                {
                    return [.. Enumerable.Range(0, count).Select(i => Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size)) ?? "")];
                }
                finally
                {
                    LocalFree(argv);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        finally
        {
            CloseHandle(h);
        }
    }

    /// <summary>The program file of process <paramref name="pid"/>, or null when it is gone.</summary>
    internal static string? ImagePath(int pid)
    {
        IntPtr h = OpenProcess(ProcessQueryLimitedInformation, false, (uint)pid);
        if (h == IntPtr.Zero)
            return null;
        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally
        {
            CloseHandle(h);
        }
    }

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hWnd, StringBuilder name, int max);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, uint flags, StringBuilder name, ref int size);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("ntdll.dll")] static extern int NtQueryInformationProcess(IntPtr h, int infoClass, IntPtr info, int size, out int returned);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CommandLineToArgvW(string line, out int count);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr memory);
}
