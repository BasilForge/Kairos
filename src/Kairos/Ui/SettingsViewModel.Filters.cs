using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Kairos.App;
using Kairos.Engine.Filters;
using Kairos.Settings;

namespace Kairos.Ui;

/// <summary>
/// The Game looks page's Game filters card: the games that have filters, each with its warning (confirmed once), its
/// state, and its looks shown on a picture of the game to pick from, with one strength bar; the key that compares in
/// the game. The files beside each game are written from here at once (<see cref="FilterFiles"/>); the engine only puts
/// them right at its start.
/// </summary>
public sealed partial class SettingsViewModel
{
    public ObservableCollection<FilterGameRow> FilterGames { get; } = [];

    public bool HasFilterGames => _s.Filters.Games.Count > 0;

    /// <summary>The Gaming hub's line for it: none yet, the one game and whether on, or how many and how many on.</summary>
    public string FiltersStatus => _s.Filters.Games switch
    {
        [] => Text.Get("gaming.noGames"),
        [var game] => $"{FilterGameRow.NameOf(game)} · {Text.Get(game.On ? "gaming.on" : "gaming.off")}",
        var games => Text.Format("gaming.gamesOn", Text.Count("count.games", games.Count), games.Count(g => g.On)),
    };

    /// <summary>The installed games for "Add a game", read once per page visit (Steam, GOG, Epic), those listed left out.</summary>
    public IReadOnlyList<InstalledGame> AddFilterGames()
    {
        _installed ??= GameLibrary.Find();
        return [.. _installed.Where(g => _s.Filters.Games.All(f => !string.Equals(f.Exe, g.Exe, StringComparison.OrdinalIgnoreCase)))];
    }

    IReadOnlyList<InstalledGame>? _installed;

    /// <summary>Tests: the installed games "Add a game" offers.</summary>
    internal void SeedInstalledGames(IReadOnlyList<InstalledGame> games) => _installed = games;

    /// <summary>A game from the list (or picked by hand) added: its row shows the warning until confirmed. Known online games are never added.</summary>
    public void AddFilterGame(string exe, string label, string? picture)
    {
        if (FilterGuard.Check(exe) == GameGuard.Online || _s.Filters.Games.Any(g => string.Equals(g.Exe, exe, StringComparison.OrdinalIgnoreCase)))
            return;
        _openFilterGame = exe;
        ChangeFilterGames(() =>
        {
            _s.Filters.Games.Add(new FilteredGame { Exe = exe, Label = label, Picture = picture });
            _s.Filters.Leftovers.RemoveAll(e => string.Equals(e, exe, StringComparison.OrdinalIgnoreCase)); // its files are its row's again
        });
    }

    /// <summary>The game whose looks show when the rows are made: the last one added, else the first listed.</summary>
    string? _openFilterGame;

    ICommand? _removeFilterGame;

    public ICommand RemoveFilterGameCommand => _removeFilterGame ??= new RelayCommand(p =>
    {
        if (p is not FilterGameRow row)
            return;
        bool gone = row.TakeOff();
        ChangeFilterGames(() =>
        {
            _s.Filters.Games.RemoveAll(g => string.Equals(g.Exe, row.Exe, StringComparison.OrdinalIgnoreCase));
            // The game ran: its DLL is taken off at the next start. Those taken off since are dropped from the list.
            _s.Filters.Leftovers.RemoveAll(exe => !File.Exists(Path.Combine(Path.GetDirectoryName(exe) ?? "", FilterFiles.Manifest)));
            if (!gone && !_s.Filters.Leftovers.Contains(row.Exe, StringComparer.OrdinalIgnoreCase))
                _s.Filters.Leftovers.Add(row.Exe);
        });
    });

    /// <summary>The keys the compare key can be: ones games rarely use, never F9-F11 (keys OBS users often bind).</summary>
    public IReadOnlyList<Option> FilterKeys { get; } =
        [new("Scroll Lock", FilterSettings.ScrollLock), new("Pause", 0x13), new("Insert", 0x2D), new("Home", 0x24), new("End", 0x23)];

    public int FilterToggleKey
    {
        get => _s.Filters.ToggleKey;
        set
        {
            if (value == _s.Filters.ToggleKey)
                return;
            Set(() => _s.Filters.ToggleKey = value);
            foreach (var game in _s.Filters.Games.Where(g => g.On))
                FilterGameRow.Quietly(() => FilterFiles.WriteKey(game.Exe, GameFilters.KairosExe, value));
        }
    }

