using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Kairos.App;
using Kairos.Engine;
using Kairos.Engine.Share;

namespace Kairos.Ui;

public sealed class ClipItem : INotifyPropertyChanged
{
    BitmapSource? _thumbnail;
    bool _selected;

    public required string Path { get; init; }
    public required string Name { get; init; }
    public required string App { get; init; }
    public required DateTime Time { get; init; }
    public required long Size { get; init; }
    public ClipKind Kind { get; init; }
    /// <summary>The clip's own camera file (opened from its card), or null.</summary>
    public string? Camera { get; init; }

    /// <summary>The day heading the card is listed under ("Today", "Yesterday"…).</summary>
    public string GroupLabel
    {
        get => _groupLabel;
        set
        {
            if (_groupLabel == value)
                return;
            _groupLabel = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(GroupLabel)));
        }
    }
    string _groupLabel = "";
    /// <summary>A screenshot (or any picture): opened in Kairos's viewer, shown with a camera badge.</summary>
    public bool IsPicture => Kind == ClipKind.Picture;
    /// <summary>The full time and size (the viewers' top bars, the card's tooltip); invariant, so another calendar never gives other years.</summary>
    public string Meta => $"{Time.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture)}  •  {SettingsViewModel.FormatSize(Size)}";

    /// <summary>The card's picture, asked of Windows the first time it is read: only the cards on screen read it.</summary>
    public BitmapSource? Thumbnail
    {
        get
        {
            if (_thumbnail == null && !_asked)
            {
                _asked = true;
                Keep();
                var ui = System.Windows.Application.Current?.Dispatcher;
                bool video = !IsPicture;
                // Its length is read on the pictures' own worker too, from the file's header (only cards on screen read it).
                ShellThumbnail.Request(Path, image =>
                {
                    double seconds = video ? ClipsViewModel.LibraryDuration(Path) : 0;
                    ui?.BeginInvoke(() =>
                    {
                        if (!_asked)
                            return; // let go meanwhile: it asks again when shown
                        Thumbnail = image;
                        Duration = seconds;
                    });
                }, wanted: () => _wanted);
            }
            return _thumbnail;
        }
        set { _thumbnail = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail))); }
    }

    bool _asked;

    /// <summary>
    /// The cards whose pictures are kept (about 230 KB each), the last asked at the end: past <see cref="KeptPictures"/>
    /// the first ones let theirs go and ask again when shown, so scrolling through a library of thousands never keeps them
    /// all. A card let go before its turn on the worker is skipped there (scrolled past quickly).
    /// </summary>
    static readonly LinkedList<ClipItem> KeptCards = [];
    internal const int KeptPictures = 300;
    LinkedListNode<ClipItem>? _keptAt;
    volatile bool _wanted;

    void Keep()
    {
        lock (KeptCards)
        {
            if (_keptAt != null)
                KeptCards.Remove(_keptAt);
            _keptAt = KeptCards.AddLast(this);
            _wanted = true;
            while (KeptCards.Count > KeptPictures && KeptCards.First!.Value is var old)
            {
                KeptCards.RemoveFirst();
                old._keptAt = null;
                old._wanted = false;
                old._asked = false;
                old._thumbnail = null; // a card still showing it keeps it in its Image until it is reused
            }
        }
    }
    /// <summary>Its picture was asked for (the card has been shown).</summary>
    internal bool ThumbnailAsked => _asked;

    public bool IsSelected
    {
        get => _selected;
        set
        {
            if (_selected == value)
                return;
            _selected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            SelectionChanged?.Invoke();
        }
    }

    /// <summary>Saved while the Clips page was open (shown with a "New" mark until the page is opened again).</summary>
    public bool IsNew
    {
        get => _new;
        set
        {
            if (_new == value)
                return;
            _new = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsNew)));
        }
    }

    bool _new;

    /// <summary>Its H.264 copy is being made for a drag (<see cref="PlayableCopies"/>): the card shows a ring.</summary>
    public bool Preparing
    {
        get => _preparing;
        set
        {
            if (_preparing == value)
                return;
            _preparing = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Preparing)));
        }
    }

    public double PrepareProgress
    {
        get => _prepareProgress;
        set
        {
            _prepareProgress = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PrepareProgress)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PreparePercent)));
        }
    }

    public string PreparePercent => $"{(int)(_prepareProgress * 100)}%";
    bool _preparing;
    double _prepareProgress;
    public Action? SelectionChanged { get; set; }
    public event PropertyChangedEventHandler? PropertyChanged;

    void Set<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string name = "", string? also = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        if (also != null)
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(also));
    }

    /// <summary>The video's length in seconds, read with its picture (0: not known, no badge).</summary>
    public double Duration { get => _duration; set => Set(ref _duration, value, also: nameof(DurationText)); }
    double _duration;

    /// <summary>"1:05" on the card's picture; empty without a length.</summary>
    public string DurationText => _duration > 0 ? Text.Duration((int)Math.Round(_duration)) : "";

    /// <summary>What the card is called: the name before its time in Kairos's own names (the game, or what it was renamed to), else its folder.</summary>
    public string Title => ClipLibrary.TitleOf(Name) ?? App;

    /// <summary>The title as shown: its Latin letters and numbers stay in order inside Arabic.</summary>
    public string TitleText => Text.Ltr(Title);

    /// <summary>The card's short line: when (by its day heading) and the size.</summary>
    public string CardLine { get => _cardLine; set => Set(ref _cardLine, value); }
    string _cardLine = "";

    /// <summary>Its title is being typed over on its card.</summary>
    public bool IsRenaming { get => _renaming; set => Set(ref _renaming, value); }
    bool _renaming;

    /// <summary>Why the last rename did not happen (shown under the title), or empty.</summary>
    public string RenameError { get => _renameError; set => Set(ref _renameError, value); }
    string _renameError = "";

    /// <summary>Kept by the user (the star): the folder size limit never removes it.</summary>
    public bool IsKept { get => _kept; set => Set(ref _kept, value); }
    bool _kept;

    /// <summary>The same clip under a new path (renamed): what the card showed and knew comes along.</summary>
    internal ClipItem MovedTo(string path)
    {
        var moved = new ClipItem
        {
            Path = path, Name = System.IO.Path.GetFileNameWithoutExtension(path), App = App, Time = Time, Size = Size, Kind = Kind,
            Camera = Camera == null ? null : ClipLibrary.CameraOf(path),
            // A picture still on its way lands on the old card: the new one asks again.
            _thumbnail = _thumbnail, _asked = _thumbnail != null, _duration = _duration, _kept = _kept, _selected = _selected, _new = _new,
            _groupLabel = _groupLabel, _cardLine = _cardLine,
        };
        if (moved._asked)
            moved.Keep(); // its picture counts among the kept ones
        return moved;
    }
}

