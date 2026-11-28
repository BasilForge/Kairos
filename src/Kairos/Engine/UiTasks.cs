namespace Kairos.Engine;

/// <summary>
/// libobs hands some work to "the UI thread" (obs_queue_task with OBS_TASK_UI: in the plugins Kairos loads, only
/// win-wasapi's reset of audio monitoring when Windows' default playback device changes). Without a handler libobs
/// drops the task and writes an error for each one; with this they run on the engine's own thread.
/// </summary>
public static class UiTasks
{
    /// <summary>A posted task that never runs (Kairos leaving) is not waited for longer than this.</summary>
    static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(10);

    /// <param name="post">Hands an action to the program's thread; null when there is none (a self-test).</param>
    /// <param name="wait">The caller wants the task done when this returns.</param>
    /// <param name="onUiThread">The caller is that thread itself.</param>
    public static void Run(Action<Action>? post, Action task, bool wait, bool onUiThread)
    {
        if (post == null || onUiThread)
        {
            task();
            return;
        }
        var done = wait ? new ManualResetEventSlim() : null; // not disposed: a late task may still set it
        try
        {
            post(wait ? () =>
            {
                task();
                done!.Set();
            } : task);
        }
        catch (Exception e) when (e is InvalidOperationException or ObjectDisposedException)
        {
            task(); // the thread takes no more work (Kairos is leaving): here rather than never
            return;
        }
        done?.Wait(WaitLimit);
    }
}
