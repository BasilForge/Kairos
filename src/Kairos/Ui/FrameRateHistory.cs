namespace Kairos.Ui;

/// <summary>
/// How many pictures a second the recorder has been writing, from the engine's counters as the status polls bring them.
/// Only while the window looks: the engine keeps no history and nothing runs for this when the window is closed.
/// </summary>
public sealed class FrameRateHistory
{
    /// <summary>Two minutes, one point a second.</summary>
    public const int Points = 120;

    /// <summary>The lost share is over the last 20 seconds.</summary>
    public const double LostSeconds = 20;

    readonly List<double> _rates = [];
    readonly List<(double At, Engine.FrameCount Frames)> _recent = [];
    Engine.FrameCount _last;
    double _at;
    bool _started;

    public IReadOnlyList<double> Rates => _rates;
    /// <summary>
    /// Pictures lost in the last 20 s (late or skipped, the larger share, as the engine's lag guard counts); null when none
    /// was written in them (nothing records, or no new frames): idle, never 0 of 0.
    /// </summary>
    public double? LostShare { get; private set; }
    public double Latest => _rates.Count > 0 ? _rates[^1] : 0;

    /// <summary>The engine's counters at a moment; a point goes in once a second has passed.</summary>
    /// <param name="seconds">Any clock in seconds.</param>
    public void Add(Engine.FrameCount frames, double seconds)
    {
        // A new engine (or a restarted pipeline) counts from zero again.
        if (!_started || frames.WentBack(_last))
        {
            if (_started)
                _rates.Clear();
            (_started, _last, _at, LostShare) = (true, frames, seconds, null);
            _recent.Clear();
            _recent.Add((seconds, frames));
            return;
        }
        double passed = seconds - _at;
        if (passed < 1)
            return;
        _rates.Add((frames.Encoded - _last.Encoded) / passed);
        if (_rates.Count > Points)
            _rates.RemoveAt(0);
        (_last, _at) = (frames, seconds);
        _recent.Add((seconds, frames));
        while (_recent.Count > 1 && seconds - _recent[1].At >= LostSeconds)
            _recent.RemoveAt(0);
        LostShare = frames.ShareSince(_recent[0].Frames);
    }

    /// <summary>Nothing is being written.</summary>
    public void Stop()
    {
        if (!_started)
            return;
        _started = false;
        _rates.Clear();
        _recent.Clear();
        LostShare = null;
    }
}
