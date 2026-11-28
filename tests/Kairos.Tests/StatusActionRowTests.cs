using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Kairos.App;
using Kairos.Engine;
using Kairos.Settings;
using Kairos.Ui;
using Kairos.Ui.Pages;

namespace Kairos.Tests;

/// <summary>The Status page's actions: a row of their own under the picture, each button with its icon, its name and its key.</summary>
public static class StatusActionRowTests
{
    static StatusDto Status(bool recording = false, bool paused = false, double seconds = 0, long bytes = 0) =>
        new(new EngineStatus(true, recording, 60, 0, 0, 0, 300, 300, "obs_nvenc_av1_tex", 2560, 1440, 700, 600, @"D:\Clips", false, null, paused, seconds, bytes),
            null, null, false, false, "1.2.0");

    /// <summary>The real page on a model with a test settings file and no engine, in a window far off screen; <paramref name="check"/> sees it laid out.</summary>
    static void WithPage(bool replay, StatusDto? status, Action<StatusPage, SettingsViewModel> check, string language = "en", double width = 1200, double viewport = 1400) => OnSta(() => LanguageTests.WithLanguage(language, () =>
    {
        if (Application.Current == null)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add((ResourceDictionary)Application.LoadComponent(new Uri("/Kairos;component/Ui/Theme.xaml", UriKind.Relative)));
        }
        var factory = SettingsViewModel.PreviewFactory;
        SettingsViewModel.PreviewFactory = () => null;
        string path = Path.Combine(Path.GetTempPath(), "kairos-actionrow-" + Guid.NewGuid().ToString("N") + ".json");
        Window? window = null;
        try
        {
            var s = new AppSettings();
            s.Normalize();
            var vm = new SettingsViewModel { SettingsPath = path, Send = (_, _) => null };
            vm.SeedSettings(s);
            vm.SeedReplay(replay);
            if (status != null)
                vm.SeedStatus(status);
            var page = new StatusPage { DataContext = vm, Width = width };
            window = WindowPlacement.OffScreen(new Window { Width = width + 100, Height = viewport, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, FlowDirection = language == "ar" ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, Content = new ScrollViewer { Content = page } });
            window.Show();
            window.UpdateLayout();
            check(page, vm);
        }
        finally
        {
            window?.Close();
            SettingsViewModel.PreviewFactory = factory;
            File.Delete(path);
        }
    }));

    static IEnumerable<T> Below<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T found)
                yield return found;
            foreach (var deeper in Below<T>(child))
                yield return deeper;
        }
    }

    static Panel Row(StatusPage page) => page.FindName("Actions") as Panel ?? throw new InvalidOperationException("the page has no row of actions (Actions)");

    /// <summary>The row's places showing now (a button, or Stop and Pause sharing one while recording), in the order the row lays them out.</summary>
    static List<FrameworkElement> Slots(StatusPage page) => Row(page).Children.OfType<FrameworkElement>().Where(c => c.Visibility == Visibility.Visible).ToList();

    /// <summary>The buttons showing now, in the order the row lays them out; the two parts of a shared place each on their own.</summary>
    static List<ButtonBase> Shown(StatusPage page) =>
        Slots(page).SelectMany(s => s is ButtonBase b ? new List<ButtonBase> { b } : Below<ButtonBase>(s).ToList()).ToList();

    /// <summary>The place in the row that holds <paramref name="button"/>.</summary>
    static FrameworkElement SlotOf(StatusPage page, DependencyObject button)
    {
        var up = button;
        while (VisualTreeHelper.GetParent(up) is { } parent && !ReferenceEquals(parent, Row(page)))
            up = parent;
        return (FrameworkElement)up;
    }

    /// <summary>The middle of <paramref name="e"/> across the screen, left to right in both languages (the picture never mirrors).</summary>
    static double Middle(StatusPage page, FrameworkElement e) => e.TranslatePoint(new Point(e.ActualWidth / 2, 0), (UIElement)page.FindName("Stage")!).X;

    static string Words(DependencyObject button) => string.Join("|", Below<TextBlock>(button).Where(t => t.Text.Length > 0).Select(t => t.Text));

    [Test]
    public static void The_picture_holds_no_buttons() => WithPage(replay: true, Status(), (page, vm) =>
    {
        var stage = (FrameworkElement)page.FindName("Stage")!;
        var picture = (DependencyObject)stage.Parent; // the card the live picture, its head and its foot share
        // Restart Kairos and Save a report stay: they only mend a replay that could not start, and are no action of the row.
        var buttons = Below<ButtonBase>(picture).Where(b => !ReferenceEquals(b.Command, vm.RestartCommand) && !ReferenceEquals(b.Command, vm.ReportCommand)).ToList();
        Assert.True(buttons.Count == 0, "no button over the picture: " + string.Join(", ", buttons.Select(Words)));
        Assert.True(!Below<SaveMorph>(picture).Any(), "not Save clip either");
    });

    [Test]
    public static void The_row_names_every_action() => WithPage(replay: true, Status(), (page, vm) =>
    {
        var shown = Shown(page);
        string[] names = ["status.saveNow", "status.record", "status.shot", "status.pause"];
        Assert.Equal(4, shown.Count, "Save clip, Start recording, Take screenshot and Pause instant replay: " + string.Join(" / ", shown.Select(Words)));
        ICommand[] commands = [vm.SaveNowCommand, vm.RecordCommand, vm.ScreenshotCommand, vm.PauseCommand];
        for (int i = 0; i < 4; i++)
        {
            Assert.True(Words(shown[i]).Contains(Text.Get(names[i]), StringComparison.Ordinal), $"button {i + 1} says {Text.Get(names[i])}: " + Words(shown[i]));
            Assert.True(ReferenceEquals(commands[i], shown[i].Command), $"button {i + 1} keeps its command");
        }
        double[] left = shown.Select(b => b.TranslatePoint(new Point(), page).X).ToArray();
        Assert.True(left.Zip(left.Skip(1), (a, b) => a < b).All(x => x), "in reading order, left to right in English: " + string.Join(", ", left) + " of " + Row(page).ActualWidth + ", buttons " + string.Join(", ", shown.Select(b => b.ActualWidth)));
    });

    [Test]
    public static void Recording_turns_start_into_stop_with_its_time() => WithPage(replay: true, Status(recording: true, seconds: 83, bytes: 5_000_000), (page, vm) =>
    {
        var shown = Shown(page);
        var stop = shown.SingleOrDefault(b => ReferenceEquals(b.Command, vm.RecordCommand));
        Assert.True(stop != null, "one button still holds the recording command: " + string.Join(" / ", shown.Select(Words)));
        Assert.True(Words(stop!).Contains(Text.Get("status.stopRecord"), StringComparison.Ordinal), "it says Stop: " + Words(stop!));
        Assert.True(vm.RecordDetail.Length > 0 && Words(stop!).Contains(vm.RecordDetail, StringComparison.Ordinal), "with the time and size: " + Words(stop!));
        var pause = shown.SingleOrDefault(b => ReferenceEquals(b.Command, vm.PauseRecordCommand));
        Assert.True(pause != null, "and Pause recording on it");
        Assert.True(!Below<TextBlock>(page).Any(t => t.IsVisible && t.Text == Text.Get("status.recording")), "no strip of its own under the picture");
        Assert.True(Below<TextBlock>(page).Count(t => t.IsVisible && t.Text == vm.RecordDetail) == 1, "the time and size are shown once, in the row");
    });

    static string? IconOf(DependencyObject button) => Below<PhIcon>(button).Single().Kind;

    [Test]
    public static void A_paused_recording_offers_resume() => WithPage(replay: true, Status(recording: true, paused: true, seconds: 83, bytes: 5_000_000), (page, vm) =>
    {
        var pause = Shown(page).SingleOrDefault(b => ReferenceEquals(b.Command, vm.PauseRecordCommand));
        Assert.True(pause != null, "Pause's part shows while paused");
        Assert.Equal("play", IconOf(pause!), "its icon is play");
        Assert.Equal(Text.Get("tray.resumeRecord"), System.Windows.Automation.AutomationProperties.GetName(pause!), "and it is named Resume recording");
    });

    /// <summary>While recording Pause sits on Stop, one place of the row: four places in every state, so the row never reflows when a recording starts.</summary>
    [Test]
    public static void Recording_puts_pause_on_stop_in_one_of_four_places()
    {
        foreach (string language in new[] { "en", "ar" })
            foreach (bool paused in new[] { false, true })
                WithPage(replay: true, Status(recording: true, paused: paused, seconds: 83, bytes: 5_000_000), (page, vm) =>
                {
                    string when = $"{language}{(paused ? ", paused" : "")}";
                    var slots = Slots(page);
                    Assert.Equal(4, slots.Count, $"{when}: Save clip, Stop with Pause, Take screenshot, Pause instant replay: " + string.Join(" / ", slots.Select(Words)));
                    var stop = Shown(page).Single(b => ReferenceEquals(b.Command, vm.RecordCommand));
                    var pause = Shown(page).Single(b => ReferenceEquals(b.Command, vm.PauseRecordCommand));
                    Assert.True(ReferenceEquals(SlotOf(page, stop), SlotOf(page, pause)), $"{when}: Stop and Pause share one place");
                    Assert.True(ReferenceEquals(SlotOf(page, stop), slots[1]), $"{when}: where Start recording was");
                    Assert.True(language == "ar" ? Middle(page, pause) < Middle(page, stop) : Middle(page, pause) > Middle(page, stop),
                        $"{when}: Pause at the place's end ({(language == "ar" ? "left" : "right")}): Pause at {Middle(page, pause)}, Stop at {Middle(page, stop)}");
                    Assert.True(pause.ActualWidth < stop.ActualWidth / 2, $"{when}: Pause is the narrow part: {pause.ActualWidth} of Stop's {stop.ActualWidth}");
                    Assert.True(stop.ActualWidth >= stop.DesiredSize.Width - 0.5, $"{when}: Stop's name is never cut: {stop.ActualWidth} of {stop.DesiredSize.Width}");
                    Assert.True(new[] { stop, pause }.All(b => b.Focusable && b.IsTabStop), $"{when}: each part a Tab stop of its own");
                }, language);
    }

    /// <summary>A common window (about 1120×710, a page about 850 wide), Arabic at 1280×720 (about 1010) and the editor's 1760×990 (about 1490): recording keeps one line.</summary>
    [Test]
    public static void Recording_keeps_the_row_on_one_line_where_four_fit()
    {
        // Stop's time and size sit beside its name: a long recording ("1:02:34 • 12.4 GB") keeps one line too.
        foreach (var (language, width, paused, seconds, bytes) in new[] { ("en", 850.0, false, 83, 5_000_000L), ("en", 850.0, true, 83, 5_000_000L),
                     ("en", 850.0, false, 754, 1_200_000_000L), ("en", 850.0, false, 3754, 12_400_000_000L), ("ar", 1010.0, false, 3754, 12_400_000_000L),
                     ("ar", 1010.0, false, 83, 5_000_000L), ("ar", 1010.0, true, 83, 5_000_000L), ("en", 1490.0, false, 83, 5_000_000L), ("ar", 1490.0, false, 83, 5_000_000L) })
            WithPage(replay: true, Status(recording: true, paused: paused, seconds: seconds, bytes: bytes), (page, vm) =>
            {
                string when = $"{language} {width} {seconds} s{(paused ? " paused" : "")}";
                var slots = Slots(page);
                double top = slots[0].TranslatePoint(new Point(), page).Y;
                Assert.True(slots.All(s => Math.Abs(s.TranslatePoint(new Point(), page).Y - top) < 0.5) && Row(page).ActualHeight <= 49,
                    $"{when}: one line ({Row(page).ActualHeight} high): " + string.Join(", ", slots.Select(s => s.TranslatePoint(new Point(), page))));
                Assert.True(slots.All(s => s.ActualWidth >= s.DesiredSize.Width - 0.5), $"{when}: no place narrower than what it holds");
                var stop = Shown(page).Single(b => ReferenceEquals(b.Command, vm.RecordCommand));
                if (KeyCaps.GetHidden(Row(page)) && !string.IsNullOrEmpty(vm.HkRecord))
                    Assert.True(SlotOf(page, stop).ToolTip is string tip && tip.Contains(Text.Get("status.stopRecord"), StringComparison.Ordinal) && tip.Contains(vm.HkRecord, StringComparison.Ordinal),
                        $"{when}: caps hidden, Stop's key in its tooltip: {SlotOf(page, stop).ToolTip}");
            }, language, width);
    }

    /// <summary>Pause's part is its icon alone: its name for screen readers, its command, and its name and key in its tooltip.</summary>
    [Test]
    public static void The_pause_part_has_its_name_command_and_key() => WithPage(replay: true, Status(recording: true, seconds: 83, bytes: 5_000_000), (page, vm) =>
    {
        var pause = Shown(page).Single(b => ReferenceEquals(b.Command, vm.PauseRecordCommand));
        Assert.Equal(Text.Get("tray.pauseRecord"), System.Windows.Automation.AutomationProperties.GetName(pause), "named Pause recording");
        Assert.Equal("", Words(pause), "no words on it, only its icon");
        Assert.Equal("pause", IconOf(pause), "the pause icon while it records");
        Assert.True(!string.IsNullOrEmpty(vm.HkPauseRecord), "a pause key by default");
        Assert.Equal($"{Text.Get("tray.pauseRecord")} ({vm.HkPauseRecord})", pause.ToolTip as string, "its name and key in its tooltip");
        vm.HkPauseRecord = "";
        page.UpdateLayout();
        Assert.Equal(Text.Get("tray.pauseRecord"), pause.ToolTip as string, "no key: its name alone");
    });

    [Test]
    public static void Replay_off_makes_recording_the_rose_one() => WithPage(replay: false, Status(), (page, vm) =>
    {
        var shown = Shown(page);
        Assert.True(!shown.Any(b => b is SaveMorph || ReferenceEquals(b.Command, vm.PauseCommand)), "no Save clip and no replay pause: " + string.Join(" / ", shown.Select(Words)));
        var record = shown.SingleOrDefault(b => ReferenceEquals(b.Command, vm.RecordCommand));
        Assert.True(record != null, "Start recording shows");
        Assert.True(ReferenceEquals(record!.Style, page.FindResource("Primary")), "in the solid rose style");
        Assert.True(Shown(page).Count(b => ReferenceEquals(b.Style, page.FindResource("Primary"))) == 1, "the only one");
    });

    [Test]
    public static void With_no_engine_only_start_shows_and_leaves_no_gap() => WithPage(replay: true, null, (page, vm) =>
    {
        var shown = Shown(page);
        Assert.Equal(1, shown.Count, "only Start: " + string.Join(" / ", shown.Select(Words)));
        Assert.True(ReferenceEquals(shown[0].Command, vm.StartEngineCommand), "it starts the engine");
        Assert.True(Row(page).ActualHeight <= 49, "one line of it, no height left over: " + Row(page).ActualHeight);
        double cell = (Row(page).ActualWidth - 3 * 10) / 4;
        Assert.True(Math.Abs(shown[0].ActualWidth - cell) < 1, $"one column wide, not the page: {shown[0].ActualWidth} of {cell}");
        Assert.True(shown[0].TranslatePoint(new Point(), page).X < 1, "at the reading start");
    });

    [Test]
    public static void Replay_off_leaves_its_two_buttons_in_the_first_two_of_four_columns() => WithPage(replay: false, Status(), (page, _) =>
    {
        var shown = Shown(page);
        double cell = (Row(page).ActualWidth - 3 * 10) / 4;
        Assert.Equal(2, shown.Count, "Start recording and Take screenshot");
        Assert.True(shown.All(b => Math.Abs(b.ActualWidth - cell) < 1), $"each one column wide: {string.Join(", ", shown.Select(b => b.ActualWidth))} of {cell}");
        Assert.True(shown[0].TranslatePoint(new Point(), page).X < 1 && Math.Abs(shown[1].TranslatePoint(new Point(), page).X - (cell + 10)) < 1, "the first two columns");
    });

    [Test]
    public static void Every_button_has_a_name_for_screen_readers()
    {
        void Named(bool replay, StatusDto? status) => WithPage(replay, status, (page, _) =>
            Assert.True(Shown(page).All(b => System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(b)?.GetName() is { Length: > 0 }),
                "every button of the row is named: " + string.Join(" / ", Shown(page).Select(b => $"[{System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(b)?.GetName()}] {Words(b)}"))));
        Named(true, Status());
        Named(false, Status());
        Named(true, null);
        Named(true, Status(recording: true, seconds: 83, bytes: 5_000_000));
        Named(true, Status(recording: true, paused: true, seconds: 83, bytes: 5_000_000));
    }

    static double RowBottom(StatusPage page)
    {
        DependencyObject? up = page;
        while (up != null && up is not ScrollViewer)
            up = VisualTreeHelper.GetParent(up);
        return Row(page).TranslatePoint(new Point(0, Row(page).ActualHeight), (ScrollViewer)up!).Y;
    }

    /// <summary>The smallest window (page about 730 wide, 470 high under the title): the picture gives up height, the row shows whole, every line of it.</summary>
    [Test]
    public static void The_smallest_window_shows_the_whole_row_in_every_state()
    {
        foreach (string language in new[] { "en", "ar" })
            foreach (var (name, replay, status) in new (string, bool, StatusDto?)[]
            {
                ("idle", true, Status()), ("replay off", false, Status()), ("engine off", true, null),
                ("recording", true, Status(recording: true, seconds: 83, bytes: 5_000_000)),
            })
                WithPage(replay, status, (page, _) =>
                {
                    double bottom = RowBottom(page);
                    Assert.True(bottom <= 470.5, $"{language} {name}: the row ends at {bottom} in a 470 high window ({Row(page).ActualHeight} high, {Slots(page).Count} places)");
                }, language, 730, 470);
    }

    [Test]
    public static void Caps_come_back_when_the_window_widens_and_their_tooltips_go() => WithPage(replay: true, Status(), (page, _) =>
    {
        var window = Window.GetWindow(page)!;
        Assert.True(KeyCaps.GetHidden(Row(page)) && Shown(page).All(b => b.ToolTip is string), "narrow: caps hidden, keys in the tooltips");
        page.Width = 1700;
        window.Width = 1800;
        window.UpdateLayout();
        Assert.True(!KeyCaps.GetHidden(Row(page)), "wide: caps shown again");
        Assert.True(Shown(page).All(b => b.ToolTip == null), "and no tooltip left");
        Assert.True(Below<KeyCaps>(page).Any(k => k.Visibility == Visibility.Visible), "the caps are on the buttons");
    }, width: 700);

    /// <summary>At the width where caps with and without differ by a sliver, the row never flips between the two on repeated layouts.</summary>
    [Test]
    public static void The_caps_choice_holds_at_the_exact_boundary_width() => OnSta(() =>
    {
        ActionRow Row4(out List<KeyCaps> caps)
        {
            var row = new ActionRow { Gap = 10 };
            caps = [];
            for (int i = 0; i < 4; i++)
            {
                var keys = new KeyCaps { Keys = "Alt+F7" };
                caps.Add(keys);
                row.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { new Border { Width = 150, Height = 40 }, keys } });
            }
            return row;
        }
        var probe = Row4(out var probeCaps);
        probe.Measure(new Size(2000, 100));
        double boundary = 4 * (150 + probeCaps[0].ShownWidth) + 30;
        var row = Row4(out var caps);
        bool Hidden(double width)
        {
            for (int pass = 0; pass < 2; pass++)
            {
                row.InvalidateMeasure();
                row.Measure(new Size(width, 100));
            }
            return KeyCaps.GetHidden(row);
        }
        Assert.True(!Hidden(2000), "room: caps shown");
        Assert.True(Hidden(boundary - 0.5), "a little short: hidden");
        Assert.True(Hidden(boundary), "at the boundary it stays hidden (a DIP to spare is needed to show them again)");
        Assert.True(Hidden(boundary + 0.5), "still");
        Assert.True(!Hidden(boundary + 2), "a DIP and more: shown");
        Assert.True(!Hidden(boundary), "once shown, at the boundary they stay (they fit)");
    });

    [Test]
    public static void A_cleared_key_leaves_no_caps_and_no_gap() => WithPage(replay: true, Status(), (page, vm) =>
    {
        var shot = Shown(page).Single(b => ReferenceEquals(b.Command, vm.ScreenshotCommand));
        var caps = Below<KeyCaps>(shot).Single();
        Assert.True(caps.Visibility == Visibility.Visible, "the screenshot key shows as caps");
        vm.HkScreenshot = "";
        page.UpdateLayout();
        Assert.True(caps.Visibility == Visibility.Collapsed, "cleared: no caps");
        Assert.Equal(0.0, caps.ActualWidth, "and no width");
    });

    /// <summary>The smallest window's page (about 730 wide) in Arabic while recording, the longest names: each place whole, inside the page, none over another.</summary>
    [Test]
    public static void Arabic_at_the_smallest_window_cuts_no_name() => WithPage(replay: true, Status(recording: true, seconds: 83, bytes: 5_000_000), (page, vm) =>
    {
        var slots = Slots(page);
        Assert.Equal(4, slots.Count, "Save clip, Stop with Pause, Take screenshot and Pause instant replay");
        var boxes = slots.Select(b => new Rect(b.TranslatePoint(new Point(), page), new Size(b.ActualWidth, b.ActualHeight))).ToList();
        for (int i = 0; i < slots.Count; i++)
        {
            Assert.True(boxes[i].Left >= -0.5 && boxes[i].Right <= page.ActualWidth + 0.5, $"{Words(slots[i])} inside the page: {boxes[i]} of {page.ActualWidth}");
            Assert.True(boxes[i].Width >= slots[i].DesiredSize.Width - 0.5, $"{Words(slots[i])} not narrower than its name");
            for (int j = i + 1; j < slots.Count; j++)
                Assert.True(!boxes[i].IntersectsWith(Rect.Inflate(boxes[j], -0.5, -0.5)), $"{Words(slots[i])} and {Words(slots[j])} do not overlap");
        }
        var stop = Shown(page).Single(b => ReferenceEquals(b.Command, vm.RecordCommand));
        Assert.True(stop.ActualWidth >= stop.DesiredSize.Width - 0.5, $"Stop's part not narrower than its name: {stop.ActualWidth} of {stop.DesiredSize.Width}");
        Assert.True(slots.Any(b => Words(b).Contains(Text.Get("status.pause"), StringComparison.Ordinal)), "the longest name is there: " + Text.Get("status.pause"));
    }, language: "ar", width: 730);

    /// <summary>The window's default page (about 830 wide): four equal buttons on one line, 40 high; the caps may go for it, their keys then in the tooltip.</summary>
    [Test]
    public static void At_the_default_window_four_equal_buttons_make_one_line() => WithPage(replay: true, Status(), (page, vm) =>
    {
        var shown = Shown(page);
        Assert.Equal(4, shown.Count, "four buttons");
        Assert.True(shown.All(b => Math.Abs(b.TranslatePoint(new Point(), page).Y - shown[0].TranslatePoint(new Point(), page).Y) < 0.5), "one line: " + Row(page).ActualHeight);
        Assert.True(shown.All(b => Math.Abs(b.ActualWidth - shown[0].ActualWidth) < 0.5), "equal columns: " + string.Join(", ", shown.Select(b => b.ActualWidth)));
        Assert.True(shown.All(b => Math.Abs(b.ActualHeight - 40) < 0.5), "40 high: " + string.Join(", ", shown.Select(b => b.ActualHeight)));
        if (KeyCaps.GetHidden(Row(page)))
            Assert.True(shown.All(b => b.ToolTip is string tip && tip.Contains('(')), "caps hidden: each key is in its tooltip");
    }, width: 830);

    /// <summary>
    /// The picture leaves room for all the page under it, so the page fits the window with no space to scroll to (owner,
    /// 2026-11-28: "a space under the latest clip"); never shorter than 220, never taller than 430.
    /// </summary>
    [Test]
    public static void The_picture_leaves_room_for_the_whole_page_under_it()
    {
        object Stage(double viewport, double row, double below) => new StageHeightConverter().Convert([viewport, row, below], typeof(double), null, null!);
        Assert.Equal(430.0, Stage(900, 48, 220), "a tall window: the design height");
        Assert.Equal(376.0, Stage(690, 48, 230), "a shorter one: what is left once the row, the meters, the latest clip and their gaps fit");
        Assert.Equal(220.0, Stage(400, 48, 230), "never below what its head and foot need");
        Assert.Equal(430.0, Stage(0, 48, 230), "no scroller: the design height");
    }

    /// <summary>The names fit one line while they can; two lines of two when it does not. Nothing is made narrower than its name.</summary>
    [Test]
    public static void The_row_wraps_to_two_lines_when_the_names_do_not_fit() => OnSta(() =>
    {
        double HeightAt(double width)
        {
            var row = new ActionRow { Gap = 8 };
            for (int i = 0; i < 4; i++)
                row.Children.Add(new Border { Width = 200, Height = 48, HorizontalAlignment = HorizontalAlignment.Center });
            row.Measure(new Size(width, double.PositiveInfinity));
            row.Arrange(new Rect(new Point(), row.DesiredSize));
            return row.DesiredSize.Height;
        }
        Assert.Equal(48.0, HeightAt(1000), "room for four: one line");
        Assert.Equal(104.0, HeightAt(700), "not for four: two of two");
    });
}
