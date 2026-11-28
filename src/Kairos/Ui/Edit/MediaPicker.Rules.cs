using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Kairos.App;
using Kairos.Engine;

namespace Kairos.Ui.Edit;

/// <summary>What the picker looks for: videos to join, sounds (videos give their sound) or pictures to put over the video.</summary>
public enum PickKind { Video, Sound, Image, Over }

/// <summary>What the list is ordered by (the Details view's columns).</summary>
public enum PickerSort { Name, Date, Type, Size }

/// <summary>What a key does in the picker (<see cref="PickerRules.KeyAction"/>).</summary>
public enum PickerKey { None, Close, LeaveAddress, Back, Forward, Up, Refresh, Search, Address, ChooseAll }

/// <summary>Where the picker is: a folder's path, or one of Windows' own views (Home, This PC).</summary>
public static class PickerSpot
{
    public const string Home = "::home", ThisPc = "::thispc";

    public static bool IsView(string spot) => spot is Home or ThisPc;

    /// <summary>The same place, however it was written ("D:\Clips\" is "d:\clips").</summary>
    public static bool Same(string a, string b) => string.Equals(Trimmed(a), Trimmed(b), StringComparison.OrdinalIgnoreCase);

    static string Trimmed(string spot) => IsView(spot) ? spot : Path.TrimEndingDirectorySeparator(spot);
}

/// <summary>One step of the address bar: its words and where it goes (its arrow lists the folders in it).</summary>
public sealed record PickerCrumb(string Label, string Spot)
{
    public bool Lists => Spot != PickerSpot.Home;
}

/// <summary>A folder Windows knows by name (Desktop, Downloads...): its words in Kairos's language, its icon, where this user keeps it.</summary>
public sealed record KnownFolder(string Label, string Glyph, string Path);

/// <summary>A folder, a drive or a file in the picker's list, with what its Details row shows.</summary>
public sealed class PickerEntry(string path, bool isFolder, string glyph) : INotifyPropertyChanged
{
    /// <summary>The width of a drive's bar in This PC (its used part is <see cref="Used"/> of it).</summary>
    public const double DriveBar = 196;

    int _number;
    ImageSource? _thumbnail;

    public string Path { get; } = path;
    /// <summary>A place to open (a folder or a drive), not a file to add.</summary>
    public bool IsFolder { get; } = isFolder;
    public bool IsFile => !IsFolder;
    public string Name { get; init; } = System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(path)) is { Length: > 0 } name ? name : path;
    public DateTime? Modified { get; init; }
    public long? Size { get; init; }
    public string TypeText { get; init; } = "";
    /// <summary>A drive's "X free of Y".</summary>
    public string Detail { get; init; } = "";
    /// <summary>How full a drive is (0 to 1); null: not a drive.</summary>
    public double? Used { get; init; }
    /// <summary>Home's part it is in: Quick access or Recent.</summary>
    public string Group { get; init; } = "";
    /// <summary>A folder pinned to Windows' Quick access.</summary>
    public bool Pinned { get; init; }
    /// <summary>A file only in the cloud (OneDrive's online-only): reading it downloads it, so it keeps its icon.</summary>
    public bool InCloud { get; init; }

    public bool IsDrive => Used != null;
    public bool NearlyFull => Used > 0.9;
    public double UsedWidth => (Used ?? 0) * DriveBar;
    /// <summary>Its icon while it has no picture (a picture takes its place).</summary>
    public string Glyph => _thumbnail == null ? glyph : "";
    /// <summary>Its icon always (the Details row's).</summary>
    public string Icon => glyph;
    public string ModifiedText => Modified is { } when ? when.ToString("g", ClipsViewModel.CardCulture()) : "";
    public string SizeText => Size is { } bytes && !IsDrive ? Text.Ltr(SettingsViewModel.FormatSize(bytes)) : "";
    public Visibility PinShown => Pinned ? Visibility.Visible : Visibility.Collapsed;

    public ImageSource? Thumbnail
    {
        get => _thumbnail;
        set
        {
            _thumbnail = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        }
    }

    /// <summary>Its place in the order chosen, shown once two or more are chosen; 0: not shown.</summary>
    public int Number
    {
        get => _number;
        set
        {
            if (_number == value)
                return;
            _number = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        }
    }

    public Visibility NumberShown => _number > 0 ? Visibility.Visible : Visibility.Collapsed;

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>A row of the picker's side list: a place, a folder in it (its own folders read when it opens), or the line between groups.</summary>
public sealed class PaneItem : INotifyPropertyChanged
{
    const string Waiting = "::waiting";

