using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Kairos.App;
using Kairos.Engine.Filters;
using Kairos.Engine.Trophies;
using Microsoft.Win32;

namespace Kairos.Ui;

/// <summary>
/// The Gaming page's Steam achievements card: a game picked from those the signed-in account played, its achievements
/// as Steam has them (through <see cref="AchievementSession"/>), each switched on or off at once, all of them after an
/// inline confirmation, filtered and searched. No game is picked when the page opens, and leaving it lets the game go,
/// so Steam shows the user playing it only while its list is open.
/// </summary>
public sealed class AchievementsCard : INotifyPropertyChanged
{
    readonly AchievementSession _session;
    readonly Action<Action> _post;
    readonly Action<string> _send;
    readonly Func<IReadOnlyList<AchievementGame>> _findGames;
    readonly Func<uint, bool> _running;
    readonly Func<bool> _steamUp;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(5) };
    readonly List<AchievementGameItem> _games = [];
    readonly List<AchievementRow> _all = [];
    bool _gamesAsked;

    /// <param name="post">Runs an action on the window's thread.</param>
    /// <param name="send">A command to the engine (it shows no trophy for a change made here).</param>
    /// <param name="start">Tests: the helper processes.</param>
    /// <param name="games">Tests: the games to list.</param>
    /// <param name="running">Tests: a game is running.</param>
    /// <param name="steamUp">Tests: Steam runs with someone signed in.</param>
    public AchievementsCard(Action<Action> post, Action<string> send, Func<uint, Action<string?>, IHelperProcess>? start = null, Func<DateTime>? now = null,
        Func<IReadOnlyList<AchievementGame>>? games = null, Func<uint, bool>? running = null, Func<bool>? steamUp = null)
    {
        _post = post;
        _send = send;
        _session = new AchievementSession(post, start, now);
        _session.Received += OnLine;
        _findGames = games ?? (() => GameLibrary.SteamFolder() is { } steam ? AchievementGames.Find(steam, AchievementGames.SignedInAccount(steam)) : []);
        _running = running ?? GameRuns;
        _steamUp = steamUp ?? SteamUp;
        _timer.Tick += (_, _) => Tick();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    void Raise(params string[] names)
    {
        foreach (string name in names)
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    // ------------------------------------------------------------------ the game

    /// <summary>The games found, the search applied.</summary>
    public ObservableCollection<AchievementGameItem> Games { get; } = [];

    public bool GamesLoading { get; private set; }
    public bool NoGames => _gamesAsked && !GamesLoading && _games.Count == 0;

    public string GameSearch
    {
        get;
        set
        {
            field = value ?? "";
            Raise(nameof(GameSearch));
            ShowGames();
        }
    } = "";

    public bool PickerOpen
    {
        get;
        set
        {
            field = value;
            Raise(nameof(PickerOpen));
        }
    }

    public AchievementGameItem? Game { get; private set; }
    public bool HasGame => Game != null;

    public ICommand PickCommand => field ??= new RelayCommand(p =>
    {
        if (p is AchievementGameItem game)
            Pick(game);
    });

    void ShowGames()
    {
        Games.Clear();
        foreach (var game in _games.Where(g => GameSearch.Length == 0 || g.Game.Name.Contains(GameSearch, StringComparison.CurrentCultureIgnoreCase)))
            Games.Add(game);
    }

    /// <summary>The Gaming page shows: the games are read the first time (off this thread), the timer runs.</summary>
    public void Show()
    {
        _timer.Start();
        if (_gamesAsked)
            return;
        _gamesAsked = true;
        GamesLoading = true;
        Raise(nameof(GamesLoading), nameof(NoGames));
        Task.Run(() =>
        {
            IReadOnlyList<AchievementGame> found;
            try
            {
                found = _findGames();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                found = [];
            }
            _post(() => UseGames(found));
        });
    }

    void UseGames(IReadOnlyList<AchievementGame> found)
    {
        _games.Clear();
        _games.AddRange(found.Select(g => new AchievementGameItem(g)));
        GamesLoading = false;
        ShowGames();
        Raise(nameof(GamesLoading), nameof(NoGames));
    }

    /// <summary>The page left or the window closing: the game let go, none picked when it comes back.</summary>
    public void Leave()
    {
        _timer.Stop();
        _session.Stop();
        Game = null;
        _all.Clear();
        Rows.Clear();
        (Loading, SteamClosed, GameRunning, ConfirmingAll, Note) = (false, false, false, false, null);
        Raise(nameof(Game), nameof(HasGame), nameof(Loading), nameof(SteamClosed), nameof(GameRunning), nameof(ConfirmingAll), nameof(Note), nameof(HasNote));
        RaiseCounts();
    }

    void Pick(AchievementGameItem game)
    {
        PickerOpen = false;
        if (Game?.Game.AppId == game.Game.AppId && _session.App != 0)
            return;
        Game = game;
        _all.Clear();
        Rows.Clear();
        (Loading, SteamClosed, ConfirmingAll, Note) = (true, false, false, null);
        GameRunning = _running(game.Game.AppId);
        _session.Open(game.Game.AppId);
        Raise(nameof(Game), nameof(HasGame), nameof(Loading), nameof(SteamClosed), nameof(GameRunning), nameof(ConfirmingAll), nameof(Note), nameof(HasNote));
        RaiseCounts();
    }

    /// <summary>Every 5 s while the page shows: the helper let go after a minute, the game's state, Steam back.</summary>
    internal void Tick()
    {
        _session.Tick();
        if (Game == null)
            return;
        // Steam's library files and every process, off the window's thread: a sleeping drive never freezes it
        uint app = Game.Game.AppId;
        Task.Run(() =>
        {
            try
            {
                bool running = _running(app);
                _post(() =>
                {
                    if (Game?.Game.AppId != app || running == GameRunning)
                        return;
                    GameRunning = running;
                    Raise(nameof(GameRunning));
                });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A manifest Steam writes at that moment: the next look reads it
            }
        });
        if (SteamClosed && _steamUp())
        {
            (SteamClosed, Loading) = (false, true);
            _session.Open(Game.Game.AppId);
            Raise(nameof(SteamClosed), nameof(Loading));
        }
    }

    // ------------------------------------------------------------------ its achievements

    /// <summary>The rows the filter and the search let through, in Steam's order.</summary>
    public ObservableCollection<AchievementRow> Rows { get; } = [];

    public bool Loading { get; private set; }
    public bool SteamClosed { get; private set; }
    public bool GameRunning { get; private set; }
    /// <summary>A line under the list: no achievements to change, or what Steam would not do.</summary>
    public string? Note { get; private set; }
    public bool HasNote => Note != null;

    /// <summary>0 all, 1 unlocked, 2 locked.</summary>
    public int Filter
    {
        get;
        set
        {
            field = value;
            Raise(nameof(Filter), nameof(ShowAll), nameof(ShowUnlocked), nameof(ShowLocked));
            ShowRows();
        }
    }

    public bool ShowAll { get => Filter == 0; set { if (value) Filter = 0; } }
    public bool ShowUnlocked { get => Filter == 1; set { if (value) Filter = 1; } }
    public bool ShowLocked { get => Filter == 2; set { if (value) Filter = 2; } }

    public string Search
    {
        get;
        set
        {
            field = value ?? "";
            Raise(nameof(Search));
            ShowRows();
        }
    } = "";

    int Unlocked => _all.Count(r => r.IsOn);
    public string Progress => Text.Format("achievements.progress", Unlocked, _all.Count, _all.Count == 0 ? 0 : (int)Math.Round(100.0 * Unlocked / _all.Count));
    public double Share => _all.Count == 0 ? 0 : (double)Unlocked / _all.Count;
    /// <summary>Under the picked game's name: how many of its achievements are unlocked.</summary>
    public string GameSub => _all.Count == 0 ? Game?.CountText ?? "" : Text.Format("achievements.of", Unlocked, Text.Count("count.achievements", _all.Count));
    public bool HasRows => _all.Count > 0;

    void RaiseCounts() => Raise(nameof(Progress), nameof(Share), nameof(GameSub), nameof(HasRows), nameof(CanUnlockAll), nameof(CanLockAll));

    /// <summary>The list changed in place, never emptied and filled again (a plain list: every row's visuals made anew, focus lost).</summary>
    internal void ShowRows()
    {
        var want = _all.Where(r => (Filter == 0 || r.IsOn == (Filter == 1)) && r.Matches(Search)).ToList();
        var keep = want.ToHashSet();
        for (int i = Rows.Count - 1; i >= 0; i--)
            if (!keep.Contains(Rows[i]))
                Rows.RemoveAt(i);
        // What is left is in _all's order, as want is: each missing one goes in at its place
        for (int i = 0; i < want.Count; i++)
            if (i >= Rows.Count || Rows[i] != want[i])
                Rows.Insert(i, want[i]);
    }

    void OnLine(AchievementLine line)
    {
        if (line.Api != null)
        {
            var row = _all.FirstOrDefault(r => r.Api == line.Api);
            if (row == null)
            {
                row = new AchievementRow(line, this);
                _all.Add(row);
                if (!Loading)
                    ShowRows();
            }
            else
                row.Update(line);
            if (!Loading)
                RaiseCounts();
            return;
        }
        if (line.Ready != null)
        {
            Loading = false;
            Note = _all.Count(r => r.CanSwitch) == 0 ? Text.Get("achievements.none") : Note;
            ShowRows();
            Raise(nameof(Loading), nameof(Note), nameof(HasNote));
            RaiseCounts();
            return;
        }
        if (line.Done is int done)
        {
            foreach (var row in _all.Where(r => r.Pending == done))
                row.Answered();
            if (line.Error != null)
                Say(Text.Get("achievements.refused"));
            Settle();
            return;
        }
        if (line.Error == null)
            return;
        // What went wrong: Steam closed (a line with a button), the helper gone (the changes waiting go back), anything else said
        var waiting = _all.Where(r => r.Pending != null).ToList();
        foreach (var row in waiting)
            row.Answered();
        if (waiting.Count > 0)
            Say(Text.Get("achievements.refused"));
        if (line.Error is SteamStats.NotRunning or SteamStats.NoUser)
        {
            (SteamClosed, Loading) = (true, false);
            Raise(nameof(SteamClosed), nameof(Loading));
        }
        else if (line.Error != AchievementSession.Ended)
        {
            Loading = false;
            Raise(nameof(Loading));
            Say(Text.Get("achievements.noConnect"));
        }
        else if (Loading)
        {
            Loading = false;
            Raise(nameof(Loading));
            if (!SteamClosed && Note == null)
                Say(Text.Get("achievements.noConnect"));
        }
        Settle();
    }

    void Say(string note)
    {
        Note = note;
        Raise(nameof(Note), nameof(HasNote));
    }

    /// <summary>After an answer: the rows in their new places (a row switched off under Unlocked leaves it), the counts.</summary>
    void Settle()
    {
        ShowRows();
        RaiseCounts();
    }

    /// <summary>A row's switch: sent at once (the engine told first: no trophy for it).</summary>
    internal int Change(bool on, string? api)
    {
        var game = Game ?? throw new InvalidOperationException("no game is picked");
        _send($"trophy-quiet {game.Game.AppId}");
        if (Note == Text.Get("achievements.refused"))
        {
            Note = null; // an old refusal goes with the next change
            Raise(nameof(Note), nameof(HasNote));
        }
        return _session.Send(on, api);
    }

    // ------------------------------------------------------------------ all at once

    public bool CanUnlockAll => !Loading && _all.Any(r => r.CanSwitch && !r.IsOn);
    public bool CanLockAll => !Loading && _all.Any(r => r.CanSwitch && r.IsOn);
    public bool ConfirmingAll { get; private set; }
    bool _confirmOn;

    /// <summary>How many "Unlock all" or "Lock all" would change, as the inline confirmation asks.</summary>
    public string ConfirmAllText => Text.Format(_confirmOn ? "achievements.confirmUnlock" : "achievements.confirmLock",
        Text.Count("count.achievements", _all.Count(r => r.CanSwitch && r.IsOn != _confirmOn)));

    /// <summary>The confirmation's button: the same words as the one that asked.</summary>
    public string ConfirmAllButton => Text.Get(_confirmOn ? "achievements.unlockAll" : "achievements.lockAll");
    public bool ConfirmingLock => ConfirmingAll && !_confirmOn;

    public ICommand OpenPickerCommand => field ??= new RelayCommand(_ => PickerOpen = true);

    public ICommand UnlockAllCommand => field ??= new RelayCommand(_ => AskAll(true));
    public ICommand LockAllCommand => field ??= new RelayCommand(_ => AskAll(false));
    public ICommand CancelAllCommand => field ??= new RelayCommand(_ =>
    {
        ConfirmingAll = false;
        Raise(nameof(ConfirmingAll));
    });

    public ICommand ConfirmAllCommand => field ??= new RelayCommand(_ =>
    {
        ConfirmingAll = false;
        Raise(nameof(ConfirmingAll));
        var changing = _all.Where(r => r.CanSwitch && r.IsOn != _confirmOn).ToList();
        if (changing.Count == 0)
            return;
        int id = Change(_confirmOn, null);
        foreach (var row in changing)
            row.Wait(_confirmOn, id);
        Settle();
    });

    void AskAll(bool on)
    {
        _confirmOn = on;
        ConfirmingAll = true;
        Raise(nameof(ConfirmingAll), nameof(ConfirmAllText), nameof(ConfirmAllButton), nameof(ConfirmingLock));
    }

    /// <summary>Opens Steam (the only time Kairos starts it): the list comes once it is up.</summary>
    public ICommand OpenSteamCommand => field ??= new RelayCommand(_ =>
    {
        try
        {
            Process.Start(new ProcessStartInfo("steam://open/main") { UseShellExecute = true })?.Dispose();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
        }
    });

    /// <summary>The game's own program runs (a process in its install folder), as the trophy watcher finds it.</summary>
    static bool GameRuns(uint app) => GameLibrary.SteamApp(app) is var (_, folder) && Directory.Exists(folder) && TrophyWatcher.ProcessIn(folder) != null;

    /// <summary>Steam runs with someone signed in (its own record of its process).</summary>
    static bool SteamUp()
    {
        if (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam\ActiveProcess", "pid", 0) is not int pid || pid == 0
            || Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam\ActiveProcess", "ActiveUser", 0) is not int user || user == 0)
            return false;
        return TrophyHelper.Alive(pid);
    }

    /// <summary>The render harness: a made-up game and its rows, as if Steam had answered.</summary>
    internal void SeedForRender(AchievementGameItem game, IEnumerable<AchievementLine> rows, bool running)
    {
        Game = game;
        _all.Clear();
        _all.AddRange(rows.Select(l => new AchievementRow(l, this)));
        (Loading, GameRunning, _gamesAsked) = (false, running, true);
        _games.Add(game);
        ShowGames();
        ShowRows();
        Raise(nameof(Game), nameof(HasGame), nameof(Loading), nameof(GameRunning));
        RaiseCounts();
    }
}

/// <summary>A game in the card's picker: its picture, name and how many achievements it has.</summary>
public sealed class AchievementGameItem(AchievementGame game, ImageSource? picture = null)
{
    public AchievementGame Game => game;
    public string Name => Text.Ltr(game.Name);
    public string CountText => Text.Count("count.achievements", game.Count);
    public ImageSource? PictureImage => picture ??= FilterGameRow.SmallPicture(game.Picture);
}

/// <summary>
/// One achievement in the card: as Steam has it, or as just switched while Steam answers. A hidden one still locked
/// shows Steam's words for hidden ones until "Show" (a description can spoil the story), and the search never finds it
/// by its real words meanwhile.
/// </summary>
public sealed class AchievementRow : INotifyPropertyChanged
{
    readonly AchievementsCard _card;
    AchievementLine _line;
    bool _revealed;
    bool? _wanted;
    ImageSource? _icon;

    internal AchievementRow(AchievementLine line, AchievementsCard card)
    {
        _line = line;
        _card = card;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Api => _line.Api!;
    /// <summary>The change sent for it that Steam has not answered yet.</summary>
    internal int? Pending { get; private set; }

    public bool IsOn
    {
        get => _wanted ?? _line.Achieved;
        set
        {
            if (!CanSwitch || value == IsOn)
                return;
            Wait(value, _card.Change(value, Api));
        }
    }

    internal void Wait(bool on, int id)
    {
        (_wanted, Pending) = (on, id);
        RaiseAll();
    }

    /// <summary>Steam answered (or the helper went): the row is what Steam says again.</summary>
    internal void Answered()
    {
        (_wanted, Pending) = (null, null);
        RaiseAll();
    }

    internal void Update(AchievementLine line)
    {
        bool newIcon = line.Icon != _line.Icon;
        _line = line;
        if (newIcon)
            _icon = null;
        RaiseAll();
    }

    void RaiseAll() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));

    public bool CanSwitch => !_line.Protected;
    public bool Protected => _line.Protected;
    public bool HiddenLocked => _line.Hidden && !IsOn && !_revealed;

    public string Name => HiddenLocked ? Text.Get("achievements.hidden") : Text.Ltr(_line.Name is { Length: > 0 } name ? name : Api);
    public string Description => HiddenLocked ? Text.Get("achievements.hiddenTip") : Text.Ltr(_line.Description ?? "");
    public bool HasDescription => Description.Length > 0;

    public ICommand ShowCommand => field ??= new RelayCommand(_ =>
    {
        _revealed = true;
        RaiseAll();
    });

    /// <summary>The search finds it by the words it shows (never a hidden one's real words).</summary>
    internal bool Matches(string search) => search.Length == 0
        || Name.Contains(search, StringComparison.CurrentCultureIgnoreCase) || Description.Contains(search, StringComparison.CurrentCultureIgnoreCase);

    // Arabic writes 68.2 as Steam does (its culture's comma reads oddly beside the Western digits the dates use)
    public string PlayersText => _line.Percent < 0 ? "" : Text.Format("achievements.players",
        _line.Percent.ToString("0.#", Text.IsRightToLeft ? System.Globalization.CultureInfo.InvariantCulture : ClipsViewModel.CardCulture()));
    /// <summary>Under 10 % of players: its share in gold, as a gold trophy.</summary>
    public bool Rare => _line.Percent >= 0 && _line.Percent < TrophyRules.Rare;

    public string StateText => !IsOn ? Text.Get("achievements.locked")
        : _line.Achieved && _line.Time > 0 ? Text.Format("achievements.unlockedOn",
            DateTimeOffset.FromUnixTimeSeconds(_line.Time).LocalDateTime.ToString(Text.Get("date.dayMonthYear"), ClipsViewModel.CardCulture()))
        : Text.Get("achievements.unlocked");

    /// <summary>Why it is as it is: protected, its stat set back when locked, or a stat that cannot be.</summary>
    public string? Tip => _line.Protected ? Text.Get("achievements.protectedTip")
        : _line.Keeps ? Text.Get("achievements.keeps")
        : _line.Linked ? Text.Get("achievements.linkedTip") : null;

    /// <summary>Steam's icon for its state (null until Steam has it).</summary>
    public ImageSource? Icon => _icon ??= Picture(_line);

    static ImageSource? Picture(AchievementLine line)
    {
        if (line.Icon == null || line.IconWidth <= 0 || line.IconHeight <= 0)
            return null;
        byte[] pixels;
        try
        {
            pixels = Convert.FromBase64String(line.Icon);
        }
        catch (FormatException)
        {
            return null;
        }
        if (pixels.Length != line.IconWidth * line.IconHeight * 4)
            return null;
        for (int i = 0; i < pixels.Length; i += 4)
            (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]); // RGBA to BGRA
        var image = BitmapSource.Create(line.IconWidth, line.IconHeight, 96, 96, PixelFormats.Bgra32, null, pixels, line.IconWidth * 4);
        image.Freeze();
        return image;
    }
}
