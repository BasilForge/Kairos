using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Kairos.Ui.Edit;

/// <summary>One thing a library pane offers: its icon (or its own small picture), its name, and what a press does.</summary>
/// <param name="Group">The chip it shows under (null: under every chip).</param>
/// <param name="Words">What the pane's search looks in (null: its name).</param>
public sealed record LibraryTile(string Icon, string Name, ICommand? Command, object? Parameter = null, ImageSource? Thumb = null, string? Group = null, string? Words = null);

/// <summary>
/// A pane of Advanced's library: its title and a line on how it is used, an optional search and chips that narrow its
/// tiles, then the tiles three across. Built in code: every pane is the same shape, only its tiles differ.
/// </summary>
public sealed class LibraryPane : DockPanel
{
    // The tiles' own end margin (8) comes off; the scroll bar goes out into the pane's margin (12), clear of the tiles.
    const double ScrollOut = 12;
    readonly UniformGrid _grid = new() { Columns = 3, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, ScrollOut - 8, 0) };
    IReadOnlyList<LibraryTile> _tiles;
    readonly TextBlock _none;
    string _search = "";
    string? _chip;

    /// <param name="top">Something of the pane's own above its tiles (a button, a note).</param>
    /// <param name="chips">The groups its tiles can be narrowed to: each one's key in <see cref="LibraryTile.Group"/> and its word.</param>
    /// <param name="all">A chip for every tile comes first; without it the first chip's tiles show first.</param>
    /// <param name="empty">What it says while it has no tiles to show.</param>
    public LibraryPane(string title, string hint, IReadOnlyList<LibraryTile> tiles, bool search = false,
        IReadOnlyList<(string Key, string Word)>? chips = null, FrameworkElement? top = null, string? empty = null, bool all = true)
    {
        _tiles = tiles;
        LastChildFill = true;
        Margin = new Thickness(14, 14, 14, 0);
        var heading = new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold };
        heading.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
        Add(heading, new Thickness(0));
        if (hint.Length > 0)
            Add(Quiet(hint), new Thickness(0, 2, 0, 0));
        if (search)
        {
            string word = App.Text.Get("picker.search");
            var box = new TextBox { Height = 34, Padding = new Thickness(32, 0, 8, 0), VerticalContentAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(box, word);
            var glass = new PhIcon { Kind = "magnifying-glass", Size = 16, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), IsHitTestVisible = false };
            glass.SetResourceReference(PhIcon.ForegroundProperty, "Idle");
            var ghost = Quiet(word);
            ghost.Margin = new Thickness(34, 0, 0, 0);
            ghost.VerticalAlignment = VerticalAlignment.Center;
            ghost.IsHitTestVisible = false;
            ghost.TextWrapping = TextWrapping.NoWrap;
            box.TextChanged += (_, _) =>
            {
                _search = box.Text.Trim();
                ghost.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                Fill();
            };
            Add(new Grid { Children = { box, glass, ghost } }, new Thickness(0, 12, 0, 0));
        }
        if (chips is { Count: > 0 })
        {
            var row = new WrapPanel();
            _chip = all ? null : chips[0].Key;
            foreach (var (key, word) in all ? chips.Prepend(("", App.Text.Get("editor.lib.all"))) : chips)
            {
                var chip = new RadioButton { Content = word, GroupName = "LibraryChips" + GetHashCode(), IsChecked = key == (_chip ?? ""), Margin = new Thickness(0, 0, 6, 6) };
                chip.SetResourceReference(StyleProperty, "LibraryChip");
                chip.Checked += (_, _) =>
                {
                    _chip = key.Length == 0 ? null : key;
                    Fill();
                };
                row.Children.Add(chip);
            }
            Add(row, new Thickness(0, 12, 0, -6));
        }
        if (top != null)
            Add(top, new Thickness(0, 12, 0, 0));
        _none = Quiet(empty ?? "");
        Add(_none, new Thickness(0, 12, 0, 0));
        Children.Add(new ScrollViewer
        {
            Content = _grid,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
            Margin = new Thickness(0, 12, -ScrollOut, 0),
        });
        Fill();
    }

    static TextBlock Quiet(string words)
    {
        var text = new TextBlock { Text = words, FontSize = 12, TextWrapping = TextWrapping.Wrap };
        text.SetResourceReference(TextBlock.ForegroundProperty, "Idle");
        return text;
    }

    void Add(FrameworkElement piece, Thickness margin)
    {
        piece.Margin = margin;
        SetDock(piece, Dock.Top);
        Children.Add(piece);
    }

    /// <summary>Other tiles in the pane (their pictures were made): what is searched for and the chip pressed stay.</summary>
    public void Update(IReadOnlyList<LibraryTile> tiles)
    {
        _tiles = tiles;
        Fill();
    }

    /// <summary>The pane's tiles as they show now (tests).</summary>
    internal IReadOnlyList<Button> Tiles => [.. _grid.Children.OfType<Button>()];

    void Fill()
    {
        _grid.Children.Clear();
        foreach (var tile in _tiles.Where(t => (_chip == null || t.Group == null || t.Group == _chip) && (t.Words ?? t.Name).Contains(_search, StringComparison.CurrentCultureIgnoreCase)))
        {
            var button = new Button
            {
                Tag = tile.Thumb == null ? tile.Icon : null,
                Content = new TextBlock { Text = tile.Name, TextTrimming = TextTrimming.CharacterEllipsis },
                Command = tile.Command,
                CommandParameter = tile.Parameter,
                ToolTip = tile.Name,
            };
            button.SetResourceReference(StyleProperty, "LibraryTile");
            if (tile.Thumb != null)
                button.Background = new ImageBrush(tile.Thumb) { Stretch = Stretch.UniformToFill };
            AutomationProperties.SetName(button, tile.Name);
            _grid.Children.Add(button);
        }
        _none.Visibility = _grid.Children.Count == 0 && _none.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}