/// <summary>
/// One entry of the Clips page's folder list. It stays the same object while its count changes, so the list keeps
/// showing what was chosen when clips are added or removed.
/// </summary>
public sealed class FolderChoice(string value, string label) : INotifyPropertyChanged
{
    string _label = label;

    public string Value { get; } = value;

    public string Label
    {
        get => _label;
        set
        {
            if (_label == value)
                return;
            _label = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Label)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>
/// One line of the Library: as many cards as fit across, all from one day; a day's first line carries its heading. The
/// list makes only the lines on screen.
/// </summary>
public sealed class LibraryRow(string? heading, IReadOnlyList<ClipItem> cards, int columns, bool isLast, bool isFirst = false)
{
    public string? Heading { get; } = heading;
    public IReadOnlyList<ClipItem> Cards { get; } = cards;
    public int Columns { get; } = columns;
    /// <summary>The list's last line: room under it for the floating bar of chosen clips.</summary>
    public bool IsLast { get; } = isLast;
    /// <summary>The list's first line: its heading sits close under the page's head (later headings keep room above them).</summary>
    public bool IsFirst { get; } = isFirst;

    /// <summary>It shows the same: the heading, the shape and the very same cards.</summary>
    public bool SameAs(LibraryRow other) => Heading == other.Heading && Columns == other.Columns && IsLast == other.IsLast && IsFirst == other.IsFirst
        && Cards.Count == other.Cards.Count && Cards.Zip(other.Cards).All(p => ReferenceEquals(p.First, p.Second));
}

/// <summary>
/// Every video and picture in the clips folder and its subfolders, newest first, in lines of cards under day headings
/// (only those on screen are made, with their pictures), with selection and deletion; filtered by folder and by kind.
/// </summary>
public sealed class ClipsViewModel : INotifyPropertyChanged
{
    readonly Func<string> _folder;
    readonly Func<string> _saveHotkey;
    readonly Func<string> _shotHotkey;
    List<ClipItem> _all = [];
    List<ClipItem> _filtered = [];
    string _filter = "";
    string _kind = "";
    bool _confirmingPermanent;

    /// <param name="kept">The clips kept with the star (tests pass their own; the window's is <see cref="ClipIndex.KeptPath"/>).</param>
    public ClipsViewModel(Func<string> folder, Func<string> saveHotkey, Func<string>? shotHotkey = null, ClipIndex? kept = null)
    {
        _folder = folder;
        _saveHotkey = saveHotkey;
        _shotHotkey = shotHotkey ?? (() => "");
        _kept = kept ?? new ClipIndex(ClipIndex.KeptPath);
        KeepCommand = new RelayCommand(p => { if (p is ClipItem c) ToggleKeep(c); });
        PlayCommand = new RelayCommand(p =>
        {
            if (p is ClipItem { IsPicture: true } picture)
                PictureRequested?.Invoke(picture);
            else if (p is ClipItem video && VideoRequested != null)
                VideoRequested(video); // Kairos's own player (with Edit)
            else
                Open((p as ClipItem)?.Path);
        });
        ShowCommand = new RelayCommand(p => ShowInFolder((p as ClipItem)?.Path));
        OpenCameraCommand = new RelayCommand(p => Open((p as ClipItem)?.Camera));
        DeleteCommand = new RelayCommand(p => { if (p is ClipItem c) Remove([c], permanent: false); });
        // Share on a card that is one of several chosen: all of them go to the phone (owner, 2026-11-28), not one to a site.
        ShareCommand = new RelayCommand(p =>
        {
            if (p is ClipItem { IsSelected: true } && SelectedCount > 1)
                PhoneRequested?.Invoke(Selected);
            else if (p is ClipItem c)
                ShareRequested?.Invoke(c);
        });
        SendToPhoneCommand = new RelayCommand(_ => { if (HasSelection) PhoneRequested?.Invoke(Selected); });
        EditCommand = new RelayCommand(p =>
        {
            if (p is not ClipItem c)
                return;
            // Online only: Windows downloads all of it at its first read, which the editor makes on the window's thread (it
            // froze): the player opens it off that thread instead, and Edit is one press from there (review 2026-11-14).
            if (!CloudFiles.IsLocal(c.Path))
                PlayCommand.Execute(c);
            else
                EditRequested?.Invoke(c);
        });
        SelectAllCommand = new RelayCommand(_ => SetAll(!AllSelected));
        ClearSelectionCommand = new RelayCommand(_ => SetAll(false));
        RecycleSelectedCommand = new RelayCommand(_ => Remove(Selected, permanent: false));
        AskPermanentCommand = new RelayCommand(_ => { _confirmingPermanent = true; Raise(); });
        ConfirmPermanentCommand = new RelayCommand(_ => Remove(Selected, permanent: true));
        CancelPermanentCommand = new RelayCommand(_ => { _confirmingPermanent = false; Raise(); });
        UpdateChoices(Kinds, KindChoices(0, 0)); // the kinds bar binds its three entries before the folder is read
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    /// <summary>The share button on a clip card: the window opens the share panel for it.</summary>
    public event Action<ClipItem>? ShareRequested;
    /// <summary>The chosen clips and pictures, in the Library's order: the window sends them to the phone in one code.</summary>
    public event Action<IReadOnlyList<ClipItem>>? PhoneRequested;
    public event Action<ClipItem>? EditRequested;

    /// <summary>What a card's drag hands on (set by the window: its share host's copies); null: the clip itself.</summary>
    public PlayableCopies? Copies { get; set; }

    /// <summary>The file a card's drag hands on: the clip, or an HEVC clip's H.264 copy (null while it is still to make).</summary>
    public string? DragFile(ClipItem clip)
    {
        if (clip.IsPicture || Copies == null)
            return clip.Path;
        try
        {
            return Copies.FileFor(clip.Path);
        }
        catch (Exception e) when (e is ShareException or IOException)
        {
            return clip.Path; // cannot be read: dragged as it is
        }
    }

    /// <summary>A drag with nothing to hand on yet: the H.264 copy is made, its ring on the card, for the next drag.</summary>
    public void PrepareDrag(ClipItem clip)
    {
        if (Copies is not { } copies || clip.Preparing)
            return;
        clip.Preparing = true;
        clip.PrepareProgress = 0;
        var ui = System.Windows.Application.Current?.Dispatcher;
        Task.Run(() =>
        {
            try
            {
                copies.Make(clip.Path, new InlineProgress(p => ui?.BeginInvoke(() => clip.PrepareProgress = p)), CancellationToken.None);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                ObsLog.Warn($"library drag: the H.264 copy of {Path.GetFileName(clip.Path)} was not made: {e.Message}");
            }
            finally
            {
                ui?.BeginInvoke(() => clip.Preparing = false);
            }
        });
    }
    /// <summary>A picture card was opened: the window shows it in its own viewer.</summary>
    public event Action<ClipItem>? PictureRequested;
    /// <summary>A video to play in Kairos's own player.</summary>
    public event Action<ClipItem>? VideoRequested;
    void Raise(string? property = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));

    /// <summary>Every clip shown (the folder and the kind chosen), newest first.</summary>
    public IReadOnlyList<ClipItem> Items => _filtered;
    public ObservableCollection<FolderChoice> Apps { get; } = [];
    /// <summary>All / Videos / Screenshots, with counts; the same entries stay while the counts change.</summary>
    public ObservableCollection<FolderChoice> Kinds { get; } = [];

    /// <summary>The picture <paramref name="step"/> places on from <paramref name="from"/> among what is shown, skipping videos.</summary>
    public ClipItem? NextPicture(ClipItem from, int step) => Next(from, step, picture: true);

    /// <summary>The clip a step (+1 next, -1 before) away on the page, skipping pictures, or null.</summary>
    public ClipItem? NextVideo(ClipItem from, int step) => Next(from, step, picture: false);

    ClipItem? Next(ClipItem from, int step, bool picture)
    {
        int at = _filtered.IndexOf(from);
        if (at < 0 || step == 0)
            return null;
        for (int i = at + Math.Sign(step); i >= 0 && i < _filtered.Count; i += Math.Sign(step))
            if (_filtered[i].IsPicture == picture)
                return _filtered[i];
        return null;
    }

    /// <summary>"" (everything), "video" or "picture".</summary>
    public string Kind
    {
        get => _kind;
        set
        {
            // Null comes from the list itself while it is rebuilt: not a choice.
            if (value == null || value == _kind)
                return;
            _kind = value;
            ApplyFilter(restart: true);
        }
    }
    public string Filter
    {
        get => _filter;
        set
        {
            // Null comes from the folder list itself while its items are being replaced: not a choice.
            if (value == null || value == _filter)
                return;
            _filter = value;
            ApplyFilter(restart: true);
        }
    }

    // What is chosen among the clips shown (also those whose cards are not loaded yet: Select all takes them too).
    List<ClipItem> Selected => _filtered.Where(c => c.IsSelected).ToList();
    public int SelectedCount => _filtered.Count(c => c.IsSelected);
    public bool HasSelection => SelectedCount > 0;
    public bool AllSelected => _filtered.Count > 0 && _filtered.All(c => c.IsSelected);
    /// <summary>The chosen clips' size, beside the page's title (empty with nothing chosen).</summary>
    public string SelectedSizeText => HasSelection ? Text.Ltr(SettingsViewModel.FormatSize(Selected.Sum(c => c.Size))) : "";
    public bool ConfirmingPermanent => _confirmingPermanent && HasSelection;
    public string SelectedText => Text.Format("clips.selected", SelectedCount);
    public string SelectAllLabel => Text.Get(AllSelected ? "clips.clearSelection" : "clips.selectAll");
    public string ConfirmText => Text.Format("clips.confirmForever", Text.Count("count.files", SelectedCount));
    /// <summary>Nothing to show once the folder has been looked at (never before: "no clips yet" would flash).</summary>
    public bool IsEmpty => _scanned && _filtered.Count == 0;
    /// <summary>The empty Library's line: the key that saves (or takes a screenshot), or where to choose one when there is none.</summary>
    public string EmptyText => (_kind == "picture" ? _shotHotkey() : _saveHotkey()) is { Length: > 0 } key
        ? Text.Format(_kind == "picture" ? "clips.emptyShots" : "clips.empty", key)
        : Text.Get(_kind == "picture" ? "clips.emptyShotsNoKey" : "clips.emptyNoKey");

    public string CountText
    {
        get
        {
            int pictures = _all.Count(c => c.IsPicture), videos = _all.Count - pictures;
            var parts = new List<string>();
            if (videos > 0 || pictures == 0)
                parts.Add(Text.Count("count.clips", videos));
            if (pictures > 0)
                parts.Add(Text.Count("count.shots", pictures));
            parts.Add(Text.Ltr(SettingsViewModel.FormatSize(_all.Sum(c => c.Size))));
            return string.Join(" • ", parts);
        }
    }

    /// <summary>The lines of cards the list shows (it makes only those on screen).</summary>
    public ObservableCollection<LibraryRow> Rows { get; } = [];

    /// <summary>How many cards fit across the list (the page sets it from its width); 0 until it is laid out: no lines yet.</summary>
    public int Columns
    {
        get => _columns;
        set
        {
            if (value == _columns)
                return;
            _columns = value;
            ShowRows(restart: false);
        }
    }
    int _columns;

    /// <summary>The list starts again from its first line (another folder or kind was chosen): the page scrolls to its top.</summary>
    public event Action? ListStarted;

    /// <summary>The clips in lines of <paramref name="columns"/>: a line never mixes two days, and a day's first line has its heading.</summary>
    internal static List<LibraryRow> BuildRows(IReadOnlyList<ClipItem> items, int columns)
    {
        var rows = new List<LibraryRow>();
        for (int day = 0; day < items.Count;)
        {
            int end = day;
            while (end < items.Count && items[end].GroupLabel == items[day].GroupLabel)
                end++;
            for (int at = day; at < end; at += columns)
            {
                var cards = new List<ClipItem>(columns);
                for (int i = at; i < Math.Min(end, at + columns); i++)
                    cards.Add(items[i]);
                string? heading = at == day && items[day].GroupLabel.Length > 0 ? items[day].GroupLabel : null;
                rows.Add(new LibraryRow(heading, cards, columns, isLast: end == items.Count && at + columns >= end, isFirst: rows.Count == 0));
            }
            day = end;
        }
        return rows;
    }

    /// <summary>
    /// Brings the lines shown to <paramref name="wanted"/> in place: those that did not change stay (with their cards), a line
    /// coming or going moves the ones after it, and the list is never cleared, so it keeps its place.
    /// </summary>
    internal static void UpdateRows(ObservableCollection<LibraryRow> shown, List<LibraryRow> wanted)
    {
        for (int i = 0; i < wanted.Count; i++)
        {
            if (i < shown.Count && shown[i].SameAs(wanted[i]))
                continue;
            if (i < shown.Count && i + 1 < wanted.Count && shown[i].SameAs(wanted[i + 1]))
                shown.Insert(i, wanted[i]); // a line came before it
            else if (i + 1 < shown.Count && shown[i + 1].SameAs(wanted[i]))
                shown.RemoveAt(i); // the one here went
            else if (i < shown.Count)
                shown[i] = wanted[i];
            else
                shown.Add(wanted[i]);
        }
        while (shown.Count > wanted.Count)
            shown.RemoveAt(shown.Count - 1);
    }

    void ShowRows(bool restart)
    {
        if (_columns <= 0)
            return;
        var wanted = BuildRows(_filtered, _columns);
        if (!restart)
        {
            UpdateRows(Rows, wanted);
            return;
        }
        Rows.Clear();
        foreach (var row in wanted)
            Rows.Add(row);
        ListStarted?.Invoke();
    }

    public ICommand PlayCommand { get; }
    public ICommand ShowCommand { get; }
    public ICommand DeleteCommand { get; }
    public ICommand ShareCommand { get; }
    /// <summary>Straight to the editor from a card (its button or its menu), without opening the clip first.</summary>
    public ICommand EditCommand { get; }
    public ICommand SelectAllCommand { get; }
    public ICommand ClearSelectionCommand { get; }
    public ICommand SendToPhoneCommand { get; }
    public ICommand RecycleSelectedCommand { get; }
    /// <summary>Opens a clip's camera file in the usual player.</summary>
    public ICommand OpenCameraCommand { get; }
    public ICommand AskPermanentCommand { get; }
    public ICommand ConfirmPermanentCommand { get; }
    public ICommand CancelPermanentCommand { get; }

    /// <summary>How the folder is read (tests count and time it).</summary>
    internal static Func<string, List<LibraryClip>> Scanner = ClipLibrary.Scan;

    /// <summary>The folder as last read: a delete takes its clips out of it without reading the folder again.</summary>
    List<LibraryClip> _lastScan = [];
    bool _scanned;
    int _scanRun;

    /// <summary>A look at the folder is on its way (off the window's thread); the cards shown stay until it is done.</summary>
    internal bool Scanning { get; private set; }
    bool _scanLive;

    /// <summary>Reads the folder here and shows what changed (tests and the measuring harness).</summary>
    /// <param name="live">A clip was saved while the page is open: what is new is marked so.</param>
    public void Refresh(bool live = false)
    {
        _scanRun++; // a look still on its way is older
        Scanning = false;
        var found = Scanner(_folder());
        _keptSet = LoadKept();
        Apply(found, live);
    }

    /// <summary>Reads the folder off the window's thread and shows what changed when it is done (the newest call wins).</summary>
    /// <param name="live">A clip was saved while the page is open: what is new is marked so.</param>
    public void RefreshSoon(bool live = false)
    {
        int run = ++_scanRun;
        Scanning = true;
        _scanLive = live;
        string folder = _folder();
        var ui = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        Task.Run(() =>
        {
            List<LibraryClip>? found = null;
            try
            {
                found = Scanner(folder);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // The folder could not be read now: the cards shown stay.
            }
            var kept = LoadKept();
            ui.BeginInvoke(() =>
            {
                if (run != _scanRun)
                    return;
                Scanning = false;
                if (found != null)
                {
                    _keptSet = kept;
                    Apply(found, live);
                }
            });
        });
    }

    void Apply(List<LibraryClip> library, bool live)
    {
        _lastScan = library;
        bool first = !_scanned;
        _scanned = true;
        // Clips that did not change keep their card (and its picture): coming back to the page rebuilds nothing.
        var known = _all.ToDictionary(c => c.Path, StringComparer.OrdinalIgnoreCase);
        var next = library
            .Select(c => known.TryGetValue(c.Path, out var old) && old.Time == c.Time && old.Size == c.Size && old.App == c.Group && old.Camera == c.Camera
                ? old
                : new ClipItem
                {
                    Path = c.Path,
                    Name = System.IO.Path.GetFileNameWithoutExtension(c.Path),
                    App = c.Group,
                    Time = c.Time,
                    Size = c.Size,
                    Kind = c.Kind,
                    Camera = c.Camera,
                    IsNew = live,
                    IsKept = _keptSet.Contains(c.Path),
                })
            .ToList();
        if (!live)
            foreach (var clip in next)
                clip.IsNew = false; // the page was opened again: nothing is "new" any more
        // Every folder, with how many videos it has (built from all of them, not just the cards shown); the lists are
        // brought up to date in place on every refresh, so they are there for an empty library too.
        UpdateChoices(Apps, [("", $"{Text.Get("clips.all")} ({next.Count})"),
            .. ClipLibrary.Groups(library).Select(g => (g.Group, $"{g.Group} ({g.Count})"))]);
        UpdateChoices(Kinds, KindChoices(next.Count, next.Count(c => c.IsPicture)));
        if (_filter.Length > 0 && !Apps.Any(a => a.Value == _filter))
        {
            _filter = ""; // its folder is gone
            Raise(nameof(Filter));
        }
        if (next.Count == _all.Count && next.Zip(_all).All(p => ReferenceEquals(p.First, p.Second)))
        {
            if (_confirmingPermanent || first)
            {
                _confirmingPermanent = false;
                Raise(); // the first look: "no clips yet" when there are none
            }
            return;
        }
        _all = next;
        foreach (var clip in _all)
            clip.SelectionChanged = () =>
            {
                _confirmingPermanent = false;
                if (!_choosingAll)
                    Raise();
            };
        _confirmingPermanent = false;
        ApplyFilter(restart: false);
    }

    static List<(string Value, string Label)> KindChoices(int all, int pictures) =>
        [("", Text.Format("clips.kind.all", all)), ("video", Text.Format("clips.kind.videos", all - pictures)), ("picture", Text.Format("clips.kind.pictures", pictures))];

    /// <summary>Brings a choice list to <paramref name="wanted"/> in place: same entries, new counts, gone ones out.</summary>
    static void UpdateChoices(ObservableCollection<FolderChoice> list, List<(string Value, string Label)> wanted)
    {
        for (int i = list.Count - 1; i >= 0; i--)
            if (!wanted.Any(w => w.Value == list[i].Value))
                list.RemoveAt(i);
        for (int i = 0; i < wanted.Count; i++)
        {
            var (value, label) = wanted[i];
            int at = -1;
            for (int j = 0; j < list.Count; j++)
                if (list[j].Value == value)
                    at = j;
            if (at < 0)
                list.Insert(i, new FolderChoice(value, label));
            else
            {
                if (at != i)
                    list.Move(at, i);
                list[i].Label = label;
            }
        }
    }

    /// <param name="restart">Another folder or kind: the list starts again at its top; otherwise only what changed moves.</param>
    void ApplyFilter(bool restart)
    {
        _filtered = _all.Where(c => (_filter.Length == 0 || string.Equals(c.App, _filter, StringComparison.OrdinalIgnoreCase))
                                    && (_kind.Length == 0 || c.IsPicture == (_kind == "picture"))).ToList();
        var now = DateTime.Now;
        var culture = CardCulture();
        foreach (var clip in _filtered)
        {
            string group = DayGroup(clip.Time, now);
            clip.GroupLabel = Text.Get(group);
            clip.CardLine = $"{WhenText(clip.Time, group, now, culture)}  •  {Text.Ltr(SettingsViewModel.FormatSize(clip.Size))}";
        }
        ShowRows(restart);
        Raise();
    }

    /// <summary>The key of Today, Yesterday, This week, This month or Older.</summary>
    static string DayGroup(DateTime time, DateTime now)
    {
        var day = time.Date;
        var today = now.Date;
        return day >= today ? "clips.groupToday"
            : day == today.AddDays(-1) ? "clips.groupYesterday"
            : day > today.AddDays(-7) ? "clips.groupWeek"
            : day > today.AddDays(-30) ? "clips.groupMonth"
            : "clips.groupOlder";
    }

    /// <summary>
    /// When a card's clip was made, as short as its day heading allows: the time under Today and Yesterday, the weekday
    /// and time under This week, else the day and month (and the year when it is not this one).
    /// </summary>
    internal static string WhenText(DateTime time, string groupKey, DateTime now, System.Globalization.CultureInfo culture) => groupKey switch
    {
        "clips.groupToday" or "clips.groupYesterday" => time.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture),
        "clips.groupWeek" => time.ToString("dddd HH:mm", culture),
        _ => time.ToString(Text.Get(time.Year != now.Year ? "date.dayMonthYear" : "date.dayMonth"), culture), // each language's own order (zh: 11月28日)
    };

    static (string Language, System.Globalization.CultureInfo Culture)? _cardCulture;

    /// <summary>The UI language's day and month names, always on the Gregorian calendar (a region's Hijri calendar never shows).</summary>
    internal static System.Globalization.CultureInfo CardCulture()
    {
        if (_cardCulture is { } known && known.Language == Text.Language)
            return known.Culture;
        var culture = (System.Globalization.CultureInfo)System.Globalization.CultureInfo.GetCultureInfo(Text.Language).Clone();
        if (culture.DateTimeFormat.Calendar is not System.Globalization.GregorianCalendar)
            culture.DateTimeFormat.Calendar = culture.OptionalCalendars.OfType<System.Globalization.GregorianCalendar>()
                .OrderBy(c => c.CalendarType != System.Globalization.GregorianCalendarTypes.Localized).FirstOrDefault()
                ?? new System.Globalization.GregorianCalendar();
        _cardCulture = (Text.Language, culture);
        return culture;
    }

    bool _choosingAll;

    void SetAll(bool selected)
    {
        _choosingAll = true; // one update for the page, not one per clip
        try
        {
            foreach (var c in _filtered)
                c.IsSelected = selected;
        }
        finally
        {
            _choosingAll = false;
        }
        Raise();
    }

    void Remove(List<ClipItem> clips, bool permanent)
    {
        if (clips.Count == 0)
            return;
        ClipDeleter.Delete(clips.Select(c => c.Path), permanent, ClipDeleter.Recycle);
        // What really went (a file held open stays) leaves the list, with no new look at the folder.
        var gone = clips.Where(c => !File.Exists(c.Path)).Select(c => c.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _scanRun++; // a look on its way would bring them back
        Scanning = false;
        Apply(_lastScan.Where(c => !gone.Contains(c.Path)).ToList(), live: false);
    }

    FileSystemWatcher? _watcher;
    System.Windows.Threading.DispatcherTimer? _watchDelay;

    /// <summary>
    /// While the Library shows, clips and folders that come, go or are renamed (Explorer, another app, the engine) show by
    /// themselves half a second later. Only names are watched: a recording being written raises nothing.
    /// </summary>
    public void Watch(bool on)
    {
        _watcher?.Dispose();
        _watcher = null;
        _watchDelay?.Stop();
        string folder = _folder();
        if (!on || !Directory.Exists(folder))
            return;
        var ui = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        if (_watchDelay == null)
        {
            var timer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background, ui) { Interval = TimeSpan.FromMilliseconds(500) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                RefreshSoon(live: true);
            };
            _watchDelay = timer;
        }
        var delay = _watchDelay;
        void Soon() => ui.BeginInvoke(() =>
        {
            delay.Stop();
            delay.Start();
        });
        // A clip or picture, or a folder (no extension); not the part files clips are written through.
        static bool Counts(string path) => !path.EndsWith(".part", StringComparison.OrdinalIgnoreCase)
            && (ClipLibrary.KindOf(path) != null || System.IO.Path.GetExtension(path).Length == 0);
        var watcher = new FileSystemWatcher();
        try
        {
            watcher.Path = folder;
            watcher.IncludeSubdirectories = true;
            watcher.NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName;
            watcher.Created += (_, e) => { if (Counts(e.FullPath)) Soon(); };
            watcher.Deleted += (_, e) => { if (Counts(e.FullPath)) Soon(); };
            watcher.Renamed += (_, e) => { if (Counts(e.FullPath) || Counts(e.OldFullPath)) Soon(); };
            watcher.Error += (_, _) => Soon();
            watcher.EnableRaisingEvents = true;
            _watcher = watcher;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException)
        {
            // A folder Windows cannot watch (a network share): the page still looks again each time it shows.
            watcher.Dispose();
        }
    }

    static void Open(string? path)
    {
        if (path != null && File.Exists(path))
            App.ShellPaths.Open(path);
    }

    static void ShowInFolder(string? path) => App.ShellPaths.ShowInExplorer(path);

    /// <summary>
    /// A video's length for its card, from its header: 0 (no badge) for a file only in the cloud (never downloaded for
    /// this), one that cannot be read, or an old recording written in fragments (no FFmpeg is run for it).
    /// </summary>
    internal static double LibraryDuration(string path)
    {
        try
        {
            if (!CloudFiles.IsLocal(File.GetAttributes(path)))
                return 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return 0;
        }
        var (_, seconds, _) = Mp4Duration.Read(path);
        return seconds > 0 ? seconds : 0;
    }

    /// <summary>
    /// Gives <paramref name="clip"/> a new title (its file renamed, the time in its name kept) and returns its new card;
    /// null when nothing changed. The file is moved off the window's thread (a held file is tried again for a moment); a
    /// refusal shows on its card.
    /// </summary>
    public async Task<ClipItem?> Rename(ClipItem clip, string title)
    {
        clip.IsRenaming = false;
        clip.RenameError = "";
        // The box starts with the card's title, which for a name outside Kairos's pattern is its folder: left as it was,
        // the file keeps its own name.
        if (ClipOrganizer.Sanitize(title) == ClipOrganizer.Sanitize(clip.Title) || SideEffects.Held("rename a clip"))
            return null;
        string old = clip.Path;
        string renamed;
        try
        {
            renamed = await Task.Run(() => ClipRenamer.Rename(old, title));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            clip.RenameError = Text.Get("clips.renameFailed");
            return null;
        }
        if (renamed == old)
            return null;
        ObsLog.Info("library: a clip was renamed");
        // The star and the engine's own list of Kairos's clips follow the new name (the engine offline: the clip only
        // stops counting toward the size limit, the safe side).
        var kept = _kept;
        _ = Task.Run(() =>
        {
            try { kept.Rename(old, renamed); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Left off the engine's list instead: the size limit never takes a starred clip whose star could not follow.
                ObsLog.Warn($"library: the star did not follow the new name ({e.GetType().Name})");
                return;
            }
            PipeClient.Send($"renamed {old}\t{renamed}", 800);
        });
        if (_keptSet.Remove(old))
            _keptSet.Add(renamed);
        var moved = clip.MovedTo(renamed);
        int at = _all.IndexOf(clip);
        int scanAt = _lastScan.FindIndex(c => string.Equals(c.Path, old, StringComparison.OrdinalIgnoreCase));
        if (scanAt >= 0)
            _lastScan[scanAt] = _lastScan[scanAt] with { Path = renamed, Camera = moved.Camera };
        if (at >= 0)
        {
            _all = [.. _all];
            _all[at] = moved;
            moved.SelectionChanged = clip.SelectionChanged;
            ApplyFilter(restart: false);
        }
        if (Scanning)
            RefreshSoon(_scanLive); // a look begun before the rename would bring the old name back: it looks again after it
        return moved;
    }

    readonly ClipIndex _kept;
    HashSet<string> _keptSet = new(StringComparer.OrdinalIgnoreCase);
    Task _keepWrites = Task.CompletedTask;

    /// <summary>The star on a card (and in the player).</summary>
    public ICommand KeepCommand { get; }

    /// <summary>Keeps the clip or lets it go; written off the window's thread, one write after another. A write that fails turns the star back.</summary>
    public void ToggleKeep(ClipItem clip)
    {
        string path = clip.Path;
        void Show(bool kept)
        {
            clip.IsKept = kept;
            if (kept)
                _keptSet.Add(path);
            else
                _keptSet.Remove(path);
        }
        bool on = !clip.IsKept;
        Show(on);
        var list = _kept;
        var ui = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        _keepWrites = _keepWrites.ContinueWith(_ =>
        {
            try
            {
                list.Set(path, on);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                ui.BeginInvoke(() => Show(!on));
            }
        }, TaskScheduler.Default);
    }

    /// <summary>The kept-list writes still on their way (tests wait for them).</summary>
    internal Task KeepWrites => _keepWrites;

    /// <summary>Whether the clip at <paramref name="path"/> is kept (a card made for it outside the Library shows its star right).</summary>
    public bool IsKept(string path) => _all.FirstOrDefault(c => string.Equals(c.Path, path, StringComparison.OrdinalIgnoreCase))?.IsKept
        ?? (_lastScan.Count > 0 ? _keptSet : LoadKept()).Contains(path); // the Library not read yet: the small list itself

    HashSet<string> LoadKept()
    {
        try
        {
            return _kept.Load();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new(StringComparer.OrdinalIgnoreCase); // no stars this time; the engine's own read fails closed
        }
    }
}