    void ChangeFilterGames(Action change)
    {
        Set(change);
        RebuildFilterRows();
    }

    void RebuildFilterRows()
    {
        FilterGames.Clear();
        string? open = _s.Filters.Games.Any(g => string.Equals(g.Exe, _openFilterGame, StringComparison.OrdinalIgnoreCase))
            ? _openFilterGame : _s.Filters.Games.FirstOrDefault()?.Exe;
        foreach (var game in _s.Filters.Games)
            FilterGames.Add(new FilterGameRow(game, _s, Set, RebuildColourList, () => EffectiveFolder,
                string.Equals(game.Exe, open, StringComparison.OrdinalIgnoreCase)));
    }
}

/// <summary>Where a listed game stands, as its row says it.</summary>
public enum FilterRowState { Confirm, On, Off, Restart, Taken, Protected, Vulkan, Missing, Online }

/// <summary>
/// A game in the Game filters card: its state, warning and switch, then its looks, each a tile showing a picture of the
/// game through it (the first tile the game as it draws itself), the picked one big against the picture as it was, a
/// strength bar and Smooth edges. Each change is written beside the game at once.
/// </summary>
public sealed class FilterGameRow : INotifyPropertyChanged
{
    readonly FilteredGame _game;
    readonly AppSettings _settings;
    readonly Action<Action> _change;
    readonly Action _coloursChanged;
    readonly Func<string> _clipsFolder;
    readonly DispatcherTimer _write, _redraw;
    readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    FilterRowState _state;
    bool _open;

    /// <param name="coloursChanged">The colour rows made again (a game's screen vibrance moved into its filters).</param>
    /// <param name="clipsFolder">Kairos's clips folder, where a picture of the game may be.</param>
    /// <param name="open">Its looks show at once.</param>
    internal FilterGameRow(FilteredGame game, AppSettings settings, Action<Action> change, Action coloursChanged, Func<string> clipsFolder, bool open)
    {
        _game = game;
        _settings = settings;
        _change = change;
        _coloursChanged = coloursChanged;
        _clipsFolder = clipsFolder;
        _open = open;
        Tiles = [.. Enum.GetValues<LookGroup>().SelectMany(LookGroups.In).Select(l => new FilterTile(this, l))];
        Groups = [.. Enum.GetValues<LookGroup>().Select(g => new GroupTab(this, g))];
        _shown = [.. Enum.GetValues<LookGroup>().Select(g => (IReadOnlyList<FilterTile>)[.. Tiles.Where(t => LookGroups.Of(t.Look) == g)])];
        _group = LookGroups.Of(Picked);
        // The strength bar dragged writes the look at most 20 times a second (the game reads it ten times a second) and
        // draws the tiles again once it rests
        _write = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        _write.Tick += (_, _) =>
        {
            _write.Stop();
            if (_game.On)
                Quietly(() => FilterFiles.WriteLook(_game.Exe, _game.Values(), GameFilters.Assets));
        };
        _redraw = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _redraw.Tick += (_, _) =>
        {
            _redraw.Stop();
            Draw();
        };
        if (ForRender?.Invoke(game) is var (state, guard))
            (_state, Guard) = (state, guard);
        else
        {
            Guard = File.Exists(game.Exe) ? FilterGuard.Check(game.Exe) : GameGuard.Free;
            _state = Look();
        }
        if (ShowsGallery)
            FindPicture();
    }

    /// <summary>Renders: each made-up game's state and guard (their programs are not on the PC).</summary>
    internal static Func<FilteredGame, (FilterRowState State, GameGuard Guard)?>? ForRender;

    /// <summary>Renders and tests: the picture the looks show on (drawn at once) instead of one found on the PC.</summary>
    internal static (byte[] Pixels, int Width, int Height, PictureFrom From)? ForRenderPicture;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Exe => _game.Exe;
    public string Name => NameOf(_game);

    internal static string NameOf(FilteredGame game) => Text.Ltr(game.Label.Length > 0 ? game.Label : Path.GetFileNameWithoutExtension(game.Exe));
    public string? Picture => _game.Picture != null && File.Exists(_game.Picture) ? _game.Picture : null;
    public GameGuard Guard { get; }
    public bool AntiCheat => Guard == GameGuard.AntiCheat;

