namespace Kairos.Ui;

/// <summary>
/// The one settings window: its lock, and the event the engine sets to bring it forward (a click on the icon). Both go the
/// moment the window is gone (<see cref="Release"/>), not when its process ends: that may take seconds more (a change
/// applied, an edit stopped), and a click meanwhile woke a window that was ending, so nothing opened (owner, 2026-11-14).
/// </summary>
sealed class SettingsInstance : IDisposable
{
    readonly Mutex _lock;
    readonly EventWaitHandle? _show;
    volatile bool _released;
    bool _listening;

    /// <summary>Whether this start is the window (else one is open: <see cref="BringForward"/> it).</summary>
    public bool First { get; }

    public SettingsInstance(string lockName, string showName)
    {
        _lock = new Mutex(false, lockName);
        try
        {
            // Taken, not made: a window that is ending may still hold the lock's name for a moment after letting it go.
            First = _lock.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            First = true; // the last window was ended without letting go: this one is the window now
        }
        if (First)
            _show = new EventWaitHandle(false, EventResetMode.AutoReset, showName);
    }

    /// <summary>Brings the open window forward; false when there is none.</summary>
    public static bool BringForward(string showName)
    {
        if (!EventWaitHandle.TryOpenExisting(showName, out var show))
            return false;
        using (show)
            show.Set();
        return true;
    }

    /// <summary>Runs <paramref name="asked"/> (on a thread of its own) each time the window is asked for, until released.</summary>
    public void Listen(Action asked)
    {
        var show = _show ?? throw new InvalidOperationException("only the window listens");
        _listening = true;
        _listener = new Thread(() =>
        {
            using (show)
                while (show.WaitOne() && !_released)
                    asked();
        }) { IsBackground = true, Name = "settings show" };
        _listener.Start();
    }

    Thread? _listener;
    /// <summary>Tests: the listening thread's state.</summary>
    internal ThreadState? ListenerState => _listener?.ThreadState;

    /// <summary>The window is gone: the lock goes (on the thread that took it) and the event closes, so the next click starts a window.</summary>
    public void Release()
    {
        if (_released)
            return;
        _released = true;
        if (First)
            try
            {
                _lock.ReleaseMutex();
            }
            catch (ApplicationException)
            {
                // another thread: closing it below lets it go all the same
            }
        _lock.Dispose();
        if (_show == null)
            return;
        if (!_listening)
            _show.Dispose();
        else
            try
            {
                _show.Set(); // its listener wakes, ends and closes it
            }
            catch (ObjectDisposedException)
            {
                // a click woke it just before: closed already
            }
    }

    public void Dispose() => Release();
}
