using Kairos.Settings;

namespace Kairos.Engine.Voice;

/// <summary>What the settings window shows about Smart Save.</summary>
/// <param name="Mode">"idle", "enrolling" or "testing".</param>
/// <param name="Message">A <c>Text</c> key for the last enrollment result, or null.</param>
/// <param name="HasShotPhrase">A second phrase that takes a screenshot is recorded.</param>
/// <param name="EnrollingFor">"clip" or "shot": which phrase a recording in progress is for.</param>
/// <param name="LastPhrase">"clip" or "shot": the phrase the last utterance came closest to (what a test names).</param>
public sealed record VoiceStatus(
    bool Available, bool HasPhrase, string Mode, int Samples, string? Message,
    double? LastScore, bool LastMatch, double Threshold, bool ModelsFound = true,
    bool HasShotPhrase = false, string EnrollingFor = "clip", string? LastPhrase = null);

/// <summary>
/// Smart Save's listener. The microphone tap calls <see cref="Feed"/> on libobs's audio thread; a
/// below-normal worker thread resamples, runs the voice detector and, at the end of each utterance,
/// compares it with the recorded phrases (one saves a clip, the other takes a screenshot). Nothing runs unless Smart Save is on with a phrase, or the
/// user is recording or testing one.
/// </summary>
public sealed class VoiceTrigger : IDisposable
{
    public static readonly TimeSpan Cooldown = TimeSpan.FromSeconds(10);
    static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(90);
    const int MaxQueuedBlocks = 400;                    // ~4 s of 10 ms blocks; older audio is dropped

    readonly string _modelsDir, _dataDir;
    readonly object _gate = new();
    readonly Queue<(float[] Samples, ulong At)> _queue = new();
    readonly AutoResetEvent _wake = new(false);
    readonly List<float[]> _samples = [];
    Thread? _worker;
    volatile bool _stopping;

    SpeechModels? _models;
    VoicePhrase? _phrase, _shotPhrase;
    volatile bool _phraseOnDisk, _shotOnDisk;
    VoiceAction _enrollFor = VoiceAction.Clip;
    /// <summary>How many times loose samples (<see cref="VoicePhrase.TightSpread"/>) were asked again in this recording.</summary>
    int _looseRetries;
    volatile bool _enabled, _micConnected;
    VoiceSensitivity _sensitivity = VoiceSensitivity.Normal;
    volatile string _mode = "idle";
    string? _message;
    double? _lastScore, _lastThreshold;
    /// <summary>How close each phrase's talk comes while listening (under the lock): the line stays clear of it.</summary>
    readonly Dictionary<VoiceAction, TalkFloor> _talk = new() { [VoiceAction.Clip] = new(), [VoiceAction.Shot] = new() };
    string? _lastPhrase;
    bool _lastMatch;
    // Times below are Environment.TickCount64 (ms): the wall clock set back would hold them.
    long _lastMatchAt;

    /// <summary>A match stays shown this long: a later start inside the same words (a pause in the phrase) does not hide it.</summary>
    static readonly TimeSpan MatchShown = TimeSpan.FromSeconds(2);
    readonly Dictionary<VoiceAction, long?> _lastTrigger = new() { [VoiceAction.Clip] = null, [VoiceAction.Shot] = null };
    long _testStarted;

    /// <summary>
    /// A recording or test ends once the settings window stops asking how it goes (it asks every 200 ms while one runs):
    /// a window that ended without its cancel, or whose cancel was lost, never leaves Smart Save deaf to the phrase.
    /// </summary>
    internal TimeSpan UnwatchedAfter { get; set; } = TimeSpan.FromSeconds(15);
    long _askedAt;
    int _generation;                                    // bumps on every mode change so stale audio is ignored

    long _blocks, _chunks;
    /// <summary>Microphone blocks accepted and 32 ms chunks analysed (self-test figures).</summary>
    public long BlocksReceived => Interlocked.Read(ref _blocks);
    public long ChunksAnalysed => Interlocked.Read(ref _chunks);

