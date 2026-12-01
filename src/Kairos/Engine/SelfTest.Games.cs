using System.Diagnostics;
using System.Runtime.InteropServices;
using Kairos.App;

namespace Kairos.Engine;

public static partial class SelfTest
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindowW(string? className, string? title);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool PostMessageW(IntPtr window, uint message, IntPtr w, IntPtr l);

    const uint WmClose = 0x0010;

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);

    /// <summary>
    /// The test game's process, as the engine's look gives it (a game Kairos cannot open is never hooked); this process
    /// for a window that does not exist, which opens like any game of the user's own.
    /// </summary>
    static uint GamePid(string? window)
    {
        IntPtr found = window != null ? FindWindowW(WindowTarget.ClassName(window), WindowTarget.Title(window)) : IntPtr.Zero;
        return found != IntPtr.Zero && GetWindowThreadProcessId(found, out uint pid) != 0 ? pid : (uint)Environment.ProcessId;
    }

    /// <summary>
    /// Games and screen with the test "game" (ffplay parked off-screen by tools/check-all.ps1): with no game the
    /// screen is copied; the game hooked, it is not; the game closed, it is again (<see cref="HookedGame"/>). An off-screen
    /// window is never fullscreen, so the game capture is pointed at it; the rest is the engine's own once-a-second look
    /// and libobs's signal. <paramref name="compare"/>: --compare-copy's seconds, the game's picture showing.
    /// </summary>
    static int GamesGameScene(CapturePipeline pipeline, string folder, TextWriter output, string window, int compare)
    {
        Thread.Sleep(1000);
        double? screenLit = ScreenLit(pipeline);
        bool copiedAlone = pipeline.ScreenCopied;
        using var helpers = new HelperCount();
        pipeline.TargetGameForTest(window, GamePid(window));
        bool hooked = false;
        for (int i = 0; i < 20 && !hooked; i++)
        {
            Thread.Sleep(1000);
            pipeline.WatchGame(); // the engine's once-a-second look
            hooked = pipeline.GameHooked;
        }
        if (hooked && compare > 0)
            CompareCopy(pipeline, () => pipeline.WatchGame(), () => pipeline.ScreenCopied, compare, output);
        int colours = CanvasColours(pipeline, folder);
        output.WriteLine($"scene screen-game: the screen copied with no game {copiedAlone}, the game hooked {hooked}, {colours} colours, {helpers.Started} helper(s)");
        string? why = !copiedAlone ? "no game: the screen it falls back to is not copied"
            : !hooked ? "the game was never hooked"
            : helpers.Started != 1 ? $"{helpers.Started} helpers for a game that takes the hook"
            : colours <= 1 ? "the canvas is black"
            : HookedGame(pipeline, folder, output, window, screenLit);
        why ??= helpers.Started != 1 ? $"{helpers.Started} helpers: going back into the game started one" : null;
        pipeline.WatchGame();
        why ??= pipeline.ScreenCopied ? null : "the game gone, the screen is not copied";
        output.WriteLine(why == null ? "scene ok" : $"scene: FAIL {why}");
        return why == null ? 0 : 1;
    }

    /// <summary>Counts Kairos's inject helpers while it lives, as they come and go (a helper lives 4 s).</summary>
    sealed class HelperCount : IDisposable
    {
        readonly HashSet<uint> _seen = [];
        readonly CancellationTokenSource _stop = new();
        readonly Task _watch;

        public HelperCount() => _watch = Task.Run(async () =>
        {
            while (!_stop.IsCancellationRequested)
            {
                var now = ProcessList.All().Where(p => p.Name.StartsWith("inject-helper", StringComparison.OrdinalIgnoreCase)).ToList();
                lock (_seen)
                {
                    MostAtOnce = Math.Max(MostAtOnce, now.Count);
                    _seen.UnionWith(now.Select(p => p.Pid));
                }
                await Task.Delay(50);
            }
        });

        public int MostAtOnce { get; private set; }

        public int Started
        {
            get
            {
                lock (_seen)
                    return _seen.Count;
            }
        }

        public void Dispose()
        {
            _stop.Cancel();
            _watch.Wait();
            _stop.Dispose();
        }
    }

    /// <summary>
    /// Games and screen with a game in front that refuses the hook (League of Legends on a user's PC, Roblox; here a window that never
    /// reads its messages, from tools/check-all.ps1): libobs started a helper every 2 s for as long as it ran. Now three
    /// helpers at most, one at a time, then the game capture lets it go and the screen records it. The second helper is
    /// ended as a hung one would be. <paramref name="tries"/>: the helpers it gets (<see cref="GameDetect.HookTries"/>),
    /// one when it is not known as a game.
    /// </summary>
    static int GamesRefusedScene(CapturePipeline pipeline, string folder, TextWriter output, string? window, int tries)
    {
        // Its window there: a test game that did not start (ended at once) would leave this process as "the game", and pass on nothing
        if (window == null || GamePid(window) == (uint)Environment.ProcessId)
        {
            output.WriteLine("scene: FAIL a game window is needed (the test game's is not there)");
            return 2;
        }
        var game = new FullscreenApp(window, GamePid(window), WindowTarget.ExeName(window) ?? "", pipeline.CaptureDevice ?? "");
        using var helpers = new HelperCount();
        bool seenByKairos = false;
        int ended = 0;
        for (int i = 0; i < 70; i++)
        {
            pipeline.WatchGame(game); // the engine's once-a-second look
            Thread.Sleep(1000);
            bool running = GameHook.HelperRunning();
            seenByKairos |= running;
            if (running && helpers.Started == 2 && ended == 0)
                ended = GameHook.EndHelpers();
        }
        bool letGo = pipeline.GameTargetNow.Length == 0;
        Thread.Sleep(1500);
        int colours = CanvasColours(pipeline, folder);
        output.WriteLine($"scene games-refused: {helpers.Started} helper(s) in 70 s, {helpers.MostAtOnce} at once, seen {seenByKairos}, ended {ended}, " +
                         $"let go {letGo}, the screen copied {pipeline.ScreenCopied}, {colours} colours");
        string? why = helpers.Started == 0 ? "no helper was started (it cannot refuse)"
            : helpers.Started > tries ? $"{helpers.Started} helpers for one game (at most {tries})"
            : helpers.MostAtOnce > 1 ? $"{helpers.MostAtOnce} helpers at once"
            : !seenByKairos ? "Kairos does not see its own helpers"
            : tries > 1 && ended != 1 ? "a helper could not be ended"
            : pipeline.GameHooked ? "it took the hook: not a game that refuses"
            : !letGo ? "the game capture still has the game"
            : !pipeline.ScreenCopied ? "the screen does not record it"
            : colours <= 1 ? "the canvas is black" : null;
        output.WriteLine(why == null ? "scene ok" : $"scene: FAIL {why}");
        return why == null ? 0 : 1;
    }

    /// <summary>
    /// Under Windows HDR (said by the test) a game's 10-bit picture goes to the screen copy, and an 8-bit one stays with
    /// its hook (both from tools/check-all.ps1).
    /// </summary>
    /// <param name="realHdr">Windows's own answer for the screen (the PC's HDR turned on by hand), not the test's.</param>
    static int ScreenHdrScene(CapturePipeline pipeline, TextWriter output, string? window, bool tenBit, bool realHdr = false)
    {
        // Its window there: a test game that did not start (ended at once) would leave this process as "the game", and pass on nothing
        if (window == null || GamePid(window) == (uint)Environment.ProcessId)
        {
            output.WriteLine("scene: FAIL a game window is needed (the test game's is not there)");
            return 2;
        }
        pipeline.HdrForTest = realHdr ? null : true;
        var game = new FullscreenApp(window, GamePid(window), WindowTarget.ExeName(window) ?? "", pipeline.CaptureDevice ?? Displays.For(null)?.Device ?? "");
        bool hookedOnce = false;
        for (int i = 0; i < 25; i++)
        {
            pipeline.WatchGame(game);
            Thread.Sleep(1000);
            hookedOnce |= pipeline.GameHooked;
        }
        bool shown = pipeline.GameHooked, copied = pipeline.ScreenCopied;
        output.WriteLine($"scene screen-hdr: hooked at a look {hookedOnce}, the layer shows {shown}, the screen copied {copied}");
        string? why = tenBit
            ? shown ? "a 10-bit picture under HDR stays with the hook" : !copied ? "the screen does not record it" : null
            : !shown ? "an 8-bit picture under HDR left its hook" : null;
        if (why == null && !tenBit)
        {
            // A hook silent past the limit is let go and taken again, with no new helper (a user's Overwatch kept a frozen picture).
            ObsLog.HookSilentSince = DateTime.UtcNow.AddSeconds(-11);
            bool wentAway = false, back = false;
            for (int i = 0; i < 15 && !(wentAway && back); i++)
            {
                pipeline.WatchGame(game);
                Thread.Sleep(1000);
                bool now = pipeline.GameHooked;
                wentAway |= !now;
                back |= wentAway && now;
            }
            output.WriteLine($"scene silent hook: let go {wentAway}, taken again {back}");
            why = !wentAway ? "a silent hook was not let go" : !back ? "a silent hook was not taken again" : null;
        }
        output.WriteLine(why == null ? "scene ok" : $"scene: FAIL {why}");
        return why == null ? 0 : 1;
    }

    /// <summary>
    /// Games and screen with a game in front Kairos cannot hook (Apex, guarded by its anti-cheat): Games mode with the screen
    /// off recorded it black (no hook, no screen). The screen is copied under it and the game capture never tries it; with
    /// no game the screen is copied too ("Only record while gaming" makes the engine's replay wait, never the scene black).
    /// </summary>
    static int UnhookableScene(CapturePipeline pipeline, string folder, TextWriter output)
    {
        pipeline.NoHookForTest = true;
        var game = new FullscreenApp("Protected test game:none:protected-test.exe", (uint)Environment.ProcessId, "protected-test",
            pipeline.CaptureDevice ?? "");
        Thread.Sleep(1000);
        pipeline.WatchGame();
        Thread.Sleep(1500); // a copy starts or lets go on its next tick
        bool alone = pipeline.ScreenCopied;
        pipeline.WatchGame(game);
        Thread.Sleep(1500);
        bool under = pipeline.ScreenCopied;
        string targetUnder = pipeline.GameTargetNow;
        int colours = CanvasColours(pipeline, folder);
        pipeline.WatchGame();
        Thread.Sleep(1500);
        bool after = pipeline.ScreenCopied;
        string targetAfter = pipeline.GameTargetNow;
        output.WriteLine($"scene screen-unhookable: the screen copied with no game {alone}, under the game {under} ({colours} colours), after it {after}; " +
                         $"game capture on \"{targetUnder}\" then \"{targetAfter}\"");
        string? why = !alone ? "no game: the screen is not copied (black)"
            : !under ? "the game Kairos cannot hook is not recorded from the screen (black)"
            : colours <= 1 ? "the canvas is black"
            : !after ? "the screen is not copied after the game was left"
            : targetUnder.Length > 0 || targetAfter.Length > 0 ? "the game capture tries to open the game it cannot open" : null;
        output.WriteLine(why == null ? "scene ok" : $"scene: FAIL {why}");
        return why == null ? 0 : 1;
    }

    /// <summary>
    /// One app with the test game as the chosen app (tools/check-all.ps1): the window capture shows
    /// it; with the game fullscreen in front (as the engine's look would see it) the game layer hooks it and the window
    /// is not copied under it; leaving the game (an alt-tab, recorded) shows no black frame, and a look later the window
    /// is copied again with the layer gone. Back in the game, its hook lost while it stays open (a new resolution): the
    /// "unhooked" signal alone brings the window back, black only while Windows starts its capture. A sure game (the
    /// test game marked as one, <see cref="GameDetect.ForTest"/>) is hooked in its window once in front, and stays hooked
    /// when it is left.
    /// </summary>
    static int AppsGameScene(CapturePipeline pipeline, string folder, TextWriter output, string? window, int compare)
    {
        if (WindowTarget.ExeName(window) is not { } exe)
        {
            output.WriteLine("scene: FAIL a game window is needed");
            return 2;
        }
        var game = new FullscreenApp(window!, GamePid(window), exe, pipeline.CaptureDevice ?? "");
        bool sureGame = GameDetect.Kind(exe, null) == AppKind.Game;
        var inFront = sureGame ? null : game; // a sure game in its window, any other app full screen
        // The engine's once-a-second looks, the game (full screen or not) or another app in front, until the condition holds.
        bool Look(FullscreenApp? front, string frontExe, Func<bool> until, int looks)
        {
            for (int i = 0; i < looks; i++)
            {
                pipeline.WatchWindow(front, frontExe);
                Thread.Sleep(1000);
                if (until())
                    return true;
            }
            return false;
        }
        Look(null, "explorer", () => false, 3);
        bool copiedAlone = pipeline.WindowCopied, noticeAlone = pipeline.CaptureNotice == null;
        bool hooked = Look(inFront, exe, () => pipeline.GameLayerShown, 20);
        if (hooked && compare > 0)
            CompareCopy(pipeline, () => pipeline.WatchWindow(inFront, exe), () => pipeline.WindowCopied, compare, output);
        Thread.Sleep(1500); // the window capture lets go on its next frame
        bool copiedUnder = pipeline.WindowCopied;
        int colours = CanvasColours(pipeline, folder);
        output.WriteLine($"scene apps-game: sure game {sureGame}, the window copied alone {copiedAlone} (picture {noticeAlone}), the game layer shown {hooked}, " +
                         $"the window copied under it {copiedUnder}, {colours} colours");
        string? why = !copiedAlone || !noticeAlone ? "the chosen window alone is not recorded"
            : !hooked ? "the game layer never hooked the game"
            : copiedUnder ? "the window is still copied under the game's picture"
            : colours <= 1 ? "the canvas is black"
            : null;
        if (why == null && sureGame)
        {
            bool stays = !Look(null, "explorer", () => !pipeline.GameLayerShown || pipeline.WindowCopied, 3);
            output.WriteLine($"left the game: its hook still gives the picture {stays}");
            why = stays ? null : "a sure game left: its window capture came back under its hook";
        }
        else if (why == null)
        {
            pipeline.SetBufferActive(true);
            var (lit, back) = RecordAround(pipeline, folder, "alt-tab", () => pipeline.WatchWindow(null, "explorer"), () => pipeline.WindowCopied);
            why = Judge("alt-tab", lit, back, maxBlack: 0, screenDark: false, output);
            bool layerGone = Look(null, "explorer", () => !pipeline.GameLayerShown, 3);
            int after = CanvasColours(pipeline, folder);
            output.WriteLine($"left the game: the layer gone {layerGone}, the window copied {pipeline.WindowCopied}, {after} colours, notice {pipeline.CaptureNotice ?? "none"}");
            why ??= !layerGone ? "the game layer stayed after the game was left"
                : !pipeline.WindowCopied || after <= 1 || pipeline.CaptureNotice != null ? "the window was not recorded again" : null;
        }
        if (why == null)
        {
            bool backIn = Look(inFront, exe, () => pipeline.GameLayerShown, 20);
            Thread.Sleep(1500);
            if (!backIn || pipeline.WindowCopied)
                why = "back in the game: the window is still copied under it";
            else
            {
                pipeline.SetBufferActive(true);
                var (lit, back) = RecordAround(pipeline, folder, "hook-lost", pipeline.DropGameLayerHookForTest, () => pipeline.WindowCopied);
                why = Judge("hook lost", lit, back, maxBlack: WindowStartFrames, screenDark: false, output);
            }
        }
        output.WriteLine(why == null ? "scene ok" : $"scene: FAIL {why}");
        return why == null ? 0 : 1;
    }

    /// <summary>
    /// Black frames allowed while Windows starts capturing the window again (its first picture comes on its own thread:
    /// one frame later, measured three times at 30 fps; a few when the PC is busy).
    /// </summary>
    const int WindowStartFrames = 4;

    /// <summary>
    /// --compare-copy &lt;seconds&gt;: the game's picture showing, four phases of that length in turn, the capture under
    /// it (the screen, One app's window) on as before 1.1.1 or not; <paramref name="look"/> is the engine's look that
    /// applies it. Each says its times (for a GPU sampler outside the process), the frames lagged and skipped in it, and
    /// Kairos's CPU time.
    /// </summary>
    static void CompareCopy(CapturePipeline pipeline, Action look, Func<bool> copiedNow, int seconds, TextWriter output)
    {
        pipeline.SetBufferActive(true);
        using var self = Process.GetCurrentProcess();
        foreach (bool copied in new[] { false, true, false, true })
        {
            pipeline.KeepCaptureUnder = copied;
            look();
            Thread.Sleep(1000); // the copy starts or lets go
            var before = pipeline.FrameCounts();
            self.Refresh();
            var cpu = self.TotalProcessorTime;
            var from = DateTime.Now;
            Thread.Sleep(seconds * 1000);
            var after = pipeline.FrameCounts();
            self.Refresh();
            double cpuMs = (self.TotalProcessorTime - cpu).TotalMilliseconds;
            output.WriteLine(FormattableString.Invariant(
                $"phase {(copied ? "copied" : "not-copied")} {from:HH:mm:ss.fff} {DateTime.Now:HH:mm:ss.fff} the capture under the game on {copiedNow()}, lagged {after.Lagged - before.Lagged} of {after.Rendered - before.Rendered}, skipped {after.Skipped - before.Skipped} of {after.Encoded - before.Encoded}, cpu {cpuMs:F0} ms"));
        }
        pipeline.KeepCaptureUnder = false;
        look();
    }

    /// <summary>The screen's lit share before any game (<see cref="ScreenCheck.LitShare"/>): a dark one cannot show a black frame.</summary>
    static double? ScreenLit(CapturePipeline pipeline)
    {
        var (w, h) = pipeline.Base;
        return ScreenCheck.LookLit(w, h).GetAwaiter().GetResult();
    }

    /// <summary>
    /// A hooked test game whose picture shows: the screen under it must not be copied (libobs lets its duplication go).
    /// Then, while recording, the game closes: libobs's "unhooked" signal alone (no once-a-second look runs) must bring the
    /// screen back, black only while the screen copy starts: one frame, a few when starting it holds libobs's graphics
    /// thread (the game's picture is gone at once; OBS's game capture stays black). Null when all hold, else why not.
    /// </summary>
    static string? HookedGame(CapturePipeline pipeline, string folder, TextWriter output, string window, double? screenLit)
    {
        Thread.Sleep(1500); // the screen capture lets its duplication go on its next frame
        bool copiedUnder = pipeline.ScreenCopied;
        output.WriteLine($"hooked game: the screen copied under its picture {copiedUnder}");
        if (copiedUnder)
            return "the screen is still copied under the game's picture";
        if (!pipeline.SetBufferActive(true))
            return $"could not start the replay ({pipeline.LastError})";
        bool screenDark = screenLit is not { } seen || seen < 0.05;
        if (screenDark)
            output.WriteLine($"the screen alone is dark ({screenLit:P1}): a black frame cannot be told from it");
        IntPtr game = FindWindowW(WindowTarget.ClassName(window), WindowTarget.Title(window));
        if (game == IntPtr.Zero)
            return "the game window is not found";
        // Alt-tabbed out to the desktop: Full screen records the screen again, with no black (the owner, 2026-12-01); back
        // in the game, its hook is taken again (with no new helper: GamesGameScene counts them).
        var (left, leftBack) = RecordAround(pipeline, folder, "alt-tab", () =>
        {
            pipeline.WatchGame(null, "explorer"); // the window in front changed: the screen copied under the game's picture
            Thread.Sleep(150);
            pipeline.WatchGame(null, "explorer"); // the engine's look 150 ms later: the hook let go
        }, () => pipeline.ScreenCopied);
        if (Judge("alt-tabbed out", left, leftBack, maxBlack: 0, screenDark, output) is { } outWhy)
            return outWhy;
        if (pipeline.GameHooked)
            return "alt-tabbed out, the game is still recorded";
        bool backIn = false;
        for (int i = 0; i < 20 && !backIn; i++)
        {
            pipeline.WatchGame(null, WindowTarget.ExeName(window));
            Thread.Sleep(250);
            backIn = pipeline.GameHooked;
        }
        pipeline.WatchGame(null, WindowTarget.ExeName(window));
        Thread.Sleep(1500); // the screen copy lets its duplication go on its next frame
        output.WriteLine($"alt-tab: back in the game, hooked again {backIn}, the screen copied under it {pipeline.ScreenCopied}");
        if (!backIn || pipeline.ScreenCopied)
            return !backIn ? "back in the game, its hook is not taken again" : "back in the game, the screen is still copied under it";
        var (closed, closedBack) = RecordAround(pipeline, folder, "close", () => PostMessageW(game, WmClose, IntPtr.Zero, IntPtr.Zero),
            () => pipeline.ScreenCopied);
        return Judge("game closed", closed, closedBack, maxBlack: 4, screenDark, output);
    }

    /// <summary>
    /// Records 1.5 s, does <paramref name="act"/>, waits (5 s at most) for the capture under the game to be on again
    /// (<paramref name="copied"/>), records 1.5 s more: each frame's lit share, and how long it took (-1: never).
    /// </summary>
    static (List<double>? Lit, long BackMs) RecordAround(CapturePipeline pipeline, string folder, string name, Action act, Func<bool> copied)
    {
        string? recorded = null;
        using var stopped = new SemaphoreSlim(0);
        Action<string, double, IReadOnlyList<string>> onStopped = (path, _, _) =>
        {
            recorded = path;
            stopped.Release();
        };
        pipeline.RecordingStopped += onStopped;
        try
        {
            if (!pipeline.ToggleRecording(Path.Combine(folder, name + ".mp4")))
                return (null, -1);
            Thread.Sleep(1500);
            var clock = Stopwatch.StartNew();
            act();
            long back = -1;
            while (back < 0 && clock.ElapsedMilliseconds < 5000)
            {
                if (copied())
                    back = clock.ElapsedMilliseconds;
                else
                    Thread.Sleep(2);
            }
            Thread.Sleep(1500);
            pipeline.ToggleRecording();
            stopped.Wait(TimeSpan.FromSeconds(15));
            return (recorded != null ? FrameLitShares(recorded) : null, back);
        }
        finally
        {
            pipeline.RecordingStopped -= onStopped;
        }
    }

    /// <summary>The screen came back, and at most <paramref name="maxBlack"/> frames were black, in a row; null when so.</summary>
    static string? Judge(string what, List<double>? lit, long back, int maxBlack, bool screenDark, TextWriter output)
    {
        if (lit is not { Count: > 30 })
            return $"{what}: the recording could not be read";
        var black = Enumerable.Range(0, lit.Count).Where(i => ScreenCheck.IsBlack(lit[i])).ToList();
        output.WriteLine($"{what}: the capture under the game on again after {back} ms; {lit.Count} frames, black {black.Count}" +
                         (black.Count > 0 ? " (" + string.Join(", ", black) + ")" : "") + FormattableString.Invariant($", darkest {lit.Min():P1}"));
        bool inARow = black.Count == 0 || black[^1] - black[0] == black.Count - 1;
        return back < 0 ? $"{what}: the screen never came back"
            : !screenDark && (black.Count > maxBlack || !inARow) ? $"{what}: {black.Count} black frames (at most {maxBlack}, in a row)"
            : null;
    }

    /// <summary>Each frame's lit share (<see cref="ScreenCheck.LitShare"/>) in a small copy of the clip, decoded as the editor plays it.</summary>
    static List<double> FrameLitShares(string path)
    {
        const int W = 64, H = 36;
        using var clip = new Share.ClipPlayback(path, W, H);
        var bgra = new byte[W * H * 4];
        var shares = new List<double>();
        while (clip.NextPicture())
        {
            clip.CopyPicture(bgra);
            shares.Add(ScreenCheck.LitShare(new ScreenshotFrame(bgra, W, H)));
        }
        return shares;
    }
}
