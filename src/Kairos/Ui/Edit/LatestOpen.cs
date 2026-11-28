namespace Kairos.Ui.Edit;

/// <summary>
/// Opens one thing at a time on another thread, the latest asked for winning: Next held down asks for a clip at each key
/// repeat, and only the last one asked for opens once the one running is done (unless it is the very one running). What
/// nobody wants any more (a later one asked for, or <see cref="Cancel"/>) is let go of at once, so <see cref="LetGo"/> can
/// wait for its file to be free.
/// </summary>
/// <param name="opened">Gets what was opened, on the thread <paramref name="post"/> runs on (the window's).</param>
sealed class LatestOpen<T>(Action<T> opened, Action<Action> post) where T : class, IDisposable
{
    readonly object _gate = new();
    (string Key, Func<T?> Open)? _next;
    Task? _running;
    string? _runningKey;
    int _run, _runningRun;
    /// <summary>Opened and wanted, on its way to the window's thread.</summary>
    T? _posted;

    /// <summary>
    /// Opens <paramref name="key"/> (a clip's path) once the one running is done; one asked for before it and not started
    /// yet is dropped. Asked for while it is the one running, that one is kept.
    /// </summary>
    public void Want(string key, Func<T?> open)
    {
        T? stale;
        lock (_gate)
        {
            stale = Drop();
            if (_running != null && key == _runningKey)
                _runningRun = _run; // wanted again (Next, then Previous): what it opens is given after all
            else
            {
                _next = (key, open);
                if (_running == null)
                    Start();
            }
        }
        stale?.Dispose();
    }

    /// <summary>Nothing asked for so far is given: what is still opening is let go of when it is done.</summary>
    public void Cancel()
    {
        T? stale;
        lock (_gate)
            stale = Drop();
        stale?.Dispose();
    }

    /// <summary>Cancels, then waits up to <paramref name="wait"/> for an open still running to let go; true when nothing holds on.</summary>
    public bool LetGo(TimeSpan wait)
    {
        Cancel();
        Task? running;
        lock (_gate)
            running = _running;
        return running == null || Task.WaitAny([running], wait) == 0; // WaitAny: a failed open does not throw here
    }

    /// <summary>Under the gate: what was asked for so far is no longer wanted; returns a result already on its way.</summary>
    T? Drop()
    {
        _run++;
        _next = null;
        var posted = _posted;
        _posted = null;
        return posted;
    }

    /// <summary>Under the gate: the open asked for last starts.</summary>
    void Start()
    {
        var (key, open) = _next!.Value;
        _next = null;
        (_runningKey, _runningRun) = (key, _run);
        _running = Task.Run(() =>
        {
            T? result = null;
            try
            {
                result = open();
            }
            finally
            {
                Done(result);
            }
        });
    }

    void Done(T? result)
    {
        bool wanted;
        lock (_gate)
        {
            wanted = _runningRun == _run && result != null;
            if (wanted)
                _posted = result;
            _runningKey = null; // done: the same one asked for from here on opens anew
        }
        if (!wanted)
            result?.Dispose(); // before this task ends: LetGo waits for it
        lock (_gate)
        {
            _running = null;
            if (_next != null)
                Start();
        }
        if (wanted)
            post(Deliver);
    }

    void Deliver()
    {
        T? result;
        lock (_gate)
        {
            result = _posted;
            _posted = null;
        }
        if (result != null)
            opened(result);
    }
}
