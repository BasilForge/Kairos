using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Kairos.App;
using Kairos.Engine.Share;

namespace Kairos.Ui.Edit;

/// <summary>
/// Choosing videos, sounds or pictures to add the way Windows' Open window does (what it lists: MediaPicker.Rules.cs): its side
/// list, the address bar with Back, Forward, Up and Refresh, a search through the folder, Large icons or Details, the File name
/// box, and files dragged in from Windows. Kairos keeps the order files were chosen in (numbered: the clips join in it) and,
/// while Ctrl picks, the files chosen in other folders.
/// </summary>
public partial class MediaPicker : UserControl
{
    const int Page = 200;

    readonly PickKind _kind;
    readonly PickerHistory _history = new();
    readonly ObservableCollection<PickerEntry> _shown = [];
    readonly Task<QuickAccess.Lists> _quick;
    readonly DispatcherTimer _searchWait = new() { Interval = TimeSpan.FromMilliseconds(350) };
    /// <summary>The sizes the lists have read, for the files chosen: no disk asked on each press (a network one least of all).</summary>
    readonly Dictionary<string, long> _sizes = new(StringComparer.OrdinalIgnoreCase);
    List<string> _chosen = [];
    List<PickerEntry> _all = [];
    CancellationTokenSource? _work;
    Task _pictures = Task.CompletedTask;
    string _spot = PickerSpot.Home;
    PickerSort _sort = PickerSort.Date;
    bool _descending = true, _details, _filled, _paneFilled, _selecting, _settingSearch;

    /// <summary>The files chosen, in order (an empty list: nothing, closed).</summary>
    public event Action<IReadOnlyList<string>>? Finished;

    /// <summary>Its side list and list are in and its pictures drawn (a render waits for it).</summary>
    internal bool Settled => _filled && _paneFilled && _pictures.IsCompleted;

    /// <summary>Where the list is and the files chosen, in their order (the mouse walk reads them).</summary>
    internal string Spot => _spot;

    internal IReadOnlyList<string> Chosen => _chosen;

    /// <param name="start">Where it opens; null: where files were last added from for this kind, else the clips folder, else Home.</param>
    public MediaPicker(PickKind kind, string clipsRoot, string? start = null)
    {
        InitializeComponent();
        _kind = kind;
        Heading.Text = Text.Get(kind switch { PickKind.Sound => "picker.addSound", PickKind.Image => "picker.addImage", PickKind.Over => "picker.addOver", _ => "picker.addVideo" });
        Hint.Text = Text.Get(kind switch { PickKind.Sound => "picker.soundHint", PickKind.Image => "picker.imageHint", PickKind.Over => "picker.overHint", _ => "picker.videoHint" });
        Types.ItemsSource = new[] { PickerRules.Types(kind) };
        Types.SelectedIndex = 0;
        _quick = QuickAccess.ReadAsync(name => PickerRules.Offers(name, kind), TimeSpan.FromSeconds(2));
        _searchWait.Tick += (_, _) =>
        {
            _searchWait.Stop();
            Fill();
        };
        // Always in parts (Home's two, one without a name elsewhere): a list that has parts to show but none in it, as when
        // emptied for the next folder, lays its items in one column whatever its own panel.
        CollectionViewSource.GetDefaultView(_shown).GroupDescriptions.Add(new PropertyGroupDescription(nameof(PickerEntry.Group)));
        _details = EditorLookMemory.PickerDetails();
        ShowView();
        ShowSort();
        FillPane();
        Drop += OnDrop;
        // A smaller editor keeps a moved window whole inside it.
        Backdrop.SizeChanged += (_, _) => MoveCard(new Vector(CardShift.X, CardShift.Y));
        Loaded += OnLoaded;
        Unloaded += (_, _) =>
        {
            _work?.Cancel();
            _searchWait.Stop();
        };
        string? last = EditorLookMemory.PickerFolder(kind);
        // A place on another computer is not asked about here (seconds when that computer is away): its list comes empty if it is gone.
        static bool There(string? folder) => folder is { Length: > 0 } && (PickerRules.OnNetwork(folder) || Directory.Exists(folder));
        Go(start ?? (There(last) ? last! : There(clipsRoot) ? clipsRoot : PickerSpot.Home));
    }

