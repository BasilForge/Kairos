using Kairos.Engine.Trophies;

namespace Kairos.App;

/// <summary>Trophy notifications: a Steam achievement's card and sound, the platinum's after the last one, a clip if asked.</summary>
public sealed partial class EngineApp
{
    /// <summary>Its own card: a trophy never cuts off a "clip saved" card, nor one of those a trophy's.</summary>
    readonly SaveToast _trophyToast = new();
    readonly TrophyWatcher _trophies;
    /// <summary>Trophies still to show: several unlocked at once each get their whole card and sound, one after another.</summary>
    readonly TrophyQueue _trophyQueue;
    /// <summary>A trophy's clip is on its way: more trophies meanwhile are in that one clip.</summary>
    bool _trophyClipPending;

    static readonly ToastTiming TrophyTiming = new(0.35, 5, 0.5, 28);
    /// <summary>Each trophy's turn: the PS5 card's six seconds (Kairos's own card is shorter) and a breath.</summary>
    const int TrophyEachMs = 6200;
    /// <summary>A quick clip this long after an unlock: the moment and the whole card, which is in the video too.</summary>
    const int TrophyClipDelayMs = TrophyEachMs + 800;
    /// <summary>The look shown: the other notifier's once taken, else the shipped one (null: neither loads, Kairos's own card).</summary>
    TrophyTheme? _trophyTheme;
    bool _trophyThemeTaking;

    void OnTrophy(TrophyLine line, string game)
    {
        _trophyQueue.Add(new(Text.Get("trophy.earned"), line.Name ?? line.Api ?? "", TrophyRules.Tier(line.Percent), TrophyCard.IconOf(line)));
        if (TrophyRules.Platinum(line))
            _trophyQueue.Add(new(Text.Get("trophy.platinum"), game, TrophyTier.Platinum, null));
        if (_settings.Trophies.SaveClip && _settings.Replay.Enabled && _pipeline != null && !_trophyClipPending)
        {
            _trophyClipPending = true;
            Once(TrophyClipDelayMs, () =>
            {
                _trophyClipPending = false;
                var (quick, seconds) = TrophyRules.ClipOf(_settings.Replay);
                SaveClip(quick, length: seconds);
            });
        }
    }

    /// <summary>The Try button: a sample trophy, then the platinum after it, so both sounds are heard.</summary>
    void ShowSampleTrophy()
    {
        _trophyQueue.Add(new(Text.Get("trophy.earned"), Text.Get("trophies.sample"), TrophyTier.Gold, null));
        _trophyQueue.Add(new(Text.Get("trophy.platinum"), "Kairos", TrophyTier.Platinum, null));
    }

    void ShowTrophy(TrophyShown trophy)
    {
        // Heard in the clip as it is in the room (the owner, 2026-11-28): the card is in the video too (CopyTrophyCard)
        TrophySound.Play(trophy.Tier, TrophySound.Of(trophy.Tier));
        string said = $"{trophy.Title} | {trophy.Name} ({trophy.Tier})";
        if ((_trophyTheme ??= TrophyTheme.Load()) is { } theme)
            _trophyToast.ShowFilm(scale => new Ps5Card(theme, trophy, scale), said);
        else
            _trophyToast.ShowCard(scale => TrophyCard.Paint(trophy.Title, trophy.Name, trophy.Tier, trophy.Icon, Text.IsRightToLeft, scale), TrophyTiming, said);
    }

    /// <summary>
    /// Each picture of the trophy's card on screen, into the video too: its window is kept out of every capture (and a
    /// game capture sees only the game), so the clip would hold the moment without it.
    /// </summary>
    void CopyTrophyCard(System.Drawing.Bitmap picture, System.Drawing.Rectangle onScreen, byte alpha, System.Drawing.Rectangle monitor)
    {
        try
        {
            _pipeline?.ShowCard(picture, onScreen, alpha, monitor);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.Runtime.InteropServices.ExternalException)
        {
            Engine.ObsLog.Warn($"card in the video: {e.Message}"); // the card still shows on screen
        }
    }

    /// <summary>
    /// Once a run, trophies on: Steam Achievement Notifier's look and sounds become Kairos's own (off this thread: a big
    /// background picture), and the two sound files an earlier Kairos made go, the theme's taking their place.
    /// </summary>
    void TakeTrophyTheme()
    {
        // Taken whole once; a run whose sounds did not come (FFmpeg busy, a file locked) tries them again
        if (_trophyThemeTaking || (TrophyTheme.Ready() && System.IO.File.Exists(TrophyTheme.SoundPath(TrophyTier.Bronze))))
            return;
        _trophyThemeTaking = true;
        Task.Run(() =>
        {
            Engine.ObsLog.Info($"trophy theme: {(TrophyTheme.Import() ? "taken" : "none (the shipped look)")}");
        });
    }

    static void Once(int milliseconds, Action then)
    {
        var timer = new System.Windows.Forms.Timer { Interval = Math.Max(1, milliseconds) };
        timer.Tick += (_, _) =>
        {
            timer.Dispose();
            then();
        };
        timer.Start();
    }
}

/// <summary>One trophy card: its line, the name under it, the tier and the achievement's icon.</summary>
public sealed record TrophyShown(string Title, string Name, TrophyTier Tier, (int Width, int Height, byte[] Rgba)? Icon);

/// <summary>
/// Trophies shown one after another: the first at once, each next one when the one before has had its time. All on the
/// engine's thread.
/// </summary>
/// <param name="show">Shows one (its card and sound).</param>
/// <param name="later">Runs an action after that many milliseconds.</param>
public sealed class TrophyQueue(Action<TrophyShown> show, Action<int, Action> later, int eachMs)
{
    readonly Queue<TrophyShown> _waiting = new();
    bool _showing;

    public void Add(TrophyShown trophy)
    {
        _waiting.Enqueue(trophy);
        if (!_showing)
            Next();
    }

    void Next()
    {
        if (!_waiting.TryDequeue(out var trophy))
        {
            _showing = false;
            return;
        }
        _showing = true;
        show(trophy);
        later(eachMs, Next);
    }
}