    /// <summary>The warning confirmed once: stronger (and red) for a game with an anti-cheat in its folder.</summary>
    public string ConfirmText => Text.Get(AntiCheat ? "filters.confirmAntiCheat" : "filters.confirm");

    ImageSource? _picture;

    /// <summary>The game's picture, read once and small (the file is not held: Steam may replace it).</summary>
    public ImageSource? PictureImage => _picture ??= SmallPicture(Picture);

    /// <summary>A game's picture for a 92×43 box, read once (the file is not held: Steam may replace it); null when it does not read.</summary>
    internal static ImageSource? SmallPicture(string? path)
    {
        if (path == null)
            return null;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 184;
            image.UriSource = new Uri(path);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is IOException or NotSupportedException or UriFormatException or InvalidOperationException)
        {
            return null;
        }
    }

    public FilterRowState State
    {
        get => _state;
        private set
        {
            _state = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        }
    }

    public bool Confirming => State == FilterRowState.Confirm;
    public bool Taken => State == FilterRowState.Taken;
    public bool CanSwitch => State is FilterRowState.On or FilterRowState.Off or FilterRowState.Restart;

    /// <summary>The looks show once the warning is confirmed and the filters can go in (on or off), while the row is open.</summary>
    public bool ShowsGallery => _open && CanSwitch;

    /// <summary>The caret beside the switch: the looks shown or folded away.</summary>
    public bool IsOpen
    {
        get => _open;
        set
        {
            if (value == _open)
                return;
            _open = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
            if (ShowsGallery)
                FindPicture();
        }
    }

    ICommand? _toggle;

    public ICommand ToggleOpenCommand => _toggle ??= new RelayCommand(_ => IsOpen = !IsOpen);

    /// <summary>The state's line under the name ("" when on and nothing to say).</summary>
    public string Note => State switch
    {
        FilterRowState.Restart => Text.Get("filters.restart"),
        FilterRowState.Taken => Text.Get("filters.taken"),
        FilterRowState.Protected => Text.Get("filters.protected"),
        FilterRowState.Vulkan => Text.Get("filters.vulkan"),
        FilterRowState.Missing => Text.Get("filters.missing"),
        FilterRowState.Online => Text.Get("filters.online"),
        _ => "",
    };

    public bool HasNote => Note.Length > 0;

    /// <summary>The switch: off takes the files away (a running game's DLL waits for the next start), on puts them back.</summary>
    public bool IsOn
    {
        get => _game.On;
        set
        {
            if (value == _game.On || !CanSwitch)
                return;
            if (value)
                TurnOn();
            else
            {
                _change(() => _game.On = false);
                Quietly(() => FilterFiles.Remove(_game.Exe));
                State = FilterRowState.Off;
                Chosen();
            }
        }
    }

    ICommand? _confirm, _takeOver;

    /// <summary>"Turn on" under the warning: the game's screen vibrance moves into its filters, then the files go in and the looks show.</summary>
    public ICommand ConfirmCommand => _confirm ??= new RelayCommand(_ =>
    {
        string name = Path.GetFileNameWithoutExtension(_game.Exe);
        var colour = _settings.Colours.Games.FirstOrDefault(c => string.Equals(c.Exe, name, StringComparison.OrdinalIgnoreCase));
        _change(() =>
        {
            _game.Confirmed = true;
            if (colour != null)
            {
                _game.Look = FilterLook.Vivid;
                _game.Strength = Math.Max(_game.Strength, FilterValues.StrengthFromScreen(colour.Level));
                _settings.Colours.Games.Remove(colour);
            }
        });
        if (colour != null)
            _coloursChanged();
        TurnOn();
        IsOpen = true;
        if (ShowsGallery)
            FindPicture();
    });

    /// <summary>"Let Kairos manage it": the other ReShade or mod goes aside (and comes back when the filters go).</summary>
    public ICommand TakeOverCommand => _takeOver ??= new RelayCommand(_ =>
    {
        _change(() => _game.TakeOver = true);
        TurnOn();
        if (ShowsGallery)
            FindPicture();
    });

    void TurnOn()
    {
        bool running = GameFilters.Running(_game.Exe);
        bool put = false;
        Quietly(() => put = GameFilters.Put(_game, _settings.Filters.ToggleKey));
        if (put)
        {
            _change(() =>
            {
                _game.On = true;
                _game.FirstOn ??= DateTime.UtcNow;
            });
            State = running ? FilterRowState.Restart : FilterRowState.On;
        }
        else
            State = Look();
        Chosen();
        Draw(tiles: false);
    }

    /// <summary>The row's state from the game's folder (read when the row is made and after a failed turn on).</summary>
    FilterRowState Look()
    {
        if (!File.Exists(_game.Exe))
            return FilterRowState.Missing;
        if (Guard == GameGuard.Online)
            return FilterRowState.Online;
        if (!_game.Confirmed)
            return FilterRowState.Confirm;
        GameBinary? binary = null;
        Quietly(() => binary = GameBinary.Read(_game.Exe));
        if (binary is not { } b)
            return FilterRowState.Missing;
        if (b.Api == GraphicsApi.Vulkan)
            return FilterRowState.Vulkan;
        var (state, _) = FilterFiles.Look(_game.Exe, b);
        return state switch
        {
            FolderState.On => _game.On ? FilterRowState.On : FilterRowState.Off,
            FolderState.Taken when !_game.TakeOver => FilterRowState.Taken,
            FolderState.Protected => FilterRowState.Protected,
            _ => _game.On ? FilterRowState.On : FilterRowState.Off,
        };
    }

    /// <summary>The row removed: the game's folder back as it was; false while the game runs (its DLL waits, its look is off).</summary>
    internal bool TakeOff()
    {
        bool gone = false;
        Quietly(() => gone = FilterFiles.Remove(_game.Exe));
        return gone;
    }

    /// <summary>The tiles: the game as it draws itself, then each look, tab by tab.</summary>
    public IReadOnlyList<FilterTile> Tiles { get; }

    /// <summary>The tabs over the looks: Kairos, Realism, Cinematic, Atmosphere.</summary>
    public IReadOnlyList<GroupTab> Groups { get; }

    LookGroup _group;

    /// <summary>The tab open: at first the one holding the picked look (Kairos while the filters are off).</summary>
    public LookGroup Group
    {
        get => _group;
        set
        {
            if (value == _group)
                return;
            _group = value;
            foreach (var tab in Groups)
                tab.Changed();
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Group)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShownTiles)));
        }
    }

    readonly IReadOnlyList<FilterTile>[] _shown;

    /// <summary>The open tab's tiles, in its order (the same list each time, so the list keeps its rows and the keyboard's place).</summary>
    public IReadOnlyList<FilterTile> ShownTiles => _shown[(int)_group];

    /// <summary>The look picked: none while the filters are off.</summary>
    internal FilterLook? Picked => _game.On ? _game.Look : null;

    /// <summary>A tile picked: the game as it draws (the filters off), or a look (turned on with it when off).</summary>
    internal void Pick(FilterLook? look)
    {
        if (look == Picked || !CanSwitch)
        {
            Chosen();
            return;
        }
        if (look is not { } l)
        {
            IsOn = false;
            return;
        }
        _change(() => _game.Look = l);
        if (!_game.On)
        {
            TurnOn();
            return;
        }
        Quietly(() => FilterFiles.WriteLook(_game.Exe, _game.Values(), GameFilters.Assets));
        Chosen();
        Draw(tiles: false);
    }

    /// <summary>The strength bar, 0..100 (the middle: each look as made).</summary>
    public double Strength
    {
        get => _game.Strength;
        set
        {
            int strength = Math.Clamp((int)Math.Round(value), 0, 100);
            if (strength == _game.Strength)
                return;
            _change(() => _game.Strength = strength);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Strength)));
            _write.Stop();
            _write.Start();
            _redraw.Stop();
            _redraw.Start();
        }
    }

    public bool Edges
    {
        get => _game.Edges;
        set
        {
            if (value == _game.Edges)
                return;
            _change(() => _game.Edges = value);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Edges)));
            if (_game.On)
                Quietly(() => FilterFiles.WriteLook(_game.Exe, _game.Values(), GameFilters.Assets));
        }
    }

    // The picture of the game as found (before), a quarter as wide for the tiles, through the picked look drawn whole
    // (after), and where it came from
    byte[]? _pixels;
    (byte[]? Pixels, int Width, int Height) _small;
    int _width, _height, _drawnBig, _drawnTiles;
    bool _finding;
    PictureFrom _from = PictureFrom.None;
    ImageSource? _before, _after;
    (FilterLook Look, ImageSource Image)? _big;
    readonly Dictionary<FilterLook, ImageSource> _looks = [];

    public ImageSource? Before => _before;
    public ImageSource? After => _after;
    public bool HasPicture => _before != null;

    /// <summary>Where the picture is from, and how to see the looks on the game itself when it is not.</summary>
    public string PictureNote => Text.Get(_from switch
    {
        PictureFrom.Clip => "filters.fromClip",
        PictureFrom.Store => "filters.fromStore",
        PictureFrom.Steam => "filters.fromSteam",
        PictureFrom.Art => "filters.fromArt",
        _ => "filters.fromNone",
    });

    /// <summary>
    /// Looks for a picture of the game once (off the UI thread): a clip's frame through the shell's thumbnail, or a
    /// picture read small; none, the made-up scene. Then the tiles are drawn.
    /// </summary>
    void FindPicture()
    {
        if (_finding)
            return;
        _finding = true;
        if (ForRenderPicture is var (pixels, width, height, from))
        {
            Took(pixels, width, height, from);
            return;
        }
        string? steam = Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
        string clips = _clipsFolder();
        var game = (_game.Exe, _game.Label, _game.FirstOn, _game.Picture);
        Task.Run(() =>
        {
            try
            {
                var (path, found) = GamePicture.Find(game.Exe, game.Label, clips, steam, game.FirstOn, game.Picture,
                    id => SteamStore.Shot(id, Path.Combine(SettingsStore.LocalDataDir, "steam-shots")));
                if (path != null && GamePicture.IsVideo(path))
                    ShellThumbnail.Request(path, frame => Read(frame, found), Wide, Wide * 9 / 16);
                else
                    Read(path != null ? Small(path) : null, found);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                Read(null, PictureFrom.None);
            }
        });
    }

    /// <summary>The width the looks are drawn at: enough for the big picture, small enough to draw them all at once.</summary>
    const int Wide = 960;

    static BitmapSource? Small(string path)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = Wide;
            image.UriSource = new Uri(path);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is IOException or NotSupportedException or UriFormatException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>A found picture as BGRA pixels (any thread; none: the made-up scene), handed to the UI thread.</summary>
    void Read(BitmapSource? image, PictureFrom from)
    {
        byte[]? pixels = null;
        int width = 0, height = 0;
        try
        {
            if (image != null && image.PixelWidth > 1 && image.PixelHeight > 1)
            {
                BitmapSource source = image;
                if (source.PixelWidth > Wide)
                {
                    double k = (double)Wide / source.PixelWidth;
                    source = new TransformedBitmap(source, new ScaleTransform(k, k));
                }
                var bgra = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
                (width, height) = (bgra.PixelWidth, bgra.PixelHeight);
                pixels = new byte[width * height * 4];
                bgra.CopyPixels(pixels, width * 4, 0);
            }
        }
        catch (Exception e) when (e is IOException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            pixels = null;
        }
        if (pixels == null)
        {
            (width, height, from) = (Wide, Wide * 9 / 16, PictureFrom.None);
            pixels = FilterPreview.Sample(width, height);
        }
        _ui.BeginInvoke(() => Took(pixels, width, height, from));
    }

    void Took(byte[] pixels, int width, int height, PictureFrom from)
    {
        (_pixels, _width, _height, _from) = (pixels, width, height, from);
        var before = Frozen(pixels, width, height);
        _before = before;
        var small = new FormatConvertedBitmap(new TransformedBitmap(before, new ScaleTransform(0.25, 0.25)), PixelFormats.Bgra32, null, 0);
        _small = (new byte[small.PixelWidth * small.PixelHeight * 4], small.PixelWidth, small.PixelHeight);
        small.CopyPixels(_small.Pixels, small.PixelWidth * 4, 0);
        Tiles[0].Thumb = Frozen(_small.Pixels!, _small.Width, _small.Height);
        Chosen();
        Draw();
    }

    /// <summary>
    /// The looks on the picture at the bar's strength (off the UI thread; a newer draw wins): the picked one whole first,
    /// so the big picture follows the bar at once, then every tile a quarter as wide (a sixteenth of the work).
    /// <paramref name="tiles"/> false: the big picture only (a new pick; the tiles stay as drawn).
    /// </summary>
    void Draw(bool tiles = true)
    {
        if (_pixels is not { } pixels || _small.Pixels is not { } small)
            return;
        int width = _width, height = _height, smallWidth = _small.Width, smallHeight = _small.Height, strength = _game.Strength;
        int big = ++_drawnBig, draw = tiles ? ++_drawnTiles : 0;
        FilterLook? picked = Picked;
        void Work(Action<Action> show)
        {
            if (picked is { } look)
            {
                var whole = FilterPreview.Apply(pixels, width, height, FilterValues.Of(look, strength));
                show(() =>
                {
                    if (big != _drawnBig)
                        return; // a newer draw started
                    _big = (look, Frozen(whole, width, height));
                    Chosen();
                });
            }
            if (!tiles || draw != _drawnTiles)
                return;
            var looks = Enum.GetValues<FilterLook>().ToDictionary(l => l, l => FilterPreview.Apply(small, smallWidth, smallHeight, FilterValues.Of(l, strength)));
            show(() =>
            {
                if (draw != _drawnTiles)
                    return;
                foreach (var tile in Tiles)
                    if (tile.Look is { } l)
                        tile.Thumb = _looks[l] = Frozen(looks[l], smallWidth, smallHeight);
                Chosen();
            });
        }
        if (ForRenderPicture != null)
            Work(step => step());
        else
            Task.Run(() => Work(step => _ui.BeginInvoke(step)));
    }

    /// <summary>The tiles and the big picture follow the look picked (its tile's small picture until it is drawn whole).</summary>
    void Chosen()
    {
        _after = Picked is not { } look ? _before
            : _big is { } big && big.Look == look ? big.Image
            : _looks.GetValueOrDefault(look) ?? _before;
        foreach (var tile in Tiles)
            tile.Changed();
        foreach (var tab in Groups)
            tab.Changed();
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    static BitmapSource Frozen(byte[] pixels, int width, int height)
    {
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        image.Freeze();
        return image;
    }

    /// <summary>A file step that may meet a held or locked file: the state read again later says what came of it.</summary>
    internal static void Quietly(Action step)
    {
        try
        {
            step();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Engine.ObsLog.Warn($"filters: {e.Message}");
        }
    }
}

