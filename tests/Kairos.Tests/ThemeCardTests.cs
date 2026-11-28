using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Kairos.App;
using Kairos.Settings;
using Kairos.Ui;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

/// <summary>General's Theme card: one colour or two picked in a square, worn at once (once a frame while dragging), Kairos again in one press.</summary>
public static class ThemeCardTests
{
    /// <summary>An Application with Theme.xaml (one an earlier test left may have had its dictionaries taken away).</summary>
    internal static void WithApp()
    {
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        if (app.Resources["Card"] == null)
            app.Resources.MergedDictionaries.Add((ResourceDictionary)Application.LoadComponent(new Uri("/Kairos;component/Ui/Theme.xaml", UriKind.Relative)));
    }

    internal static SettingsViewModel Seeded(string path)
    {
        var s = new AppSettings();
        s.General.Language = Text.Language;
        s.Normalize();
        var vm = new SettingsViewModel { SettingsPath = path, Send = (_, _) => null };
        vm.SeedSettings(s);
        return vm;
    }

    internal static string TempSettings() => Path.Combine(Path.GetTempPath(), "kairos-theme-" + Guid.NewGuid().ToString("N") + ".json");

    static readonly ThemePalette Kairos = ThemePalette.From(ThemePalette.KairosSeed);

    /// <summary>What waits on this thread at the drawing's priority and above (a theme waiting for the next frame) is done.</summary>
    static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);

    /// <summary>A test on a seeded model and its settings file; Kairos's look again after it.</summary>
    static void WithCard(Action<SettingsViewModel, string> test) => OnSta(() =>
    {
        string path = TempSettings();
        try
        {
            WithApp();
            test(Seeded(path), path);
            Pump();
        }
        finally
        {
            ThemeAccent.Apply(Application.Current!.Resources, Kairos);
            File.Delete(path);
        }
    });

    static IEnumerable<DependencyObject> Logical(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var below in Logical(child))
                yield return below;
        }
    }

    static IEnumerable<DependencyObject> Visual(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var below in Visual(child))
                yield return below;
        }
    }

    /// <summary>The code's colours and the windows' resources (a colour left as it was included) are <paramref name="want"/>'s.</summary>
    static void SameKeys(ThemePalette want, string what)
    {
        var resources = Application.Current!.Resources;
        foreach (string key in want.Keys)
        {
            Assert.Equal($"#{want[key]:X8}", $"#{ThemeColors.Current[key]:X8}", $"{what}: {key}");
            if (resources[key] is SolidColorBrush { Color: var c })
                Assert.Equal($"#{want[key]:X8}", $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}", $"{what}: the windows' {key}");
            else
                Assert.True(key == "Bg" && want.BgEnd != null, $"{what}: the windows' {key} is {resources[key]?.GetType().Name ?? "missing"}");
        }
    }

    [Test]
    public static void General_starts_with_the_theme_card() => OnSta(() =>
    {
        WithApp();
        var page = new Kairos.Ui.Pages.GeneralPage();
        var card = ((Panel)page.Content).Children.OfType<Border>().First(b => b.Style == page.FindResource("Card"));
        var title = ((Panel)card.Child).Children.OfType<TextBlock>().First();
        Assert.Equal(Text.Get("general.cardTheme"), title.Text, "the first card's title");
    });

    [Test]
    public static void Picking_white_makes_the_app_light() => WithCard((vm, path) =>
    {
        Assert.True(vm.IsKairosTheme && vm.ThemeFirst == "#2E2726", $"Kairos's look shows its brown ({vm.ThemeFirst})");
        vm.ThemeFirst = "#FFFFFF";
        Assert.True(!vm.IsKairosTheme && !vm.IsDirty && vm.LiveDue, "worn without a Save to press: the live save is due");
        Pump();
        Assert.True(ThemeColors.Current.IsLight, "white makes the window light");
        vm.FlushLive(wait: true);
        var saved = SettingsStore.Load(path).Appearance;
        Assert.Equal("custom", saved.Theme, "written as the custom theme");
        Assert.Equal("#FFFFFF", saved.First, "with its colour");
    });

    [Test]
    public static void Reset_returns_to_kairos() => WithCard((vm, path) =>
    {
        vm.ThemeFirst = "#3366FF";
        vm.ThemeSecond = "#FF66AA";
        Pump();
        Assert.True(ThemeColors.Current.BgEnd != null && vm.HasThemeSecond, "two colours worn");
        vm.ResetThemeCommand.Execute(null);
        Pump();
        Assert.True(vm.IsKairosTheme && vm.ThemeSecond == null && !vm.HasThemeSecond, "both colours gone");
        Assert.Equal("#2E2726", vm.ThemeFirst, "the first circle shows Kairos's brown");
        SameKeys(Kairos, "Kairos again");
        vm.FlushLive(wait: true);
        Assert.Equal("kairos", SettingsStore.Load(path).Appearance.Theme, "written");
        // A first colour picked from Kairos's look starts a theme of one colour.
        vm.ThemeFirst = "#22AA44";
        Assert.True(vm.ThemeSecond == null && !vm.IsKairosTheme, "one colour");
    });

    [Test]
    public static void Random_wears_two_new_colours_each_press() => WithCard((vm, _) =>
    {
        vm.RandomThemeCommand.Execute(null);
        Pump();
        Assert.True(!vm.IsKairosTheme && vm.HasThemeSecond && ThemeColors.Current.BgEnd != null, "from Kairos's look: two colours worn");
        var seen = new HashSet<string>();
        for (int i = 0; i < 20; i++)
        {
            vm.RandomThemeCommand.Execute(null);
            Assert.True(ThemeChoice.TryHex(vm.ThemeFirst, out uint _) && ThemeChoice.TryHex(vm.ThemeSecond, out uint _) && vm.ThemeFirst != vm.ThemeSecond,
                $"two colours: {vm.ThemeFirst} {vm.ThemeSecond}");
            seen.Add(vm.ThemeFirst + vm.ThemeSecond);
        }
        Assert.True(seen.Count >= 18, $"new colours each press ({seen.Count} of 20)");
    });

    [Test]
    public static void Removing_the_second_makes_it_flat() => WithCard((vm, _) =>
    {
        vm.ThemeFirst = "#3366FF";
        vm.ThemeSecond = "#FF66AA";
        Pump();
        Assert.True(ThemeColors.Current.BgEnd != null, "a gradient first");
        vm.RemoveThemeSecondCommand.Execute(null);
        Pump();
        Assert.True(ThemeColors.Current.BgEnd == null && !vm.HasThemeSecond && vm.ThemeSecond == null, "one colour, flat");
        Assert.True(!vm.IsKairosTheme && vm.ThemeFirst == "#3366FF", "the first stays worn");
    });

    [Test]
    public static void A_drag_applies_once_per_frame() => WithCard((vm, _) =>
    {
        Pump();
        int changed = 0;
        void Count() => changed++;
        ThemeColors.Changed += Count;
        try
        {
            string last = "";
            for (int i = 0; i < 50; i++)
                vm.ThemeFirst = last = ColourMath.ToHex(i * 7, 0.8, 0.3 + i / 100.0);
            Assert.True(changed <= 2, $"{changed} theme changes before the frame (50 picks in one turn)");
            Pump();
            Assert.True(changed >= 1, "worn by the frame");
            Assert.True(ThemeChoice.TryHex(last, out uint rgb), last);
            SameKeys(ThemePalette.Discord(rgb, null), "the last pick");
        }
        finally
        {
            ThemeColors.Changed -= Count;
        }
    });

    [Test]
    public static void The_second_circle_waits_for_a_first() => WithCard((vm, _) =>
    {
        var page = new Kairos.Ui.Pages.GeneralPage { DataContext = vm };
        page.Measure(new Size(900, 3000));
        page.Arrange(new Rect(0, 0, 900, 3000));
        Pump(); // the bindings take the model
        var square = Logical(page).OfType<ThemeSquare>().Single();
        var reset = Logical(page).OfType<Button>().Single(b => ReferenceEquals(b.Command, vm.ResetThemeCommand));
        Assert.True(!square.SecondCircle.IsEnabled && !reset.IsEnabled, "Kairos's look: no second colour and nothing to reset");
        Assert.True(square.FirstCircle.IsEnabled, "the first circle starts a theme");
        Assert.Equal(Text.Get("general.themeFirst"), AutomationProperties.GetName(square.FirstCircle), "the first circle's name");
        Assert.Equal(Text.Get("general.themeAddSecond"), AutomationProperties.GetName(square.SecondCircle), "no second: the second circle adds one");
        vm.ThemeFirst = "#3366FF";
        Assert.True(square.SecondCircle.IsEnabled && reset.IsEnabled, "a first colour: a second can be added, and Kairos comes back");
        vm.ThemeSecond = "#FF66AA";
        Assert.Equal(Text.Get("general.themeSecond"), AutomationProperties.GetName(square.SecondCircle), "a second: its name");
    });

    [Test]
    public static void The_keyboard_goes_into_a_circles_picker() => WithCard((vm, _) =>
    {
        // Opened from the keyboard, the keyboard goes to the picker's hex field (no swatches over it: the owner, 2026-11-28).
        // The pop-up's content is taken out and laid out in a window off screen: no pop-up shows.
        var square = new ThemeSquare { DataContext = vm };
        var (content, _) = square.TakePicker(second: false);
        var window = WindowPlacement.OffScreen(new Window { Width = 400, Height = 400, WindowStyle = WindowStyle.None, DataContext = vm, Content = content });
        try
        {
            window.Show();
            window.UpdateLayout();
            Assert.True(!Visual(content).OfType<RadioButton>().Any(), "no suggested colours over the picker");
            Assert.True(ThemeSquare.WayIn(content) is TextBox, "the picker's hex field");
        }
        finally
        {
            window.Close();
        }
    });

    /// <summary>
    /// The picker's field dragged for two seconds over the real window on General (off screen), one move a frame: each frame's
    /// work on the window's thread (the move, the model, the theme, the layout), printed. The test desktop is never composed,
    /// so the work is what is measured, not the screen's frames. A mouse that reports at 1000 Hz sends several moves a frame:
    /// a burst of eight is measured too.
    /// </summary>
    [Test]
    public static void A_two_second_drag_on_the_picker_is_measured() => Drag(second: null, open: false);

    /// <summary>
    /// The same with the picker's pop-up open (it draws its field as it moves; on the test desktop, never shown), with one
    /// colour and then with two (the window's background a gradient written again each frame).
    /// </summary>
    [Test]
    public static void A_two_colour_drag_with_the_picker_open_is_measured()
    {
        Drag(second: null, open: true);
        Drag(second: "#FF66AA", open: true);
    }

    static void Drag(string? second, bool open) => OnSta(() => LanguageTests.WithLanguage("en", () =>
    {
        string path = TempSettings();
        WithApp();
        var vm = Seeded(path);
        var window = WindowPlacement.OffScreen(new MainWindow(vm));
        int applies = 0;
        void Count() => applies++;
        string what = $"{(second == null ? "one colour" : "two colours")}, pop-up {(open ? "open" : "closed")}";
        ThemeSquare? square = null;
        try
        {
            window.Show();
            window.ShowPage("general");
            window.UpdateLayout();
            Pump();
            square = Visual(window).OfType<ThemeSquare>().First();
            var picker = Logical(square.FirstPopup.Child).OfType<ColourPicker>().Single();
            if (second != null)
            {
                vm.ThemeFirst = "#3366FF";
                vm.ThemeSecond = second;
            }
            square.FirstPopup.IsOpen = open;
            Pump();
            window.UpdateLayout();
            Assert.True(square.FirstPopup.IsOpen == open && (second == null) == (ThemeColors.Current.BgEnd == null), $"{what}: as asked");
            var fromField = typeof(ColourPicker).GetMethod("FromField", BindingFlags.NonPublic | BindingFlags.Instance)!;
            // A place is its share of the field (0..1 across and down); in a closed pop-up the field is not laid out (taken as 1×1).
            var field = (FrameworkElement)picker.FindName("Field");
            void Move(double across, double down) => fromField.Invoke(picker, [new Point(across * Math.Max(1, field.ActualWidth), down * Math.Max(1, field.ActualHeight))]);
            double Frame(Action moves)
            {
                long start = Stopwatch.GetTimestamp();
                moves();
                Pump();
                window.UpdateLayout();
                return Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            }
            for (int i = 0; i < 10; i++) // warmed: the first theme, light and dark, the first layout of the card's new colours
                Frame(() => Move(i / 10.0, i % 2 == 0 ? 0.05 : 0.9));
            ThemeColors.Changed += Count;
            var frames = new List<double>();
            var flips = new List<double>(); // the frames that turned the window light or dark
            var sets = new List<double>();
            var clock = Stopwatch.StartNew();
            for (int step = 0; clock.Elapsed.TotalSeconds < 2; step++)
            {
                // Back and forth across the field, light to dark and back: Discord's light and dark sides both.
                double t = step / 60.0;
                bool light = ThemeColors.Current.IsLight;
                frames.Add(Frame(() =>
                {
                    long set = Stopwatch.GetTimestamp();
                    Move(0.1 + 0.8 * Math.Abs(Math.Sin(t * 2.1)), 0.05 + 0.9 * Math.Abs(Math.Sin(t * 1.3)));
                    sets.Add(Stopwatch.GetElapsedTime(set).TotalMilliseconds);
                }));
                if (ThemeColors.Current.IsLight != light)
                    flips.Add(frames[^1]);
            }
            int dragApplies = applies;
            applies = 0;
            var bursts = new List<double>();
            for (int b = 0; b < 30; b++)
                bursts.Add(Frame(() =>
                {
                    for (int m = 0; m < 8; m++)
                        Move((b * 8 + m) % 50 / 50.0, 0.3);
                }));
            int burstApplies = applies;
            static double P(List<double> v, double q)
            {
                var s = v.Order().ToList();
                return s[Math.Min(s.Count - 1, (int)(q * s.Count))];
            }
            Console.WriteLine(FormattableString.Invariant(
                $"THEMEDRAG {what}, 2 s: {frames.Count} frames, each p50 {P(frames, 0.5):F2} ms p90 {P(frames, 0.9):F2} ms p99 {P(frames, 0.99):F2} ms worst {frames.Max():F2} ms; {dragApplies} theme applies; the move alone (picker, model, bindings) p50 {P(sets, 0.5):F2} ms worst {sets.Max():F2} ms; {flips.Count} light/dark turns: {string.Join(" ", flips.Select(f => f.ToString("F0", System.Globalization.CultureInfo.InvariantCulture)))} ms"));
            Console.WriteLine(FormattableString.Invariant(
                $"THEMEDRAG {what}, bursts of 8 moves a frame: {bursts.Count} frames, p50 {P(bursts, 0.5):F2} ms worst {bursts.Max():F2} ms, {burstApplies} theme applies"));
            Assert.True(dragApplies <= frames.Count && burstApplies <= bursts.Count, $"at most one theme a frame ({dragApplies} in {frames.Count}, {burstApplies} in {bursts.Count})");
            Assert.Equal(open, square.FirstPopup.IsOpen, $"{what}: the pop-up as it was, after a drag across light and dark");
        }
        finally
        {
            ThemeColors.Changed -= Count;
            if (square != null)
                square.FirstPopup.IsOpen = false;
            window.Close();
            ThemeAccent.Apply(Application.Current!.Resources, Kairos);
            File.Delete(path);
        }
    }));
}