    /// <summary>Test mode logs every score; listening logs only near matches, not every sentence the user says.</summary>
    public static bool ShouldLog(string mode, double score, double threshold) => mode == "testing" || score < 1.5 * threshold;

    /// <summary>
    /// Raised on the worker thread when a phrase is heard outside its cooldown, with what it does and when (libobs's clock,
    /// in ns) the speech checked began, its short pre-roll included; 0 when the microphone gave no time.
    /// </summary>
    public event Action<VoiceAction, ulong>? Triggered;

    public VoiceTrigger(string modelsDir, string dataDir)
    {
        _modelsDir = modelsDir;
        _dataDir = dataDir;
        _phraseOnDisk = VoicePhrase.HasSamples(dataDir);
        _shotOnDisk = VoicePhrase.HasSamples(dataDir, VoiceAction.Shot);
    }

    /// <summary>
    /// Whether microphone audio is wanted right now. Asked 100 times a second on libobs's audio thread, so it takes no
    /// lock: the fields it reads are volatile (each written under the lock).
    /// </summary>
    public bool Listening => _mode != "idle" || (_enabled && (_phraseOnDisk || _shotOnDisk));

    /// <summary>
    /// Saves and deletes of the phrases' files (done outside the lock), counted before and after each: a look at the disk
    /// (<see cref="LookOnDisk"/>) that overlaps one is not taken.
    /// </summary>
    int _diskChanges;

    /// <summary>
    /// Whether each phrase is on the disk, looked at outside the lock: a slow disk (an antivirus scan) never holds the
    /// microphone's thread, which takes the lock for each block it hands over.
    /// </summary>
    (int Changes, bool Clip, bool Shot) LookOnDisk() =>
        (Volatile.Read(ref _diskChanges), VoicePhrase.HasSamples(_dataDir), VoicePhrase.HasSamples(_dataDir, VoiceAction.Shot));

    /// <summary>Takes what <see cref="LookOnDisk"/> saw, unless a save or a delete came meanwhile. Call under the lock.</summary>
    void TakeDisk((int Changes, bool Clip, bool Shot) disk)
    {
        if (disk.Changes != _diskChanges)
            return;
        _phraseOnDisk = disk.Clip;
        _shotOnDisk = disk.Shot;
    }

    public void Configure(bool enabled, VoiceSensitivity sensitivity)
    {
        var disk = LookOnDisk();
        lock (_gate)
        {
            TakeDisk(disk);
            _enabled = enabled;
            _sensitivity = sensitivity;
        }
        EnsureWorker();
    }

    public void SetMicConnected(bool connected)
    {
        lock (_gate)
            _micConnected = connected;
    }

    /// <summary>
    /// Microphone audio at 48 kHz (one channel), and when its first sample was heard (libobs's clock, ns; 0: unknown).
    /// Cheap; safe to call from libobs's audio thread.
    /// </summary>
    public void Feed(ReadOnlySpan<float> samples48k, ulong timestampNs = 0)
    {
        if (!Listening)
            return;
        var copy = samples48k.ToArray();
        Interlocked.Increment(ref _blocks);
        lock (_gate)
        {
            _queue.Enqueue((copy, timestampNs));
            if (_queue.Count > MaxQueuedBlocks)
                _queue.Dequeue();
        }
        _wake.Set();
    }

    /// <summary>Records the phrase for <paramref name="action"/> (three samples).</summary>
    public void StartEnroll(VoiceAction action = VoiceAction.Clip)
    {
        lock (_gate)
            _enrollFor = action;
        SetMode("enrolling", clearSamples: true);
    }

    public void StartTest()
    {
        var disk = LookOnDisk();
        lock (_gate)
        {
            TakeDisk(disk);
            if (!_phraseOnDisk && !_shotOnDisk)
                return;
            _testStarted = Environment.TickCount64;
        }
        SetMode("testing", clearSamples: false);
    }

    public void Cancel() => SetMode("idle", clearSamples: true);

    public void DeletePhrase(VoiceAction action = VoiceAction.Clip)
    {
        Interlocked.Increment(ref _diskChanges); // a look at the disk begun before the delete is not taken
        VoicePhrase.DeleteSamples(_dataDir, action); // outside the lock: the microphone's thread never waits for the disk
        lock (_gate)
        {
            Interlocked.Increment(ref _diskChanges);
            Forget(action);
        }
        SetMode("idle", clearSamples: true);
    }

