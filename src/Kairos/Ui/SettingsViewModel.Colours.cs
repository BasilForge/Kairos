using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using Kairos.App;
using Kairos.Settings;

namespace Kairos.Ui;

/// <summary>The Capture page's Game colours card: the listed games, each with its level, and the same colours in clips.</summary>
public sealed partial class SettingsViewModel
{
    static readonly Lazy<bool> ColourCardHere = new(() => Displays.Adapters().Any(a =>
        a.Name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("AMD", StringComparison.OrdinalIgnoreCase)
        || a.Name.Contains("Radeon", StringComparison.OrdinalIgnoreCase)));

    /// <summary>The card shows on a PC with an NVIDIA or AMD graphics card only (Intel has no such setting); tests set their own.</summary>
    internal static Func<bool> ColourCards = () => ColourCardHere.Value;

    public bool ColoursAvailable => ColourCards();

    /// <summary>One row per listed game (made again only when the list changes, so a slider being moved stays).</summary>
    public ObservableCollection<GameColourRow> ColourGames { get; } = [];

    public bool HasColourGames => _s.Colours.Games.Count > 0;

    /// <summary>The Gaming hub's line for it: none yet, the one game and its level, or how many.</summary>
    public string ColoursStatus => _s.Colours.Games switch
    {
        [] => Text.Get("gaming.noGames"),
        [var game] => $"{GameColourRow.NameOf(game)} · {game.Level}%", // the level unmarked: in Arabic it follows the name as the filters row's word does
        var games => Text.Count("count.games", games.Count),
    };

    /// <summary>What "Add a game" offers: the open apps that may be games (no browser or player), minus those listed.</summary>
    public IReadOnlyList<Option> AddColourGames =>
        [.. OpenApps().Where(a => Engine.GameDetect.Kind(a.Value, null) != Engine.AppKind.NotGame
                                  && _s.Colours.Games.All(g => !string.Equals(g.Exe, a.Value, StringComparison.OrdinalIgnoreCase)))
            .Select(a => new Option(a.Name, a))];

    ICommand? _addColourGame, _removeColourGame;

    public ICommand AddColourGameCommand => _addColourGame ??= new RelayCommand(p =>
    {
        if (p is NameValue app)
            ChangeColourGames(() => _s.Colours.Games.Add(new GameColour { Exe = app.Value, Label = app.Name }));
    });

    public ICommand RemoveColourGameCommand => _removeColourGame ??= new RelayCommand(p =>
    {
        if (p is GameColourRow row)
            ChangeColourGames(() => _s.Colours.Games.RemoveAll(g => string.Equals(g.Exe, row.Exe, StringComparison.OrdinalIgnoreCase)));
    });

    public bool ColoursOnRecording { get => _s.Colours.OnRecording; set => Set(() => _s.Colours.OnRecording = value); }

    void ChangeColourGames(Action change)
    {
        Set(change);
        RebuildColourRows();
    }

    void RebuildColourRows()
    {
        RebuildColourList();
        RebuildFilterRows(); // the settings read anew: the filter rows hold the new ones too
    }

    /// <summary>The colour rows alone (a game's vibrance moved into its filters).</summary>
    void RebuildColourList()
    {
        ColourGames.Clear();
        foreach (var game in _s.Colours.Games)
            ColourGames.Add(new GameColourRow(game, Set));
    }
}

/// <summary>A listed game's row: its name and its level (50 % the screen's own colours, 100 % the most).</summary>
public sealed class GameColourRow : INotifyPropertyChanged
{
    readonly GameColour _game;
    readonly Action<Action> _change;

    /// <param name="game">The settings' own entry (the rows are made again whenever the settings are read anew).</param>
    internal GameColourRow(GameColour game, Action<Action> change)
    {
        _game = game;
        _change = change;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Exe => _game.Exe;
    public string Name => NameOf(_game);

    internal static string NameOf(GameColour game) => Text.Ltr(game.Label.Length > 0 ? game.Label : game.Exe);

    /// <summary>Each program's Steam picture once looked for (null: none), for this run: the look reads every Steam game's folder.</summary>
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string?> Pictures = new(StringComparer.OrdinalIgnoreCase);

    System.Windows.Media.ImageSource? _picture;
    bool _looked;

    /// <summary>
    /// Its Steam picture, as a filtered game shows (a game outside Steam keeps the controller): looked for off the UI thread
    /// the first time, so the page never waits for it, and shown when found.
    /// </summary>
    public System.Windows.Media.ImageSource? PictureImage
    {
        get
        {
            if (_looked)
                return _picture;
            _looked = true;
            return _picture = PictureOf(Exe, found =>
            {
                _picture = found;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PictureImage)));
            });
        }
    }

    /// <summary>
    /// A program's Steam picture (<paramref name="exe"/>: its process name): at once when looked for before this run, else
    /// null now and looked for off the UI thread, then handed to <paramref name="found"/> on it (null: none).
    /// </summary>
    internal static System.Windows.Media.ImageSource? PictureOf(string exe, Action<System.Windows.Media.ImageSource?> found)
    {
        if (Pictures.TryGetValue(exe, out string? known))
            return FilterGameRow.SmallPicture(known);
        var ui = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        Task.Run(() => Pictures[exe] = Engine.Filters.GameLibrary.SteamPictureFor(exe))
            .ContinueWith(look => ui.BeginInvoke(() => found(FilterGameRow.SmallPicture(look.IsCompletedSuccessfully ? look.Result : null))));
        return null;
    }

    /// <summary>In percent (a double: the slider's own type).</summary>
    public double Level
    {
        get => _game.Level;
        set
        {
            int level = Math.Clamp((int)Math.Round(value), ColourSettings.Off, ColourSettings.Max);
            if (_game.Level == level)
                return;
            _change(() => _game.Level = level);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Level)));
        }
    }
}
