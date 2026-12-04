using System.Windows.Controls;

namespace Kairos.Ui.Pages;

public partial class StatusPage : UserControl { public StatusPage() => InitializeComponent(); }

/// <summary>Support for the owner: Kairos stays free; the page, its link and its code to scan.</summary>
public partial class DonatePage : UserControl
{
    public DonatePage()
    {
        InitializeComponent();
        Code.Source = PhoneQr.Make(AppInfo.DonateUrl);
        Link.Text = AppInfo.DonateUrl["https://".Length..];
    }

    void OnDonate(object sender, System.Windows.RoutedEventArgs e) => App.ShellPaths.Open(AppInfo.DonateUrl);
}

public partial class ClipsPage : UserControl
{
    public ClipsPage()
    {
        InitializeComponent();
        SizeChanged += OnHeadSized;
        // As many cards across as fit: the scroll bar's room always counted, so its coming and going never changes them.
        List.SizeChanged += (_, _) =>
        {
            if (DataContext is ClipsViewModel vm)
                vm.Columns = CardGrid.ColumnsFor(Math.Max(0, List.ActualWidth - RowSides - System.Windows.SystemParameters.VerticalScrollBarWidth));
        };
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is ClipsViewModel old)
                old.ListStarted -= ScrollToTop;
            if (e.NewValue is ClipsViewModel vm)
                vm.ListStarted += ScrollToTop;
        };
        _hoverWait.Tick += (_, _) =>
        {
            _hoverWait.Stop();
            PlayHovered();
        };
        IsVisibleChanged += (_, _) => StopHover();
        Loaded += (_, _) =>
        {
            if (Scroller is { } scroller && !_watchingScroll)
            {
                _watchingScroll = true;
                scroller.ScrollChanged += (_, e) =>
                {
                    if (e.VerticalChange != 0)
                        StopHover(); // nothing plays while the list moves; the next rest starts again
                };
            }
        };
    }

    /// <summary>The cards' lines keep this much from the page's sides (24 and 22, as the head).</summary>
    const double RowSides = 46;

    /// <summary>The cards' own scroller (the head above it stays).</summary>
    internal ScrollViewer? Scroller => List.Template?.FindName("Scroll", List) as ScrollViewer;

    void ScrollToTop() => Scroller?.ScrollToTop();

    /// <summary>The picture of <paramref name="item"/>'s card, when its line is on the page (the player grows out of it).</summary>
    internal System.Windows.FrameworkElement? PictureOf(ClipItem item) => First<Fitted>(List, picture => ReferenceEquals(picture.DataContext, item));

    /// <summary>The first <typeparamref name="T"/> under <paramref name="root"/> (depth first, in order) that matches.</summary>
    internal static T? First<T>(System.Windows.DependencyObject? root, Func<T, bool> match) where T : class
    {
        var stack = new Stack<System.Windows.DependencyObject>();
        if (root != null)
            stack.Push(root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (node is T found && match(found))
                return found;
            for (int i = System.Windows.Media.VisualTreeHelper.GetChildrenCount(node) - 1; i >= 0; i--)
                stack.Push(System.Windows.Media.VisualTreeHelper.GetChild(node, i));
        }
        return null;
    }

    /// <summary>What to show goes to a row of its own when the top row has no room for it.</summary>
    void OnHeadSized(object sender, System.Windows.SizeChangedEventArgs e)
    {
        // What the row needs in this language with these counts: the title, the kinds and the rest of the row.
        double rest = 0;
        for (int i = 3; i < Head.ColumnDefinitions.Count; i++)
            rest += Head.ColumnDefinitions[i].ActualWidth;
        // The page's width inside the head's sides: the row itself stays as wide as what it holds, however little room there is.
        // With room kept for the chosen clips' size, so that choosing one moves nothing.
        const double SizeRoom = 66; // "1.2 GB" at the window's text size (about 55) and a little gap
        double room = ActualWidth - Head.Margin.Left - Head.Margin.Right;
        bool narrow = room < HeadTitle.Children[0].DesiredSize.Width + SizeRoom + KindBar.DesiredSize.Width - KindBar.Margin.Left + 14 + rest;
        System.Windows.Controls.Grid.SetRow(KindBar, narrow ? 1 : 0);
        System.Windows.Controls.Grid.SetColumn(KindBar, narrow ? 0 : 1);
        System.Windows.Controls.Grid.SetColumnSpan(KindBar, narrow ? Head.ColumnDefinitions.Count : 1);
        KindBar.Margin = narrow ? new System.Windows.Thickness(0, 10, 0, 0) : new System.Windows.Thickness(14, 0, 0, 0);
    }

    /// <summary>Each card's picture can be dragged out as its file (the card it shows when the drag starts).</summary>
    void OnCardInitialized(object? sender, EventArgs e)
    {
        if (sender is System.Windows.FrameworkElement { Parent: Grid picture })
            WatchHover(picture);
        if (sender is not System.Windows.FrameworkElement card)
            return;
        // Ctrl+click chooses the clip (as its circle does) instead of opening or dragging it, as Explorer chooses a file.
        card.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (System.Windows.Input.Keyboard.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Control) && card.DataContext is ClipItem clip)
            {
                clip.IsSelected = !clip.IsSelected;
                e.Handled = true;
            }
        };
        FileDrag.Attach(card,
                // Null from the Library (an HEVC clip's H.264 copy still to make) means nothing to drag yet, never the clip.
                () => card.DataContext is ClipItem clip ? DataContext is ClipsViewModel library ? library.DragFile(clip) : clip.Path : null,
                () =>
                {
                    if (card.DataContext is ClipItem clip)
                        (DataContext as ClipsViewModel)?.PrepareDrag(clip);
                });
    }

    // Renaming a card: F2 on it or a double click on its title opens the box over the title. Enter or leaving the box
    // keeps the new title, Esc leaves it as it was.

    protected override void OnPreviewKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.F2 && System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.None
            && System.Windows.Input.Keyboard.FocusedElement is System.Windows.FrameworkElement { DataContext: ClipItem clip } and not TextBox)
        {
            clip.IsRenaming = true;
            e.Handled = true;
        }
        base.OnPreviewKeyDown(e);
    }

    void OnTitlePressed(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && sender is System.Windows.FrameworkElement { DataContext: ClipItem clip })
        {
            clip.IsRenaming = true;
            e.Handled = true;
        }
    }

    void OnRenameShown(object sender, System.Windows.DependencyPropertyChangedEventArgs e)
    {
        if (sender is TextBox { IsVisible: true, DataContext: ClipItem clip } box)
        {
            box.SetCurrentValue(TextBox.TextProperty, clip.Title); // what an earlier, left rename typed goes
            // After the layout that shows it (a box being shown cannot take the focus yet).
            box.Dispatcher.BeginInvoke(() =>
            {
                box.Focus();
                box.SelectAll();
            }, System.Windows.Threading.DispatcherPriority.Input);
        }
    }

    void OnRenameKey(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (sender is not TextBox { DataContext: ClipItem clip } box)
            return;
        if (e.Key == System.Windows.Input.Key.Enter)
        {
            e.Handled = true;
            Commit(clip, box.Text, keys: true);
        }
        else if (e.Key == System.Windows.Input.Key.Escape)
        {
            e.Handled = true;
            clip.IsRenaming = false;
            clip.RenameError = "";
            FocusCard(clip);
        }
    }

    void OnRenameLeft(object sender, System.Windows.Input.KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox { DataContext: ClipItem clip } box)
            Commit(clip, box.Text);
    }

    /// <summary>
    /// Once per rename: the first of Enter or leaving the box (the rename itself ends the renaming). After Enter the keys
    /// go on to the card, the renamed one once its line is made again.
    /// </summary>
    internal async void Commit(ClipItem clip, string title, bool keys = false)
    {
        if (!clip.IsRenaming || DataContext is not ClipsViewModel vm)
            return;
        StopHover(); // its clip playing under the mouse holds the file: the move would be refused
        var moved = await vm.Rename(clip, title);
        if (keys)
            _ = Dispatcher.BeginInvoke(() => FocusCard(moved ?? clip), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>Puts the keys on <paramref name="clip"/>'s card (its picture's button), when its line is on the page.</summary>
    void FocusCard(ClipItem clip) => First<Button>(PictureOf(clip), _ => true)?.Focus();

    // A video's card plays its clip, muted, once the mouse rests on its picture: one card at a time, through the player
    // the Library's own player uses (no pictures made for it), never while the list scrolls; it stops when the mouse leaves.

    /// <summary>How long the mouse rests on a picture before its clip plays.</summary>
    internal static readonly TimeSpan HoverDelay = TimeSpan.FromMilliseconds(600);
    readonly System.Windows.Threading.DispatcherTimer _hoverWait = new() { Interval = HoverDelay };
    Edit.PlayerSession? _hoverPlayer;
    /// <summary>The picture the mouse rests on, and the layer its clip plays in once it does.</summary>
    System.Windows.FrameworkElement? _hoverOn;
    Border? _hoverShown;
    bool _watchingScroll;

    void WatchHover(Grid picture)
    {
        picture.MouseEnter += (_, _) => Rest(picture);
        picture.MouseMove += (_, _) =>
        {
            if (_hoverShown == null)
                Rest(picture); // still moving: the wait starts again
        };
        picture.MouseLeave += (_, _) =>
        {
            if (_hoverOn == picture)
                StopHover();
        };
        picture.PreviewMouseDown += (_, _) => StopHover(); // opened, dragged or chosen: its own picture again
    }

    void Rest(System.Windows.FrameworkElement picture)
    {
        _hoverOn = picture;
        _hoverWait.Stop();
        _hoverWait.Start();
    }

    void PlayHovered()
    {
        if (_hoverOn is Grid { IsMouseOver: true } picture && IsVisible)
            PlayCard(picture);
    }

    /// <summary>A video card's clip plays, muted, over its picture (the render harness calls it without a mouse).</summary>
    internal void PlayCard(Grid picture)
    {
        if (picture is not { DataContext: ClipItem { IsPicture: false, IsRenaming: false } item } // its box open: the rename needs the file
            || picture.Children.OfType<Border>().FirstOrDefault(b => b.Name == "HoverPicture") is not { } shown
            || !App.CloudFiles.IsLocal(item.Path)) // online only: a resting mouse must not download the clip
            return;
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(picture);
        var (width, height) = HoverSize(picture.ActualWidth * dpi.DpiScaleX, item.Thumbnail);
        _hoverPlayer ??= new Edit.PlayerSession { Silent = true };
        _hoverShown = shown;
        _hoverPlayer.Start(item.Path, 0, item.Duration > 0 ? item.Duration : 3600, width, height, bitmap =>
        {
            if (_hoverShown != shown)
                return;
            shown.Background = new System.Windows.Media.ImageBrush(bitmap) { Stretch = System.Windows.Media.Stretch.UniformToFill };
            shown.Visibility = System.Windows.Visibility.Visible;
        }, _ => { }, failure =>
        {
            if (_hoverShown != shown)
                return;
            if (failure == null && picture.IsMouseOver) // its end: again from the start (its last picture stays meanwhile), after this tick
                Dispatcher.BeginInvoke(() =>
                {
                    if (_hoverShown == shown)
                        PlayCard(picture);
                });
            else
                StopHover();
        });
    }

    /// <summary>
    /// The size a card's clip plays at: the picture's width in pixels, the clip's shape from its card picture (16:9 without
    /// one); small, so it decodes lightly.
    /// </summary>
    internal static (int Width, int Height) HoverSize(double pixelWidth, System.Windows.Media.Imaging.BitmapSource? thumbnail)
    {
        double aspect = thumbnail is { PixelWidth: > 0, PixelHeight: > 0 } t ? t.PixelWidth / (double)t.PixelHeight : 16 / 9.0;
        int w = Math.Clamp((int)Math.Round(pixelWidth) & ~1, 2, 1280);
        return (w, Math.Max(2, (int)Math.Round(w / aspect) & ~1));
    }

    /// <summary>A card's clip is on its picture now (the render harness waits for it).</summary>
    internal bool CardPlaying => _hoverShown is { Visibility: System.Windows.Visibility.Visible };

    void HideHover()
    {
        _hoverPlayer?.Stop();
        if (_hoverShown is { } shown)
        {
            shown.Visibility = System.Windows.Visibility.Collapsed;
            shown.Background = null;
        }
        _hoverShown = null;
    }

    // ---- A card's right-click menu: every action of a card in one place, in reading order (owner, 2026-11-14).

    // A right click, the Menu key or Shift+F10 (WPF asks the same way for all three; the keys give no mouse place).
    void OnCardMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not System.Windows.FrameworkElement { DataContext: ClipItem clip } card || clip.IsRenaming)
            return;
        StopHover();
        CardMenu(clip, card, fromKeyboard: e.CursorLeft < 0 && e.CursorTop < 0).IsOpen = true;
        e.Handled = true;
    }

    /// <summary>This press only closes an open card menu: the card under it does not open (as in the player).</summary>
    bool _menuDismissing;

    protected override void OnPreviewMouseDown(System.Windows.Input.MouseButtonEventArgs e)
    {
        base.OnPreviewMouseDown(e);
        e.Handled |= _menuDismissing;
    }

    /// <summary>The menu of <paramref name="clip"/>, at the mouse over <paramref name="target"/> (the render harness draws it).</summary>
    internal ContextMenu CardMenu(ClipItem clip, System.Windows.FrameworkElement target, bool fromKeyboard = false)
    {
        var vm = (ClipsViewModel)DataContext;
        var menu = new ContextMenu
        {
            PlacementTarget = target, FlowDirection = FlowDirection,
            Placement = fromKeyboard ? System.Windows.Controls.Primitives.PlacementMode.Bottom : System.Windows.Controls.Primitives.PlacementMode.MousePoint,
        };
        menu.AddHandler(System.Windows.Input.Mouse.PreviewMouseDownOutsideCapturedElementEvent, (System.Windows.Input.MouseButtonEventHandler)((_, _) =>
        {
            _menuDismissing = true;
            Dispatcher.BeginInvoke(() => _menuDismissing = false, System.Windows.Threading.DispatcherPriority.Input); // this very press only
        }), true);
        void Add(string key, System.Windows.Input.ICommand? command, System.Action? act = null, bool? check = null)
        {
            var item = new MenuItem { Header = App.Text.Get(key) };
            if (check is { } on)
                (item.IsCheckable, item.IsChecked) = (true, on);
            if (command != null)
                (item.Command, item.CommandParameter) = (command, clip);
            else if (act != null)
                item.Click += (_, _) => act();
            menu.Items.Add(item);
        }
        Add(clip.IsPicture ? "clips.open" : "clips.play", vm.PlayCommand);
        Add("clips.share", vm.ShareCommand);
        Add("viewer.edit", vm.EditCommand);
        menu.Items.Add(new Separator());
        Add("clips.rename", null, () => clip.IsRenaming = true);
        Add("clips.keep", vm.KeepCommand, check: clip.IsKept);
        if (clip.Camera != null)
            Add("clips.openCamera", vm.OpenCameraCommand);
        Add("clips.show", vm.ShowCommand);
        menu.Items.Add(new Separator());
        Add("clips.recycle", vm.DeleteCommand);
        return menu;
    }

    void StopHover()
    {
        if (_hoverOn == null && _hoverShown == null)
            return; // nothing waits or plays (it is asked at every frame of a scroll)
        _hoverWait.Stop();
        _hoverOn = null;
        HideHover();
    }
}

