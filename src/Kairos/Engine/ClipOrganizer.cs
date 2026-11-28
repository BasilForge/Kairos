using System.Text;
using System.Text.RegularExpressions;

namespace Kairos.Engine;

public static partial class ClipOrganizer
{
    const int MaxNameLength = 60;
    internal const string Desktop = "Desktop";

    static readonly HashSet<string> ShellProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "shellexperiencehost", "startmenuexperiencehost", "searchhost", "searchapp",
        "lockapp", "textinputhost", "kairos",
    };

    static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    static readonly HashSet<char> InvalidChars = [.. Path.GetInvalidFileNameChars()];

    /// <summary>The build words Unreal Engine adds to a game's exe ("VALORANT-Win64-Shipping").</summary>
    [GeneratedRegex(@"-(Win64|Win32|WinGDK)-(Shipping|Test|Development|DebugGame)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UnrealBuild();

    /// <summary>
    /// The folder a saved clip goes to: the app in front, unless that is the desktop or Kairos's own window (a save from a
    /// macro, the tray or Kairos's Save button) while a game was in front within the clip's length: that game's (a user's
    /// ARC Raiders clips all went to "Desktop"). Kairos's window and the game's name are looked up only when needed.
    /// </summary>
    public static string SaveFolderName(string front, Func<bool> frontIsKairos, Func<string>? lastGame, TimeSpan sinceLastGame, double clipSeconds) =>
        lastGame != null && sinceLastGame.TotalSeconds <= clipSeconds && (front == Desktop || frontIsKairos()) ? lastGame() : front;

    /// <summary>
    /// The app last seen full screen (for <see cref="SaveFolderName"/>), after a tick that saw process <paramref name="pid"/>
    /// of kind <paramref name="kind"/> so: a game or an app it cannot tell (an overlay over a game leaves the game), its
    /// folder looked up once for each process, so a save after it closed still finds its game (an emulator's ROM). An app
    /// that names no folder is kept too, as Desktop: the sure game played before it does not name its clips.
    /// </summary>
    public static (uint Pid, string Exe, string Folder, DateTime At)? SeenInFront((uint Pid, string Exe, string Folder, DateTime At)? last,
        uint pid, string exe, AppKind kind, Func<string> folder, DateTime now) =>
        kind is not (AppKind.Game or AppKind.Unknown) ? last
        : (pid, exe, last is { } seen && seen.Pid == pid && seen.Exe == exe ? seen.Folder : folder(), now);

    /// <summary>
    /// Folder-safe name for an app: its file's product name, else (<paramref name="installName"/>: its install folder's,
    /// as NVIDIA names games) its exe, else its window's title.
    /// </summary>
    public static string AppFolderName(string? processName, string? productName, string? windowTitle, string? installName = null)
    {
        if (string.IsNullOrWhiteSpace(processName) || ShellProcesses.Contains(processName))
            return Desktop;

        bool genericProduct = productName != null &&
            productName.Contains("Windows", StringComparison.OrdinalIgnoreCase) &&
            productName.Contains("Operating System", StringComparison.OrdinalIgnoreCase);

        // An Unreal Engine game with no product name in its file: its window's title names it (VALORANT's exe is
        // "VALORANT-Win64-Shipping", Wuthering Waves's "Client-Win64-Shipping"), else its exe without the build words.
        string? product = genericProduct ? null : productName;
        string project = UnrealBuild().Replace(processName, "");
        string?[] candidates = project != processName ? [product, windowTitle, project] : [product, installName, processName, windowTitle];
        foreach (string? candidate in candidates)
        {
            string name = Sanitize(candidate);
            if (name.Length > 0)
                return ReservedNames.Contains(name) ? name + "_" : name;
        }
        return Desktop;
    }

    /// <summary>What an emulator is given beside its game: its core, settings and scripts.</summary>
    static readonly HashSet<string> NotRoms = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".cfg", ".ini", ".json", ".xml", ".txt", ".lua", ".yml", ".yaml", ".conf", ".opt", ".bat", ".cmd", ".ps1", ".lnk",
    };

    /// <summary>
    /// The game an emulator was started with (a frontend gives its file: RetroBat, LaunchBox, Playnite), from the
    /// emulator's command line: the last argument that is a file and no core or settings, its name without tags. Null when
    /// there is none (a game opened from the emulator's own menu).
    /// </summary>
    public static string? RomName(IReadOnlyList<string> args, Func<string, bool> isFile)
    {
        for (int i = args.Count - 1; i > 0; i--)
            if (!NotRoms.Contains(Path.GetExtension(args[i])) && isFile(args[i]))
                return Sanitize(Untagged(Path.GetFileNameWithoutExtension(args[i]))) is { Length: > 0 } name ? name : null;
        return null;
    }

    /// <summary>Folders that name no game: where a game keeps its program (NVIDIA's list: game, bin, win32, win64, x86, x64, data).</summary>
    static readonly HashSet<string> GenericFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "game", "games", "bin", "binaries", "win32", "win64", "x86", "x64", "data", "retail",
    };

    /// <summary>
    /// The name of a game's install folder (<see cref="GameDetect.InstallFolder"/>), past the generic folders its program
    /// sits in ("Some Game\bin\x64\Game.exe": "Some Game"); null when only generic folders lead to the drive.
    /// </summary>
    public static string? InstallName(string exePath)
    {
        for (string? folder = GameDetect.InstallFolder(exePath); !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
            if (Path.GetFileName(folder) is { Length: > 0 } name && !GenericFolders.Contains(name))
                return Sanitize(name) is { Length: > 0 } clean ? clean : null;
        return null;
    }

    [GeneratedRegex(@"\s*(\([^)]*\)|\[[^\]]*\])")]
    private static partial Regex Tags();

    /// <summary>A ROM's name without its region, revision and dump tags ("Final Fantasy X (USA) [!]": "Final Fantasy X").</summary>
    public static string Untagged(string name) => Tags().Replace(name, "").Trim() is { Length: > 0 } bare ? bare : name;

    internal static string Sanitize(string? s)
    {
        if (string.IsNullOrWhiteSpace(s))
            return "";
        var sb = new StringBuilder(s.Length);
        foreach (char c in s)
        {
            bool bad = InvalidChars.Contains(c) || char.IsControl(c);
            char next = bad ? ' ' : c;
            if (next == ' ' && (sb.Length == 0 || sb[^1] == ' '))
                continue;
            sb.Append(next);
        }
        string result = sb.ToString().Trim().TrimEnd('.').Trim();
        return result.Length > MaxNameLength ? result[..MaxNameLength].TrimEnd() : result;
    }

    /// <summary>
    /// Where clips go: the folder, whether it is another than the chosen one, whether none takes clips, and whether the
    /// chosen one refused Kairos in a place security apps guard (<see cref="InProtectedPlace"/>).
    /// </summary>
    public readonly record struct FolderChoice(string Folder, bool FellBack, bool NoneUsable, bool Blocked);

    /// <summary>
    /// The first usable of: <paramref name="preferred"/>, Videos\Kairos, then %USERPROFILE%\Kairos (outside every folder
    /// security apps guard by default). None usable: <paramref name="preferred"/>, said as such (no other place is claimed).
    /// </summary>
    /// <param name="canUse">Whether clips can be written in a folder, and when not, whether Windows refused it (access denied).</param>
    public static FolderChoice ResolveFolder(string preferred, Func<string, (bool Usable, bool Denied)> canUse, IEnumerable<string>? protectedRoots = null)
    {
        var (usable, denied) = canUse(preferred);
        if (usable)
            return new(preferred, false, false, false);
        bool blocked = denied && InProtectedPlace(preferred, protectedRoots);
        string own = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), AppInfo.Name);
        foreach (string other in new[] { Settings.OutputSettings.DefaultFolder, own })
            if (!string.Equals(other, preferred, StringComparison.OrdinalIgnoreCase) && canUse(other).Usable)
                return new(other, true, false, blocked);
        return new(preferred, false, true, blocked);
    }

    /// <summary>
    /// Under Videos, Pictures, Documents, Desktop, Music or Favorites, or the Public ones: what Controlled folder access
    /// guards by default (antivirus ransomware shields guard much the same).
    /// </summary>
    public static bool InProtectedPlace(string folder, IEnumerable<string>? roots = null) =>
        (roots ?? new[]
        {
            Environment.SpecialFolder.MyVideos, Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyDocuments,
            Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.MyMusic, Environment.SpecialFolder.Favorites,
            Environment.SpecialFolder.CommonVideos, Environment.SpecialFolder.CommonPictures, Environment.SpecialFolder.CommonDocuments,
            Environment.SpecialFolder.CommonDesktopDirectory, Environment.SpecialFolder.CommonMusic,
        }.Select(Environment.GetFolderPath)).Any(root => root.Length > 0 && App.InstallPaths.IsInside(root, folder));

    /// <summary>
    /// Clips can go in <paramref name="folder"/>: writable, and not inside the install (an uninstall removes the whole
    /// install folder, and clips must never go with it).
    /// </summary>
    /// <param name="denied">Not writable because Windows refused it (<see cref="CanWrite"/>).</param>
    public static bool Usable(string folder, string? installRoot, out bool denied)
    {
        denied = false;
        return (installRoot == null || !App.InstallPaths.IsInside(installRoot, folder)) && CanWrite(folder, out denied);
    }

    /// <summary>True when the folder exists or can be created and a file can be written in it.</summary>
    /// <param name="denied">Not writable because Windows refused it (access denied: the folder's rights, or a security app guarding it).</param>
    public static bool CanWrite(string folder, out bool denied)
    {
        denied = false;
        try
        {
            Directory.CreateDirectory(folder);
            string probe = Path.Combine(folder, $".kairos-{Guid.NewGuid():N}.tmp");
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            denied = e is UnauthorizedAccessException || (e.HResult & 0xFFFF) == 5; // ERROR_ACCESS_DENIED
            return false;
        }
    }

    public static string TargetPath(string root, string app, DateTime time, bool perAppFolders, string extension = ".mp4")
    {
        // Invariant: a region with another calendar would otherwise give other years (1448-05-01) in file names.
        string file = $"{app} {time.ToString("yyyy-MM-dd HH-mm-ss", System.Globalization.CultureInfo.InvariantCulture)}{extension}";
        return perAppFolders ? Path.Combine(root, app, file) : Path.Combine(root, file);
    }

    /// <summary>A picture (a screenshot) rather than a video, by its extension.</summary>
    public static bool IsPicture(string path) => ClipLibrary.KindOf(path) == ClipKind.Picture;

    /// <summary>
    /// Whether <paramref name="path"/> is <paramref name="target"/> (in its folder, its name, or that name with " (n)"
    /// when it was taken): a clip written where it belongs.
    /// </summary>
    public static bool IsAt(string path, string? target) =>
        target != null
        && string.Equals(Path.GetDirectoryName(path), Path.GetDirectoryName(target), StringComparison.OrdinalIgnoreCase)
        && Path.GetFileNameWithoutExtension(path).StartsWith(Path.GetFileNameWithoutExtension(target), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// <paramref name="target"/>, or with " (n)" added when a file of that name is already there, or is <paramref name="taken"/>
    /// (a clip of the same second still being written: its file comes only at its end).
    /// </summary>
    public static string FreePath(string target, string? taken = null)
    {
        string stem = Path.Combine(Path.GetDirectoryName(target)!, Path.GetFileNameWithoutExtension(target));
        string ext = Path.GetExtension(target);
        string final = target;
        for (int n = 2; File.Exists(final) || string.Equals(final, taken, StringComparison.OrdinalIgnoreCase); n++)
            final = $"{stem} ({n}){ext}";
        return final;
    }

    /// <summary>
    /// Moves <paramref name="source"/> to <paramref name="target"/>, adding " (n)" if taken. Returns the final path. A file
    /// another program holds open for a moment (an antivirus or a thumbnail reading a clip just written) is tried again
    /// for up to 3 s (or <paramref name="totalMs"/>) before the move gives up.
    /// </summary>
    public static string Move(string source, string target, int totalMs = 3000)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        return HeldFile.Retry(() =>
        {
            string final = FreePath(target);
            File.Move(source, final);
            return final;
        }, totalMs: totalMs);
    }
}