    void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        List().Focus();
    }

    /// <summary>The side list, read in the background with Windows' Quick access, the list beside it meanwhile.</summary>
    void FillPane()
    {
        var quick = _quick;
        Task.Run(() =>
        {
            var pane = PickerRules.Pane(quick.Result.Folders);
            Dispatcher.BeginInvoke(() =>
            {
                Pane.ItemsSource = pane;
                ShowPane();
                _paneFilled = true;
            });
        });
    }

    /// <summary>The list shown: Details or Large icons.</summary>
    ListBox List() => _details ? DetailsList : IconsList;

    bool IsChosen(string path) => _chosen.Any(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));

    void Go(string spot)
    {
        if (_history.Go(spot))
            Open(spot);
    }

    void Open(string spot)
    {
        _spot = spot;
        _searchWait.Stop();
        _settingSearch = true;
        Search.Text = "";
        _settingSearch = false;
        LeaveAddress();
        Fill();
    }

    void Back()
    {
        // A search is a step of its own, as in Explorer: Back leaves it first, to the folder searched.
        if (Search.Text.Trim().Length > 0)
            Open(_spot);
        else if (_history.Back() is { } spot)
            Open(spot);
    }

    void Forward()
    {
        if (_history.Forward() is { } spot)
            Open(spot);
    }

    void Up()
    {
        if (PickerRules.Parent(_spot) is { } parent)
            Go(parent);
    }

    void OnBack(object sender, RoutedEventArgs e) => Back();

    void OnForward(object sender, RoutedEventArgs e) => Forward();

    void OnUp(object sender, RoutedEventArgs e) => Up();

    void OnRefresh(object sender, RoutedEventArgs e) => Fill();

    /// <summary>What the place holds (a search's finds while a word is typed), read in the background; the list shown keeps its old entries until then.</summary>
    void Fill()
    {
        _work?.Cancel();
        var stop = (_work = new CancellationTokenSource()).Token;
        _filled = false;
        string spot = _spot, word = Search.Text.Trim();
        var (sort, descending, kind, quick) = (_sort, _descending, _kind, _quick);
        ShowPlace();
        Status.Text = Text.Get("picker.loading");
        Message.Visibility = Visibility.Collapsed;
        Task.Run(() =>
        {
            var entries = spot == PickerSpot.Home ? PickerRules.Home(quick.Result, kind)
                : spot == PickerSpot.ThisPc ? PickerRules.Drives()
                : PickerRules.Sorted(word.Length > 0 ? PickerRules.Search(spot, kind, word, stop) : PickerRules.Folder(spot, kind, stop), sort, descending);
            if (PickerSpot.IsView(spot) && word.Length > 0)
                entries = [.. entries.Where(x => x.Name.Contains(word, StringComparison.CurrentCultureIgnoreCase))];
            // Back on the picker's own thread, whoever opened it (a render opens it before the window's loop runs).
            Dispatcher.BeginInvoke(() =>
            {
                if (stop.IsCancellationRequested)
                    return;
                // A column's head pressed meanwhile: its order (Home and This PC keep Windows' own).
                _all = PickerSpot.IsView(spot) || (_sort, _descending) == (sort, descending) ? entries : PickerRules.Sorted(entries, _sort, _descending);
                foreach (var entry in entries)
                    if (entry is { IsFile: true, Size: { } size })
                        _sizes[entry.Path] = size;
                Show(word.Length > 0);
                _filled = true;
            });
        });
    }

    /// <summary>The place's entries into the list (the first 200), the chosen ones selected; a line when there are none.</summary>
    void Show(bool searched)
    {
        _selecting = true;
        _shown.Clear();
        _selecting = false;
        Number();
        More();
        Message.Text = Text.Get(searched ? "picker.noResults" : "picker.empty");
        Message.Visibility = _all.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowChosen();
        if (_shown.Count > 0)
            List().ScrollIntoView(_shown[0]);
    }

    /// <summary>The next 200 into the list, their pictures after them.</summary>
    void More()
    {
        var page = _all.Skip(_shown.Count).Take(Page).ToList();
        if (page.Count == 0)
            return;
        _selecting = true;
        foreach (var entry in page)
        {
            _shown.Add(entry);
            if (entry.IsFile && IsChosen(entry.Path))
                List().SelectedItems.Add(entry);
        }
        _selecting = false;
        LoadPictures(page);
    }

    void OnScroll(object sender, ScrollChangedEventArgs e)
    {
        // The list's own scroller only: Details' heads scroll beside the rows in one of their own, always at its end.
        if (e.OriginalSource is not ScrollViewer { TemplatedParent: var owner } || !ReferenceEquals(owner, sender))
            return;
        // Less than a screen left: the next 200 (in items or pixels, whichever the list scrolls by).
        if (_shown.Count < _all.Count && e.ExtentHeight - e.VerticalOffset - e.ViewportHeight <= e.ViewportHeight)
            More();
    }

    /// <summary>A picture of each clip (each picture, small), one after another in the background; none of a file only in the cloud (reading it downloads it).</summary>
    void LoadPictures(List<PickerEntry> entries)
    {
        var stop = _work?.Token ?? CancellationToken.None;
        bool image = _kind == PickKind.Image;
        var wanted = entries.Where(x => x is { IsFile: true, InCloud: false, Thumbnail: null } && PickerRules.Offers(x.Path, image ? PickKind.Image : PickKind.Video)).ToList();
        if (wanted.Count == 0)
            return;
        _pictures = _pictures.ContinueWith(_ =>
        {
            foreach (var entry in wanted)
            {
                if (stop.IsCancellationRequested)
                    return;
                try
                {
                    var bitmap = image ? PictureThumbnail(entry.Path) : VideoThumbnail(entry.Path);
                    if (bitmap != null)
                        Dispatcher.BeginInvoke(() => entry.Thumbnail = bitmap);
                }
                catch (Exception e) when (e is ShareException or IOException or InvalidOperationException or NotSupportedException
                                              or UnauthorizedAccessException or FileFormatException or ArgumentException)
                {
                    // No picture: its icon stays.
                }
            }
        }, TaskScheduler.Default);
    }

    static BitmapSource? VideoThumbnail(string path)
    {
        using var grabber = new FrameGrabber(path);
        return grabber.Grab(1, 200, exact: false)?.ToBitmap();
    }

    /// <summary>A picture read small (200 px wide), so a folder of large photos stays light.</summary>
    static BitmapSource PictureThumbnail(string path)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.DecodePixelWidth = 200;
        image.UriSource = new Uri(path);
        image.EndInit();
        image.Freeze();
        return image;
    }

    /// <summary>The address bar, the buttons and the search's words for the place.</summary>
    void ShowPlace()
    {
        var crumbs = PickerRules.Crumbs(_spot);
        Crumbs.ItemsSource = crumbs;
        SpotIcon.Kind = PickerRules.SpotGlyph(_spot);
        BackButton.IsEnabled = _history.CanBack || Search.Text.Trim().Length > 0;
        ForwardButton.IsEnabled = _history.CanForward;
        UpButton.IsEnabled = PickerRules.Parent(_spot) != null;
        SearchHint.Text = Text.Format("picker.searchIn", crumbs[^1].Label);
        // A deep place shows its last steps, as Explorer does.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => CrumbScroll.ScrollToRightEnd());
        ShowSort();
        ShowPane();
    }

    /// <summary>The side list's row for the place shown, when it has one.</summary>
    void ShowPane()
    {
        if (Pane.ItemsSource is not IEnumerable<PaneItem> items)
            return;
        _selecting = true;
        var rows = Flatten(items).Where(i => !i.IsGap && !i.IsWaiting).ToList();
        var here = rows.FirstOrDefault(i => PickerSpot.Same(i.Spot, _spot));
        foreach (var row in rows)
            row.IsSelected = row == here;
        _selecting = false;
    }

    static IEnumerable<PaneItem> Flatten(IEnumerable<PaneItem> items) => items.SelectMany(i => Flatten(i.Children).Prepend(i));

    void OnPaneChoice(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (!_selecting && e.NewValue is PaneItem { IsGap: false, IsWaiting: false } row)
            Go(row.Spot);
    }

    async void OnPaneExpanded(object sender, RoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is not PaneItem { Unread: true } row)
            return;
        var folders = await Task.Run(() => PickerRules.Subfolders(row.Spot, row.Depth + 1));
        if (!row.Unread)
            return; // read by an earlier opening meanwhile
        row.Children.Clear();
        foreach (var folder in folders)
            row.Children.Add(folder);
        ShowPane();
    }

    void OnSelection(object sender, SelectionChangedEventArgs e)
    {
        if (_selecting || !ReferenceEquals(sender, List()))
            return;
        // Ctrl keeps what was chosen in other folders, and so does pressing a folder (to open it); a plain press on a file starts
        // afresh, on one already chosen too (the list then adds nothing, or changes nothing at all: OnItemPress).
        Repick(Keyboard.Modifiers.HasFlag(ModifierKeys.Control) || !List().SelectedItems.OfType<PickerEntry>().Any(x => x.IsFile));
    }

    /// <summary>The files chosen after the list's selection changed; <paramref name="keep"/>: those chosen in other folders stay.</summary>
    void Repick(bool keep)
    {
        _chosen = PickerRules.Repick(_chosen, [.. List().SelectedItems.OfType<PickerEntry>().Where(x => x.IsFile).Select(x => x.Path)],
            [.. _shown.Where(x => x.IsFile).Select(x => x.Path)], keep);
        Number();
        ShowChosen();
    }

    // A box dragged from the list's empty space chooses the files it touches, as Explorer's does (with Ctrl, beside those chosen).
    Point? _lassoFrom; // where it was pressed, in the list's content: it stays put while the list scrolls
    bool _lassoKeep;
    PickerEntry[] _lassoBefore = [];

    Vector Scrolled() => Pages.ClipsPage.First<ScrollViewer>(List(), _ => true) is { } s ? new Vector(s.HorizontalOffset, s.VerticalOffset) : default;

    /// <summary>Whether <paramref name="source"/> (what a press landed on) is in a <typeparamref name="T"/>.</summary>
    static bool Within<T>(object source) where T : DependencyObject
    {
        for (var at = source as DependencyObject; at != null; at = at is Visual ? VisualTreeHelper.GetParent(at) : LogicalTreeHelper.GetParent(at))
            if (at is T)
                return true;
        return false;
    }

    void OnLassoPress(object sender, MouseButtonEventArgs e)
    {
        // From the empty space only: a tile or a row is pressed as before; a scroll bar and the column heads keep their own.
        if (!ReferenceEquals(sender, List()) || Within<ListBoxItem>(e.OriginalSource) || Within<ScrollBar>(e.OriginalSource)
            || Within<GridViewHeaderRowPresenter>(e.OriginalSource))
            return;
        List().Focus();
        LassoStart(e.GetPosition(List()), Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
        List().CaptureMouse();
        e.Handled = true;
    }

    void OnLassoMove(object sender, MouseEventArgs e)
    {
        if (_lassoFrom == null || !ReferenceEquals(sender, List()))
            return;
        var at = e.GetPosition(List());
        // Past the list's top or bottom: it scrolls on, as Explorer's does.
        if ((at.Y < 0 || at.Y > List().ActualHeight) && Pages.ClipsPage.First<ScrollViewer>(List(), _ => true) is { } scroller)
            scroller.ScrollToVerticalOffset(scroller.VerticalOffset + (at.Y < 0 ? at.Y : at.Y - List().ActualHeight));
        LassoTo(at);
        e.Handled = true;
    }

    void OnLassoUp(object sender, MouseButtonEventArgs e)
    {
        if (_lassoFrom == null)
            return;
        LassoEnd();
        List().ReleaseMouseCapture();
        e.Handled = true;
    }

    void OnLassoLost(object sender, MouseEventArgs e) => LassoEnd();

    /// <summary>A box starts at <paramref name="at"/> (in the list); <paramref name="keep"/> (Ctrl): the files chosen stay chosen.</summary>
    internal void LassoStart(Point at, bool keep)
    {
        _lassoFrom = at + Scrolled();
        _lassoKeep = keep;
        _lassoBefore = keep ? [.. List().SelectedItems.OfType<PickerEntry>()] : [];
        LassoTo(at);
    }

    /// <summary>The box drawn to <paramref name="at"/> (in the list), and the files it touches chosen, in the list's order.</summary>
    internal void LassoTo(Point at)
    {
        if (_lassoFrom is not { } from)
            return;
        var list = List();
        var box = new Rect(from - Scrolled(), at);
        var corner = list.TranslatePoint(box.TopLeft, LassoLayer);
        Canvas.SetLeft(Lasso, corner.X);
        Canvas.SetTop(Lasso, corner.Y);
        (Lasso.Width, Lasso.Height) = (box.Width, box.Height);
        Lasso.Visibility = Visibility.Visible;
        var touched = _shown.Where(x => x.IsFile && list.ItemContainerGenerator.ContainerFromItem(x) is ListBoxItem item
                                        && item.TransformToAncestor(list).TransformBounds(new Rect(item.RenderSize)).IntersectsWith(box)).ToHashSet();
        touched.UnionWith(_lassoBefore);
        _selecting = true;
        foreach (var gone in list.SelectedItems.OfType<PickerEntry>().Where(x => !touched.Contains(x)).ToList())
            list.SelectedItems.Remove(gone);
        foreach (var entry in _shown.Where(x => touched.Contains(x) && !list.SelectedItems.Contains(x)))
            list.SelectedItems.Add(entry);
        _selecting = false;
        Repick(_lassoKeep);
    }

    internal void LassoEnd()
    {
        _lassoFrom = null;
        _lassoBefore = [];
        Lasso.Visibility = Visibility.Collapsed;
    }

    // Its title bar held moves the window about the editor, kept whole inside it.
    Point? _heldAt;

    void OnTitlePress(object sender, MouseButtonEventArgs e)
    {
        if (Within<ButtonBase>(e.OriginalSource))
            return; // its close
        _heldAt = e.GetPosition(Backdrop) - new Vector(CardShift.X, CardShift.Y);
        TitleBar.CaptureMouse();
        e.Handled = true;
    }

    void OnTitleMove(object sender, MouseEventArgs e)
    {
        if (_heldAt is { } held && TitleBar.IsMouseCaptured)
            MoveCard(e.GetPosition(Backdrop) - held);
    }

    void OnTitleUp(object sender, MouseButtonEventArgs e)
    {
        _heldAt = null;
        TitleBar.ReleaseMouseCapture();
    }

    /// <summary>The window moved <paramref name="shift"/> from where it opens, as far as the editor's edges let it.</summary>
    internal void MoveCard(Vector shift)
    {
        var home = Card.TranslatePoint(default, Backdrop) - new Vector(CardShift.X, CardShift.Y);
        CardShift.X = Math.Clamp(shift.X, -home.X, Math.Max(-home.X, Backdrop.ActualWidth - Card.ActualWidth - home.X));
        CardShift.Y = Math.Clamp(shift.Y, -home.Y, Math.Max(-home.Y, Backdrop.ActualHeight - Card.ActualHeight - home.Y));
    }

    /// <summary>Each chosen file's place in the order, on its tile or row once two or more are chosen.</summary>
    void Number()
    {
        var at = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < _chosen.Count; i++)
            at.TryAdd(_chosen[i], i + 1);
        foreach (var entry in _all.Where(x => x.IsFile))
            entry.Number = _chosen.Count > 1 && at.TryGetValue(entry.Path, out int number) ? number : 0;
    }

    /// <summary>Add (N), the File name box and the status line for the files chosen.</summary>
    void ShowChosen()
    {
        // The count once there is an order to keep, as the numbers on the files show it.
        AddButton.Content = _chosen.Count > 1 ? Text.Format("picker.addCount", _chosen.Count) : Text.Get("editor.add.media");
        if (!FileName.IsKeyboardFocused)
            FileName.Text = PickerRules.FileNames(_chosen);
        ShowAdd();
        string status = Text.Count("count.items", _all.Count);
        if (_chosen.Count > 0)
            status += "   |   " + Text.Count("count.selected", _chosen.Count) + "   " + Text.Ltr(SettingsViewModel.FormatSize(_chosen.Sum(SizeOf)));
        Status.Text = status;
    }

    /// <summary>Add takes the files chosen, or the names typed in the File name box (Windows' Open does).</summary>
    void ShowAdd() => AddButton.IsEnabled = _chosen.Count > 0 || FileName.Text.Trim().Length > 0;

    void OnFileNameChanged(object sender, TextChangedEventArgs e) => ShowAdd();

    long SizeOf(string path)
    {
        if (_sizes.TryGetValue(path, out long size))
            return size;
        try
        {
            size = new FileInfo(path).Length; // one dropped in, or typed: once
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            size = 0;
        }
        return _sizes[path] = size;
    }

    /// <summary>A plain press on a file already chosen makes it the only choice, as on any other (the list sees no change when it was the only one chosen here).</summary>
    void OnItemPress(object sender, MouseButtonEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None || sender is not ListBoxItem { IsSelected: true, DataContext: PickerEntry { IsFile: true } entry })
            return;
        _chosen = [entry.Path];
        Number();
        ShowChosen();
    }

    void OnItemDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || sender is not ListBoxItem { DataContext: PickerEntry entry })
            return;
        e.Handled = true;
        Activate(entry);
    }

    /// <summary>A folder or a drive opens; a file is added with the others chosen.</summary>
    void Activate(PickerEntry entry)
    {
        if (entry.IsFolder)
        {
            Go(entry.Path);
            return;
        }
        if (!IsChosen(entry.Path))
            _chosen.Add(entry.Path);
        Finish();
    }

    void OnListKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        e.Handled = true;
        if (List().SelectedItems.Count == 1 && List().SelectedItem is PickerEntry { IsFolder: true } folder)
            Go(folder.Path);
        else if (_chosen.Count > 0)
            Finish();
    }

    void OnCrumb(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is PickerCrumb crumb)
            Go(crumb.Spot);
    }

    /// <summary>A step's arrow: the folders in it (This PC's: its drives), to go to one.</summary>
    async void OnCrumbMenu(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: PickerCrumb crumb } arrow)
            return;
        var places = new List<(string Label, string Glyph, string Spot)>();
        if (crumb.Spot == PickerSpot.ThisPc)
            places.AddRange((await Task.Run(PickerRules.Drives)).Select(d => (d.Name, "hard-drive", d.Path)));
        else
            places.AddRange((await Task.Run(() => PickerRules.Subfolders(crumb.Spot, 0))).Select(f => (f.Label, f.Glyph, f.Spot)));
        if (places.Count == 0)
            return;
        var menu = new ContextMenu { PlacementTarget = arrow, Placement = PlacementMode.Bottom, FlowDirection = FlowDirection };
        foreach (var (label, glyph, spot) in places)
        {
            var item = new MenuItem { Header = label, Icon = new PhIcon { Kind = glyph, Size = 16 } };
            item.Click += (_, _) => Go(spot);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    void OnAddressBar(object sender, MouseButtonEventArgs e)
    {
        // Beside the steps (a step's button takes its own press): the place as text to edit, as in Explorer.
        EditAddress();
        e.Handled = true;
    }

    void EditAddress()
    {
        AddressBox.Text = PickerSpot.IsView(_spot) ? PickerRules.Crumbs(_spot)[0].Label : _spot;
        CrumbBar.Visibility = Visibility.Hidden;
        AddressBox.Visibility = Visibility.Visible;
        AddressBox.Focus();
        AddressBox.SelectAll();
    }

    void LeaveAddress()
    {
        AddressBox.Visibility = Visibility.Collapsed;
        CrumbBar.Visibility = Visibility.Visible;
    }

    void OnAddressLost(object sender, KeyboardFocusChangedEventArgs e) => LeaveAddress();

    void OnAddressKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        e.Handled = true;
        string typed = AddressBox.Text.Trim();
        string? found = PickerRules.Resolve(typed, _spot);
        if (found != null && (PickerSpot.IsView(found) || Directory.Exists(found)))
        {
            LeaveAddress();
            List().Focus();
            Go(found);
        }
        else if (found != null && PickerRules.Offers(found, _kind))
        {
            _chosen = [found];
            Finish();
        }
        else
            Status.Text = Text.Format("picker.notFound", typed);
    }

    void OnSearch(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_settingSearch)
            return;
        _searchWait.Stop();
        _searchWait.Start();
    }

    void OnSearchKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        e.Handled = true;
        _searchWait.Stop();
        Fill();
    }

    void OnFileNameKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        e.Handled = true;
        UseFileName();
    }

    /// <summary>Add, or Enter in the File name box: what the box holds, as Windows' Open takes it (the files chosen, names typed, or a folder to go to).</summary>
    void UseFileName()
    {
        string typed = FileName.Text.Trim();
        if (typed.Length == 0 || typed == PickerRules.FileNames(_chosen))
        {
            if (_chosen.Count > 0)
                Finish();
            return;
        }
        var names = PickerRules.Names(typed);
        if (names.Count == 1 && PickerRules.Resolve(names[0], _spot) is { } place && (PickerSpot.IsView(place) || Directory.Exists(place)))
        {
            FileName.Text = "";
            Go(place);
            return;
        }
        var files = names.Select(n => PickerRules.Resolve(n, _spot)).ToList();
        int missing = files.FindIndex(f => f == null || !File.Exists(f) || !PickerRules.Offers(f, _kind));
        if (missing >= 0)
        {
            Status.Text = Text.Format("picker.notFound", names[missing]);
            return;
        }
        _chosen = [.. files.OfType<string>()];
        Finish();
    }

    void OnSort(object sender, RoutedEventArgs e)
    {
        // Home and This PC keep Windows' own order.
        if (sender is not GridViewColumnHeader { Tag: string column } || !Enum.TryParse(column, out PickerSort sort) || PickerSpot.IsView(_spot))
            return;
        // A new column starts as Explorer's does: names A to Z, the newest and the largest first.
        _descending = sort == _sort ? !_descending : sort is PickerSort.Date or PickerSort.Size;
        _sort = sort;
        ShowSort();
        _all = PickerRules.Sorted(_all, _sort, _descending);
        Show(Search.Text.Trim().Length > 0);
    }

    /// <summary>The column the list is ordered by has its arrow: down for Z to A (newest, largest first), up for A to Z; none in Home and This PC.</summary>
    void ShowSort()
    {
        foreach (var (caret, sort) in new[] { (NameCaret, PickerSort.Name), (DateCaret, PickerSort.Date), (TypeCaret, PickerSort.Type), (SizeCaret, PickerSort.Size) })
        {
            caret.Visibility = sort == _sort && !PickerSpot.IsView(_spot) ? Visibility.Visible : Visibility.Hidden;
            caret.RenderTransform = new RotateTransform(_descending ? 0 : 180);
        }
    }

    void OnDetails(object sender, RoutedEventArgs e) => UseDetails(true);

    void OnIcons(object sender, RoutedEventArgs e) => UseDetails(false);

    /// <summary>Details or Large icons, kept for the next open.</summary>
    internal void UseDetails(bool details)
    {
        if (details == _details)
            return;
        _details = details;
        EditorLookMemory.SavePickerDetails(details);
        ShowView();
        List().Focus();
    }

    void ShowView()
    {
        _selecting = true;
        IconsList.ItemsSource = _details ? null : _shown;
        DetailsList.ItemsSource = _details ? _shown : null;
        IconsList.Visibility = _details ? Visibility.Collapsed : Visibility.Visible;
        DetailsList.Visibility = _details ? Visibility.Visible : Visibility.Collapsed;
        DetailsButton.IsChecked = _details;
        IconsButton.IsChecked = !_details;
        foreach (var entry in _shown.Where(x => x.IsFile && IsChosen(x.Path)))
            List().SelectedItems.Add(entry);
        _selecting = false;
    }

    /// <summary>Ctrl+A: every file the place holds, past the pages shown too (the list alone chooses only those), after the ones chosen.</summary>
    internal void ChooseAll()
    {
        string[] files = [.. _all.Where(x => x.IsFile).Select(x => x.Path)];
        _chosen = PickerRules.Repick(_chosen, files, files, keepOthers: true);
        _selecting = true;
        foreach (var entry in _shown.Where(x => x.IsFile && !List().SelectedItems.Contains(x)).ToList())
            List().SelectedItems.Add(entry);
        _selecting = false;
        Number();
        ShowChosen();
    }

    /// <summary>Files chosen as if pressed with Ctrl, in this order (a render shows two chosen).</summary>
    internal void Choose(IEnumerable<string> files)
    {
        foreach (string file in files.Where(f => !IsChosen(f)))
            _chosen.Add(file);
        _selecting = true;
        foreach (var entry in _shown.Where(x => x.IsFile && IsChosen(x.Path) && !List().SelectedItems.Contains(x)))
            List().SelectedItems.Add(entry);
        _selecting = false;
        Number();
        ShowChosen();
    }

    void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
            Choose(files.Where(f => PickerRules.Offers(f, _kind) && File.Exists(f)));
    }

    void Finish()
    {
        if (!PickerSpot.IsView(_spot))
            EditorLookMemory.SavePickerFolder(_kind, _spot);
        Finished?.Invoke(_chosen);
    }

    void OnAdd(object sender, RoutedEventArgs e) => UseFileName();

    void OnCancel(object sender, RoutedEventArgs e) => Finished?.Invoke([]);

    void OnBackdrop(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource == Backdrop)
            Finished?.Invoke([]);
    }

    void OnCard(object sender, MouseButtonEventArgs e) => e.Handled = true;

    /// <summary>Explorer's keys (<see cref="PickerRules.KeyAction"/>).</summary>
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        switch (PickerRules.KeyAction(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers, Keyboard.FocusedElement is TextBox,
                    AddressBox.Visibility == Visibility.Visible, Types.IsKeyboardFocusWithin, Types.IsDropDownOpen))
        {
            case PickerKey.None:
                return;
            case PickerKey.LeaveAddress:
                LeaveAddress();
                List().Focus();
                break;
            case PickerKey.Close:
                Finished?.Invoke([]);
                break;
            case PickerKey.Back:
                Back();
                break;
            case PickerKey.Forward:
                Forward();
                break;
            case PickerKey.Up:
                Up();
                break;
            case PickerKey.Refresh:
                Fill();
                break;
            case PickerKey.Search:
                Search.Focus();
                Search.SelectAll();
                break;
            case PickerKey.Address:
                EditAddress();
                break;
            case PickerKey.ChooseAll:
                ChooseAll();
                break;
        }
        e.Handled = true;
    }

    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseDown(e);
        if (e.ChangedButton == MouseButton.XButton1)
            Back();
        else if (e.ChangedButton == MouseButton.XButton2)
            Forward();
        else
            return;
        e.Handled = true;
    }
}