public partial class CapturePage : UserControl { public CapturePage() => InitializeComponent(); }

/// <summary>Game looks: the screen colours card and the game filters card.</summary>
public partial class LooksPage : UserControl
{
    public LooksPage() => InitializeComponent();

    /// <summary>"Add a game": the open apps that may be games, read as it opens (the Audio page's menu, one group).</summary>
    void OnAddColourGame(object sender, System.Windows.RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm)
            return;
        var menu = AudioPage.OptionsMenu((Button)sender, "capture.coloursNone", (null, vm.AddColourGames, vm.AddColourGameCommand));
        // Each open game with its Steam picture, as the filters' menu shows its games (found after it opens: it never waits)
        foreach (var item in menu.Items.OfType<MenuItem>())
            if (item.CommandParameter is App.NameValue app)
                item.Icon = MenuPicture(GameColourRow.PictureOf(app.Value, found => item.Icon = MenuPicture(found)));
        menu.IsOpen = true;
    }

    /// <summary>A game's picture in a menu row (none: no icon).</summary>
    static System.Windows.Controls.Image? MenuPicture(System.Windows.Media.ImageSource? picture) => picture == null ? null
        : new System.Windows.Controls.Image { Width = 46, Height = 22, Stretch = System.Windows.Media.Stretch.UniformToFill, Source = picture };

    /// <summary>
    /// The filters' "Add a game": the installed games with their pictures (known online games shown, not choosable; one
    /// with an anti-cheat marked offline only), then "Another game…" to pick a program by hand.
    /// </summary>
    async void OnAddFilterGame(object sender, System.Windows.RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm)
            return;
        // The library read off the window's thread (every game's folder looked through: seconds on a big one on a slow
        // disk), the button resting meanwhile so a second press opens no second menu
        var button = (Button)sender;
        button.IsEnabled = false;
        IReadOnlyList<Engine.Filters.InstalledGame> games;
        try
        {
            games = await Task.Run(vm.AddFilterGames);
        }
        finally
        {
            button.IsEnabled = true;
        }
        var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var game in games)
        {
            // By name alone first: a big library's menu opens at once.
            bool online = Engine.Filters.FilterGuard.IsOnline(game.Exe, game.Folder);
            var item = new MenuItem
            {
                Header = online ? $"{game.Name} · {App.Text.Get("filters.notAllowed")}" : game.Name,
                IsEnabled = !online,
                // Read small and let go; a picture that does not read (half downloaded) leaves its game without one.
                Icon = MenuPicture(FilterGameRow.SmallPicture(game.Picture)),
            };
            item.Click += (_, _) => vm.AddFilterGame(game.Exe, game.Name, game.Picture);
            menu.Items.Add(item);
            // Its folders looked at in the background (the menu never waits): an anti-cheat says so beside its name
            if (!online)
                _ = Task.Run(() =>
                {
                    if (Engine.Filters.FilterGuard.Check(game.Exe, game.Folder) == Engine.Filters.GameGuard.AntiCheat)
                        item.Dispatcher.BeginInvoke(() => item.Header = $"{game.Name} · {App.Text.Get("filters.antiCheatOnly")}");
                });
        }
        if (menu.Items.Count > 0)
            menu.Items.Add(new Separator());
        var other = new MenuItem { Header = App.Text.Get("filters.browse") };
        other.Click += (_, _) =>
        {
            var pick = new Microsoft.Win32.OpenFileDialog { Filter = App.Text.Get("filters.programs") + " (*.exe)|*.exe" };
            if (pick.ShowDialog(System.Windows.Window.GetWindow(this)) == true)
            {
                var info = System.Diagnostics.FileVersionInfo.GetVersionInfo(pick.FileName);
                string name = string.IsNullOrWhiteSpace(info.ProductName) ? System.IO.Path.GetFileNameWithoutExtension(pick.FileName) : info.ProductName!;
                vm.AddFilterGame(pick.FileName, name, null);
            }
        };
        menu.Items.Add(other);
        menu.IsOpen = true;
    }
}