    /// <summary>The phrase for <paramref name="action"/> is gone from the disk. Call under the lock.</summary>
    void Forget(VoiceAction action)
    {
        _talk[action].Clear();
        if (action == VoiceAction.Shot)
        {
            _shotPhrase = null;
            _shotOnDisk = false;
        }
        else
        {
            _phrase = null;
            _phraseOnDisk = false;
        }
    }

    /// <summary>
    /// Whether the recording or test should end: a test after <see cref="TestTimeout"/>, either one once nobody asks how
    /// it goes (<see cref="UnwatchedAfter"/>). Call under the lock.
    /// </summary>
    bool Overdue(long now) => _mode != "idle" &&
        (now - _askedAt > UnwatchedAfter.TotalMilliseconds || _mode == "testing" && now - _testStarted > TestTimeout.TotalMilliseconds);

    public VoiceStatus Status()
    {
        var disk = LookOnDisk();
        bool models = !_modelsFailed && SpeechModels.Available(_modelsDir);
        long now = Environment.TickCount64;
        lock (_gate)
        {
            if (Overdue(now))
                Enter("idle", clearSamples: true);
            _askedAt = now;
            if (_mode != "enrolling")
                TakeDisk(disk);
            return new VoiceStatus(_micConnected && models, _phraseOnDisk, _mode,
                _samples.Count, _message, _lastScore, _lastMatch,
                _lastThreshold ?? _talk[_phrase != null ? VoiceAction.Clip : VoiceAction.Shot].Limit(Threshold(_phrase ?? _shotPhrase)), models,
                _shotOnDisk, _enrollFor == VoiceAction.Shot ? "shot" : "clip", _lastPhrase);
        }
    }

    void SetMode(string mode, bool clearSamples)
    {
        lock (_gate)
            Enter(mode, clearSamples);
        EnsureWorker();
    }

    /// <summary>The mode changes: what was heard for the last one is forgotten. Call under the lock.</summary>
    void Enter(string mode, bool clearSamples)
    {
        _mode = mode;
        _askedAt = Environment.TickCount64; // a recording or test is watched from its start
        _message = null;
        _lastScore = null;
        _lastThreshold = null;
        _lastPhrase = null;
        _lastMatch = false;
        _generation++;
        _queue.Clear();
        if (clearSamples)
        {
            _samples.Clear();
            _looseRetries = 0;
        }
    }

    void EnsureWorker()
    {
        if (_worker != null || !Listening)
            return;
        // Lowest in the engine's above-normal process (CpuPriority): the game's own level, so its model never goes first.
        _worker = new Thread(Run) { IsBackground = true, Name = "Smart Save", Priority = ThreadPriority.Lowest };
        _worker.Start();
    }

