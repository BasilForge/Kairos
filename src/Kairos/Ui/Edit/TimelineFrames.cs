using System.IO;
using System.Windows.Media.Imaging;
using Kairos.Engine.Share;

namespace Kairos.Ui.Edit;

/// <summary>
/// Pictures for what the timeline shows, by frame number: read on demand by one below-normal background thread (exact
/// ones in time order, key frames nearest the view's middle first) and kept up to <see cref="Cap"/>. Idle 10 s, the thread ends and frees its
/// decoder; the next wish starts it again. Safe to call from the window's thread while the reader runs.
/// </summary>
internal sealed class TimelineFrames : IDisposable
{
    public const int Cap = 400, Width = 120;
    const int IdleMs = 10_000;

    readonly string _source;
    readonly double _fps;
    readonly int _cap, _idleMs;
    readonly Action _arrived;
    readonly object _lock = new();
    readonly SortedList<long, BitmapSource> _cache = [];
    readonly Queue<long> _added = []; // oldest first, for the cap
    readonly HashSet<long> _missing = []; // nothing could be decoded there: not asked again
    List<(long Key, bool Exact)> _wanted = [];
    bool _running, _stop, _failed;

    /// <param name="fps">The clip's frame rate (0: 60).</param>
    /// <param name="arrived">Called on the reading thread after a picture arrives.</param>
    /// <param name="cap">How many pictures are kept, and <paramref name="idleMs"/> how long the reader waits for more (tests: less).</param>
    public TimelineFrames(string source, double fps, Action arrived, int cap = Cap, int idleMs = IdleMs)
    {
        _source = source;
        (_cap, _idleMs) = (cap, idleMs);
        _fps = fps > 0 ? fps : 60;
        _arrived = arrived;
    }

    public string Source => _source;

    public int Count
    {
        get { lock (_lock) return _cache.Count; }
    }

    /// <summary>Whether the reading thread runs (tests: it ends when idle).</summary>
    internal bool Running
    {
        get { lock (_lock) return _running; }
    }

    /// <summary>
    /// The frame number for a slot of the strip at <paramref name="source"/> seconds. A slot of a second or more takes the
    /// key frame before a whole power-of-two step of seconds (Kairos clips have one a second: quick to read, and the same
    /// pictures at nearby zooms); a shorter slot its exact picture.
    /// </summary>
    public static (long Key, bool Exact) KeyFor(double source, double slotSeconds, double fps)
    {
        fps = fps > 0 ? fps : 60;
        if (slotSeconds < 1)
            return ((long)Math.Round(source * fps), true);
        double step = Math.Pow(2, Math.Floor(Math.Log2(slotSeconds)));
        return ((long)Math.Round(Math.Floor(source / step) * step * fps), false);
    }

    /// <summary>The picture for a frame number, or the nearest one read while it loads; null when none is read yet.</summary>
    public BitmapSource? Get(long key)
    {
        lock (_lock)
        {
            if (_cache.TryGetValue(key, out var exact))
                return exact;
            var keys = _cache.Keys;
            if (keys.Count == 0)
                return null;
            int lo = 0, hi = keys.Count - 1;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (keys[mid] < key)
                    lo = mid + 1;
                else
                    hi = mid;
            }
            // keys[lo] is the first after the key (or the last of all): it or the one before, whichever is nearer.
            if (lo > 0 && keys[lo] > key && key - keys[lo - 1] <= keys[lo] - key)
                lo--;
            return _cache.Values[lo];
        }
    }

    /// <summary>The pictures the timeline shows now (replacing the last wish): those not read yet are read, key frames nearest <paramref name="middle"/> first.</summary>
    public void Want(IEnumerable<(long Key, bool Exact)> keys, long middle)
    {
        lock (_lock)
        {
            if (_stop || _failed)
                return;
            _wanted = [.. keys.Where(k => !_cache.ContainsKey(k.Key) && !_missing.Contains(k.Key)).DistinctBy(k => k.Key)
                // Exact pictures in time order, so the decoder steps on from one to the next instead of going back each time.
                .OrderBy(k => !k.Exact).ThenBy(k => k.Exact ? k.Key : Math.Abs(k.Key - middle))];
            if (_wanted.Count == 0)
                return;
            if (_running)
            {
                Monitor.Pulse(_lock);
                return;
            }
            _running = true;
        }
        new Thread(Read) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Timeline frames" }.Start();
    }

    void Read()
    {
        FrameGrabber? grabber = null;
        try
        {
            while (true)
            {
                (long Key, bool Exact) next;
                lock (_lock)
                {
                    while (_wanted.Count == 0 && !_stop)
                        if (!Monitor.Wait(_lock, _idleMs) && _wanted.Count == 0)
                        {
                            _running = false;
                            return;
                        }
                    if (_stop)
                    {
                        _running = false;
                        return;
                    }
                    next = _wanted[0];
                    _wanted.RemoveAt(0);
                }
                grabber ??= new FrameGrabber(_source);
                if (grabber.Grab(next.Key / _fps, Width, next.Exact) is not { } frame)
                {
                    lock (_lock)
                        _missing.Add(next.Key);
                    continue;
                }
                var bitmap = frame.ToBitmap();
                lock (_lock)
                {
                    if (!_cache.TryAdd(next.Key, bitmap))
                        continue;
                    _added.Enqueue(next.Key);
                    while (_cache.Count > _cap)
                        _cache.Remove(_added.Dequeue());
                }
                _arrived();
            }
        }
        catch (Exception e) when (e is ShareException or IOException or InvalidOperationException)
        {
            // No pictures: the parts show plain.
            lock (_lock)
            {
                _failed = true;
                _running = false;
            }
        }
        finally
        {
            grabber?.Dispose();
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _stop = true;
            Monitor.Pulse(_lock);
        }
    }
}