public partial class QualityPage : UserControl { public QualityPage() => InitializeComponent(); }

public partial class AudioPage : UserControl
{
    public AudioPage() => InitializeComponent();

    void OnAddSource(object sender, System.Windows.RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm)
            AddSourceMenu(vm, (Button)sender).IsOpen = true;
    }

    /// <summary>"+ Add source": the built-in rows that were removed, the apps open now, input devices, then playback devices (each list only when it has any).</summary>
    internal static ContextMenu AddSourceMenu(SettingsViewModel vm, System.Windows.FrameworkElement under) =>
        OptionsMenu(under, "audio.addNone",
            (null, vm.AddBuiltIns, vm.AddBuiltInCommand),
            ("audio.addApps", vm.AddAudioApps, vm.AddAudioAppCommand),
            ("audio.addDevices", vm.AddAudioDevices, vm.AddAudioDeviceCommand),
            ("audio.addOutputs", vm.AddAudioOutputs, vm.AddAudioOutputCommand));

    /// <summary>A menu under <paramref name="under">: each group that has options (its title first, when it has one), else the <paramref name="none"> line.</summary>
    internal static ContextMenu OptionsMenu(System.Windows.FrameworkElement under, string none,
        params (string? Title, IReadOnlyList<Option> Options, System.Windows.Input.ICommand Command)[] groups)
    {
        var menu = new ContextMenu { PlacementTarget = under, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var (title, options, command) in groups)
        {
            if (options.Count == 0)
                continue;
            if (menu.Items.Count > 0)
                menu.Items.Add(new Separator());
            if (title != null)
                menu.Items.Add(new MenuItem { Header = App.Text.Get(title), IsEnabled = false });
            foreach (var o in options)
                menu.Items.Add(new MenuItem
                {
                    Header = o.Label, Command = command, CommandParameter = o.Value,
                    Icon = o.Glyph == null ? null : new PhIcon { Kind = o.Glyph, Size = 16 },
                });
        }
        if (menu.Items.Count == 0)
            menu.Items.Add(new MenuItem { Header = App.Text.Get(none), IsEnabled = false });
        return menu;
    }
}

public partial class HotkeysPage : UserControl { public HotkeysPage() => InitializeComponent(); }

public partial class SmartSavePage : UserControl { public SmartSavePage() => InitializeComponent(); }

public partial class ConnectionsPage : UserControl { public ConnectionsPage() => InitializeComponent(); }

public partial class GeneralPage : UserControl { public GeneralPage() => InitializeComponent(); }
