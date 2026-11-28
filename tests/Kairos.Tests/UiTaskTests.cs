using Kairos.Engine;

namespace Kairos.Tests;

/// <summary>libobs's tasks for the program's own thread (obs_set_ui_task_handler): run there, once, instead of dropped.</summary>
public static class UiTaskTests
{
    [Test]
    public static void A_task_runs_once_on_the_posted_thread()
    {
        var posted = new List<Action>();
        int ran = 0;
        UiTasks.Run(posted.Add, () => ran++, wait: false, onUiThread: false);
        Assert.Equal(0, ran, "not on the caller's thread");
        Assert.Equal(1, posted.Count, "handed to the program's thread");
        posted[0]();
        Assert.Equal(1, ran, "and run there, once");
    }

    [Test]
    public static void A_waited_task_has_run_when_the_call_returns()
    {
        int ran = 0;
        // The program's thread, played by the pool: it runs what is posted a little later.
        UiTasks.Run(a => Task.Run(() =>
        {
            Thread.Sleep(30);
            a();
        }), () => ran++, wait: true, onUiThread: false);
        Assert.Equal(1, ran, "the caller waited for it");
    }

    [Test]
    public static void On_the_programs_own_thread_or_without_one_it_runs_at_once()
    {
        var posted = new List<Action>();
        int ran = 0;
        UiTasks.Run(posted.Add, () => ran++, wait: true, onUiThread: true);
        Assert.Equal((1, 0), (ran, posted.Count), "already there: run now (a wait on itself would never end)");
        UiTasks.Run(null, () => ran++, wait: false, onUiThread: false);
        Assert.Equal(2, ran, "a self-test has no such thread: run where it is");
    }

    [Test]
    public static void A_thread_that_takes_no_more_tasks_does_not_hang_the_caller()
    {
        int ran = 0;
        UiTasks.Run(_ => throw new InvalidOperationException("the window is gone"), () => ran++, wait: true, onUiThread: false);
        Assert.Equal(1, ran, "Kairos is leaving: run where it is rather than dropped");
    }
}
