using System.Collections.Specialized;
using Kairos.App;
using Kairos.Engine;
using Kairos.Ui;

namespace Kairos.Tests;

/// <summary>
/// The Library in lines of cards: one day per line, a heading on each day's first, lines kept in place when clips come
/// and go (the list keeps its place), the folder read off the window's thread and watched while the page shows.
/// </summary>
public static class LibraryRowsTests
{
    static string TempRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "kairos-rows-" + Guid.NewGuid().ToString("N"), "Videos");
        Directory.CreateDirectory(root);
        return root;
    }

    static string Put(string root, string relative, DateTime time)
    {
        string path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, [0, 1, 2]);
        File.SetLastWriteTime(path, time);
        return path;
    }

    static void Clean(string root) => Directory.Delete(Path.GetDirectoryName(root)!, recursive: true);

    static ClipItem Card(string name, string day) =>
        new() { Path = $@"C:\Clips\{name}.mp4", Name = name, App = "Game", Time = DateTime.Now, Size = 1, GroupLabel = day };

    /// <summary>Runs the window's thread until <paramref name="done"/> or the time is up.</summary>
    internal static bool PumpUntil(Func<bool> done, double seconds)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!done() && DateTime.UtcNow < deadline)
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                frame.Continue = false;
            };
            timer.Start();
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        }
        return done();
    }

    [Test]
    public static void Rows_hold_as_many_cards_as_fit_with_a_heading_on_each_days_first_row()
    {
        var items = new[] { Card("a", "Today"), Card("b", "Today"), Card("c", "Today"), Card("d", "Today"), Card("e", "Today"), Card("f", "Yesterday"), Card("g", "Yesterday") };
        var rows = ClipsViewModel.BuildRows(items, 3);
        Assert.Equal("Today:a,b,c | -:d,e | Yesterday:f,g", string.Join(" | ", rows.Select(r => $"{r.Heading ?? "-"}:{string.Join(",", r.Cards.Select(c => c.Name))}")),
            "three across, a day never shares a line, its first line has its heading");
        Assert.True(rows.All(r => r.Columns == 3), "every line lays its cards out three across (a short one keeps their width)");
        Assert.True(rows[^1].IsLast && rows.Take(2).All(r => !r.IsLast), "only the last line leaves room for the floating bar");
        Assert.True(rows[0].IsFirst && rows.Skip(1).All(r => !r.IsFirst), "only the first line's heading sits close under the page's head");
        Assert.Equal(0, ClipsViewModel.BuildRows([], 3).Count, "nothing to show: no lines");
    }

    [Test]
    public static void A_line_with_fewer_cards_keeps_the_width_of_the_others() => TestKit.OnSta(() =>
    {
        var grid = new CardGrid { Columns = 4 };
        grid.Children.Add(new System.Windows.Controls.Border { Height = 10 });
        grid.Children.Add(new System.Windows.Controls.Border { Height = 10 });
        grid.Measure(new System.Windows.Size(1000, double.PositiveInfinity));
        grid.Arrange(new System.Windows.Rect(0, 0, 1000, grid.DesiredSize.Height));
        Assert.Near((1000 - 3 * 12) / 4.0, grid.Children[1].RenderSize.Width, 0.01, "a quarter of the width less the gaps, as in a full line");
        Assert.Equal(4, CardGrid.ColumnsFor(1000), "the list's count for that width");
    });

    /// <summary>A new clip moves only the lines of its own day: no line of an older day is made again, the list is never cleared.</summary>
    [Test]
    public static void A_new_clip_changes_only_its_days_rows_and_never_resets_the_list()
    {
        Text.Language = "en";
        string root = TempRoot();
        try
        {
            var today = DateTime.Now.Date.AddHours(1);
            var yesterday = DateTime.Now.Date.AddDays(-1).AddHours(12);
            for (int i = 0; i < 3; i++)
                Put(root, $@"Game\Game today {i}.mp4", today.AddMinutes(i));
            for (int i = 0; i < 3; i++)
                Put(root, $@"Game\Game yesterday {i}.mp4", yesterday.AddMinutes(i));
            var vm = new ClipsViewModel(() => root, () => "Alt+F10");
            vm.Refresh();
            vm.Columns = 3;
            var older = vm.Rows[1];
            var actions = new List<NotifyCollectionChangedAction>();
            vm.Rows.CollectionChanged += (_, e) => actions.Add(e.Action);

            Put(root, @"Game\Game today 3.mp4", today.AddMinutes(10)); // today's line was full: a line more for today
            vm.Refresh(live: true);
            Assert.Equal(3, vm.Rows.Count, "today's two lines and yesterday's");
            Assert.True(ReferenceEquals(older, vm.Rows[2]), "yesterday's line is the very same");
            Assert.True(!actions.Contains(NotifyCollectionChangedAction.Reset), "never cleared: " + string.Join(", ", actions));

            File.Delete(Path.Combine(root, "Game", "Game today 0.mp4"));
            vm.Refresh();
            Assert.Equal(2, vm.Rows.Count, "back to one line for today");
            Assert.True(ReferenceEquals(older, vm.Rows[1]), "yesterday's line stays the same through that too");
            Assert.True(!actions.Contains(NotifyCollectionChangedAction.Reset), "still never cleared");
        }
        finally
        {
            Clean(root);
        }
    }

    [Test]
    public static void Deleting_a_clip_removes_its_card_without_a_rescan()
    {
        Text.Language = "en";
        string root = TempRoot();
        var scan = ClipsViewModel.Scanner;
        int scans = 0;
        ClipsViewModel.Scanner = folder =>
        {
            scans++;
            return scan(folder);
        };
        try
        {
            for (int i = 0; i < 4; i++)
                Put(root, $@"Game\Game {i}.mp4", DateTime.Now.AddMinutes(-i));
            var vm = new ClipsViewModel(() => root, () => "Alt+F10");
            vm.Refresh();
            vm.Columns = 3;
            var gone = vm.Items[0];
            gone.IsSelected = true;
            vm.ConfirmPermanentCommand.Execute(null); // deleted for good: no Recycle Bin in a test
            Assert.True(!File.Exists(gone.Path), "the file is gone");
            Assert.Equal(1, scans, "the folder was not read again");
            Assert.True(!vm.Items.Contains(gone) && vm.Items.Count == 3, "its card left the list");
            Assert.True(!vm.Rows.SelectMany(r => r.Cards).Contains(gone), "and its line");
        }
        finally
        {
            ClipsViewModel.Scanner = scan;
            Clean(root);
        }
    }

    [Test]
    public static void A_new_filter_starts_the_list_again()
    {
        Text.Language = "en";
        string root = TempRoot();
        try
        {
            for (int i = 0; i < 4; i++)
                Put(root, $@"{(i % 2 == 0 ? "Game" : "Other")}\Clip {i}.mp4", DateTime.Now.AddMinutes(-i));
            var vm = new ClipsViewModel(() => root, () => "Alt+F10");
            vm.Refresh();
            vm.Columns = 3;
            bool reset = false, started = false;
            vm.Rows.CollectionChanged += (_, e) => reset |= e.Action == NotifyCollectionChangedAction.Reset;
            vm.ListStarted += () => started = true;
            vm.Filter = "Game";
            Assert.True(reset && started, "another folder: the list starts again at its top");
            Assert.True(vm.Rows.SelectMany(r => r.Cards).All(c => c.App == "Game"), "with that folder's clips");
        }
        finally
        {
            Clean(root);
        }
    }

    [Test]
    public static void The_folder_is_scanned_off_the_windows_thread() => TestKit.OnSta(() =>
    {
        Text.Language = "en";
        string root = TempRoot();
        var scan = ClipsViewModel.Scanner;
        int scannedOn = 0;
        ClipsViewModel.Scanner = folder =>
        {
            scannedOn = Environment.CurrentManagedThreadId;
            return scan(folder);
        };
        try
        {
            Put(root, @"Game\Game 0.mp4", DateTime.Now);
            var vm = new ClipsViewModel(() => root, () => "Alt+F10");
            vm.RefreshSoon();
            Assert.True(vm.Scanning && !vm.IsEmpty, "looking: no \"no clips yet\" before the folder is read");
            Assert.True(PumpUntil(() => !vm.Scanning, 5), "done");
            Assert.True(scannedOn != 0 && scannedOn != Environment.CurrentManagedThreadId, "read on another thread");
            Assert.Equal(1, vm.Items.Count, "and shown here");
        }
        finally
        {
            ClipsViewModel.Scanner = scan;
            Clean(root);
        }
    });

    [Test]
    public static void A_file_added_to_the_folder_shows_by_itself() => TestKit.OnSta(() =>
    {
        Text.Language = "en";
        string root = TempRoot();
        var vm = new ClipsViewModel(() => root, () => "Alt+F10");
        try
        {
            Put(root, @"Game\Game 0.mp4", DateTime.Now.AddMinutes(-5));
            vm.Refresh();
            vm.Watch(true);
            string added = Put(root, @"Game\Game 1.mp4", DateTime.Now);
            Assert.True(PumpUntil(() => vm.Items.Any(c => c.Path == added), 5), "it shows without the page being opened again");
            Assert.True(vm.Items.First(c => c.Path == added).IsNew, "marked new, as a clip saved while the page is open");
        }
        finally
        {
            vm.Watch(false);
            Clean(root);
        }
    });

    [Test]
    public static void Cards_ask_for_their_picture_only_when_shown()
    {
        Text.Language = "en";
        string root = TempRoot();
        try
        {
            for (int i = 0; i < 5; i++)
                Put(root, $@"Game\Game {i}.mp4", DateTime.Now.AddMinutes(-i));
            var vm = new ClipsViewModel(() => root, () => "Alt+F10");
            vm.Refresh();
            vm.Columns = 3;
            Assert.True(vm.Items.All(c => !c.ThumbnailAsked), "listing the clips asks for no picture");
            _ = vm.Items[0].Thumbnail; // as a card on screen reads it
            Assert.True(vm.Items[0].ThumbnailAsked && vm.Items.Skip(1).All(c => !c.ThumbnailAsked), "only the card shown asked");
        }
        finally
        {
            Clean(root);
        }
    }
}