    void Run()
    {
        var resampler = new Resampler48To16();
        var segmenter = new VoiceSegmenter();
        bool headSet = false;
        VadState? vad = null;
        var pending = new List<float>();
        var chunk = new float[VoiceSegmenter.Chunk]; // filled for each chunk (the segmenter keeps its own copies)
        int generation = -1;
        while (!_stopping)
        {
            _wake.WaitOne(500);
            lock (_gate)
                if (Overdue(Environment.TickCount64))
                {
                    ObsLog.Info($"smart save: {_mode} ended (its time is up, or the settings window no longer asks)");
                    Enter("idle", clearSamples: true);
                }
            while (!_stopping) // a long queue is left as Kairos stops: Dispose waits only 2 s
            {
                float[] block;
                ulong at;
                lock (_gate)
                {
                    if (_queue.Count == 0)
                        break;
                    (block, at) = _queue.Dequeue();
                    if (_generation != generation)
                    {
                        // New mode: forget half-heard speech from before.
                        generation = _generation;
                        resampler = new Resampler48To16();
                        segmenter = _mode == "enrolling"
                            ? new VoiceSegmenter(enrolling: true)
                            : new VoiceSegmenter();
                        headSet = false;
                        vad = null;
                        pending.Clear();
                    }
                }
                try
                {
                    var models = Models();
                    if (models == null)
                        continue;
                    vad ??= models.NewVad();
                    if (!headSet)
                    {
                        // Listening checks the start of what is said, as long as the longest recorded phrase.
                        segmenter.HeadChunks = HeadChunks(models);
                        headSet = true;
                    }
                    pending.AddRange(resampler.Process(block));
                    ulong blockEnd = at == 0 ? 0 : at + (ulong)(block.Length * 1e9 / 48000); // the newest pending sample was heard then
                    int used = 0;
                    for (; used + VoiceSegmenter.Chunk <= pending.Count; used += VoiceSegmenter.Chunk)
                    {
                        System.Runtime.InteropServices.CollectionsMarshal.AsSpan(pending).Slice(used, VoiceSegmenter.Chunk).CopyTo(chunk);
                        Interlocked.Increment(ref _chunks);
                        ulong chunkEnd = Earlier(blockEnd, (pending.Count - used - VoiceSegmenter.Chunk) / (double)SpeechModels.SampleRate);
                        // A segment ends with the chunk just pushed.
                        foreach (var segment in segmenter.Push(chunk, models.SpeechProbability(vad, chunk)))
                            Handle(models, segment, generation, Earlier(chunkEnd, segment.Length / (double)SpeechModels.SampleRate));
                    }
                    pending.RemoveRange(0, used);
                }
                catch (Exception e)
                {
                    ObsLog.Warn($"smart save: {e.Message}");
                }
            }
        }
    }

    /// <summary>The models failed to load once (a damaged file): not tried again for every block, 100 times a second.</summary>
    volatile bool _modelsFailed;

    SpeechModels? Models()
    {
        if (_models == null && !_modelsFailed && SpeechModels.Available(_modelsDir))
        {
            try
            {
                _models = new SpeechModels(_modelsDir);
            }
            catch (Exception e) when (e is Microsoft.ML.OnnxRuntime.OnnxRuntimeException or IOException or UnauthorizedAccessException)
            {
                _modelsFailed = true; // the window shows Smart Save's files as missing
                ObsLog.Warn($"smart save: its models do not load ({e.Message})");
            }
        }
        return _models;
    }

    /// <summary><paramref name="seconds"/> before <paramref name="ns"/> on libobs's clock; 0 stays unknown.</summary>
    static ulong Earlier(ulong ns, double seconds)
    {
        double t = ns - seconds * 1e9;
        return ns == 0 || t <= 0 ? 0 : (ulong)t;
    }