/// <summary>
/// Advanced's library card: a rail of tabs at its start and the open tab's pane beside it. Where there is no room for the
/// pane beside the picture (<see cref="Lay"/>) it opens over the picture in <c>flyout</c>, the editor's own piece, and
/// shuts on a tile's press or a press elsewhere.
/// </summary>
public sealed class EditorLibrary : Grid
{
    readonly EditorViewModel _vm;
    readonly StackPanel _rail = new() { Margin = new Thickness(0, 8, 0, 8) };
    readonly Border _paneHost = new();
    readonly Border _flyout;
    readonly Dictionary<LibraryTab, FrameworkElement> _panes = [];
    readonly Dictionary<LibraryTab, RadioButton> _tabs = [];
    bool _flies, _open, _words = true;

    public EditorLibrary(EditorViewModel vm, Border flyout)
    {
        _vm = vm;
        _flyout = flyout;
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });
        ColumnDefinitions.Add(new ColumnDefinition());
        // The card's own corners at the rail's start (mirrored with the card in Arabic).
        var rail = new Border
        {
            Child = new ScrollViewer { Content = _rail, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Focusable = false },
            BorderThickness = new Thickness(0, 0, 1, 0),
            CornerRadius = new CornerRadius(EditorLayout.CardRadius - 1, 0, 0, EditorLayout.CardRadius - 1),
        };
        rail.SetResourceReference(Border.BackgroundProperty, "NavBg");
        rail.SizeChanged += (_, _) => Fit(rail.ActualHeight);
        rail.SetResourceReference(Border.BorderBrushProperty, "Surface");
        Children.Add(rail);
        SetColumn(_paneHost, 1);
        Children.Add(_paneHost);
        foreach (var tab in LibraryTabs.For(vm.IsPicture))
        {
            string word = App.Text.Get(LibraryTabs.WordKey(tab));
            var button = new RadioButton { Tag = LibraryTabs.Icon(tab), Content = word, GroupName = "LibraryTab", ToolTip = word };
            button.SetResourceReference(StyleProperty, "LibraryTab");
            AutomationProperties.SetName(button, word);
            // A press on the tab already open opens its pane again where it flies (it shut), or shuts it.
            button.Click += (_, _) =>
            {
                bool same = _vm.LibraryTab == tab;
                _vm.LibraryTab = tab;
                _open = !(same && _open);
                Show();
            };
            _tabs[tab] = button;
            _rail.Children.Add(button);
        }
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(EditorViewModel.LibraryTab))
                Show();
        };
        // A tile acted: the pane over the picture has done its job.
        flyout.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((_, e) =>
        {
            if (e.OriginalSource is Button)
                CloseFlyout();
        }));
        Show();
    }

    /// <summary>The rail's tabs in order (tests, the mouse walk).</summary>
    internal IReadOnlyList<RadioButton> Tabs => [.. _rail.Children.OfType<RadioButton>()];

    /// <summary>The pane of a tab (null: none set yet).</summary>
    internal FrameworkElement? Pane(LibraryTab tab) => _panes.GetValueOrDefault(tab);

    /// <summary>The pane is over the picture now.</summary>
    internal bool FlyoutOpen => _flies && _open;

    /// <summary>The pane flies out over the picture rather than standing beside the rail.</summary>
    internal bool Flies => _flies;

    /// <summary>Gives a tab its pane (a later one replaces it).</summary>
    public void SetPane(LibraryTab tab, FrameworkElement pane)
    {
        _panes[tab] = pane;
        Show();
    }

    /// <summary>Shuts the pane over the picture (a press elsewhere, Escape, a tile that acted).</summary>
    public void CloseFlyout()
    {
        if (!FlyoutOpen)
            return;
        _open = false;
        Show();
    }

    /// <summary>
    /// A tab's height on a rail this high, and whether its word fits under its icon: every tab shows without scrolling down to
    /// the shortest window, the words giving way first (tooltips name the tabs), then the tabs closing up.
    /// </summary>
    internal static (double Height, bool Words) TabFit(double railHeight, int tabs, bool words)
    {
        double each = (railHeight - 16) / Math.Max(1, tabs) - 2; // the rail's own 8 over and under its tabs, 2 between them
        words &= each >= 44;
        return (Math.Clamp(each, 28, words ? 54 : 44), words);
    }

    void Fit(double railHeight)
    {
        if (railHeight <= 0)
            return;
        var (height, words) = TabFit(railHeight, _tabs.Count, _words);
        foreach (var (tab, button) in _tabs)
        {
            button.Content = words ? App.Text.Get(LibraryTabs.WordKey(tab)) : null;
            button.Height = height;
        }
    }

    /// <summary>The rail's width, the words under its icons, and whether the pane stands beside the rail (else it flies out from it).</summary>
    public void Lay(double rail, bool words, bool paneBeside)
    {
        ColumnDefinitions[0].Width = new GridLength(rail);
        _words = words;
        Fit(ActualHeight > 0 ? ActualHeight : 9999); // not laid out yet: as its words ask, then as its height allows
        if (_flies == !paneBeside)
            return;
        _flies = !paneBeside;
        _open = false;
        Show();
    }

    void Show()
    {
        var pane = _panes.GetValueOrDefault(_vm.LibraryTab);
        // No tab looks open while its pane is shut over the picture.
        foreach (var (tab, button) in _tabs)
            button.IsChecked = tab == _vm.LibraryTab && (!_flies || _open);
        // One parent at a time: the pane leaves the place it is not shown in.
        if (_flies)
        {
            _paneHost.Child = null;
            _flyout.Child = pane;
        }
        else
        {
            _flyout.Child = null;
            _paneHost.Child = pane;
        }
        _flyout.Visibility = FlyoutOpen ? Visibility.Visible : Visibility.Collapsed;
    }
}
