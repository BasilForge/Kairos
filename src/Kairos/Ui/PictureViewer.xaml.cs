using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Kairos.App;

namespace Kairos.Ui;

/// <summary>A screenshot at full size over the settings window, with what can be done with it.</summary>
public partial class PictureViewer : UserControl
{
    readonly DispatcherTimer _copiedFor = new() { Interval = TimeSpan.FromSeconds(1.6) };
    ClipItem? _item;
    /// <summary>Counts the pictures shown: one read after Next, Previous or a close is let go.</summary>
    int _run;
    /// <summary>The full picture being read (the file is open meanwhile): a delete waits for it.</summary>
    Task? _load;

    /// <summary>The full picture is shown, or there is none to read (the harness waits for it).</summary>
    internal bool Ready { get; private set; }

    public PictureViewer()
    {
        InitializeComponent();
        _copiedFor.Tick += (_, _) => ShowCopied(false);
    }

    public event Action<ClipItem>? ShareRequested, ShowRequested, DeleteRequested, EditRequested;

    /// <summary>The picture a step (+1 next, -1 before) away on the Library page, or null; set by the window.</summary>
    public Func<ClipItem, int, ClipItem?>? Neighbor { get; set; }

    public bool IsOpen => _item != null;

    public void Show(ClipItem item)
    {
        _item = item;
        // The card's picture at once; the full picture is read on another thread (a large screenshot held this one) and replaces it.
        Picture.Source = item.Thumbnail;
        Ready = false;
        int run = ++_run;
        string path = item.Path;
        _load = Task.Run(() =>
        {
            var full = PictureClipboard.TryLoad(path); // gone or unreadable: the viewer still opens, with its buttons
            Dispatcher.BeginInvoke(() =>
            {
                if (run != _run)
                    return;
                if (full != null)
                    Picture.Source = full;
                Ready = true;
            });
        });
        Heading.Text = item.TitleText;
        Meta.Text = item.Meta;
        ShowCopied(false);
        PrevButton.IsEnabled = Neighbor?.Invoke(item, -1) != null;
        NextButton.IsEnabled = Neighbor?.Invoke(item, +1) != null;
        Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(() => CloseButton.Focus(), DispatcherPriority.Input);
    }

    public void Hide()
    {
        _run++; // a picture still being read is not shown
        _item = null;
        Picture.Source = null; // lets go of the picture (it may be deleted next)
        Visibility = Visibility.Collapsed;
    }

    void ShowCopied(bool copied)
    {
        _copiedFor.Stop();
        CopyLabel.Text = Text.Get(copied ? "viewer.copied" : "viewer.copy");
        CopyIcon.Kind = copied ? "check" : "copy";
        if (copied)
            _copiedFor.Start();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Escape && IsOpen)
        {
            Hide();
            e.Handled = true;
        }
        // The arrow that points at a button goes that way, in either reading direction.
        else if (e.Key is Key.Left or Key.Right && IsOpen)
        {
            int step = e.Key == Key.Right ? +1 : -1;
            Step(FlowDirection == FlowDirection.RightToLeft ? -step : step);
            e.Handled = true;
        }
    }

    void OnPrev(object sender, RoutedEventArgs e) => Step(-1);

    void OnNext(object sender, RoutedEventArgs e) => Step(+1);

    void Step(int step)
    {
        if (_item != null && Neighbor?.Invoke(_item, step) is { } next)
            Show(next);
    }

    void OnScrimClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource == Scrim)
            Hide();
    }

    void OnPictureClick(object sender, MouseButtonEventArgs e) => e.Handled = true; // a click on the picture keeps it open

    void OnClose(object sender, RoutedEventArgs e) => Hide();

    void OnCopy(object sender, RoutedEventArgs e)
    {
        if (_item != null && File.Exists(_item.Path) && PictureClipboard.Copy(_item.Path))
            ShowCopied(true);
    }

    void OnShare(object sender, RoutedEventArgs e) => Act(ShareRequested, close: true);

    void OnShow(object sender, RoutedEventArgs e) => Act(ShowRequested, close: false);

    void OnDelete(object sender, RoutedEventArgs e)
    {
        if (_load is { } load)
            Task.WaitAny([load], Edit.VideoViewer.LetGoWithin); // read on its thread: the file is let go of first
        Act(DeleteRequested, close: true);
    }

    void OnEdit(object sender, RoutedEventArgs e) => Act(EditRequested, close: true);

    void Act(Action<ClipItem>? handler, bool close)
    {
        if (_item is not { } item)
            return;
        if (close)
            Hide();
        handler?.Invoke(item);
    }
}