    /// <param name="startNs">When the segment's first sample was heard (libobs's clock; 0: unknown).</param>
    void Handle(SpeechModels models, float[] segment, int generation, ulong startNs)
    {
        string mode;
        lock (_gate)
        {
            if (generation != _generation)
                return;
            mode = _mode;
        }

        if (mode == "enrolling")
        {
            List<float[]> earlier, three;
            VoiceAction target;
            lock (_gate)
            {
                earlier = [.. _samples];
                target = _enrollFor;
            }
            var problem = VoicePhrase.Check(models, segment, earlier);
            // A sample the other phrase already matches (even at Easy) could not be told apart from it.
            bool tooClose = problem == EnrollProblem.None && PhraseFor(models, Other(target)) is { } other
                            && VoiceRouting.TooClose(other.Score(models, segment), VoiceSettings.Threshold(VoiceSensitivity.Easy, other.Spread));
            lock (_gate)
            {
                if (generation != _generation)
                    return;
                if (problem != EnrollProblem.None || tooClose)
                {
                    _message = tooClose ? "voice.err.tooClose" : problem switch
                    {
                        EnrollProblem.TooShort => "voice.err.short",
                        EnrollProblem.TooLong => "voice.err.long",
                        _ => "voice.err.different",
                    };
                    return;
                }
                _samples.Add(VoicePhrase.Trim(segment));
                _message = null;
                if (_samples.Count < 3)
                    return;
                three = [.. _samples];
            }
            var built = VoicePhrase.Build(models, three);
            EnrollVerdict verdict;
            lock (_gate)
            {
                if (generation != _generation)
                    return;
                verdict = VoicePhrase.Verdict(built.Spread, _looseRetries);
                if (verdict == EnrollVerdict.SayAgain)
                {
                    // Three samples too unlike each other: the one furthest from the other two is said again.
                    if (built.Spread <= VoicePhrase.MaxSpread)
                        _looseRetries++;
                    ObsLog.Info($"voice phrase: samples {built.Spread:F3} apart (kept at once up to {VoicePhrase.TightSpread:F3}, never past {VoicePhrase.MaxSpread:F3}): sample {built.WorstSample + 1} again");
                    _samples.RemoveAt(built.WorstSample);
                    _message = "voice.err.notAlike";
                    return;
                }
            }
            // Written outside the lock: the microphone's thread hands each block over under it and never waits for the disk.
            Interlocked.Increment(ref _diskChanges);
            try
            {
                VoicePhrase.SaveSamples(_dataDir, three, target);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                ObsLog.Warn($"voice phrase: not saved ({e.Message}): the last sample is asked again");
                lock (_gate)
                    if (generation == _generation && _samples.Count > 0)
                        _samples.RemoveAt(_samples.Count - 1);
                return;
            }
            lock (_gate)
            {
                Interlocked.Increment(ref _diskChanges);
                // On the disk now: kept even when the recording was cancelled while it was written.
                _talk[target].Clear(); // a new phrase: talk comes as close to it as it does
                if (target == VoiceAction.Shot)
                {
                    _shotPhrase = built;
                    _shotOnDisk = true;
                }
                else
                {
                    _phrase = built;
                    _phraseOnDisk = true;
                }
                LogPhrase(built);
                if (generation != _generation)
                    return;
                _samples.Clear();
                _looseRetries = 0;
                _mode = "idle";
                _message = verdict == EnrollVerdict.KeepLoose ? "voice.enrolledLoose" : "voice.enrolled";
                _generation++;
            }
            return;
        }

        var clipPhrase = PhraseFor(models, VoiceAction.Clip);
        var shotPhrase = PhraseFor(models, VoiceAction.Shot);
        if (clipPhrase == null && shotPhrase == null)
            return;
        var heardEmbedding = models.Embed(segment); // once for both phrases
        double heardSeconds = segment.Length / (double)SpeechModels.SampleRate;
        double? clipScore = clipPhrase?.ScoreAtStart(heardEmbedding, heardSeconds, VoiceSegmenter.PhraseStartsWithin);
        double? shotScore = shotPhrase?.ScoreAtStart(heardEmbedding, heardSeconds, VoiceSegmenter.PhraseStartsWithin);
        VoiceAction? trigger = null;
        lock (_gate)
        {
            if (generation != _generation)
                return;
            // The sensitivity's line, kept clear of how close this voice's talk comes (the test shows the same line).
            double clipThreshold = _talk[VoiceAction.Clip].Limit(Threshold(clipPhrase)), shotThreshold = _talk[VoiceAction.Shot].Limit(Threshold(shotPhrase));
            var heard = VoiceRouting.Pick(clipScore, clipThreshold, shotScore, shotThreshold);
            if (mode == "idle")
            {
                // Talk that saved nothing (an attempt in the test never counts as talk).
                if (clipScore is { } talkC && heard != VoiceAction.Clip)
                    _talk[VoiceAction.Clip].Add(talkC);
                if (shotScore is { } talkS && heard != VoiceAction.Shot)
                    _talk[VoiceAction.Shot].Add(talkS);
            }
            // What the test shows: the phrase this came closest to; a match stays shown for a moment.
            bool shotCloser = shotScore is { } s && (clipScore is not { } c || s / shotThreshold < c / clipThreshold);
            double score = (shotCloser ? shotScore : clipScore)!.Value, threshold = shotCloser ? shotThreshold : clipThreshold;
            long now = Environment.TickCount64;
            if (heard != null || !_lastMatch || now - _lastMatchAt >= MatchShown.TotalMilliseconds)
            {
                _lastScore = score;
                _lastThreshold = threshold;
                _lastPhrase = shotCloser ? "shot" : "clip";
                _lastMatch = heard != null;
                if (heard != null)
                    _lastMatchAt = now;
            }
            // Numbers only (no audio): lets the thresholds be tuned against real voices.
            if (ShouldLog(mode, score, threshold))
                ObsLog.Info($"voice {mode}: {(shotCloser ? "screenshot" : "clip")} phrase score {score:F3} (threshold {threshold:F3}) " +
                            $"over {segment.Length / (double)SpeechModels.SampleRate:F1} s");
            if (mode == "idle" && _enabled && heard is { } action && VoiceRouting.Ready(_lastTrigger[action], now))
            {
                _lastTrigger[action] = now;
                trigger = action;
            }
        }
        if (trigger is { } act)
            Triggered?.Invoke(act, startNs);
    }

