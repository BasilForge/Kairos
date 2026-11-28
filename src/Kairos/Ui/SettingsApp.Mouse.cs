using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Kairos.Ui;

/// <summary>
/// Kairos.exe --perf mouse &lt;fixtures&gt; &lt;folder&gt; &lt;lang&gt; &lt;width&gt;x&lt;height&gt;: the walk (<see cref="PerfWalk"/>) with what it cannot see by
/// itself, since it presses through UI Automation, at one window size: whether the mouse reaches each control (nothing lies over
/// it, Windows does not take it for the title bar), whether its press arrives, whether texts lie over each other or are cut, and
/// a picture of the window at each stop, in the folder. Meant for run-hidden's own desktop: only there does the window stand where
/// the mouse's search can find it; on any other desktop it stays off screen and real presses are not tried.
/// </summary>
public static partial class SettingsApp
{
    static MouseWalk? MouseCheck;

    /// <summary>Only the areas with this in their name (the whole walk takes minutes).</summary>
    static readonly string? MouseOnly = Environment.GetEnvironmentVariable("KAIROS_MOUSE_ONLY");

    /// <summary>KAIROS_FEEL_VISIBLE: on the real screen, which its owner asked for (frames as that screen shows them).</summary>
    static readonly bool FeelVisible = Environment.GetEnvironmentVariable("KAIROS_FEEL_VISIBLE") == "1";

    static void Pause(double seconds) => WaitUntil(() => false, seconds);

    static int PerfMouse(string fixtures, string folder, string language, string size)
    {
        Directory.CreateDirectory(folder);
        var parts = size.Split('x');
        return PerfWalk(fixtures, Path.Combine(folder, $"walk-{language}-{size}.txt"), language, (folder, double.Parse(parts[0]), double.Parse(parts[1])));
    }

    /// <summary>A motion that never started or never settled: the FEEL run ends with exit code 1.</summary>
    static bool _feelFailed;

    /// <summary>The longest piece of the window thread's work (over 4 ms) during the last <see cref="FeelMotion"/>, in ms.</summary>
    static double _feelBusiest;

    /// <summary>
    /// How long the last <see cref="FeelMotion"/>'s start took before it returned, in ms: the press's own handler and what it ran
    /// at once (a look switch's ApplyLook, a click sent on the window's thread), which no dispatcher hook sees.
    /// </summary>
    static double _feelAnswered;

    /// <summary>The window thread's longest work in the last motion, its start's own included.</summary>
    static double FeelWork => Math.Max(_feelAnswered, _feelBusiest);

    /// <summary>
    /// One motion: how long until it answers, how many frames the screen got while it moved, how even they were. A motion
    /// that never starts, or never settles, is a failure, not a measurement (WPF's idle frames would read as a smooth one).
    /// </summary>
    /// <param name="started">The motion asked for has begun (by default: a spring moves).</param>
    /// <param name="finished">The motion is over (by default: no spring moves).</param>
    static (double Worst, bool Moved) FeelMotion(string what, Action start, Func<bool>? started = null, Func<bool>? finished = null)
    {
        var gaps = new List<double>();
        long last = 0;
        var lastTime = TimeSpan.MinValue;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        void OnFrame(object? sender, EventArgs e)
        {
            // WPF can tell the same frame twice: one frame per RenderingTime.
            var time = ((RenderingEventArgs)e).RenderingTime;
            if (time == lastTime)
                return;
            lastTime = time;
            long now = clock.ElapsedTicks;
            if (last != 0)
                gaps.Add((now - last) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
            last = now;
        }
        System.Windows.Media.CompositionTarget.Rendering += OnFrame;
        // What held the window's thread while it moved: every piece of work over 4 ms, by name and the frame it fell in,
        // and the garbage collections (a late frame with none of these came from the drawing side, not this thread).
        var hooks = Dispatcher.CurrentDispatcher.Hooks;
        var begun = new Dictionary<DispatcherOperation, long>();
        var held = new List<(int Frame, double Ms, string Name)>();
        void OnBegin(object? sender, DispatcherHookEventArgs e) => begun[e.Operation] = clock.ElapsedTicks;
        void OnEnd(object? sender, DispatcherHookEventArgs e)
        {
            if (!begun.Remove(e.Operation, out long from))
                return;
            double ms = (clock.ElapsedTicks - from) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            if (ms > 4)
                held.Add((gaps.Count, ms, $"{e.Operation.Priority} {OperationName(e.Operation)}"));
        }
        hooks.OperationStarted += OnBegin;
        hooks.OperationCompleted += OnEnd;
        hooks.OperationAborted += OnEnd;
        int[] gcBefore = [GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2)];
        var pausedBefore = GC.GetTotalPauseDuration();
        long allocatedBefore = GC.GetTotalAllocatedBytes();
        start();
        double page = _feelAnswered = clock.Elapsed.TotalMilliseconds;
        bool moved = WaitUntil(started ?? (() => Spring.MovingNow > 0), 0.5);
        if (!WaitUntil(finished ?? (() => Spring.MovingNow == 0), 5))
        {
            Console.WriteLine($"FEEL FAIL {what}: still moving after 3 s: {Spring.MovingWho}");
            _feelFailed = true;
        }
        double done = clock.Elapsed.TotalMilliseconds;
        Settle();
        double settled = clock.Elapsed.TotalMilliseconds;
        System.Windows.Media.CompositionTarget.Rendering -= OnFrame;
        hooks.OperationStarted -= OnBegin;
        hooks.OperationCompleted -= OnEnd;
        hooks.OperationAborted -= OnEnd;
        string gc = $"gc {GC.CollectionCount(0) - gcBefore[0]}/{GC.CollectionCount(1) - gcBefore[1]}/{GC.CollectionCount(2) - gcBefore[2]}"
            + FormattableString.Invariant($" paused {(GC.GetTotalPauseDuration() - pausedBefore).TotalMilliseconds:F1} ms, allocated {(GC.GetTotalAllocatedBytes() - allocatedBefore) / 1048576.0:F0} MB");
        _feelBusiest = held.Count == 0 ? 0 : held.Max(h => h.Ms);
        Console.WriteLine($"HELD {what}: {gc}; " + string.Join("; ", held.OrderByDescending(h => h.Ms).Take(6)
            .Select(h => FormattableString.Invariant($"#{h.Frame} {h.Ms:F0} ms {h.Name}"))));
        if (!moved)
        {
            Console.WriteLine($"FEEL FAIL {what}: nothing moved");
            _feelFailed = true;
            return (0, false);
        }
        // Which frames came late: the first ones (the page being made and drawn once) or any (something else on the thread).
        var late = gaps.Select((gap, index) => (gap, index)).Where(g => g.gap > 8).Select(g => FormattableString.Invariant($"#{g.index}:{g.gap:F0}"));
        string lateText = string.Join(" ", late);
        gaps.Sort();
        double P(double q) => gaps.Count == 0 ? 0 : gaps[Math.Min(gaps.Count - 1, (int)(q * gaps.Count))];
        double worst = gaps.Count > 0 ? gaps[^1] : 0;
        Console.WriteLine(FormattableString.Invariant(
            $"FEEL {what,-24} press answered {page,5:F0} ms, moving {done,5:F0} ms, settled {settled,5:F0} ms, frames {gaps.Count,3} ({gaps.Count / Math.Max(0.001, done / 1000):F0} a second) p50 {P(0.5),5:F1} p90 {P(0.9),5:F1} worst {worst,5:F1} late {lateText}"));
        return (worst, true);
    }

    /// <summary>The code a piece of the window's work runs (shared with the full-screen motion's log).</summary>
    static string OperationName(DispatcherOperation op) => FullScreenMotion.OperationName(op);