    bool _expanded, _selected;

    /// <param name="hasFolders">It holds folders: an arrow opens it (they are read then).</param>
    /// <param name="depth">How far in it is (This PC's drives are 1), for its indent.</param>
    public PaneItem(string label, string glyph, string spot, bool hasFolders = false, int depth = 0)
    {
        (Label, Glyph, Spot, Depth) = (label, glyph, spot, depth);
        if (hasFolders)
            Children.Add(new PaneItem("", "", Waiting));
    }

    public string Label { get; }
    public string Glyph { get; }
    public string Spot { get; }
    public int Depth { get; }
    public bool Pinned { get; init; }
    public bool IsGap => Spot.Length == 0;
    /// <summary>The stand-in row an unopened folder has, so it shows its arrow.</summary>
    public bool IsWaiting => Spot == Waiting;
    /// <summary>Its folders are not read yet.</summary>
    public bool Unread => Children.Count == 1 && Children[0].IsWaiting;
    public Thickness Indent => new(10 + Depth * 16, 0, 8, 0);
    public Visibility PinShown => Pinned ? Visibility.Visible : Visibility.Collapsed;
    public ObservableCollection<PaneItem> Children { get; } = [];

    public bool IsExpanded
    {
        get => _expanded;
        set
        {
            if (_expanded == value)
                return;
            _expanded = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded)));
        }
    }

    public bool IsSelected
    {
        get => _selected;
        set
        {
            if (_selected == value)
                return;
            _selected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    public static PaneItem Gap() => new("", "", "");

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>Back and Forward as in Explorer: going somewhere new drops what was ahead.</summary>
public sealed class PickerHistory
{
    readonly List<string> _spots = [];
    int _at = -1;

    public string? Current => _at >= 0 ? _spots[_at] : null;
    public bool CanBack => _at > 0;
    public bool CanForward => _at < _spots.Count - 1;

    /// <summary>A new place; false (nothing kept) when it is the one already shown.</summary>
    public bool Go(string spot)
    {
        if (Current is { } current && PickerSpot.Same(current, spot))
            return false;
        _spots.RemoveRange(_at + 1, _spots.Count - _at - 1);
        _spots.Add(spot);
        _at++;
        return true;
    }

    public string? Back() => CanBack ? _spots[--_at] : null;

    public string? Forward() => CanForward ? _spots[++_at] : null;
}

/// <summary>What the picker lists and where it goes, with no window (tests read it).</summary>
public static class PickerRules
{
    static readonly string[] Video = [".mp4", ".mkv", ".mov", ".webm", ".avi"];
    static readonly string[] Sound = [".wav", ".mp3", ".m4a", ".ogg", ".opus", ".flac", ".aac"];

    // Hidden and system entries stay out, as in Explorer's own view.
    static readonly EnumerationOptions Plain = new() { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };

    // Drives' names, read with their sizes (a network drive's can be slow), for the address bar.
    static readonly ConcurrentDictionary<string, string> Labels = new(StringComparer.OrdinalIgnoreCase);

    // Windows' marks for a file whose content is elsewhere (a cloud placeholder): Offline, and two .NET has no names for.
    const FileAttributes RecallOnOpen = (FileAttributes)0x40000, RecallOnDataAccess = (FileAttributes)0x400000;

    /// <summary>A file whose content is not on this PC (OneDrive's online-only): reading it would download it.</summary>
    public static bool InCloud(FileAttributes attributes) => (attributes & (FileAttributes.Offline | RecallOnOpen | RecallOnDataAccess)) != 0;

    /// <summary>A place on another computer (a share, a network drive): asking about it can wait on that computer.</summary>
    public static bool OnNetwork(string path)
    {
        if (path.StartsWith(@"\\", StringComparison.Ordinal))
            return true;
        try
        {
            return Path.GetPathRoot(path) is { Length: > 0 } root && new DriveInfo(root).DriveType == DriveType.Network;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// Explorer's keys: Alt+Left, Backspace or the mouse's back button go back; Alt+Right forward; Alt+Up up; F5 reads again;
    /// Ctrl+F or F3 search; Ctrl+L, Alt+D or F4 the address; Ctrl+A every file; Esc closes (the address bar first). Alt+F4 stays
    /// Windows' (it closes Kairos), and the types box keeps the keys that open and close its list.
    /// </summary>
    /// <param name="typing">The keys are in a text box (the address, the search, the File name).</param>
    public static PickerKey KeyAction(Key key, ModifierKeys mods, bool typing, bool addressOpen, bool inTypes, bool typesOpen)
    {
        if (typesOpen || (inTypes && (key == Key.F4 || (mods == ModifierKeys.Alt && key is Key.Up or Key.Down))))
            return PickerKey.None;
        return key switch
        {
            Key.Escape => addressOpen ? PickerKey.LeaveAddress : PickerKey.Close,
            Key.BrowserBack => PickerKey.Back,
            Key.Left when mods == ModifierKeys.Alt => PickerKey.Back,
            Key.Back when !typing => PickerKey.Back,
            Key.BrowserForward => PickerKey.Forward,
            Key.Right when mods == ModifierKeys.Alt => PickerKey.Forward,
            Key.Up when mods == ModifierKeys.Alt => PickerKey.Up,
            Key.F5 => PickerKey.Refresh,
            Key.F3 => PickerKey.Search,
            Key.F when mods == ModifierKeys.Control => PickerKey.Search,
            Key.L when mods == ModifierKeys.Control => PickerKey.Address,
            Key.D when mods == ModifierKeys.Alt => PickerKey.Address,
            Key.F4 when mods == ModifierKeys.None => PickerKey.Address,
            Key.A when mods == ModifierKeys.Control && !typing => PickerKey.ChooseAll,
            _ => PickerKey.None,
        };
    }

    static readonly Comparer<string> NameOrder = Comparer<string>.Create(StrCmpLogicalW);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int StrCmpLogicalW(string a, string b);

    /// <summary>A file the picker offers: videos; for sound, sound files as well; for a picture, pictures only.</summary>
    public static bool Offers(string path, PickKind kind)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        return kind == PickKind.Image ? ImageCache.Extensions.Contains(ext) : Video.Contains(ext) || (kind == PickKind.Sound && Sound.Contains(ext));
    }

    /// <summary>A folder's or a file's icon in the picker (a Phosphor name).</summary>
    public static string Glyph(string path, bool isFolder, PickKind kind) =>
        isFolder ? "folder" : kind == PickKind.Image ? "image" : Offers(path, PickKind.Video) ? "film-strip" : "music-notes";

    /// <summary>The file type list's one entry, as Windows writes it: "Videos (*.mp4;*.mkv;...)".</summary>
    public static string Types(PickKind kind)
    {
        string[] extensions = kind == PickKind.Image ? ImageCache.Extensions : kind == PickKind.Sound ? [.. Video, .. Sound] : Video;
        return Text.Format(kind switch { PickKind.Sound => "picker.typesSound", PickKind.Image => "picker.typesImage", _ => "picker.typesVideo" },
            Text.Ltr(string.Join(";", extensions.Select(e => "*" + e))));
    }

    /// <summary>A render's stand-in for the Videos folder (a temp folder of made-up clips), so its address bar reads as the user's would.</summary>
    internal static string? SampleVideos { get; set; }

    /// <summary>
    /// The folders Windows knows by name, where this user keeps them (a folder moved to another drive is there); in a
    /// render, its made-up Videos too, after the user's own.
    /// </summary>
    public static List<KnownFolder> KnownFolders()
    {
        List<KnownFolder> known =
        [
            .. new KnownFolder[]
            {
                new(Text.Get("picker.desktop"), "monitor", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)),
                new(Text.Get("picker.downloads"), "download-simple", ShellPaths.Downloads),
                new(Text.Get("picker.documents"), "file-text", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
                new(Text.Get("picker.pictures"), "image", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)),
                new(Text.Get("picker.music"), "music-notes", Environment.GetFolderPath(Environment.SpecialFolder.MyMusic)),
                new(Text.Get("picker.videos"), "film-strip", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)),
            }.Where(k => k.Path.Length > 0),
        ];
        if (SampleVideos != null)
            known.Add(new(Text.Get("picker.videos"), "film-strip", SampleVideos));
        return known;
    }

    /// <summary>This user's OneDrive folder, when there is one.</summary>
    public static string? OneDrive() => new[] { "OneDriveConsumer", "OneDrive" }.Select(Environment.GetEnvironmentVariable)
        .FirstOrDefault(p => !string.IsNullOrEmpty(p) && Directory.Exists(p));

    /// <summary>A folder's words and icon: Kairos's word for a folder Windows knows by name, else its own name.</summary>
    static (string Label, string Glyph) Named(string path, IReadOnlyList<KnownFolder> known, string? name = null) =>
        known.FirstOrDefault(k => PickerSpot.Same(k.Path, path)) is { } folder ? (folder.Label, folder.Glyph)
        : (name is { Length: > 0 } ? name : Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) is { Length: > 0 } own ? own : path, "folder");

    /// <summary>A drive as Explorer names it: its label (else Local Disk) and its letter, "Games (D:)".</summary>
    public static string DriveLabel(string root, string? label) =>
        (string.IsNullOrWhiteSpace(label) ? Text.Get("picker.localDisk") : label.Trim()) + " " + Text.Ltr("(" + root.TrimEnd('\\') + ")");

    /// <summary>A drive's size as Explorer writes it, to three figures: 931 GB, 45.2 GB, 1.81 TB.</summary>
    public static string DriveSize(long bytes)
    {
        var (value, unit) = bytes >= 1L << 40 ? (bytes / (double)(1L << 40), "unit.tb")
            : bytes >= 1L << 30 ? (bytes / (double)(1L << 30), "unit.gb") : (bytes / (double)(1L << 20), "unit.mb");
        return value.ToString(value >= 100 ? "0" : value >= 10 ? "0.#" : "0.##") + " " + Text.Get(unit);
    }

    /// <summary>This PC's drives as its view shows them: "Local Disk (C:)", how full, "X free of Y".</summary>
    public static List<PickerEntry> Drives()
    {
        var drives = new List<PickerEntry>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Network or DriveType.CDRom) || !drive.IsReady)
                    continue;
                string root = drive.RootDirectory.FullName, label = Labels[root] = drive.VolumeLabel;
                long total = drive.TotalSize, free = drive.AvailableFreeSpace;
                drives.Add(new PickerEntry(root, true, "hard-drive")
                {
                    Name = DriveLabel(root, label),
                    Used = total > 0 ? Math.Clamp(1 - (double)free / total, 0, 1) : 0,
                    Detail = Text.Format("picker.free", Text.Ltr(DriveSize(free)), Text.Ltr(DriveSize(total))),
                    TypeText = Text.Get("picker.localDisk"),
                    Size = total,
                });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A drive that went away while it was read: not listed.
            }
        }
        return drives;
    }

    static bool HasFolders(string folder)
    {
        try
        {
            return Directory.EnumerateDirectories(folder, "*", Plain).Any();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }

    /// <summary>
    /// The side list in Windows 11's order: Home, OneDrive, the folders pinned to Quick access (Windows' own; its six known
    /// folders when it gives none), This PC with its drives open under it.
    /// </summary>
    public static List<PaneItem> Pane(IReadOnlyList<QuickAccess.Folder> quick)
    {
        var known = KnownFolders();
        var items = new List<PaneItem> { new(Text.Get("picker.home"), "house", PickerSpot.Home) };
        if (OneDrive() is { } oneDrive)
            items.Add(new PaneItem(Text.Get("picker.oneDrive"), "cloud", oneDrive, HasFolders(oneDrive)));
        items.Add(PaneItem.Gap());
        var pinned = quick.Where(f => f.Pinned).Select(f => (f.Path, f.Name)).ToList();
        if (pinned.Count == 0)
            pinned = [.. known.DistinctBy(k => k.Label).Select(k => (k.Path, k.Label))];
        foreach (var (path, name) in pinned.Where(p => Directory.Exists(p.Path)))
        {
            var (label, glyph) = Named(path, known, name);
            items.Add(new PaneItem(label, glyph, path, HasFolders(path)) { Pinned = true });
        }
        items.Add(PaneItem.Gap());
        var thisPc = new PaneItem(Text.Get("picker.thisPc"), "desktop", PickerSpot.ThisPc) { IsExpanded = true };
        foreach (var drive in Drives())
            thisPc.Children.Add(new PaneItem(drive.Name, "hard-drive", drive.Path, HasFolders(drive.Path), 1));
        items.Add(thisPc);
        return items;
    }

    /// <summary>A folder's folders for the side list or an address arrow, in Explorer's order.</summary>
    public static List<PaneItem> Subfolders(string folder, int depth)
    {
        var known = KnownFolders();
        try
        {
            return
            [
                .. new DirectoryInfo(folder).EnumerateDirectories("*", Plain)
                    .Select(d => (d.FullName, Named: Named(d.FullName, known, d.Name)))
                    .OrderBy(d => d.Named.Label, NameOrder)
                    .Select(d => new PaneItem(d.Named.Label, d.Named.Glyph, d.FullName, HasFolders(d.FullName), depth)),
            ];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return [];
        }
    }

    /// <summary>An entry for a folder, or for a file the picker offers (never a clip's camera file); null for anything else.</summary>
    static PickerEntry? Entry(FileSystemInfo info, PickKind kind, IReadOnlyList<KnownFolder> known)
    {
        if (info is DirectoryInfo folder)
        {
            var (label, glyph) = Named(folder.FullName, known, folder.Name);
            return new PickerEntry(folder.FullName, true, glyph) { Name = label, Modified = folder.LastWriteTime, TypeText = Text.Get("picker.folderType") };
        }
        if (info is not FileInfo file || !Offers(file.Name, kind) || ClipLibrary.IsCameraFile(file.Name))
            return null;
        return new PickerEntry(file.FullName, false, Glyph(file.Name, false, kind))
        {
            Modified = file.LastWriteTime,
            Size = file.Length,
            TypeText = Text.Format("picker.fileType", file.Extension.TrimStart('.').ToUpperInvariant()),
            InCloud = InCloud(file.Attributes),
        };
    }

    /// <summary>What a folder holds that the picker shows (its folders, the files it can add), unordered; nothing when it cannot be read.</summary>
    public static List<PickerEntry> Folder(string folder, PickKind kind, CancellationToken stop = default)
    {
        var known = KnownFolders();
        var entries = new List<PickerEntry>();
        try
        {
            foreach (var info in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", Plain))
            {
                if (stop.IsCancellationRequested)
                    break;
                if (Entry(info, kind, known) is { } entry)
                    entries.Add(entry);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Gone, or not this user's to read: what was read so far (an empty folder's message).
        }
        return entries;
    }

    /// <summary>
    /// The folders and the files it can add whose names hold the word, in the folder and the folders in it (8 deep), at most
    /// <paramref name="most"/>, unordered.
    /// </summary>
    public static List<PickerEntry> Search(string folder, PickKind kind, string word, CancellationToken stop = default, int most = 500)
    {
        var known = KnownFolders();
        var found = new List<PickerEntry>();
        var deep = new EnumerationOptions
        {
            IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System, RecurseSubdirectories = true, MaxRecursionDepth = 8,
        };
        try
        {
            foreach (var info in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", deep))
            {
                if (stop.IsCancellationRequested || found.Count >= most)
                    break;
                if (info.Name.Contains(word, StringComparison.CurrentCultureIgnoreCase) && Entry(info, kind, known) is { } entry)
                    found.Add(entry);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // What was found before the folder went away.
        }
        return found;
    }

    /// <summary>Home: Windows' Quick access folders as it keeps them (pinned first), then the newest files used that the picker can add.</summary>
    public static List<PickerEntry> Home(QuickAccess.Lists lists, PickKind kind)
    {
        var known = KnownFolders();
        string quick = Text.Get("picker.quickAccess"), recent = Text.Get("picker.recent");
        var folders = lists.Folders.Count > 0 ? lists.Folders : [.. known.Select(k => new QuickAccess.Folder(k.Label, k.Path, true))];
        var entries = new List<PickerEntry>();
        foreach (var folder in folders.Where(f => Directory.Exists(f.Path)))
        {
            var (label, glyph) = Named(folder.Path, known, folder.Name);
            entries.Add(new PickerEntry(folder.Path, true, glyph) { Name = label, Group = quick, Pinned = folder.Pinned, TypeText = Text.Get("picker.folderType") });
        }
        foreach (string file in lists.Recent.Where(f => Offers(f, kind) && !ClipLibrary.IsCameraFile(f)))
        {
            try
            {
                var info = new FileInfo(file);
                entries.Add(new PickerEntry(file, false, Glyph(file, false, kind))
                {
                    Group = recent, Modified = info.LastWriteTime, Size = info.Length,
                    TypeText = Text.Format("picker.fileType", info.Extension.TrimStart('.').ToUpperInvariant()),
                    InCloud = InCloud(info.Attributes),
                });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Gone since Windows listed it.
            }
        }
        return entries;
    }

    /// <summary>Folders (drives) first, then files, each by the column: names as Explorer orders them ("Clip 2" before "Clip 10").</summary>
    public static List<PickerEntry> Sorted(IEnumerable<PickerEntry> entries, PickerSort sort, bool descending)
    {
        var order = Comparer<PickerEntry>.Create((a, b) =>
        {
            int c = sort switch
            {
                PickerSort.Date => Nullable.Compare(a.Modified, b.Modified),
                PickerSort.Type => string.Compare(a.TypeText, b.TypeText, StringComparison.CurrentCultureIgnoreCase),
                PickerSort.Size => Nullable.Compare(a.Size, b.Size),
                _ => 0,
            };
            if (c == 0)
                c = StrCmpLogicalW(a.Name, b.Name);
            return descending ? -c : c;
        });
        var all = entries.ToList();
        return [.. all.Where(e => e.IsFolder).Order(order), .. all.Where(e => e.IsFile).Order(order)];
    }

    /// <summary>
    /// The address bar's steps: from the deepest folder Windows knows by name that holds the place (its Videos, its OneDrive),
    /// else from This PC and the drive.
    /// </summary>
    public static List<PickerCrumb> Crumbs(string spot)
    {
        if (spot == PickerSpot.Home)
            return [new(Text.Get("picker.home"), spot)];
        if (spot == PickerSpot.ThisPc)
            return [new(Text.Get("picker.thisPc"), spot)];
        string full = Path.TrimEndingDirectorySeparator(spot);
        var roots = KnownFolders().Select(k => (k.Label, k.Path)).ToList();
        if (OneDrive() is { } oneDrive)
            roots.Add((Text.Get("picker.oneDrive"), oneDrive));
        var crumbs = new List<PickerCrumb>();
        string at;
        if (roots.Select(r => (r.Label, Path: Path.TrimEndingDirectorySeparator(r.Path))).Where(r => Within(full, r.Path))
                .OrderByDescending(r => r.Path.Length).FirstOrDefault() is { Path: not null } root)
        {
            crumbs.Add(new(root.Label, root.Path));
            at = root.Path;
        }
        else
        {
            at = Path.GetPathRoot(full) is { Length: > 0 } drive ? drive : full;
            if (at.StartsWith(@"\\", StringComparison.Ordinal))
                crumbs.Add(new(Path.TrimEndingDirectorySeparator(at), at));
            else
            {
                crumbs.Add(new(Text.Get("picker.thisPc"), PickerSpot.ThisPc));
                // A network drive's label is a question to its server (seconds when it is away): only one This PC has read.
                string? label = Labels.TryGetValue(at, out var read) ? read : OnNetwork(at) ? null : Labels.GetOrAdd(at, VolumeLabel);
                crumbs.Add(new(label == null ? Text.Ltr("(" + at.TrimEnd('\\') + ")") : DriveLabel(at, label), at));
            }
        }
        foreach (string part in full[Math.Min(full.Length, Path.TrimEndingDirectorySeparator(at).Length)..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            at = Path.Combine(at, part);
            crumbs.Add(new(part, at));
        }
        return crumbs;
    }

    static string VolumeLabel(string root)
    {
        try
        {
            return new DriveInfo(root).VolumeLabel;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return "";
        }
    }

    static bool Within(string path, string folder) =>
        path.Equals(folder, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(folder.EndsWith('\\') ? folder : folder + '\\', StringComparison.OrdinalIgnoreCase);

    /// <summary>The address bar's icon for a place: Home's house, This PC, a drive, a known folder's own, else a folder.</summary>
    public static string SpotGlyph(string spot) => spot == PickerSpot.Home ? "house" : spot == PickerSpot.ThisPc ? "desktop"
        : Parent(spot) == PickerSpot.ThisPc ? "hard-drive" : KnownFolders().FirstOrDefault(k => PickerSpot.Same(k.Path, spot))?.Glyph ?? "folder";

    /// <summary>Where Up goes: the folder holding it; This PC from a drive; nothing from Home, This PC or a network share.</summary>
    public static string? Parent(string spot)
    {
        if (PickerSpot.IsView(spot))
            return null;
        string full = Path.TrimEndingDirectorySeparator(spot);
        if (Path.GetPathRoot(full) is { Length: > 0 } root && PickerSpot.Same(root, full))
            return root.StartsWith(@"\\", StringComparison.Ordinal) ? null : PickerSpot.ThisPc;
        return Path.GetDirectoryName(full);
    }

    /// <summary>
    /// Where a typed place is (the address bar, the File name box): a path, one relative to the folder shown, %VARIABLES%, or a
    /// name Windows knows (Videos, This PC); null when there is no such place.
    /// </summary>
    public static string? Resolve(string typed, string? folder)
    {
        string text = Environment.ExpandEnvironmentVariables(typed.Trim().Trim('"').Trim());
        if (text.Length == 0)
            return null;
        if (text.Equals(Text.Get("picker.thisPc"), StringComparison.CurrentCultureIgnoreCase) || text.Equals("This PC", StringComparison.OrdinalIgnoreCase))
            return PickerSpot.ThisPc;
        if (text.Equals(Text.Get("picker.home"), StringComparison.CurrentCultureIgnoreCase) || text.Equals("Home", StringComparison.OrdinalIgnoreCase))
            return PickerSpot.Home;
        if (text.Length == 2 && text[1] == ':' && char.IsAsciiLetter(text[0]))
            text += '\\'; // "D:" is the drive, not the folder last used on it
        try
        {
            string full = Path.IsPathRooted(text) || folder == null || PickerSpot.IsView(folder) ? Path.GetFullPath(text) : Path.GetFullPath(Path.Combine(folder, text));
            if (Directory.Exists(full) || File.Exists(full))
                return full;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or IOException or System.Security.SecurityException)
        {
            // Not a path: perhaps a known folder's name.
        }
        return KnownFolders().FirstOrDefault(k => k.Label.Equals(text, StringComparison.CurrentCultureIgnoreCase)
            || Path.GetFileName(k.Path).Equals(text, StringComparison.OrdinalIgnoreCase))?.Path;
    }

    /// <summary>The names in the File name box: each "quoted" one, or all of it when nothing is quoted.</summary>
    public static List<string> Names(string typed)
    {
        var quoted = Regex.Matches(typed, "\"([^\"]+)\"").Select(m => m.Groups[1].Value.Trim()).Where(n => n.Length > 0).ToList();
        return quoted.Count > 0 ? quoted : typed.Trim().Length > 0 ? [typed.Trim()] : [];
    }

    /// <summary>The File name box for the files chosen, as Windows writes it: one name, or each name quoted.</summary>
    public static string FileNames(IReadOnlyList<string> chosen) =>
        chosen.Count == 1 ? Path.GetFileName(chosen[0]) : string.Join(" ", chosen.Select(p => "\"" + Path.GetFileName(p) + "\""));

    /// <summary>
    /// The files chosen, in the order they will join, after the list's selection changed: a file no longer selected leaves,
    /// newly selected ones join at the end in the list's order, and files chosen in other folders stay only when
    /// <paramref name="keepOthers"/> (Ctrl held, or a folder pressed): a plain press on a file makes it the only choice.
    /// </summary>
    public static List<string> Repick(IReadOnlyList<string> chosen, IReadOnlyCollection<string> selected, IReadOnlyList<string> shown, bool keepOthers)
    {
        var inList = new HashSet<string>(shown, StringComparer.OrdinalIgnoreCase);
        var picked = new HashSet<string>(selected, StringComparer.OrdinalIgnoreCase);
        var result = chosen.Where(p => inList.Contains(p) ? picked.Contains(p) : keepOthers).ToList();
        var have = new HashSet<string>(result, StringComparer.OrdinalIgnoreCase);
        result.AddRange(shown.Where(p => picked.Contains(p) && have.Add(p)));
        return result;
    }
}