    static VoiceAction Other(VoiceAction action) => action == VoiceAction.Shot ? VoiceAction.Clip : VoiceAction.Shot;

    /// <summary>How much of what is said listening checks: as long as the longest recorded phrase (none yet: the most).</summary>
    int HeadChunks(SpeechModels models)
    {
        double seconds = Math.Max(PhraseFor(models, VoiceAction.Clip)?.Seconds ?? 0, PhraseFor(models, VoiceAction.Shot)?.Seconds ?? 0);
        return seconds > 0 ? VoiceSegmenter.HeadFor(seconds) : VoiceSegmenter.MaxSpeechChunks;
    }

    /// <summary>The phrase for <paramref name="action"/>, built from its samples on first use; null when it is not recorded.</summary>
    VoicePhrase? PhraseFor(SpeechModels models, VoiceAction action)
    {
        bool shot = action == VoiceAction.Shot;
        lock (_gate)
        {
            if (!(shot ? _shotOnDisk : _phraseOnDisk))
                return null;
            if ((shot ? _shotPhrase : _phrase) is { } cached)
                return cached;
        }
        List<float[]> samples;
        try
        {
            samples = VoicePhrase.LoadSamples(_dataDir, action);
        }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException)
        {
            // A recording that will never load (cut short by a crash, or damaged) goes: the card then asks for the phrase
            // again, instead of Smart Save staying deaf to it and failing at every word.
            ObsLog.Warn($"smart save: the {(shot ? "screenshot" : "clip")} phrase's recording is damaged ({e.Message}): record it again");
            Interlocked.Increment(ref _diskChanges);
            try
            {
                VoicePhrase.DeleteSamples(_dataDir, action);
            }
            catch (Exception held) when (held is IOException or UnauthorizedAccessException)
            {
            }
            lock (_gate)
            {
                Interlocked.Increment(ref _diskChanges);
                Forget(action);
            }
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null; // held a moment (an antivirus scan): read at the next words
        }
        var built = samples.Count == 3 ? VoicePhrase.Build(models, samples) : null;
        if (built != null)
            LogPhrase(built);
        lock (_gate)
            return shot ? _shotPhrase ??= built : _phrase ??= built;
    }

    /// <summary>The cut-off for the current sensitivity, widened for a voice whose samples vary more. Call under the lock.</summary>
    double Threshold(VoicePhrase? phrase) => VoiceSettings.Threshold(_sensitivity, phrase?.Spread ?? 0);

    void LogPhrase(VoicePhrase phrase) =>
        ObsLog.Info($"voice phrase: spread {phrase.Spread:F3}; thresholds strict {VoiceSettings.Threshold(VoiceSensitivity.Strict, phrase.Spread):F3}, " +
                    $"normal {VoiceSettings.Threshold(VoiceSensitivity.Normal, phrase.Spread):F3}, easy {VoiceSettings.Threshold(VoiceSensitivity.Easy, phrase.Spread):F3}");

    public void Dispose()
    {
        _stopping = true;
        _wake.Set();
        if (_worker != null && !_worker.Join(2000))
            return; // still inside the models: freeing them now would crash it (they go with the process)
        _models?.Dispose();
        _wake.Dispose();
    }
}