    /// <summary>The wheel on the plainest long page (General): the same notches as the Library's, to tell its cost from WPF's own.</summary>
    static void FeelPageScroll(MainWindow window)
    {
        window.ShowPage("general");
        Pause(1);
        if (window.FindName("Scroller") is not SmoothScroller scroller || scroller.ScrollableHeight <= 0)
        {
            Console.WriteLine("FEEL General: nothing to scroll");
            return;
        }
        Console.WriteLine($"FEEL General: {scroller.ScrollableHeight:F0} px to scroll");
        foreach (var (name, delta) in new[] { ("General wheel down", -120), ("General wheel up", 120), ("General wheel down again", -120), ("General wheel up again", 120) })
        {
            MouseCheck?.HoverOver(scroller);
            Pause(0.12);
            int sent = 0;
            var timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(70) };
            timer.Tick += (_, _) =>
            {
                scroller.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, delta) { RoutedEvent = UIElement.MouseWheelEvent });
                if (++sent == 6)
                    timer.Stop();
            };
            FeelMotion(name, () => timer.Start(), () => sent > 0, () => sent == 6 && Spring.MovingNow == 0);
            Pause(0.6);
        }
    }

    /// <summary>
    /// KAIROS_FEEL_MANY (a Library of hundreds of clips): the wheel down and up the Library, a notch every 70 ms as a hand
    /// turns it, and the pointer passing over one card after another (2026-11-11: the owner felt the scrolling catch).
    /// </summary>
    static void FeelLibrary(MainWindow window)
    {
        WaitUntil(() => window.Library.Items.Count > 100, 10);
        Pause(2); // the first cards' pictures
        var scroller = Descendants(window.ClipsHost).OfType<SmoothScroller>().FirstOrDefault(s => s.IsVisible);
        if (scroller == null)
        {
            Console.WriteLine("FEEL FAIL Library: no scroller");
            _feelFailed = true;
            return;
        }
        Console.WriteLine($"FEEL Library: {window.Library.Items.Count} clips, {scroller.ScrollableHeight:F0} px to scroll");
        // What the scrolling allocates, by type (the runtime's allocation ticks, one per ~100 KB).
        using var allocations = new AllocationTally();
        foreach (var (name, delta) in new[] { ("wheel down", -120), ("wheel up", 120), ("wheel down again", -120), ("wheel up again", 120) })
        {
            MouseCheck?.HoverOver(scroller); // the pointer is over the list before the wheel turns
            Pause(0.12);
            int sent = 0;
            var timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(70) };
            timer.Tick += (_, _) =>
            {
                scroller.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, delta) { RoutedEvent = UIElement.MouseWheelEvent });
                if (++sent == 12)
                    timer.Stop();
            };
            FeelMotion(name, () => timer.Start(), () => sent > 0, () => sent == 12 && Spring.MovingNow == 0);
            Pause(0.6);
        }
        Console.WriteLine("ALLOC while the wheel scrolled: " + allocations.Top(12));
        // The pointer over one card after another (each card plays its clip while the pointer rests on it).
        var cards = Descendants(window.ClipsHost).OfType<Fitted>().Where(f => f.IsVisible).Take(8).ToList();
        int at = 0;
        var walk = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(250) };
        walk.Tick += (_, _) =>
        {
            if (at < cards.Count)
                MouseCheck?.HoverOver(cards[at]);
            if (++at >= cards.Count)
                walk.Stop();
        };
        FeelMotion("pointer over the cards", () => walk.Start(), () => true, () => at >= cards.Count && Spring.MovingNow == 0);
        Pause(0.6);
        // How a card looks in each of its states, for a person to check (its pieces are made only when they show).
        if (cards.Count > 1 && cards[0].DataContext is ClipItem first && cards[1].DataContext is ClipItem second)
        {
            MouseCheck?.HoverOver(cards[0]);
            Pause(0.5);
            MouseCheck?.Shot("library card hovered");
            first.IsSelected = true;
            second.IsRenaming = true;
            MouseCheck?.HoverOver(window.ClipsHost);
            Pause(0.5);
            MouseCheck?.Shot("library card chosen and one renamed");
            second.IsRenaming = false;
            first.IsSelected = false;
            Pause(0.3);
        }
        // KAIROS_FEEL_HOLD=s: the Library stays up that long, for a real pointer to try it.
        if (int.TryParse(Environment.GetEnvironmentVariable("KAIROS_FEEL_HOLD"), out int hold))
        {
            Console.WriteLine("FEEL HOLD " + hold);
            Pause(hold);
        }
    }

    /// <summary>The runtime's allocation ticks (about one per 100 KB allocated), summed by type and the thread that allocated.</summary>
    sealed class AllocationTally : System.Diagnostics.Tracing.EventListener
    {
        readonly Dictionary<string, long> _bytes = [];

        protected override void OnEventSourceCreated(System.Diagnostics.Tracing.EventSource source)
        {
            if (source.Name == "Microsoft-Windows-DotNETRuntime")
                EnableEvents(source, System.Diagnostics.Tracing.EventLevel.Verbose, (System.Diagnostics.Tracing.EventKeywords)0x1 /* GC */);
        }

        protected override void OnEventWritten(System.Diagnostics.Tracing.EventWrittenEventArgs e)
        {
            if (e.EventName?.StartsWith("GCAllocationTick", StringComparison.Ordinal) != true || e.Payload == null)
                return;
            int type = e.PayloadNames!.IndexOf("TypeName"), amount = e.PayloadNames.IndexOf("AllocationAmount64");
            string name = type >= 0 ? e.Payload[type]?.ToString() ?? "?" : "?";
            long bytes = amount >= 0 ? Convert.ToInt64(e.Payload[amount]) : 100_000;
            string key = $"{name} (thread {e.OSThreadId})";
            lock (_bytes)
                _bytes[key] = _bytes.GetValueOrDefault(key) + bytes;
        }

        public string Top(int count)
        {
            lock (_bytes)
                return string.Join("; ", _bytes.OrderByDescending(p => p.Value).Take(count).Select(p => FormattableString.Invariant($"{p.Value / 1048576.0:F1} MB {p.Key}")));
        }
    }

    /// <summary>How a press on the side bar and a clip opened from its card feel: when they answer, how many frames, how even.</summary>
    static int WalkFeel(MainWindow window)
    {
        Pause(1);
        // KAIROS_FEEL_EDITOR: only the way into the editor and back (FeelEditor).
        if (Environment.GetEnvironmentVariable("KAIROS_FEEL_EDITOR") != null)
        {
            (window.Left, window.Top) = (window.Left + 400, window.Top + 200); // room to grow on every side, as in the middle of a screen
            window.ShowPage("clips");
            window.Library.Refresh();
            Pause(2);
            if (window.Library.Items.FirstOrDefault(i => i.Kind == Engine.ClipKind.Video) is { } only)
                FeelEditor(window, only);
            else
                _feelFailed = true;
            Environment.Exit(_feelFailed ? 1 : 0);
            return _feelFailed ? 1 : 0;
        }
        var nav = Descendants(window.FindName("Nav") as DependencyObject).OfType<RadioButton>().ToList();
        var worstGap = new List<double>();
        foreach (var round in new[] { "first", "second", "third" })
            foreach (var choice in nav)
            {
                if (choice.IsChecked == true)
                    continue;
                MouseCheck?.HoverOver(choice); // as a hand does: the pointer comes over the item, then presses it
                Pause(0.12);
                var (worst, moved) = FeelMotion($"{round} {choice.Name}", () => choice.IsChecked = true);
                if (round != "first" && moved)
                    worstGap.Add(worst);
                Pause(0.25);
            }
        if (worstGap.Count > 0)
            Console.WriteLine(FormattableString.Invariant($"FEEL worst frame after the first round: {worstGap.Max():F1} ms, average of worsts {worstGap.Average():F1} ms"));
        // A clip opened and closed leaves nothing running: the window's thread rests and answers at once.
        void Idle(string when)
        {
            Pause(1);
            using var self = System.Diagnostics.Process.GetCurrentProcess();
            var cpu = self.TotalProcessorTime;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Pause(3);
            self.Refresh();
            double used = (self.TotalProcessorTime - cpu).TotalMilliseconds / clock.Elapsed.TotalMilliseconds * 100;
            clock.Restart();
            Settle();
            Console.WriteLine(FormattableString.Invariant($"FEEL {when}: {used:F1}% of one core, the lowest priority answers in {clock.Elapsed.TotalMilliseconds:F1} ms; refresh driver {RefreshDriver.Shown} shown, {RefreshDriver.Unseen} unseen, running {RefreshDriver.Running}"));
        }
        window.ShowPage("clips");
        window.Library.Refresh();
        Idle("Library, nothing opened yet");
        if (Environment.GetEnvironmentVariable("KAIROS_FEEL_MANY") != null)
        {
            FeelPageScroll(window);
            window.ShowPage("clips");
            Pause(0.5);
            FeelLibrary(window);
        }
        if (window.Library.Items.FirstOrDefault(i => i.Kind == Engine.ClipKind.Video) is not { } clip)
        {
            Console.WriteLine("FEEL FAIL open from its card: the Library shows no clip");
            Environment.Exit(1);
            return 1;
        }
        // The clip from its card, the way a person opens it: the mouse comes over its picture and presses it; the player grows
        // out of the picture and goes back into it. Right after the Library, while the card is where the mouse is.
        if (Descendants(window).OfType<Fitted>().FirstOrDefault(f => f.IsVisible && f.DataContext == clip) is { } picture)
        {
            for (int i = 1; i <= 3; i++)
            {
                MouseCheck?.HoverOver(picture);
                Settle();
                FeelMotion($"open from its card {i}", () => window.Library.PlayCommand.Execute(clip), () => window.VideoLayer.WithCard);
                Pause(0.6);
                FeelMotion($"back into its card {i}", () => window.VideoLayer.CloseForPerf(), () => window.VideoLayer.WithCard);
                Pause(0.6);
            }
            // Once more with the mouse away on the page's head (as the keyboard opens it): it still grows from its own card.
            MouseCheck?.HoverOver(((Pages.ClipsPage)window.ClipsHost.Content).Head);
            Settle();
            FeelMotion("open from its card 4 (mouse away)", () => window.Library.PlayCommand.Execute(clip), () => window.VideoLayer.WithCard);
            Pause(0.6);
            FeelMotion("back into its card 4", () => window.VideoLayer.CloseForPerf(), () => window.VideoLayer.WithCard);
            Pause(0.6);
        }
        else
        {
            Console.WriteLine("FEEL FAIL open from its card: its picture is not on the page");
            _feelFailed = true;
        }
        window.ShowVideo(clip);
        Idle("player open");
        window.VideoLayer.Hide();
        Idle("player closed");
        FeelEditor(window, clip);
        if (window.OpenEditor(clip.Path, false, Edit.EditorMode.Library, new RenderCaptionMaker(true, false)) != null)
        {
            Idle("editor open");
            window.CloseEditorNow();
            Idle("editor closed");
        }
        Environment.Exit(_feelFailed ? 1 : 0);
        return _feelFailed ? 1 : 0;
    }

    /// <summary>
    /// The editor opened from the Library, switched between its looks and left (owner 2026-11-20: smooth from the Library to the
    /// editor, between Advanced and Simple, and back): each step's work on the window's thread, and the Library's cards after it
    /// as they were before (back from the editor they came out too big, cut at the window's edge).
    /// </summary>
    static void FeelEditor(MainWindow window, ClipItem clip)
    {
        var page = (Pages.ClipsPage)window.ClipsHost.Content;
        string Cards()
        {
            var grid = Descendants(page.List).OfType<CardGrid>().FirstOrDefault(g => g.IsVisible);
            var card = grid == null ? null : Descendants(grid).OfType<LaterCard>().FirstOrDefault();
            return FormattableString.Invariant(
                $"window {window.ActualWidth:F0}x{window.ActualHeight:F0}, list {page.List.ActualWidth:F0}, {window.Library.Columns} across, a line {grid?.ActualWidth:F0} wide, a card {card?.ActualWidth:F0}");
        }
        Pause(0.5);
        string before = Cards();
        MouseCheck?.Shot("library before the editor");
        Edit.EditorView? editor = null;
        var film = MouseCheck?.Film("editor enter", 900);
        var corners = FeelVisible ? MouseCheck?.ScreenFilm("editor enter", 900) : null;
        FeelMotion("editor enter", () => editor = window.OpenEditor(clip.Path, false, Edit.EditorMode.Library, new RenderCaptionMaker(true, false)));
        if (editor == null)
        {
            Console.WriteLine("FEEL FAIL editor enter: it did not open");
            _feelFailed = true;
            return;
        }
        Pause(1);
        film?.Wait();
        corners?.Wait();
        string during = Cards();
        for (int i = 0; i < 4; i++)
        {
            var to = editor.Model.IsSimple ? Edit.EditorLook.Advanced : Edit.EditorLook.Simple;
            FeelMotion($"look switch to {to}", () => editor.Model.EditorLayout = to);
            Pause(0.4);
        }
        film = MouseCheck?.Film("editor leave", 900);
        FeelMotion("editor leave", () => window.CloseEditorNow(), () => true);
        Pause(1);
        film?.Wait();
        string after = Cards();
        MouseCheck?.Shot("library after the editor");
        bool same = before == after;
        Console.WriteLine($"FEEL {(same ? "" : "FAIL ")}library cards after the editor: before {before}; while it was open {during}; after {after}");
        _feelFailed |= !same;
        // The same change of size by hand, without the editor.
        (double w0, double h0) = (window.Width, window.Height);
        (window.Width, window.Height) = (1760, 990);
        Pause(1);
        string bigger = Cards();
        (window.Width, window.Height) = (w0, h0);
        Pause(1);
        string back = Cards();
        bool kept = back == before;
        Console.WriteLine($"FEEL {(kept ? "" : "FAIL ")}library cards after the window was made bigger and back: bigger {bigger}; back {back}");
        _feelFailed |= !kept;
    }

    /// <summary>The real window (off screen, on the card), each page and the player and the editor, at each size: its true pictures, in the folder.</summary>
    static int WalkShots(MainWindow window, string video, string picture, string folder)
    {
        (double, double)[] sizes = [(1400.0, 900.0), (1100.0, 700.0), (860.0, 580.0), (1920.0, 1040.0), (2560.0, 1400.0), (1600.0, 700.0)];
        // KAIROS_SHOTS_ONE: the first size only (a quick look).
        foreach (var (width, height) in Environment.GetEnvironmentVariable("KAIROS_SHOTS_ONE") != null ? sizes[..1] : sizes)
        {
            var shots = new MouseWalk(window, folder, width, height);
            Settle();
            foreach (string page in PerfPages)
            {
                window.ShowPage(page);
                Pause(0.7);
                shots.Shot("page " + page);
            }
            window.ShowPage("clips");
            window.Library.Refresh();
            Pause(0.4);
            if (window.Library.Items.FirstOrDefault(i => i.Kind == Engine.ClipKind.Video) is { } clip)
            {
                window.ShowVideo(clip);
                Pause(1);
                shots.Shot("player");
                Console.WriteLine($"SHOTS {width}x{height} player {window.VideoLayer.PictureOnScreen}");
                window.VideoLayer.ShowControlsForPicture();
                Pause(0.6);
                shots.Shot("player bar");
                window.VideoLayer.Hide();
                Settle();
            }
            window.ShowPicture(picture);
            Pause(0.8);
            shots.Shot("picture viewer");
            window.PictureLayer.Hide();
            Settle();
            var share = window.ShowShare(video);
            WaitUntil(() => share.Filmstrip.Count > 0, 5);
            Pause(0.6);
            shots.Shot("share");
            if (width == 1400)
                foreach (var platform in Enum.GetValues<Engine.Share.SharePlatform>())
                {
                    share.Platform = platform;
                    Pause(0.6);
                    shots.Shot("share " + platform);
                }
            share.Close();
            Settle();
            if (window.OpenEditor(video, false, Edit.EditorMode.Library, new RenderCaptionMaker(true, false)) is { } editor)
            {
                (window.Width, window.Height) = (width, height);
                Pause(1.2);
                shots.Shot("editor");
                Console.WriteLine($"SHOTS {width}x{height} editor {editor.PictureOnScreen} card={editor.OnCard}");
                var m = editor.Model;
                var sample = AddSampleItems(m);
                Pause(0.6);
                shots.Shot("editor sample");
                m.Select(sample.Title);
                Pause(0.5);
                shots.Shot("editor text");
                m.SelectPart(0);
                Pause(0.5);
                shots.Shot("editor part");
                m.ModeDoneCommand.Execute(null);
                window.CloseEditorNow();
                Settle();
            }
            (window.Width, window.Height) = (width, height);
        }
        Environment.Exit(0);
        return 0;
    }

    /// <summary>
    /// Every tile of Advanced's library pressed where a hand presses it (KAIROS_MOUSE_ONLY=library tiles), on a clip cut in two
    /// with the playhead on the cut: what the press changed in the edit and how much of the picture changed, then undone. A tile
    /// that opens a file picker or records is left out. Written for the report "I press effects, filters and transitions and
    /// nothing happens" (2026-11-22): each line says whether the press came, what it made and whether anything showed.
    /// </summary>
    static void LibraryTileChecks(MainWindow window, string video)
    {
        void Line(string control, bool ok, string detail) => Walked.Add(new WalkLine("library tiles", control, "check", (ok ? "ok: " : "FAIL ") + detail));
        if (MouseCheck is not { } mouse || window.OpenEditor(video, false, Edit.EditorMode.Library, new RenderCaptionMaker(true, false)) is not { } editor)
        {
            Line("open", false, "the editor did not open");
            return;
        }
        var m = editor.Model;
        m.EditorLayout = Edit.EditorLook.Advanced;
        Pause(1.5);
        // Two parts with the playhead a little into the second: a transition has its cut, and what starts at the playhead is
        // a moment in, as a person's playhead is.
        m.PlayheadOutput = m.Project.Duration / 2;
        m.SplitCommand.Execute(null);
        m.ClearChoice();
        m.PlayheadOutput = m.Project.Duration / 2 + 0.3;
        Pause(1.5);

        // The picture as drawn: each pixel's colour, to tell how much of it a press changed.
        byte[] Picture()
        {
            var image = editor.Picture;
            int w = Math.Max(1, (int)image.ActualWidth), h = Math.Max(1, (int)image.ActualHeight);
            var shot = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            shot.Render(image);
            var pixels = new byte[w * h * 4];
            shot.CopyPixels(pixels, w * 4, 0);
            return pixels;
        }
        static double Changed(byte[] a, byte[] b)
        {
            if (a.Length != b.Length || a.Length == 0)
                return 1;
            int changed = 0;
            for (int i = 0; i < a.Length; i += 4)
                if (Math.Abs(a[i] - b[i]) + Math.Abs(a[i + 1] - b[i + 1]) + Math.Abs(a[i + 2] - b[i + 2]) > 24)
                    changed++;
            return changed / (a.Length / 4.0);
        }
        static string Summary(Engine.Edit.EditProject p) =>
            $"items [{string.Join(" ", p.Items.GroupBy(i => i is Engine.Edit.EffectItem e ? "Effect:" + e.Kind : i.GetType().Name.Replace("Item", "")).Select(g => g.Key + "×" + g.Count()))}] " +
            $"look {p.Look} parts [{string.Join(" | ", p.Kept.Select(k => $"{k.Look} {k.Transition} speed {k.Speed:0.##} hold {k.Hold:0.#}"))}]";

        var library = editor.Library!;
        var kinds = Edit.LibraryTabs.For(m.IsPicture);
        for (int t = 0; t < kinds.Count; t++)
        {
            var tab = kinds[t];
            bool tabPressed = mouse.Click(library.Tabs[t]);
            if (!tabPressed)
                m.LibraryTab = tab;
            Pause(1.2); // the tab's tile pictures are made 400 ms after a still is read
            if (library.Pane(tab) is not Edit.LibraryPane pane)
            {
                Line($"{tab}", false, "no tiles pane");
                continue;
            }
            mouse.Shot($"library tiles {tab}");
            int count = tab == Edit.LibraryTab.Stickers ? Math.Min(6, pane.Tiles.Count) : pane.Tiles.Count; // 200 stickers, one command
            for (int i = 0; i < count; i++)
            {
                if ((library.Pane(tab) as Edit.LibraryPane)?.Tiles.ElementAtOrDefault(i) is not { } tile)
                    break;
                string name = System.Windows.Automation.AutomationProperties.GetName(tile);
                if (tile.Command == m.PickCommand || tile.Command == m.RecordVoiceCommand)
                {
                    Walked.Add(new WalkLine("library tiles", $"{tab} / {name}", "check", "seen: left out (opens a file picker or records)"));
                    continue;
                }
                if (library.Flies && !library.FlyoutOpen) // a narrow window: the pane flies over the picture and shut on the last tile's press
                {
                    mouse.Click(library.Tabs[t]); // the open tab pressed again opens it again
                    Pause(0.3);
                    WaitUntil(() => Spring.MovingNow == 0, 2);
                }
                tile.BringIntoView();
                Pause(0.3);
                var before = m.Project;
                var mode = m.EditMode;
                string was = Summary(before);
                var picture = Picture();
                double at = m.PlayheadOutput;
                bool pressed = mouse.Click(tile);
                // The most the picture changed while what the tile put on plays once (up to two seconds) or shows at once.
                double shown = 0;
                for (var until = DateTime.UtcNow.AddSeconds(2.8); DateTime.UtcNow < until;)
                {
                    Pause(0.1);
                    shown = Math.Max(shown, Changed(picture, Picture()));
                }
                string now = Summary(m.Project);
                bool asked = m.ShowingIntro; // auto captions ask first
                bool made = !ReferenceEquals(before, m.Project) || m.EditMode != mode || asked;
                if (!made || shown < 0.002)
                    mouse.Shot($"library tiles {tab} {name}");
                Line($"{tab} / {name}", pressed && made,
                    FormattableString.Invariant($"{(pressed ? "pressed" : "press missed")}; ") +
                    (asked ? "the auto captions question opened" : made ? (was == now ? $"mode {mode} -> {m.EditMode}" : $"{was}  ->  {now}") : "the edit did not change") +
                    FormattableString.Invariant($"; picture changed {shown:P1} at most; playhead {at:0.00} -> {m.PlayheadOutput:0.00}"));
                // Back as it was for the next tile: a question answered Not now, a mode left, a text's typing ended, the change undone.
                if (asked)
                    m.NotNowCommand.Execute(null);
                if (m.EditMode != Edit.EditMode.None)
                    m.EditMode = Edit.EditMode.None;
                m.ClearChoice();
                Pause(0.2);
                if (!ReferenceEquals(before, m.Project))
                    m.UndoCommand.Execute(null);
                m.PlayheadOutput = m.Project.Duration / 2 + 0.3;
                Pause(0.6);
            }
        }
        window.CloseEditorNow();
        Settle();
    }

    /// <summary>
    /// The editor's own checks, by real presses where a hand would press: one player through ten look switches; no frame gap over
    /// 50 ms on a look switch or a sheet opening; each sheet docked beside the picture; an unfocused number field (the text's Place
    /// tab) that drags on its first press and lets go wherever the press ends; each tab of the Video page showing its sections; a
    /// double press on a track's name; a new empty text (by the tool rail and by the Add page) that goes when pressed away; Simple's
    /// play bar over the picture coming and going with the mouse; Advanced's tool rail; and what Simple's Text tile followed by a
    /// press in its sheet does (written down as seen).
    /// </summary>
    static void EditorChecks(MainWindow window, string video, string tracks)
    {
        void Line(string control, bool ok, string detail) => Walked.Add(new WalkLine("editor checks", control, "check", (ok ? "ok: " : "FAIL ") + detail));
        void Seen(string control, string detail) => Walked.Add(new WalkLine("editor checks", control, "check", "seen: " + detail));
        Edit.EditorView? Open(string clip, Edit.EditorLook look)
        {
            var opened = window.OpenEditor(clip, false, Edit.EditorMode.Library, new RenderCaptionMaker(true, false));
            if (opened != null)
                opened.Model.EditorLayout = look;
            Pause(1);
            return opened;
        }
        string Focused() => System.Windows.Input.Keyboard.FocusedElement?.GetType().Name ?? "nothing";
        if (MouseCheck is not { } mouse || Open(video, Edit.EditorLook.Advanced) is not { } editor)
        {
            Line("open", false, "the editor did not open");
            return;
        }
        var m = editor.Model;
        var sample = AddSampleItems(m);
        Pause(0.8);
        // A tab of Advanced's panel pressed where a hand presses it (by the model when the press misses): true when pressed.
        bool PressTab(Edit.InspectorTab tab)
        {
            var radio = Descendants(editor.FindName("PanelTabs") as DependencyObject).OfType<RadioButton>()
                .FirstOrDefault(r => r.IsVisible && System.Windows.Automation.AutomationProperties.GetName(r) == Kairos.App.Text.Get(Edit.EditorView.TabWord(tab)));
            bool pressed = radio != null && mouse.Click(radio);
            if (!pressed)
                m.Tab = tab;
            Settle();
            return pressed;
        }
        Rect Box(FrameworkElement e, Visual to) => e.TransformToAncestor(to).TransformBounds(new Rect(e.RenderSize));

        // The desktop's own frame pace: a plain spring that does nothing else (a test desktop is never composed, so its frames
        // come about ten a second whatever the window does; a frame gap is judged by the window thread's work instead).
        double dummy = 0;
        var plain = new Spring(v => dummy = v, 2300, 96);
        plain.Jump(0);
        var (pace, _) = FeelMotion("plain spring (the desktop's pace)", () => plain.To(1));
        static string Ms(IEnumerable<double> values) => string.Join(", ", values.Select(g => g.ToString("F0", System.Globalization.CultureInfo.InvariantCulture)));

        // One player: the same playback and picture through ten switches, each switch's frames and work measured.
        var (playback, source) = (editor.Playback, editor.PictureSource);
        var switches = new List<double>();
        var switchWork = new List<double>();
        for (int i = 0; i < 10; i++)
        {
            var to = m.IsSimple ? Edit.EditorLook.Advanced : Edit.EditorLook.Simple;
            var (worst, moved) = FeelMotion($"look switch {i + 1} to {to}", () => m.EditorLayout = to);
            if (moved)
                switches.Add(worst);
            switchWork.Add(FeelWork);
            Pause(0.3);
        }
        bool samePlayback = ReferenceEquals(playback, window.EditorNow?.Playback), sameSource = ReferenceEquals(source, editor.PictureSource);
        Line("10 look switches", samePlayback && sameSource && source != null,
            $"the same playback: {samePlayback}; the same picture source: {sameSource} ({source?.GetType().Name ?? "none"})");
        Line("look switch work (frames not judged on this desktop)", switches.Count == 10 && switchWork.Max() <= 50,
            FormattableString.Invariant($"{switches.Count} of 10 moved; window thread's longest work, the switch's own included {Ms(switchWork)} ms; frame gaps {Ms(switches)} ms (the desktop's own pace: {pace:F0} ms)"));

        // A switch starts with the picture where it was, then glides it to its new place (the same way in Arabic, where the host
        // reads right to left): its box just before a switch and as the switch begins (no frame between) are the same, and at rest
        // it is the new look's own.
        {
            Pause(0.5);
            var was = editor.PictureBox();
            m.EditorLayout = m.IsSimple ? Edit.EditorLook.Advanced : Edit.EditorLook.Simple;
            var begins = editor.PictureBox();
            Pause(0.8);
            var rests = editor.PictureBox();
            static bool Same(Rect a, Rect b) => Math.Abs(a.X - b.X) < 1 && Math.Abs(a.Y - b.Y) < 1 && Math.Abs(a.Width - b.Width) < 1 && Math.Abs(a.Height - b.Height) < 1;
            bool still = editor.PreviewArea.RenderTransform.Value.IsIdentity;
            Line("look switch glide", !was.IsEmpty && Same(was, begins) && !Same(begins, rests) && still,
                FormattableString.Invariant($"before {was}, as it begins {begins}, at rest {rests} (its own place: {still})"));
        }

        // A sheet opening, by its tile.
        m.EditorLayout = Edit.EditorLook.Simple;
        m.ClearChoice();
        Pause(0.5);

        // Add media (owner 2026-11-20): a press opens its menu over the tile, in the editor's direction: Add clip, then Add sound,
        // each opening its picker.
        {
            var tile = editor.AddMediaTile;
            bool pressed = tile != null && mouse.Click(tile);
            Pause(0.4);
            var menu = editor.AddMediaMenu;
            var items = menu?.Items.OfType<System.Windows.Controls.MenuItem>().ToList() ?? [];
            bool open = menu?.IsOpen == true;
            bool over = open && menu!.PointToScreen(new Point(0, menu.ActualHeight)).Y <= tile!.PointToScreen(new Point()).Y + 1;
            bool right = items.Count == 2 && items.All(i => ReferenceEquals(i.Command, m.PickCommand))
                && Equals(items[0].CommandParameter, Edit.PickKind.Video) && Equals(items[1].CommandParameter, Edit.PickKind.Sound);
            bool named = tile != null && System.Windows.Automation.AutomationProperties.GetName(tile) == App.Text.Get("editor.addMedia");
            bool way = menu?.FlowDirection == editor.FlowDirection;
            if (menu != null)
                menu.IsOpen = false;
            Pause(0.3);
            Line("add media menu", pressed && open && over && right && named && way,
                $"pressed {pressed}, open {open}, over its tile {over}, items {string.Join(" / ", items.Select(i => i.Header))}, named {named}, direction {menu?.FlowDirection}");
        }

        // Simple's play bar floats over the picture (owner 2026-11-20), as the clip viewer's: the mouse on the picture brings it,
        // centred on the picture's own bottom; something chosen on the picture sends it away, the mouse leaving the picture too,
        // and a move back onto it brings it back. Hidden, it stays in the Tab order. Each answer is read right
        // after its message: a posted message never moves the real cursor, and once the page is idle WPF asks the real cursor
        // where the mouse is (after any hit-test change), which here is off this window. The rule itself: EditorLookTests; the
        // rest while playing is the clip viewer's own pattern, not seen here.
        {
            m.ClearChoice();
            m.CloseSheet();
            Pause(0.5);
            var bar = editor.PlayOverlay;
            Rect box = Box(bar, editor), picture = Box(editor.PictureFrame, editor);
            if (bar.RenderTransform is TranslateTransform rise)
                box.Offset(-rise.X, -rise.Y); // its place at rest (the rise moves it while it comes and goes)
            bool placed = box.Top >= picture.Top && Math.Abs(picture.Bottom - box.Bottom - 16) < 1.5
                && Math.Abs((box.Left + box.Right) / 2 - (picture.Left + picture.Right) / 2) < 1.5;
            bool holds = ReferenceEquals(editor.PlayBar.Parent, editor.OverlayHost);
            bool tabbable = bar.Visibility == Visibility.Visible && !bar.IsHitTestVisible;
            bool shows = false, chosenAway = false, back = false, leftAway = false;
            if (mouse.At(editor.PictureFrame, 0.5, 0.35) is { } spot && m.Project.Items.FirstOrDefault() is { } item
                && editor.AddMediaTile is { } tile && mouse.At(tile) is { } away)
            {
                mouse.Send("move", spot);
                shows = bar.IsHitTestVisible;
                m.Select(item);
                chosenAway = !bar.IsHitTestVisible;
                m.ClearChoice();
                mouse.Send("move", away);
                leftAway = !bar.IsHitTestVisible;
                mouse.Send("move", spot + new Vector(5, 0));
                back = bar.IsHitTestVisible;
            }
            m.ClearChoice();
            m.CloseSheet();
            Pause(0.5);
            Line("play bar over the picture", shows && placed && holds && chosenAway && back && leftAway && tabbable,
                FormattableString.Invariant($"the mouse on the picture: shown {shows}; at rest {box} on the picture {picture}: {placed}; holds the play bar {holds}; ") +
                $"chosen on the picture: gone {chosenAway}; the mouse on a tile: gone {leftAway}; back onto the picture: back {back}; hidden, still in the Tab order and no clicks {tabbable}");
        }
        var sheets = new List<string>();
        var docked = new List<string>();
        bool sheetsOk = true, dockedOk = true;
        foreach (var tool in new[] { Edit.SimpleTool.Speed, Edit.SimpleTool.Colors, Edit.SimpleTool.Sound, Edit.SimpleTool.Transitions })
        {
            var tile = Descendants(editor).OfType<ButtonBase>().FirstOrDefault(b => b.IsVisible && !Edit.FitPanel.IsLeftOut(b) && Equals(b.CommandParameter, tool));
            bool pressed = false;
            var (worst, moved) = FeelMotion($"sheet {tool}", () =>
            {
                pressed = tile != null && mouse.Click(tile);
                if (!pressed)
                    m.OpenToolCommand.Execute(tool);
            });
            sheetsOk &= moved && FeelWork <= 50 && m.SimpleTool == tool && pressed;
            sheets.Add(FormattableString.Invariant($"{tool}: work {FeelWork:F0} ms (press answered in {_feelAnswered:F0}), gap {worst:F0} ms{(m.SimpleTool == tool ? "" : " (did not open)")}{(pressed ? "" : " (press missed: by the model)")}"));
            // Sprung open, the sheet docks beside the picture and the play bar over it (after them in the host's own order, so on the
            // left in Arabic), whole inside the window: never over the picture whose look it changes.
            if (editor.FindName("SheetCard") is FrameworkElement { IsVisible: true } card && editor.FindName("Host") is Visual host)
            {
                Rect sheet = Box(card, host), picture = Box(editor.Picture, host), bar = Box(editor.PlayOverlay, host), shown = Box(card, window);
                bool beside = sheet.Width > 0 && sheet.Left >= Math.Max(picture.Right, bar.Right) - 1
                    && shown.Left >= -1 && shown.Right <= window.ActualWidth + 1 && shown.Bottom <= window.ActualHeight + 1;
                dockedOk &= beside;
                docked.Add(FormattableString.Invariant($"{tool}: sheet {sheet.Left:F0} to {sheet.Right:F0} ({sheet.Height:F0} high), picture to {picture.Right:F0}, play bar to {bar.Right:F0}"));
            }
            else
            {
                dockedOk = false;
                docked.Add($"{tool}: no sheet shows");
            }
            m.CloseSheet();
            Pause(0.5);
        }
        Line("sheet opening work (frames not judged on this desktop)", sheetsOk, string.Join(", ", sheets) + FormattableString.Invariant($" (the desktop's own pace: {pace:F0} ms)"));
        Line("sheet docked beside the picture", dockedOk, string.Join("; ", docked));

        // Cut (قص) cuts at the playhead at once (owner 2026-11-20): pressed, one part more and no sheet; its tooltip names S, then Q / W.
        {
            var cut = Descendants(editor).OfType<Button>().FirstOrDefault(b => b.IsVisible && Equals(b.CommandParameter, Edit.SimpleTool.Trim));
            int before = m.Project.Kept.Count;
            m.PlayheadOutput = m.Project.OutputDuration * 0.4; // inside a part, on no cut
            bool pressed = cut != null && mouse.Click(cut);
            Pause(0.4);
            int after = m.Project.Kept.Count;
            bool tip = cut?.ToolTip is StackPanel { Children.Count: 2 };
            Line("cut tile cuts at once", pressed && after == before + 1 && m.SimpleTool == null && tip,
                $"pressed {pressed}, parts {before} to {after}, sheet {m.SimpleTool?.ToString() ?? "none"}, two-line tooltip {tip}");
            if (after > before)
                m.UndoCommand.Execute(null);
            Pause(0.3);
        }

        // Delete (حذف) ends Simple's tile row and the card's header has no scissors or bin (owner 2026-11-20): dimmed while nothing
        // is chosen; a part chosen, the header says to pick a tool now, and the tile takes that part away (one step to undo).
        {
            var tiles = editor.FindName("TileRow") as Panel;
            var bin = tiles?.Children.OfType<Button>().LastOrDefault();
            bool last = bin != null && ReferenceEquals(tiles!.Children[^1], bin) && ReferenceEquals(bin.Command, m.DeleteCommand);
            bool header = editor.FindName("SplitButton") is UIElement { IsVisible: false } && editor.FindName("DeleteButton") is UIElement { IsVisible: false };
            bool split = m.Project.Kept.Count < 2; // a part can go only while another stays
            if (split)
                m.Apply(m.Project.SplitAt(m.Project.OutputDuration / 2));
            m.CloseSheet();
            m.ClearChoice();
            Pause(0.3);
            bool dimmed = bin is { IsEnabled: false, Opacity: < 0.5 };
            m.SelectPart(0);
            Pause(0.3);
            string hint = (editor.FindName("PartsHint") as System.Windows.Documents.Run)?.Text ?? "";
            bool told = hint == App.Text.Get("editor.simple.pickTool");
            int before = m.Project.Kept.Count;
            bool pressed = bin is { IsEnabled: true } && mouse.Click(bin);
            Pause(0.4);
            int after = m.Project.Kept.Count;
            Line("delete tile ends the row", last && header && dimmed && told && pressed && after == before - 1,
                $"last in the row, on Delete {last}; no scissors or bin in the header {header}; dimmed with nothing chosen {dimmed}; a part chosen, the hint \"{hint}\" {told}; pressed {pressed}, parts {before} to {after}");
            if (after < before)
                m.UndoCommand.Execute(null);
            if (split)
                m.UndoCommand.Execute(null);
            m.ClearChoice();
            Pause(0.3);
        }

        // Another tile's sheet opens at its top, not where the last one was scrolled to (a docked sheet scrolls only when even its
        // sections' least forms do not fit its height; with fewer than two such sheets at this size this is only seen).
        if (editor.FindName("SheetScroller") is ScrollViewer scroller)
        {
            // The sheets that scroll at this size; the first scrolled to its end, then the second opened.
            var tall = new List<Edit.SimpleTool>();
            bool captions = m.Project.Items.Any(i => i is Engine.Edit.TextItem { Group: not null }); // with none, the tile would start making them
            foreach (var tool in new[] { Edit.SimpleTool.Text, Edit.SimpleTool.Captions, Edit.SimpleTool.Colors, Edit.SimpleTool.Speed, Edit.SimpleTool.Transitions, Edit.SimpleTool.Sound }
                         .Where(t => t != Edit.SimpleTool.Captions || captions))
            {
                m.OpenToolCommand.Execute(tool);
                Pause(0.5);
                if (scroller.ScrollableHeight > 0)
                    tall.Add(tool);
            }
            if (tall.Count < 2)
                Seen("another sheet opens at its top", $"sheets that scroll at this size: {(tall.Count == 0 ? "none" : string.Join(", ", tall))}");
            else
            {
                m.OpenToolCommand.Execute(tall[0]);
                Pause(0.5);
                scroller.ScrollToEnd();
                Settle();
                double down = scroller.VerticalOffset;
                m.OpenToolCommand.Execute(tall[1]);
                Pause(0.6);
                Line("another sheet opens at its top", down > 0 && scroller.VerticalOffset == 0,
                    FormattableString.Invariant($"{tall[0]} scrolled down {down:F0} px; {tall[1]} (scrolls {scroller.ScrollableHeight:F0} px) opens at {scroller.VerticalOffset:F0}"));
            }
            m.CloseSheet();
            m.ClearChoice();
            Pause(0.4);
        }

        // The transform's X field (the text's Place tab), not focused: a press and a drag move it at once; let go outside it or the
        // window, it stops.
        m.EditorLayout = Edit.EditorLook.Advanced;
        m.Select(sample.Title);
        Pause(0.6);
        bool placePressed = PressTab(Edit.InspectorTab.Place);
        Pause(0.3);
        if (Descendants(editor).OfType<Slider>().FirstOrDefault(s => s.IsVisible && !Edit.FitPanel.IsLeftOut(s) && Equals(s.Tag, "X")) is not { } field || mouse.At(field) is not { } at)
            Line("X field", false, $"no X field shows for a chosen text on its {m.Tab} tab (the Place tab {(placePressed ? "pressed" : "by the model: its press missed")})");
        else
        {
            editor.Focus();
            Settle();
            bool focused = field.IsKeyboardFocusWithin;
            double? before = m.TransformX;
            mouse.Send("move", at);
            mouse.Send("down", at);
            mouse.Send("drag", at + new Vector(30, 0));
            Settle();
            double? during = m.TransformX;
            mouse.Send("up", at + new Vector(30, 0));
            Settle();
            Line("X field: first press drags", !focused && during != before,
                FormattableString.Invariant($"focused before: {focused}; {before:F0} -> {during:F0} while held; keyboard on {Focused()}"));
            foreach (var (where, off) in new[] { ("outside the field", new Vector(0, -140)), ("outside the window", new Vector(0, -at.Y - 400)) })
            {
                double? start = m.TransformX;
                mouse.Send("down", at);
                mouse.Send("drag", at + new Vector(20, 0));
                mouse.Send("drag", at + new Vector(20, 0) + off);
                mouse.Send("up", at + new Vector(20, 0) + off);
                Settle();
                double? let = m.TransformX;
                mouse.Send("move", at + new Vector(-60, 0));
                mouse.Send("move", at + new Vector(-90, 0));
                Settle();
                bool stuck = m.TransformX != let || System.Windows.Input.Mouse.Captured != null;
                Line($"X field: let go {where}", let != start && !stuck,
                    FormattableString.Invariant($"{start:F0} -> {let:F0} at the release, {m.TransformX:F0} after moving on; held by {System.Windows.Input.Mouse.Captured?.GetType().Name ?? "nothing"}"));
            }
        }

        // The Video page's tabs (a part pressed), each pressed once: its own sections show, in its order, none cut.
        m.ClearChoice();
        m.SelectPart(0);
        Pause(0.5);
        var tabsSeen = new List<string>();
        bool tabsOk = m.Page == Edit.InspectorPage.Part && m.PageTabs.Count == 4;
        foreach (var tab in m.PageTabs.ToList())
        {
            bool pressed = PressTab(tab);
            WaitUntil(() => Spring.MovingNow == 0, 1);
            var hosts = (editor.FindName("Sections") as Panel)?.Children.OfType<ContentControl>().ToList() ?? [];
            bool same = m.Tab == tab && hosts.Select(h => (object)h.ContentTemplate).SequenceEqual(m.PageSections.Select(k => editor.FindResource(k)));
            bool shows = hosts.Count > 0 && hosts.All(h => h.IsVisible) && hosts.Sum(h => h.ActualHeight) > 0;
            tabsOk &= pressed && same && shows;
            tabsSeen.Add(FormattableString.Invariant($"{tab}: {(pressed ? "pressed" : "press missed: by the model")}, on {m.Tab}, {hosts.Count} section(s) {string.Join(" ", m.PageSections)} {(same ? "" : "NOT the tab's ")}{hosts.Sum(h => h.ActualHeight):F0} px high"));
            mouse.Lint($"editor checks / Video tab {tab}", editor);
            mouse.Shot($"editor checks Video tab {tab}");
        }
        Line("Video page tabs", tabsOk, $"page {m.Page}: " + string.Join("; ", tabsSeen));

        // Advanced's library stands at the start as a card: a gap from the window's edge and from the picture's card, a gap under
        // the top bar; its rail has a tab for each kind of thing, and a pressed tab shows its pane.
        {
            m.EditorLayout = Edit.EditorLook.Advanced;
            m.ClearChoice();
            Pause(0.6);
            var host = editor.Host;
            Rect card = Box(editor.LibraryCard, host), room = Box(editor.PictureRoom, host), top = Box(editor.TopBar, host);
            double gap = Edit.EditorLayout.Gap;
            bool placed = editor.LibraryCard.IsVisible && Math.Abs(card.Left - gap) < 1 && Math.Abs(room.Left - card.Right - gap) < 1 && Math.Abs(card.Top - top.Bottom - gap) < 1;
            var tabs = editor.Library?.Tabs ?? [];
            var kinds = Edit.LibraryTabs.For(m.IsPicture);
            int shown = 0;
            for (int i = 0; i < tabs.Count && i < kinds.Count; i++)
            {
                bool pressed = mouse.Click(tabs[i]);
                Pause(0.25);
                if (pressed && m.LibraryTab == kinds[i] && editor.Library!.Pane(kinds[i]) is { IsVisible: true })
                    shown++;
            }
            Line("library", placed && tabs.Count == kinds.Count && shown == kinds.Count,
                FormattableString.Invariant($"card {card} beside the picture from {room.Left:F0}, under the top bar to {top.Bottom:F0}: {placed}; ") +
                $"{tabs.Count} tabs of {kinds.Count}, {shown} showed their pane when pressed");
        }

        // A new text left empty goes when the picture is pressed away from it: made by a style tile of the library's Text tab
        // (nothing chosen in Advanced is the facts page: it has no tiles).
        {
            m.ClearChoice();
            Pause(0.3);
            int texts = m.Project.Items.Count(i => i is Engine.Edit.TextItem);
            var page = m.Page;
            int text = Edit.LibraryTabs.For(m.IsPicture).ToList().IndexOf(Edit.LibraryTab.Text);
            if (editor.Library?.Tabs.ElementAtOrDefault(text) is { } tab && (m.LibraryTab != Edit.LibraryTab.Text || editor.Library.Flies && !editor.Library.FlyoutOpen))
                mouse.Click(tab);
            Pause(0.3);
            var button = (editor.Library?.Pane(Edit.LibraryTab.Text) as Edit.LibraryPane)?.Tiles.FirstOrDefault(b => b.IsVisible);
            bool toolPressed = button != null && mouse.Click(button);
            if (!toolPressed)
                m.AddTextCommand.Execute(null);
            Pause(0.5);
            int added = m.Project.Items.Count(i => i is Engine.Edit.TextItem);
            string typing = Focused();
            if (mouse.At(editor.Picture, 0.5, 0.15) is { } away)
            {
                mouse.Send("move", away);
                mouse.Send("down", away);
                mouse.Send("up", away);
            }
            Pause(0.5);
            int left = m.Project.Items.Count(i => i is Engine.Edit.TextItem);
            Line("empty new text from the library, pressed away",
                added == texts + 1 && left == texts && page == Edit.InspectorPage.Facts && button != null,
                $"nothing chosen: the {page} page; texts {texts} -> {added} (keyboard on {typing}) -> {left} after the press away (keyboard on {Focused()})" +
                (toolPressed ? "" : button == null ? "; no style tile shows: by the model" : "; the style tile's press missed: by the model"));
        }

        // Simple: Text, then a colour, a style or the font in its sheet (seen, not judged).
        foreach (string piece in new[] { "colour", "style", "font" })
        {
            m.EditorLayout = Edit.EditorLook.Simple;
            m.CloseSheet();
            m.ClearChoice();
            Pause(0.4);
            int texts = m.Project.Items.Count(i => i is Engine.Edit.TextItem);
            var tile = Descendants(editor).OfType<ButtonBase>().FirstOrDefault(b => b.IsVisible && !Edit.FitPanel.IsLeftOut(b) && Equals(b.CommandParameter, Edit.SimpleTool.Text));
            bool tilePressed = tile != null && mouse.Click(tile);
            if (!tilePressed)
                m.OpenToolCommand.Execute(Edit.SimpleTool.Text);
            Pause(0.6);
            var sheet = editor.FindName("Sheet") as FrameworkElement;
            // What shows: a control FitPanel left out (its stand-in shows instead) is never the one pressed.
            bool Shown(FrameworkElement c) => c.IsVisible && !Edit.FitPanel.IsLeftOut(c);
            FrameworkElement? target = piece switch
            {
                "colour" => Descendants(sheet).OfType<RadioButton>().FirstOrDefault(r => Shown(r) && r.IsChecked != true && r.Style == r.TryFindResource("SwatchDot")),
                "style" => (FrameworkElement?)Descendants(sheet).OfType<RadioButton>().FirstOrDefault(r => Shown(r) && r.IsChecked != true && r.GroupName == "effect")
                    ?? Descendants(sheet).OfType<ComboBox>().FirstOrDefault(c => Shown(c) && System.Windows.Automation.AutomationProperties.GetName(c) == Kairos.App.Text.Get("editor.style")),
                _ => Descendants(sheet).OfType<ComboBox>().FirstOrDefault(c => Shown(c) && System.Windows.Automation.AutomationProperties.GetName(c) == Kairos.App.Text.Get("editor.font")),
            };
            var newText = m.SelectedItems.OfType<Engine.Edit.TextItem>().FirstOrDefault();
            string start = $"Text {(tilePressed ? "pressed" : "tile's press missed: by the model")}: texts {texts} -> {m.Project.Items.Count(i => i is Engine.Edit.TextItem)}, "
                + $"sheet {m.SimpleTool?.ToString() ?? "none"}, keyboard on {Focused()}";
            if (target == null)
            {
                Seen($"Simple: Text, then {piece}", start + $"; no {piece} in the sheet");
                continue;
            }
            if (!mouse.Click(target))
                start += $"; the {piece} press missed";
            if (target is ComboBox font && font.Items.Count > 1)
            {
                font.IsDropDownOpen = false;
                font.SelectedIndex = font.SelectedIndex == 0 ? 1 : 0;
            }
            Pause(0.6);
            var now = newText == null ? null : m.Project.Items.OfType<Engine.Edit.TextItem>().FirstOrDefault(t => t.Id == newText.Id);
            Seen($"Simple: Text, then {piece}", start + $"; after the {piece} press: the new text {(now == null ? "is gone" : $"stays ({now.ColorHex}, {now.Effect}, {now.Font})")}, " +
                $"texts {m.Project.Items.Count(i => i is Engine.Edit.TextItem)}, sheet {m.SimpleTool?.ToString() ?? "closed"}, chosen {m.SelectedItems.Count}, keyboard on {Focused()}");
        }
        PickerChecks(editor, mouse, Line);
        window.CloseEditorNow();
        Settle();

        // A double press on a track's name: its name box, ready to type (a clip with tracks of its own).
        if (Open(tracks, Edit.EditorLook.Advanced) is not { } withTracks)
        {
            Line("track name", false, "the clip with tracks did not open");
            return;
        }
        withTracks.Model.VideoOpen = true;
        Pause(0.6);
        var timeline = Descendants(withTracks).OfType<Edit.EditTimeline>().First();
        var layout = timeline.Layout();
        int row = Enumerable.Range(0, layout.Rows.Count).FirstOrDefault(r => layout.Rows[r].Track >= 0, -1);
        if (row < 0)
            Line("track name", false, $"no track row ({withTracks.Model.ClipTracks.Count} tracks)");
        else
        {
            var name = timeline.TransformToAncestor(window).Transform(new Point(layout.NamesLeft + layout.HeadWidth * 0.6, layout.RowTop(row) + layout.RowHeightOf(row) / 2));
            int doubles = 0;
            timeline.TrackNamePressed += () => doubles++;
            bool keyboardHere = System.Windows.Input.Keyboard.FocusedElement != null;
            mouse.Send("move", name);
            foreach (string step in new[] { "down", "up", "down", "up" })
                mouse.Send(step, name);
            Pause(0.6);
            var box = Descendants(withTracks).OfType<TextBox>().FirstOrDefault(t => System.Windows.Automation.AutomationProperties.GetName(t) == Kairos.App.Text.Get("editor.track.name"));
            // A test desktop's window never has the keyboard; the box's words chosen whole show the box was taken all the same.
            bool taken = box is { IsVisible: true } && box.Text.Length > 0 && box.SelectionLength == box.Text.Length && (!keyboardHere || box.IsKeyboardFocused);
            Line("track name: double press", doubles == 1 && taken,
                $"double presses heard {doubles}; page {withTracks.Model.Page}; name box {(box == null ? "not made" : $"shown {box.IsVisible}, '{box.Text}' selected {box.SelectionLength}/{box.Text.Length}, keyboard {box.IsKeyboardFocused}")}; " +
                $"keyboard on {Focused()}{(keyboardHere ? "" : " (no window has the keyboard on this desktop)")}");

            // The track's Mute switch: pressed, it turns on with its knob sliding over, and pressed again it turns back.
            if (Descendants(withTracks).OfType<CheckBox>().FirstOrDefault(c => c.IsVisible && !Edit.FitPanel.IsLeftOut(c)
                    && System.Windows.Automation.AutomationProperties.GetName(c) == Kairos.App.Text.Get("editor.track.mute")) is not { } mute)
                Line("Mute switch", false, "no Mute switch shows on the track's page");
            else
            {
                var steps = new List<string>();
                bool slid = true;
                foreach (string way in new[] { "on", "off" })
                {
                    bool? was = mute.IsChecked, pressed = false;
                    var (_, moved) = FeelMotion($"Mute switch {way}", () => pressed = mouse.Click(mute));
                    slid &= moved && pressed == true && mute.IsChecked != was;
                    steps.Add($"{way}: pressed {pressed}, {was} -> {mute.IsChecked}, knob slid {moved}");
                }
                Line("Mute switch", slid, string.Join("; ", steps));
            }
        }
        window.CloseEditorNow();
        Settle();
    }

    /// <summary>
    /// The picker (owner 2026-11-20: "the same as Windows, only in Kairos's theme"), by real presses wherever a press needs no
    /// keyboard: a test desktop's window never has it, and a list's press takes it before it chooses, so there the list chooses as
    /// Ctrl+presses would. Checked: every control reachable and no text cut or over another; a folder opened by a double press;
    /// Back, Forward and Up; two clips kept chosen, in order, through Details, a sort by name and Large icons; the address bar
    /// turning to text; Cancel; two pictures handed over by Add in the order chosen; the window no busier with it than without.
    /// </summary>
    static void PickerChecks(Edit.EditorView editor, MouseWalk mouse, Action<string, bool, string> line)
    {
        string kairos = System.IO.Path.Combine(SamplePickerVideos(), "Kairos"), valorant = System.IO.Path.Combine(kairos, "Valorant");
        static double Busy(double seconds)
        {
            using var self = System.Diagnostics.Process.GetCurrentProcess();
            var cpu = self.TotalProcessorTime;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Pause(seconds);
            self.Refresh();
            return (self.TotalProcessorTime - cpu).TotalMilliseconds / clock.Elapsed.TotalMilliseconds * 100;
        }
        static void Rest(Edit.MediaPicker picker)
        {
            WaitUntil(() => picker.Settled, 20);
            Settle();
        }
        static string Name(FrameworkElement c) => System.Windows.Automation.AutomationProperties.GetName(c) is { Length: > 0 } name ? name
            : c is ContentControl { Content: string text } ? text : c.Name is { Length: > 0 } own ? own : c.GetType().Name;
        static string Leaf(string path) => System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(path));
        // A folder's tile pressed twice where a hand presses it: true when the list then shows that folder.
        bool DoublePress(Edit.MediaPicker picker, string folder)
        {
            var entry = picker.IconsList.Items.OfType<Edit.PickerEntry>().FirstOrDefault(x => x.IsFolder && Edit.PickerSpot.Same(x.Path, folder));
            if (entry == null || picker.IconsList.ItemContainerGenerator.ContainerFromItem(entry) is not FrameworkElement tile || mouse.At(tile) is not { } at)
                return false;
            mouse.Send("move", at);
            foreach (string step in new[] { "down", "up", "down", "up" })
                mouse.Send(step, at);
            Rest(picker);
            return Edit.PickerSpot.Same(picker.Spot, folder);
        }

        double alone = Busy(2);
        var picker = editor.OpenPicker(Edit.PickKind.Video, kairos);
        Rest(picker);
        Pause(0.5);
        double open = Busy(2);
        line("picker open: the window at rest", open <= alone + 10, FormattableString.Invariant($"{open:F1}% of one core with it open at rest, {alone:F1}% without it"));

        var blocked = new List<string>();
        var controls = new FrameworkElement[] { picker.BackButton, picker.ForwardButton, picker.UpButton, picker.CrumbBar, picker.Search, picker.FileName, picker.Types }
            .Concat(Descendants(picker).OfType<ButtonBase>()).Where(c => c.IsVisible && c.IsEnabled)
            .Where(c => c.TemplatedParent is not System.Windows.Controls.Primitives.ScrollBar) // a short window's scroll bar: Fluent's own parts, not the picker's
            .Distinct().ToList();
        foreach (var control in controls)
            if (mouse.Stops(control) is { } why)
                blocked.Add($"{Name(control)}: {why}");
        line("picker controls reachable", blocked.Count == 0, $"{controls.Count} controls; {(blocked.Count == 0 ? "none covered" : string.Join("; ", blocked))}");
        mouse.Lint("editor checks / picker", picker);
        mouse.Shot("editor checks picker");

        bool into = DoublePress(picker, valorant);
        line("picker: a folder's double press opens it", into, $"now in {Leaf(picker.Spot)}");
        var steps = new List<string>();
        bool walked = into;
        foreach (var (button, to) in new[] { (picker.BackButton, kairos), (picker.ForwardButton, valorant), (picker.UpButton, kairos) })
        {
            bool pressed = mouse.Click(button);
            Rest(picker);
            bool there = Edit.PickerSpot.Same(picker.Spot, to);
            walked &= pressed && there;
            steps.Add($"{Name(button)}: pressed {pressed}, in {Leaf(picker.Spot)}{(there ? "" : $" (not {Leaf(to)})")}");
        }
        line("picker: Back, Forward, Up", walked, string.Join("; ", steps));

        // The third newest clip, then the newest.
        DoublePress(picker, valorant);
        var clips = picker.IconsList.Items.OfType<Edit.PickerEntry>().Where(x => x.IsFile).ToList();
        if (clips.Count >= 3)
        {
            picker.IconsList.SelectedItems.Add(clips[2]);
            picker.IconsList.SelectedItems.Add(clips[0]);
            Settle();
            string[] order = [clips[2].Path, clips[0].Path];
            bool InOrder() => picker.Chosen.SequenceEqual(order, StringComparer.OrdinalIgnoreCase);
            string Chosen() => string.Join(", ", picker.Chosen.Select(Leaf));
            line("picker: two clips chosen", InOrder() && clips[2].Number == 1 && clips[0].Number == 2 && Equals(picker.AddButton.Content, App.Text.Format("picker.addCount", 2)),
                $"chosen {Chosen()}; their numbers {clips[2].Number} and {clips[0].Number}; Add reads '{picker.AddButton.Content}'");

            bool detailsPressed = mouse.Click(picker.DetailsButton);
            Settle();
            bool details = picker.DetailsList.IsVisible && !picker.IconsList.IsVisible && picker.DetailsList.SelectedItems.Count == 2 && InOrder();
            mouse.Lint("editor checks / picker details", picker);
            mouse.Shot("editor checks picker details");
            var head = Descendants(picker.DetailsList).OfType<GridViewColumnHeader>().FirstOrDefault(h => Equals(h.Tag, "Name"));
            bool sortPressed = head != null && mouse.Click(head);
            Rest(picker);
            var names = picker.DetailsList.Items.OfType<Edit.PickerEntry>().Select(x => x.Name).ToList();
            bool sorted = names.Count > 1 && names.SequenceEqual(names.Order(StringComparer.OrdinalIgnoreCase)) && picker.DetailsList.SelectedItems.Count == 2 && InOrder();
            bool iconsPressed = mouse.Click(picker.IconsButton);
            Settle();
            bool icons = picker.IconsList.IsVisible && picker.IconsList.SelectedItems.Count == 2 && InOrder();
            line("picker: Details, a sort by name, Large icons", detailsPressed && details && sortPressed && sorted && iconsPressed && icons,
                $"Details pressed {detailsPressed}, both still chosen {details}; Name's head pressed {sortPressed}, A to Z with both chosen {sorted} (first {names.FirstOrDefault()}); " +
                $"Large icons pressed {iconsPressed}, both still chosen {icons}; chosen {Chosen()}");
        }
        else
            line("picker: two clips chosen", false, $"{clips.Count} clips in {Leaf(picker.Spot)}");

        // Beside its steps the address bar takes a press as Explorer's does: the folder as text to edit (Esc and Enter need the keyboard).
        bool asText = false;
        if (mouse.At(picker.CrumbBar, 0.97, 0.5) is { } bar)
        {
            mouse.Send("move", bar);
            mouse.Send("down", bar);
            mouse.Send("up", bar);
            Settle();
            asText = picker.AddressBox.IsVisible && !picker.CrumbBar.IsVisible && Edit.PickerSpot.Same(picker.AddressBox.Text, picker.Spot);
        }
        line("picker: the address bar turns to text", asText, $"text box shown {picker.AddressBox.IsVisible}, reading '{picker.AddressBox.Text}'");

        var cancel = Descendants(picker).OfType<Button>().FirstOrDefault(b => b.IsVisible && Equals(b.Content, App.Text.Get("editor.cancel")));
        bool cancelPressed = cancel != null && mouse.Click(cancel);
        bool shut = WaitUntil(() => editor.PickerHost.Content == null, 3);
        line("picker: Cancel closes it", cancelPressed && shut, $"Cancel {(cancel == null ? "not found" : $"pressed {cancelPressed}")}; closed {shut}");
        editor.PickerHost.Content = null;
        Settle();

        // The second newest picture, then the newest: Add hands them over in that order, and they come into the edit.
        var images = editor.OpenPicker(Edit.PickKind.Image, valorant);
        Rest(images);
        var shots = images.IconsList.Items.OfType<Edit.PickerEntry>().Where(x => x.IsFile).ToList();
        IReadOnlyList<string> handed = [];
        int pictures = editor.Model.Project.Items.Count(i => i is Engine.Edit.ImageItem), atAdd = -1, readable = -1;
        // After the editor's own handler: what it took in, and what it could read.
        images.Finished += files =>
        {
            handed = files;
            atAdd = editor.Model.Project.Items.Count(i => i is Engine.Edit.ImageItem) - pictures;
            readable = files.Count(f => Edit.ImageCache.PixelSize(f) != null);
        };
        bool addPressed = false;
        string[] wanted = [];
        // What was thrown meanwhile, even if caught (a picture not read says nothing): shown if they do not all come in.
        var thrown = new List<string>();
        void Thrown(object? sender, System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs e)
        {
            lock (thrown)
                thrown.Add($"{e.Exception.GetType().Name}: {e.Exception.Message}");
        }
        if (shots.Count >= 2)
        {
            wanted = [shots[1].Path, shots[0].Path];
            images.IconsList.SelectedItems.Add(shots[1]);
            images.IconsList.SelectedItems.Add(shots[0]);
            Settle();
            AppDomain.CurrentDomain.FirstChanceException += Thrown;
            addPressed = mouse.Click(images.AddButton);
            WaitUntil(() => editor.PickerHost.Content == null, 3);
            Settle();
            AppDomain.CurrentDomain.FirstChanceException -= Thrown;
        }
        int added = editor.Model.Project.Items.Count(i => i is Engine.Edit.ImageItem) - pictures;
        line("picker: Add hands over the pictures in the order chosen", addPressed && wanted.Length == 2 && handed.SequenceEqual(wanted, StringComparer.OrdinalIgnoreCase) && added == 2 && editor.PickerHost.Content == null,
            $"{shots.Count} pictures; Add pressed {addPressed}; handed over {string.Join(", ", handed.Select(Leaf))}; {added} picture(s) came into the edit ({atAdd} as Add finished, {readable} readable, {pictures} before); closed {editor.PickerHost.Content == null}" +
            (added == 2 ? "" : $"; thrown meanwhile: {(thrown.Count == 0 ? "nothing" : string.Join(" | ", thrown.Take(6)))}"));
        editor.PickerHost.Content = null;
        Settle();
        // Right after, the edit takes in what was added and draws itself again (2026-11-20: 9 to 20 %, gone 3 s later); at rest
        // is a moment later, as with the picker open.
        double after = Busy(2);
        Pause(3);
        double closed = Busy(2);
        line("picker closed: the window at rest", closed <= alone + 10,
            FormattableString.Invariant($"{closed:F1}% of one core at rest after it closed ({after:F1}% as the edit took in what was added), {alone:F1}% before it opened"));
    }

    sealed class MouseWalk
    {
        const uint WmNcHitTest = 0x84, WmMouseMove = 0x200, WmLeftDown = 0x201, WmLeftUp = 0x202;

        readonly Window _window;
        readonly IntPtr _hwnd;
        readonly string _folder, _size;
        readonly bool _standing;
        readonly HashSet<string> _seen = [];
        object? _clicked;

        public List<string> Findings { get; } = [];

        public MouseWalk(Window window, string folder, double width, double height)
        {
            _window = window;
            _folder = folder;
            _size = $"{width}x{height}";
            _hwnd = new WindowInteropHelper(window).Handle;
            window.Width = width;
            window.Height = height;
            // On the real screen too when FeelVisible: presses stay messages to this window alone.
            _standing = OnTestDesktop() || FeelVisible;
            // KAIROS_FEEL_SCREEN=2: on a second screen, never taking the keyboard (work goes on on the first meanwhile).
            var second = Environment.GetEnvironmentVariable("KAIROS_FEEL_SCREEN") == "2"
                ? System.Windows.Forms.Screen.AllScreens.FirstOrDefault(s => !s.Primary) : null;
            if (_standing)
            {
                var dpi = VisualTreeHelper.GetDpi(window);
                (window.Left, window.Top) = second is { } on ? (on.WorkingArea.Left / dpi.DpiScaleX, on.WorkingArea.Top / dpi.DpiScaleY) : (0, 0);
            }
            if (FeelVisible && second == null)
                window.Activate(); // in front, as it is used: a screen that follows the front window's rate (G-Sync) shows its true frames
            window.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((_, e) => _clicked = e.OriginalSource), true);
            Console.WriteLine($"MOUSE {_size} standing: {_standing}{(FeelVisible ? " (the real screen)" : "")}");
        }

        void Say(string line)
        {
            if (_seen.Add(line))
            {
                Findings.Add(line);
                Console.WriteLine("MOUSE " + line);
            }
        }

        Point? Place(FrameworkElement c, double x, double y)
        {
            try
            {
                return c.TransformToAncestor(_window).Transform(new Point(c.ActualWidth * x, c.ActualHeight * y));
            }
            catch (InvalidOperationException)
            {
                return null; // in a pop-up: its own window
            }
        }

        /// <summary>What stops the mouse reaching <paramref name="c"/>, in words; null when nothing does.</summary>
        public string? Stops(FrameworkElement c)
        {
            if (!c.IsVisible || PresentationSource.FromVisual(c) == null || Edit.FitPanel.IsLeftOut(c)) // left out for lack of room: never pressed
                return null;
            c.BringIntoView();
            Settle();
            // BringIntoView stops when the control touches the viewport's edge, which is the window's resize border: a person scrolls a bit past,
            // and past the Library's floating bar of chosen clips (the list has room at its end for that).
            if (Ancestors(c).OfType<ScrollViewer>().FirstOrDefault() is { } scroller)
            {
                var box = c.TransformToAncestor(scroller).TransformBounds(new Rect(c.RenderSize));
                double foot = 24 + (_window.FindName("LibraryBar") is FrameworkElement { IsVisible: true } bar ? bar.ActualHeight + bar.Margin.Bottom : 0);
                double over = box.Bottom - (scroller.ViewportHeight - foot);
                if (over > 0 && scroller.ScrollableHeight > scroller.VerticalOffset)
                {
                    scroller.ScrollToVerticalOffset(scroller.VerticalOffset + over);
                    Settle();
                }
            }
            // What only shows under the mouse (a card's buttons) is reached by coming over it.
            if (Ancestors(c).OfType<UIElement>().Any(a => a.Opacity < 0.05))
            {
                HoverOver(c);
                Settle();
                if (Ancestors(c).OfType<UIElement>().Any(a => a.Opacity < 0.05))
                    return null;
            }
            // A button answers all over; the others in their middle.
            (double, double)[] points = c is ButtonBase ? [(0.5, 0.5), (0.12, 0.5), (0.88, 0.5), (0.5, 0.15), (0.5, 0.85)] : [(0.5, 0.5)];
            foreach (var (x, y) in points)
            {
                if (Place(c, x, y) is not { } at)
                    return null;
                if (at.X < 0 || at.Y < 0 || at.X >= _window.ActualWidth || at.Y >= _window.ActualHeight)
                    return FormattableString.Invariant($"outside the window ({at.X:F0},{at.Y:F0})");
                var screen = _window.PointToScreen(at);
                long answer = SendMessage(_hwnd, WmNcHitTest, IntPtr.Zero, Pack((int)screen.X, (int)screen.Y)).ToInt64();
                if (answer != 1)
                    return FormattableString.Invariant($"Windows answers {answer} at {x},{y} (1 is the page, 2 the title bar)");
                var hit = _window.InputHitTest(at) as DependencyObject;
                if (hit == null)
                    return FormattableString.Invariant($"nothing takes the mouse at {x},{y}");
                if (!Ancestors(hit).Contains(c))
                    return FormattableString.Invariant($"{Describe(hit)} lies over it at {x},{y}");
            }
            return null;
        }

        static string Describe(DependencyObject d)
        {
            var named = Ancestors(d).OfType<FrameworkElement>().FirstOrDefault(f => !string.IsNullOrEmpty(f.Name));
            return d.GetType().Name + (named == null ? "" : $" in {named.GetType().Name} {named.Name}");
        }

        /// <summary>A point of <paramref name="c"/> in the window (null: in a pop-up).</summary>
        public Point? At(FrameworkElement c, double x = 0.5, double y = 0.5) => Place(c, x, y);

        /// <summary>One message as a hand sends it, at a point of the window: "move", "drag" (moving, held), "down" or "up".</summary>
        public void Send(string what, Point at)
        {
            bool held = what is "down" or "drag";
            LeftHeld(held);
            SendMessage(_hwnd, what switch { "down" => WmLeftDown, "up" => WmLeftUp, _ => WmMouseMove }, new IntPtr(held ? 1 : 0), Message(at));
        }

        /// <summary>The mouse said to be over the middle of <paramref name="c"/> (a message to this window, not the real mouse).</summary>
        public void HoverOver(FrameworkElement c)
        {
            if (Place(c, 0.5, 0.5) is { } at)
                SendMessage(_hwnd, WmMouseMove, IntPtr.Zero, Message(at));
        }

        /// <summary>Presses <paramref name="c"/> with the messages a real press brings; true when its click came.</summary>
        public bool Click(FrameworkElement c)
        {
            if (!_standing || Place(c, 0.5, 0.5) is not { } at)
                return false;
            // A menu or list a press before left open would take this one, as it would a person's.
            foreach (var source in PresentationSource.CurrentSources.OfType<HwndSource>().ToList())
                if ((source.RootVisual as FrameworkElement)?.Parent is Popup popup)
                    popup.IsOpen = false;
            Settle();
            if (Place(c, 0.5, 0.5) is { } settled)
                at = settled;
            var place = Message(at);
            _clicked = null;
            // Coming over a card brings out its buttons, and the last step of the way finds them (a move to the same place is not looked at).
            SendMessage(_hwnd, WmMouseMove, IntPtr.Zero, Message(new Point(at.X + 1, at.Y)));
            SendMessage(_hwnd, WmMouseMove, IntPtr.Zero, place);
            LeftHeld(true);
            SendMessage(_hwnd, WmLeftDown, new IntPtr(1), place);
            LeftHeld(false);
            SendMessage(_hwnd, WmLeftUp, IntPtr.Zero, place);
            // A list's press lands on its own drop-down button (part of its template): that reached it.
            if (ReferenceEquals(_clicked, c) || (c is ComboBox && _clicked is FrameworkElement { TemplatedParent: var owner } && ReferenceEquals(owner, c)))
                return true;
            Say($"PRESS {Label(c)}: {(_clicked == null ? "no click came" : $"the click went to {_clicked.GetType().Name}")}");
            return false;
        }

        /// <summary>Whatever covers the whole of <paramref name="root"/> is what shows (a question over the page).</summary>
        static FrameworkElement Top(FrameworkElement root)
        {
            for (int i = VisualTreeHelper.GetChildrenCount(root) - 1; i >= 0; i--)
            {
                if (VisualTreeHelper.GetChild(root, i) is not FrameworkElement f || !f.IsVisible)
                    continue;
                if (Math.Abs(f.ActualWidth - root.ActualWidth) > 1 || Math.Abs(f.ActualHeight - root.ActualHeight) > 1)
                    continue;
                if (f is Panel { Background: not null } or Border { Background: not null })
                    return Top(f);
                var inner = Top(f);
                if (!ReferenceEquals(inner, f))
                    return inner;
            }
            return root;
        }

        /// <summary>Texts lying over each other or over a control, or cut by what holds them.</summary>
        public void Lint(string area, FrameworkElement? root)
        {
            if (root == null || !root.IsVisible)
                return;
            root = Top(root);
            var texts = new List<(TextBlock Text, Rect Box)>();
            var solids = new List<(FrameworkElement Solid, Rect Box)>();
            var stack = new Stack<DependencyObject>([root]);
            while (stack.Count > 0)
            {
                var node = stack.Pop();
                // What is drawn on the picture is the user's own, and may lie anywhere.
                if (node is Edit.EditCanvas or UIElement { IsVisible: false } or UIElement { Opacity: < 0.05 })
                    continue;
                for (int i = VisualTreeHelper.GetChildrenCount(node) - 1; i >= 0; i--)
                    stack.Push(VisualTreeHelper.GetChild(node, i));
                if (node is not FrameworkElement { ActualWidth: > 0, ActualHeight: > 0 } e)
                    continue;
                Rect box;
                try
                {
                    box = e.TransformToAncestor(_window).TransformBounds(new Rect(e.RenderSize));
                }
                catch (InvalidOperationException)
                {
                    continue;
                }
                if (Edit.FitPanel.IsLeftOut(e))
                    continue; // left out for lack of room (FitPanel lays it out of sight)
                if (e is TextBlock { Text.Length: > 0 } text)
                {
                    texts.Add((text, box));
                    Cut(area, text, box);
                }
                else if (e is Slider or ButtonBase or ComboBox or TextBox && e.TemplatedParent is not (ComboBox or Slider or ScrollBar or TextBoxBase))
                    solids.Add((e, box));
            }
            for (int i = 0; i < texts.Count; i++)
            {
                for (int j = i + 1; j < texts.Count; j++)
                    // Layers of one sample in one tile (a text's outline) are one text.
                    if (Overlap(texts[i].Box, texts[j].Box) is { } both && !(texts[i].Text.Text == texts[j].Text.Text && Ancestors(texts[i].Text).OfType<ButtonBase>().FirstOrDefault() is { } owner && Ancestors(texts[j].Text).Contains(owner)))
                        Say(FormattableString.Invariant($"OVER {area}: '{Short(texts[i].Text.Text)}' and '{Short(texts[j].Text.Text)}' share {both.Width:F0}x{both.Height:F0} at {both.X:F0},{both.Y:F0}"));
                foreach (var (solid, box) in solids)
                    // A field's hint lies over it while it is empty, and lets presses through to it.
                    if (!Ancestors(texts[i].Text).Contains(solid) && solid is not ContentControl { Content: null } && !(solid is TextBox { Text.Length: 0 } && !texts[i].Text.IsHitTestVisible)
                        && Overlap(texts[i].Box, box) is { } both)
                        Say(FormattableString.Invariant($"OVER {area}: '{Short(texts[i].Text.Text)}' on {solid.GetType().Name} {Label(solid)} share {both.Width:F0}x{both.Height:F0} at {both.X:F0},{both.Y:F0}"));
            }
        }

        static Rect? Overlap(Rect a, Rect b)
        {
            var both = Rect.Intersect(a, b);
            return !both.IsEmpty && both.Width > 2 && both.Height > 2 ? both : null;
        }

        static string Short(string text) => text.Length > 30 ? text[..30] + "…" : text.Replace('\n', ' ');

        void Cut(string area, TextBlock text, Rect box)
        {
            var whole = new TextBlock { Text = text.Text, FontFamily = text.FontFamily, FontSize = text.FontSize, FontWeight = text.FontWeight, FontStyle = text.FontStyle };
            bool wraps = text.TextWrapping != TextWrapping.NoWrap;
            TextOptions.SetTextFormattingMode(whole, TextOptions.GetTextFormattingMode(text));
            whole.TextWrapping = text.TextWrapping;
            whole.Measure(new Size(wraps ? text.ActualWidth : double.PositiveInfinity, double.PositiveInfinity));
            if (whole.DesiredSize.Width > text.ActualWidth + 1.5 || whole.DesiredSize.Height > text.ActualHeight + 1.5)
                Say(FormattableString.Invariant(
                    $"{(text.TextTrimming == TextTrimming.None ? "CUT" : "SHORTENED")} {area}: '{Short(text.Text)}' wants {whole.DesiredSize.Width:F0}x{whole.DesiredSize.Height:F0}, has {text.ActualWidth:F0}x{text.ActualHeight:F0}"));
            // Held in by something smaller than itself.
            foreach (var a in Ancestors(text).OfType<UIElement>().Skip(1))
            {
                if (ReferenceEquals(a, _window) || a is ScrollContentPresenter)
                    break; // scrolled out of view is not cut
                var clip = VisualTreeHelper.GetClip(a)?.Bounds;
                if (clip == null && !a.ClipToBounds)
                    continue;
                try
                {
                    var keep = a.TransformToAncestor(_window).TransformBounds(clip ?? new Rect(a.RenderSize));
                    var left = Rect.Intersect(box, keep);
                    if (left.IsEmpty || left.Width < box.Width - 1.5 || left.Height < box.Height - 1.5)
                    {
                        if (!left.IsEmpty && text.TextTrimming == TextTrimming.None)
                            Say(FormattableString.Invariant($"CUT {area}: '{Short(text.Text)}' is {box.Width:F0}x{box.Height:F0}, shows {left.Width:F0}x{left.Height:F0}, held by {a.GetType().Name}"));
                        return;
                    }
                }
                catch (InvalidOperationException)
                {
                    return;
                }
            }
        }

        /// <summary>The picture of a clip keeps the clip's shape.</summary>
        public void Shape(string area, Image image, double aspect)
        {
            if (image.ActualWidth <= 0 || image.ActualHeight <= 0)
            {
                Say($"PICTURE {area}: no size yet");
                return;
            }
            double shown = image.ActualWidth / image.ActualHeight;
            string note = FormattableString.Invariant($"{image.ActualWidth:F0}x{image.ActualHeight:F0} shape {shown:F3} (clip {aspect:F3}) source {image.Source?.GetType().Name}");
            Say(Math.Abs(shown - aspect) > 0.02 ? $"PICTURE WRONG {area}: {note}" : $"picture {area}: {note}");
        }

        /// <summary>A picture of the window, as the screen would have it.</summary>
        public void Shot(string name)
        {
            foreach (char bad in Path.GetInvalidFileNameChars())
                name = name.Replace(bad, ' ');
            var dpi = VisualTreeHelper.GetDpi(_window);
            int width = (int)(_window.ActualWidth * dpi.DpiScaleX), height = (int)(_window.ActualHeight * dpi.DpiScaleY);
            string file = Path.Combine(_folder, $"{_size} {name}.png");
            using var bitmap = new System.Drawing.Bitmap(width, height);
            using (var g = System.Drawing.Graphics.FromImage(bitmap))
            {
                IntPtr dc = g.GetHdc();
                PrintWindow(_hwnd, dc, 2 /* PW_RENDERFULLCONTENT */);
                g.ReleaseHdc(dc);
            }
            if (!Blank(bitmap))
            {
                bitmap.Save(file, System.Drawing.Imaging.ImageFormat.Png);
                return;
            }
            // A desktop of its own is never composed: Windows hands back an empty window. The window's own drawing then
            // (its real layout and state; only Windows' frame and pop-ups are left out).
            var picture = new System.Windows.Media.Imaging.RenderTargetBitmap(width, height, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
            picture.Render(_window);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(picture));
            using var stream = File.Create(file);
            encoder.Save(stream);
        }

        /// <summary>
        /// The window as the screen has it, picture after picture for <paramref name="ms"/> on a thread of its own (the window's
        /// thread may be held meanwhile): how much of each is the editor's dark canvas and how much was not drawn at all (owner,
        /// 2026-11-21: "a black screen" on the way into the editor), said on the console; the pictures in the folder at half size.
        /// </summary>
        public Task Film(string name, int ms) => Task.Run(() =>
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var frames = new List<(long At, System.Drawing.Bitmap Half, string Note)>();
            while (clock.ElapsedMilliseconds < ms)
            {
                long at = clock.ElapsedMilliseconds;
                GetWindowRect(_hwnd, out var place);
                int width = place.Right - place.Left, height = place.Bottom - place.Top;
                if (width <= 0 || height <= 0)
                    continue;
                using var full = new System.Drawing.Bitmap(width, height);
                using (var g = System.Drawing.Graphics.FromImage(full))
                {
                    IntPtr dc = g.GetHdc();
                    PrintWindow(_hwnd, dc, 2 /* PW_RENDERFULLCONTENT */);
                    g.ReleaseHdc(dc);
                }
                int canvas = 0, black = 0, all = 0;
                for (int x = 8; x < width; x += 16)
                    for (int y = 8; y < height; y += 16)
                    {
                        var c = full.GetPixel(x, y);
                        int top = Math.Max(c.R, Math.Max(c.G, c.B));
                        all++;
                        if (top <= 4)
                            black++;
                        else if (top <= 0x1C) // the editor's canvas (Player, #171211)
                            canvas++;
                    }
                frames.Add((at, new System.Drawing.Bitmap(full, width / 2, height / 2), $"{at,4} ms {width}x{height} at {place.Left},{place.Top}: canvas {canvas * 100 / all}%, not drawn {black * 100 / all}%"));
            }
            foreach (var (at, half, note) in frames)
            {
                Console.WriteLine($"FILM {name}: {note}");
                half.Save(Path.Combine(_folder, $"film {name} {at:0000}.jpg"), System.Drawing.Imaging.ImageFormat.Jpeg);
                half.Dispose();
            }
        });

        /// <summary>
        /// What the screen itself shows in the window's corners once it has grown (the band around the page the editor came from,
        /// which the window's own picture cannot tell from a frame Windows composed before the window drew), hundreds of times a
        /// second on a thread of its own: each change of what is there said on the console, with its picture in the folder
        /// (owner, 2026-11-21: "small flickers" as the editor opens). Nothing outside the window is read.
        /// </summary>
        public Task ScreenFilm(string name, int ms) => Task.Run(() =>
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            string last = "";
            int looks = 0;
            while (clock.ElapsedMilliseconds < ms)
            {
                GetWindowRect(_hwnd, out var place);
                int width = place.Right - place.Left, height = place.Bottom - place.Top;
                if (width <= 0 || height <= 0)
                    continue;
                long at = clock.ElapsedMilliseconds;
                looks++;
                using var picture = new System.Drawing.Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
                using (var g = System.Drawing.Graphics.FromImage(picture))
                    g.CopyFromScreen(place.Left, place.Top, 0, 0, picture.Size);
                var bits = picture.LockBits(new System.Drawing.Rectangle(0, 0, width, height), System.Drawing.Imaging.ImageLockMode.ReadOnly, picture.PixelFormat);
                var pixels = new int[width * height];
                Marshal.Copy(bits.Scan0, pixels, 0, pixels.Length);
                picture.UnlockBits(bits);
                // The side bar's chosen item (Accent, #F48BA4): where the page under the editor stands on the screen.
                long sumX = 0, sumY = 0, pink = 0;
                for (int y = 0; y < height; y += 2)
                    for (int x = 0; x < width; x += 2)
                    {
                        int c = pixels[y * width + x];
                        if (Math.Abs((c >> 16 & 255) - 0xF4) <= 4 && Math.Abs((c >> 8 & 255) - 0x8B) <= 4 && Math.Abs((c & 255) - 0xA4) <= 4)
                        {
                            sumX += x;
                            sumY += y;
                            pink++;
                        }
                    }
                string Colour(int x, int y) => (pixels[Math.Clamp(y, 0, height - 1) * width + Math.Clamp(x, 0, width - 1)] & 0xFFFFFF).ToString("X6");
                string note = (pink > 50 ? $"page at screen {place.Left + sumX / pink},{place.Top + sumY / pink} ({pink} pink)" : "page not seen")
                    + $", window {width}x{height} at {place.Left},{place.Top}, edges left {Colour(6, height / 2)} right {Colour(width - 7, height / 2)} bottom {Colour(width / 2, height - 7)}";
                if (note != last)
                    Console.WriteLine($"SCREEN {name}: {at,4} ms (look {looks}) {note}");
                last = note;
            }
            Console.WriteLine($"SCREEN {name}: {looks} looks");
        });

        [StructLayout(LayoutKind.Sequential)]
        struct FilmRect { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out FilmRect place);

        /// <summary>Every pixel one colour: nothing was drawn.</summary>
        static bool Blank(System.Drawing.Bitmap bitmap)
        {
            var first = bitmap.GetPixel(0, 0);
            for (int x = 0; x < bitmap.Width; x += 37)
                for (int y = 0; y < bitmap.Height; y += 29)
                    if (bitmap.GetPixel(x, y) != first)
                        return false;
            return true;
        }

        /// <summary>A place in the window as a mouse message says it: a window mirrored for Arabic reads it from its own right edge.</summary>
        IntPtr Message(Point at)
        {
            var dpi = VisualTreeHelper.GetDpi(_window);
            bool mirrored = (GetWindowLong(_hwnd, -20) & 0x400000) != 0;
            return Pack((int)((mirrored ? _window.ActualWidth - at.X : at.X) * dpi.DpiScaleX), (int)(at.Y * dpi.DpiScaleY));
        }

        /// <summary>What this thread reads as the left button's state: messages alone leave it up.</summary>
        static void LeftHeld(bool down)
        {
            var keys = new byte[256];
            GetKeyboardState(keys);
            keys[1 /* VK_LBUTTON */] = (byte)(down ? 0x80 : 0);
            SetKeyboardState(keys);
        }

        static IntPtr Pack(int x, int y) => new((short)x & 0xFFFF | ((short)y & 0xFFFF) << 16);

        static bool OnTestDesktop()
        {
            var name = new char[64];
            return GetUserObjectInformationW(GetThreadDesktop(GetCurrentThreadId()), 2 /* UOI_NAME */, name, name.Length * 2, out _)
                && new string(name).TrimEnd('\0') == "KairosTests";
        }

        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);
        [DllImport("user32.dll")] static extern bool GetKeyboardState(byte[] keys);
        [DllImport("user32.dll")] static extern bool SetKeyboardState(byte[] keys);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr window, int index);
        [DllImport("user32.dll")] static extern IntPtr GetThreadDesktop(uint thread);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetUserObjectInformationW(IntPtr handle, int index, char[] info, int length, out int needed);
    }
}
