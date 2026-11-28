using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

/// <summary>
/// The picker as it is used (MediaPicker.xaml.cs, an independent review on 2026-11-20): its list read a page at a time, what a
/// plain press chooses, Back from a search, a sort pressed while a folder is read, Add with a typed name, and no picture drawn
/// from a file that is only in the cloud.
/// </summary>
public static class PickerViewTests
{
    static void InFolder(Action<string> test) => TestKit.OnSta(() =>
    {
        if (Application.Current == null)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add((ResourceDictionary)Application.LoadComponent(new Uri("/Kairos;component/Ui/Theme.xaml", UriKind.Relative)));
        }
        string dir = Path.Combine(Path.GetTempPath(), "kairos-picker-view-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            test(dir);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    });

    /// <summary>The picker opened at <paramref name="folder"/> in a view (the view is kept for the next one: each test sets its own).</summary>
    static MediaPicker Open(PickKind kind, string folder, bool details = false)
    {
        var picker = new MediaPicker(kind, folder, folder);
        picker.UseDetails(details);
        Settle(picker);
        return picker;
    }

    static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    /// <summary>Laid out as in a window, without drawing it.</summary>
    static void Lay(FrameworkElement element)
    {
        element.Measure(new Size(1100, 720));
        element.Arrange(new Rect(0, 0, 1100, 720));
        element.UpdateLayout();
    }

    /// <summary>Its side list and list read and its pictures drawn (and <paramref name="until"/> true), laid out after each turn.</summary>
    static void Settle(MediaPicker picker, Func<bool>? until = null, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        bool Done() => picker.Settled && (until?.Invoke() ?? true);
        while (!Done() && clock.Elapsed < TimeSpan.FromSeconds(20))
        {
            Pump();
            Lay(picker);
            Thread.Sleep(10);
        }
        Pump(); // the pictures, handed back last
        Lay(picker);
        Assert.True(Done(),$"the picker settled (line {line}, {clock.Elapsed.TotalSeconds:F1} s: {Parts(picker)})");
    }

    /// <summary>What a picker that has not settled still waits for, and how busy the pool is.</summary>
    static string Parts(MediaPicker picker)
    {
        object? Field(string name) => typeof(MediaPicker).GetField(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.GetValue(picker);
        return $"filled {Field("_filled")}, pane {Field("_paneFilled")}, pictures {(Field("_pictures") as Task)?.Status}, "
            + $"pool {ThreadPool.ThreadCount} threads {ThreadPool.PendingWorkItemCount} waiting, process {System.Diagnostics.Process.GetCurrentProcess().Threads.Count} threads";
    }

    static void Empty(string path) => File.WriteAllBytes(path, []);

    static void Png(string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(4, 4, 96, 96, PixelFormats.Bgr32, null, new byte[4 * 4 * 4], 16)));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    static PickerEntry Entry(MediaPicker picker, string name) => picker.IconsList.Items.OfType<PickerEntry>().Concat(picker.DetailsList.Items.OfType<PickerEntry>())
        .First(x => x.Name == name);

    static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var deeper in Descendants(child))
                yield return deeper;
        }
    }

    static void Press(ButtonBase button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    static string Names(IEnumerable<string> paths) => string.Join(",", paths.Select(Path.GetFileName));

    [Test]
    public static void Over_a_bright_picture_the_cards_colour_stays_solid() => InFolder(dir =>
    {
        // The custom theme's Surface is a white veil for the window's background; under the picker lie the editor and its video.
        var app = Application.Current!;
        var custom = Kairos.Settings.ThemePalette.Discord(0x3366FF, 0xFF66AA);
        try
        {
            Kairos.Ui.ThemeAccent.Apply(app.Resources, custom); // before the picker is made: in no window, it reads its colours as it loads
            var picker = Open(PickKind.Image, dir);
            var host = new Grid { Background = Brushes.White, Children = { picker } };
            Lay(host);
            var bmp = new RenderTargetBitmap(1100, 720, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(host);
            var px = new byte[4];
            bmp.CopyPixels(new Int32Rect(50, 80, 1, 1), px, 4, 0); // inside the card, before its heading
            uint drawn = (uint)px[2] << 16 | (uint)px[1] << 8 | px[0], want = custom["FlyoutBackground"] & 0xFFFFFF;
            Assert.True(new[] { 16, 8, 0 }.All(s => Math.Abs((int)(drawn >> s & 0xFF) - (int)(want >> s & 0xFF)) <= 2),
                $"the card is #{drawn:X6} over white, the solid #{want:X6} whatever lies under it");
        }
        finally
        {
            Kairos.Ui.ThemeAccent.Apply(app.Resources, Kairos.Settings.ThemePalette.From(Kairos.Settings.ThemePalette.KairosSeed));
        }
    });

    [Test]
    public static void Details_read_a_page_at_a_time_whatever_their_heads_do() => InFolder(dir =>
    {
        // Sounds: no picture to try for any of them, so each wait is for the list alone. With 450 empty pictures one wait ran
        // past its 20 s once in the whole suite (2026-11-20, 1 run in 4; what it waited for was not caught: Settle says it now).
        for (int i = 0; i < 450; i++)
            Empty(Path.Combine(dir, $"voice {i:000}.wav"));
        var picker = Open(PickKind.Sound, dir, details: true);
        // The heads scroll beside the rows in a scroller of their own: its changes are not the list's.
        Assert.Equal(200, picker.DetailsList.Items.Count, "the first page, as many as fill the list and more");
        var name = ((GridView)picker.DetailsList.View).Columns[0];
        name.Width = name.ActualWidth + 80;
        Settle(picker);
        Assert.Equal(200, picker.DetailsList.Items.Count, "a column made wider reads no more");
        // Scrolled to where the list ends now, as a hand scrolls (ScrollToEnd would stay at the end as the list grows).
        static void ToEnd(ScrollViewer rows) => rows.ScrollToVerticalOffset(rows.ExtentHeight - rows.ViewportHeight);
        ToEnd(Descendants(picker.DetailsList).OfType<ScrollViewer>().First());
        Settle(picker);
        Assert.Equal(400, picker.DetailsList.Items.Count, "scrolled to the end, the next page");
        picker.UseDetails(false);
        Settle(picker);
        ToEnd(Descendants(picker.IconsList).OfType<ScrollViewer>().First());
        Settle(picker);
        Assert.Equal(450, picker.IconsList.Items.Count, "and in Large icons, the rest");
    });

    [Test]
    public static void A_plain_press_on_a_file_chosen_makes_it_the_only_choice() => InFolder(dir =>
    {
        string x = Directory.CreateDirectory(Path.Combine(dir, "x")).FullName, y = Directory.CreateDirectory(Path.Combine(dir, "y")).FullName;
        string a = Path.Combine(x, "a.png"), b = Path.Combine(y, "b.png"), c = Path.Combine(y, "c.png");
        foreach (string file in new[] { a, b, c })
            Empty(file);
        var picker = Open(PickKind.Image, y);
        picker.Choose([a, b, c]);
        Assert.Equal("a.png,b.png,c.png", Names(picker.Chosen), "chosen with Ctrl in two folders");
        // A plain press on c, chosen with b: the list keeps c alone and adds nothing.
        picker.IconsList.SelectedItems.Remove(Entry(picker, "b.png"));
        Assert.Equal("c.png", Names(picker.Chosen), "the only choice, as a plain press on any file");

        picker.Choose([a]);
        Assert.Equal("c.png,a.png", Names(picker.Chosen), "chosen again with Ctrl");
        // A plain press on c, the only one chosen here: the list sees no change at all.
        var tile = (ListBoxItem)picker.IconsList.ItemContainerGenerator.ContainerFromItem(Entry(picker, "c.png"));
        tile.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseDownEvent });
        Assert.Equal("c.png", Names(picker.Chosen), "still the only choice");
    });

    [Test]
    public static void Back_from_a_search_goes_back_to_the_folder_searched() => InFolder(dir =>
    {
        string clips = Directory.CreateDirectory(Path.Combine(dir, "Clips")).FullName;
        foreach (string name in new[] { "valorant.png", "apex.png" })
            Empty(Path.Combine(clips, name));
        var picker = Open(PickKind.Image, dir);
        bool Found() => picker.IconsList.Items.OfType<PickerEntry>().Any(x => x.Name == "valorant.png");
        // A search where the picker opened: Back leaves it, though there is no place before.
        picker.Search.Text = "valo";
        Settle(picker, Found);
        Assert.True(picker.BackButton.IsEnabled, "Back leaves the search");
        Press(picker.BackButton);
        Settle(picker, () => picker.Search.Text.Length == 0);
        Assert.True(PickerSpot.Same(picker.Spot, dir) && picker.IconsList.Items.Count == 1, "the folder searched, as it was");

        var folder = (ListBoxItem)picker.IconsList.ItemContainerGenerator.ContainerFromItem(Entry(picker, "Clips"));
        folder.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Control.MouseDoubleClickEvent });
        Settle(picker, () => PickerSpot.Same(picker.Spot, clips) && picker.IconsList.Items.Count == 2);
        picker.Search.Text = "valo";
        Settle(picker, () => picker.IconsList.Items.Count == 1 && Found());
        Press(picker.BackButton);
        Settle(picker, () => picker.Search.Text.Length == 0);
        Assert.True(PickerSpot.Same(picker.Spot, clips) && picker.IconsList.Items.Count == 2, $"in the folder searched, not the one before it: {picker.Spot}");
        Press(picker.BackButton);
        Settle(picker, () => PickerSpot.Same(picker.Spot, dir));
    });

    [Test]
    public static void A_sort_pressed_while_a_folder_is_read_is_kept() => InFolder(dir =>
    {
        foreach (var (name, hoursAgo) in new[] { ("a.png", 3), ("b.png", 2), ("c.png", 1) })
        {
            Empty(Path.Combine(dir, name));
            File.SetLastWriteTime(Path.Combine(dir, name), DateTime.Now.AddHours(-hoursAgo));
        }
        var picker = new MediaPicker(PickKind.Image, dir, dir);
        picker.UseDetails(true);
        Lay(picker); // the folder still being read: its list comes back on the window's next turn
        var head = Descendants(picker.DetailsList).OfType<GridViewColumnHeader>().First(h => Equals(h.Tag, "Name"));
        Press(head);
        Settle(picker, () => picker.DetailsList.Items.Count == 3);
        Assert.Equal("a.png,b.png,c.png", string.Join(",", picker.DetailsList.Items.OfType<PickerEntry>().Select(x => x.Name)), "by name, as its head shows");
        picker.UseDetails(false);
    });

    [Test]
    public static void Add_takes_the_names_typed_in_the_File_name_box() => InFolder(dir =>
    {
        string a = Path.Combine(dir, "a.png"), b = Path.Combine(dir, "b.png");
        Empty(a);
        Empty(b);
        var picker = Open(PickKind.Image, dir);
        IReadOnlyList<string>? added = null;
        picker.Finished += files => added = [.. files];
        picker.FileName.Text = "a.png";
        Assert.True(picker.AddButton.IsEnabled, "a typed name can be added, as in Windows' Open window");
        Press(picker.AddButton);
        Assert.Equal("a.png", Names(added ?? []), "the file typed");

        var again = Open(PickKind.Image, dir);
        again.Finished += files => added = [.. files];
        again.Choose([b]);
        added = null;
        Press(again.AddButton);
        Assert.Equal("b.png", Names(added ?? []), "the file chosen, its name in the box");
    });

    [Test]
    public static void Ctrl_A_chooses_every_file_of_the_place_not_only_those_shown() => InFolder(dir =>
    {
        string other = Path.Combine(Directory.CreateDirectory(Path.Combine(dir, "other")).FullName, "first.png");
        Empty(other);
        string here = Directory.CreateDirectory(Path.Combine(dir, "here")).FullName;
        for (int i = 0; i < 250; i++)
            File.WriteAllBytes(Path.Combine(here, $"shot {i:000}.png"), new byte[10]);
        var picker = Open(PickKind.Image, here);
        picker.Choose([other]);
        picker.ChooseAll();
        Assert.True(picker.Chosen.Count == 251 && PickerSpot.Same(picker.Chosen[0], other), $"the 250 after the one chosen elsewhere: {picker.Chosen.Count}");
        Assert.Equal(200, picker.IconsList.SelectedItems.Count, "the page shown is chosen; the rest as it comes");
        Assert.True(picker.Status.Text.Contains(Kairos.Ui.SettingsViewModel.FormatSize(2500), StringComparison.Ordinal), $"their size: {picker.Status.Text}");
    });

    [Test]
    public static void This_PC_keeps_Windows_own_order() => InFolder(dir =>
    {
        var picker = new MediaPicker(PickKind.Image, dir, PickerSpot.ThisPc);
        picker.UseDetails(true);
        Settle(picker);
        Press(Descendants(picker.DetailsList).OfType<GridViewColumnHeader>().First(h => Equals(h.Tag, "Name")));
        Assert.True(new[] { picker.NameCaret, picker.DateCaret, picker.TypeCaret, picker.SizeCaret }.All(c => c.Visibility != Visibility.Visible),
            "no column orders the drives, so no arrow says one does");
        picker.UseDetails(false);
    });

    sealed class BindingErrors(List<string> into) : System.Diagnostics.TraceListener
    {
        public override void Write(string? message)
        {
        }

        public override void WriteLine(string? message) => into.Add(message ?? "");
    }

    /// <summary>
    /// A tile's picture is bound without a binding error, with a picture or without one (a folder, a file not read yet, the
    /// tiles of a folder left): the walk saw "Cannot find governing FrameworkElement ... Path=Thumbnail ... ImageBrush".
    /// </summary>
    [Test]
    public static void A_tile_with_or_without_a_picture_raises_no_binding_error() => InFolder(dir =>
    {
        var errors = new List<string>();
        var listener = new BindingErrors(errors);
        System.Diagnostics.PresentationTraceSources.Refresh();
        var source = System.Diagnostics.PresentationTraceSources.DataBindingSource;
        var level = source.Switch.Level;
        source.Listeners.Add(listener);
        source.Switch.Level = System.Diagnostics.SourceLevels.Error;
        try
        {
            string inner = Directory.CreateDirectory(Path.Combine(dir, "Stickers")).FullName;
            Png(Path.Combine(dir, "a.png"));
            Empty(Path.Combine(dir, "broken.png"));
            for (int i = 0; i < 40; i++)
                Png(Path.Combine(inner, $"s{i:00}.png"));
            var picker = Open(PickKind.Image, dir);
            Assert.True(Entry(picker, "a.png").Thumbnail != null && Entry(picker, "broken.png").Thumbnail == null && Entry(picker, "Stickers").Thumbnail == null,
                "a tile with its picture, one whose file gives none, and a folder");
            var folder = (ListBoxItem)picker.IconsList.ItemContainerGenerator.ContainerFromItem(Entry(picker, "Stickers"));
            folder.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Control.MouseDoubleClickEvent });
            Settle(picker, () => PickerSpot.Same(picker.Spot, inner) && picker.IconsList.Items.Count == 40);
            Press(picker.BackButton);
            Settle(picker, () => PickerSpot.Same(picker.Spot, dir));
            Pump();
            GC.Collect(); // tiles of the folder left, let go
            GC.WaitForPendingFinalizers();
            Pump();
            Assert.Equal("", string.Join(" | ", errors.Select(e => e[..Math.Min(e.Length, 200)])), "no binding error from the tiles");
        }
        finally
        {
            source.Listeners.Remove(listener);
            source.Switch.Level = level;
        }
    });

    [Test]
    public static void A_file_only_in_the_cloud_gets_no_picture() => InFolder(dir =>
    {
        string here = Path.Combine(dir, "here.png"), cloud = Path.Combine(dir, "cloud.png");
        Png(here);
        Png(cloud);
        // OneDrive's online-only files: reading one downloads it.
        File.SetAttributes(cloud, File.GetAttributes(cloud) | FileAttributes.Offline);
        var picker = Open(PickKind.Image, dir);
        Assert.True(Entry(picker, "here.png").Thumbnail != null, "a file on this PC has its picture");
        Assert.True(Entry(picker, "cloud.png").Thumbnail == null, "one only in the cloud keeps its icon");
    });

    [Test]
    public static void A_box_dragged_from_the_empty_space_chooses_what_it_touches() => InFolder(dir =>
    {
        foreach (string name in new[] { "a.png", "b.png", "c.png" })
            Empty(Path.Combine(dir, name));
        var picker = Open(PickKind.Image, dir);
        var tiles = picker.IconsList.Items.OfType<PickerEntry>().Select(entry =>
        {
            var tile = (ListBoxItem)picker.IconsList.ItemContainerGenerator.ContainerFromItem(entry);
            return (entry.Name, Bounds: tile.TransformToAncestor(picker.IconsList).TransformBounds(new Rect(tile.RenderSize)));
        }).OrderBy(t => t.Bounds.X).ToList();
        Assert.True(tiles.Count == 3 && tiles[0].Bounds.Top == tiles[2].Bounds.Top, $"three tiles in a row: {string.Join(" ", tiles)}");
        var (first, second, third) = (tiles[0], tiles[1], tiles[2]);

        picker.LassoStart(first.Bounds.TopLeft - new Vector(3, 2), keep: false);
        picker.LassoTo(new Point(second.Bounds.Left + 10, second.Bounds.Bottom - 10));
        Assert.Equal($"{first.Name},{second.Name}", Names(picker.Chosen), "the two it touches, in the list's order");
        Assert.True(picker.Lasso.Visibility == Visibility.Visible, "the box drawn while dragged");
        picker.LassoEnd();
        Assert.True(picker.Lasso.Visibility != Visibility.Visible, "and gone when let go");

        picker.LassoStart(third.Bounds.BottomRight + new Vector(2, 2), keep: true);
        picker.LassoTo(new Point(third.Bounds.Right - 10, third.Bounds.Bottom - 10));
        Assert.Equal($"{first.Name},{second.Name},{third.Name}", Names(picker.Chosen), "with Ctrl, beside those chosen");
        picker.LassoEnd();

        var empty = third.Bounds.BottomRight + new Vector(40, 40);
        picker.LassoStart(empty, keep: false);
        picker.LassoEnd();
        Assert.True(picker.Chosen.Count == 0, "a plain press on the empty space chooses nothing, as Explorer's");
    });

    [Test]
    public static void The_window_moves_by_its_title_bar_and_stays_inside_the_editor() => InFolder(dir =>
    {
        var picker = Open(PickKind.Image, dir);
        picker.MoveCard(new Vector(20, -10));
        Assert.True((picker.CardShift.X, picker.CardShift.Y) == (20, -10), $"moved as far as it was dragged: {picker.CardShift.X},{picker.CardShift.Y}");
        picker.MoveCard(new Vector(-5000, 5000));
        var at = picker.Card.TranslatePoint(default, picker.Backdrop);
        Assert.True(Math.Abs(at.X) < 0.5 && Math.Abs(at.Y + picker.Card.ActualHeight - picker.Backdrop.ActualHeight) < 0.5,
            $"dragged past the editor: at its edges ({at}, card {picker.Card.ActualWidth}x{picker.Card.ActualHeight})");
    });
}