/// <summary>One tile of a game's looks: its name and the game's picture through it (the first: the game as it draws itself).</summary>
public sealed class FilterTile : INotifyPropertyChanged
{
    readonly FilterGameRow _row;
    ImageSource? _thumb;

    internal FilterTile(FilterGameRow row, FilterLook? look)
    {
        _row = row;
        Look = look;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public FilterLook? Look { get; }

    public string Label => Text.Get(Look switch
    {
        null => "filters.original",
        FilterLook.Sharp => "editor.look.sharp",
        FilterLook.Cinematic => "editor.look.cinematic",
        FilterLook.Warm => "editor.look.warm",
        FilterLook.Cool => "editor.look.cool",
        FilterLook.Bright => "filters.bright",
        FilterLook.Retro => "editor.look.retro",
        FilterLook.Vivid => "editor.look.vivid",
        { } look => "filters.look." + char.ToLowerInvariant(look.ToString()[0]) + look.ToString()[1..],
    });

    public ImageSource? Thumb
    {
        get => _thumb;
        internal set
        {
            _thumb = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumb)));
        }
    }

    public bool IsChecked
    {
        get => _row.Picked == Look;
        set
        {
            if (value)
                _row.Pick(Look);
            else
                Changed(); // unchecked by a click on another tile: back to what the row says
        }
    }

    internal void Changed() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChecked)));
}

/// <summary>One tab over a game's looks: its name, open or not, and a dot when it holds the picked look.</summary>
public sealed class GroupTab : INotifyPropertyChanged
{
    readonly FilterGameRow _row;

    internal GroupTab(FilterGameRow row, LookGroup group)
    {
        _row = row;
        Group = group;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public LookGroup Group { get; }

    /// <summary>The Kairos tab is "Kairos" in every language.</summary>
    public string Name => Group == LookGroup.Kairos ? "Kairos" : Text.Get("filters.group." + Group.ToString().ToLowerInvariant());

    public bool IsOpen
    {
        get => _row.Group == Group;
        set
        {
            if (value)
                _row.Group = Group;
            else
                Changed(); // another tab opened: back to what the row says
        }
    }

    public bool HasPicked => LookGroups.Of(_row.Picked) == Group;

    internal void Changed() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
}
