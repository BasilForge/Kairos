using System.ComponentModel;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Kairos.Engine.Edit;
using Kairos.Engine.Share;

namespace Kairos.Ui.Edit;

/// <summary>
/// The camera band of a "camera on top" edit in the preview: the camera file's picture at the playhead's moment, read on a
/// background thread of its own, the newest moment asked winning (so while playing it shows as many as it can read, about
/// 15 a second at most). Lives only while that layout is on show; it holds the camera file open until disposed.
/// shortcut: a slideshow, not the camera's own frame rate, while playing; the export is exact. Upgrade to a muted PlayerSession if someone finds it too choppy.
/// </summary>
sealed class CameraBand : IDisposable
{
    const int Width = 540, MinGapMs = 66;
    readonly EditorViewModel _vm;
    readonly Action<ImageSource?> _show;
    readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    readonly AutoResetEvent _wanted = new(false);
    readonly Thread _thread;
    readonly object _lock = new();
    (string File, double At)? _ask;
    volatile bool _stop;

    public CameraBand(EditorViewModel vm, Action<ImageSource?> show)
    {
        _vm = vm;
        _show = show;
        vm.PropertyChanged += OnChanged;
        _thread = new Thread(Run) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Kairos camera band" };
        _thread.Start();
        Ask();
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(EditorViewModel.PlayheadOutput) or nameof(EditorViewModel.Project))
            Ask();
    }

    void Ask()
    {
        var p = _vm.Project;
        if (p.Frame is not { Camera: { } file } frame || p.ToSource(_vm.PlayheadOutput) is not { } source)
            return;
        lock (_lock)
            _ask = (file, source + frame.CameraOffset);
        _wanted.Set();
    }

    void Run()
    {
        FrameGrabber? grabber = null;
        string? open = null;
        try
        {
            while (!_stop)
            {
                _wanted.WaitOne();
                if (_stop)
                    break;
                (string File, double At)? ask;
                lock (_lock)
                    (ask, _ask) = (_ask, null);
                if (ask is not { } now)
                    continue;
                long started = Environment.TickCount64;
                try
                {
                    if (open != now.File)
                    {
                        grabber?.Dispose();
                        grabber = new FrameGrabber(now.File);
                        open = now.File;
                    }
                    var frame = now.At < 0 ? null : grabber!.Grab(now.At, Width, exact: true);
                    var picture = frame == null ? null : BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32, null, frame.Bgra, frame.Width * 4);
                    picture?.Freeze();
                    if (!_stop)
                        _dispatcher.BeginInvoke(() =>
                        {
                            if (!_stop)
                                _show(picture);
                        });
                }
                catch (Exception e) when (e is ShareException or IOException or InvalidOperationException)
                {
                    open = null; // the camera file cannot be read: the band stays dark (the export says why, if it fails too)
                    grabber?.Dispose();
                    grabber = null;
                }
                int rest = MinGapMs - (int)(Environment.TickCount64 - started);
                if (rest > 0 && !_stop)
                    Thread.Sleep(rest);
            }
        }
        finally
        {
            grabber?.Dispose();
        }
    }

    public void Dispose()
    {
        _vm.PropertyChanged -= OnChanged;
        _stop = true;
        _wanted.Set();
    }
}
