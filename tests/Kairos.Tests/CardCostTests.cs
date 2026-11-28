using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Kairos.Ui;

namespace Kairos.Tests;

/// <summary>What a new line of the Library costs to make and lay out (printed; the scrolling pays it once per new line).</summary>
public static class CardCostTests
{
    [Test]
    public static void A_new_line_of_cards_is_cheap_to_make() => TestKit.OnSta(() =>
    {
        if (Application.Current == null)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add((ResourceDictionary)Application.LoadComponent(new Uri("/Kairos;component/Ui/Theme.xaml", UriKind.Relative)));
        }
        var page = new Kairos.Ui.Pages.ClipsPage();
        var row = (DataTemplate)page.FindResource("Row");
        var host = new StackPanel { Width = 1000 };
        var window = WindowPlacement.OffScreen(new Window { Width = 1100, Height = 900, Content = new UserControl { Content = host } });
        window.Show();
        int lines = 60;
        var items = Enumerable.Range(0, (lines + 4) * 4).Select(i => new ClipItem
        {
            Path = $@"C:\kairos-perf\Valorant\Valorant 2026-10-{i % 28 + 1:00} 12-{i % 60:00}-00.mp4",
            Name = $"Valorant 2026-10-{i % 28 + 1:00} 12-{i % 60:00}-00",
            App = "Valorant", Time = new DateTime(2026, 10, 1).AddMinutes(-i * 7), Size = 80_000_000 + i * 1000,
        }).ToList();
        var made = new List<double>();
        for (int n = 0; n < lines + 4; n++)
        {
            var clock = Stopwatch.StartNew();
            host.Children.Add(new ContentPresenter { Content = new LibraryRow(n % 3 == 0 ? "Today" : null, items.Skip(n * 4).Take(4).ToList(), 4, false), ContentTemplate = row });
            host.UpdateLayout();
            if (n >= 4)
                made.Add(clock.Elapsed.TotalMilliseconds);
            if (host.Children.Count > 6)
                host.Children.RemoveAt(0);
        }
        made.Sort();
        Console.WriteLine(FormattableString.Invariant($"CARDS a new line of four: median {made[made.Count / 2]:F2} ms, p90 {made[(int)(made.Count * 0.9)]:F2} ms, best {made[0]:F2} ms"));
        // While the Library glides: the line now, each card between frames.
        LaterCard.Gliding++;
        var lineNow = new List<double>();
        var cardLater = new List<double>();
        var hooks = System.Windows.Threading.Dispatcher.CurrentDispatcher.Hooks;
        var begun = new Dictionary<System.Windows.Threading.DispatcherOperation, long>();
        hooks.OperationStarted += (_, e) => begun[e.Operation] = Stopwatch.GetTimestamp();
        hooks.OperationCompleted += (_, e) =>
        {
            if (begun.Remove(e.Operation, out long from) && e.Operation.Priority == System.Windows.Threading.DispatcherPriority.Background)
                cardLater.Add(Stopwatch.GetElapsedTime(from).TotalMilliseconds);
        };
        try
        {
            for (int n = 0; n < 20; n++)
            {
                var clock = Stopwatch.StartNew();
                host.Children.Add(new ContentPresenter { Content = new LibraryRow(null, items.Skip(n * 4).Take(4).ToList(), 4, false), ContentTemplate = row });
                host.UpdateLayout();
                lineNow.Add(clock.Elapsed.TotalMilliseconds);
                double before = ((FrameworkElement)host.Children[^1]).ActualHeight;
                System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
                host.UpdateLayout();
                Assert.Equal(before, ((FrameworkElement)host.Children[^1]).ActualHeight, "a line keeps its height when its cards are made");
                if (host.Children.Count > 6)
                    host.Children.RemoveAt(0);
            }
        }
        finally
        {
            LaterCard.Gliding--;
        }
        window.Close();
        lineNow.Sort();
        cardLater.Sort();
        Console.WriteLine(FormattableString.Invariant($"CARDS gliding: a new line {lineNow[lineNow.Count / 2]:F2} ms (p90 {lineNow[(int)(lineNow.Count * 0.9)]:F2}), then each card {(cardLater.Count > 0 ? cardLater[cardLater.Count / 2] : 0):F2} ms (p90 {(cardLater.Count > 0 ? cardLater[(int)(cardLater.Count * 0.9)] : 0):F2}, {cardLater.Count} made later)"));
    });
}
