using System.Runtime.InteropServices;
using Kairos.Engine;

namespace Kairos.App;

/// <summary>Keeps the engine alive through errors.</summary>
public static class Resilience
{
    const int RestartNoPatch = 4, RestartNoReboot = 8;

    /// <summary>Logs unexpected exceptions; UI-thread exceptions do not end the process.</summary>
    public static void InstallHandlers()
    {
        System.Windows.Forms.Application.SetUnhandledExceptionMode(System.Windows.Forms.UnhandledExceptionMode.CatchException);
        System.Windows.Forms.Application.ThreadException += (_, e) =>
        {
            ObsLog.Error("ui thread: " + e.Exception);
            ObsLog.Flush();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            ObsLog.Error("fatal: " + e.ExceptionObject);
            ObsLog.Flush(); // the process ends next: the log's own thread may not get its turn
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            ObsLog.Warn("task: " + e.Exception);
            e.SetObserved();
        };
    }

    /// <summary>Asks Windows to relaunch the engine if it crashes (after it has run for 60 s).</summary>
    public static void RegisterRestart(string arguments) => RegisterApplicationRestart(arguments, RestartNoPatch | RestartNoReboot);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern int RegisterApplicationRestart(string commandLine, int flags);
}
