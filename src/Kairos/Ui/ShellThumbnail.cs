using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace Kairos.Ui;

/// <summary>Video thumbnails from the Windows shell, produced on one background STA thread.</summary>
public static class ShellThumbnail
{
    static readonly BlockingCollection<(string Path, int Width, int Height, Action<BitmapSource?> Done, Func<bool>? Wanted)> Queue = [];

    static ShellThumbnail()
    {
        var worker = new Thread(() =>
        {
            foreach (var (path, width, height, done, wanted) in Queue.GetConsumingEnumerable())
            {
                if (wanted?.Invoke() == false)
                    continue; // no longer wanted (a card scrolled past before its turn): nothing done, nothing called
                BitmapSource? image = null;
                try { image = Load(path, width, height); }
                catch (Exception) { }
                done(image);
            }
        }) { IsBackground = true, Name = "Kairos thumbnails", Priority = ThreadPriority.BelowNormal };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
    }

    /// <summary>
    /// Queues a thumbnail (at most <paramref name="width"/> × <paramref name="height"/>); <paramref name="done"/> runs on the
    /// worker thread with a frozen image or null, unless <paramref name="wanted"/> says false by its turn.
    /// </summary>
    public static void Request(string path, Action<BitmapSource?> done, int width = 320, int height = 180, Func<bool>? wanted = null) =>
        Queue.Add((path, width, height, done, wanted));

    static BitmapSource? Load(string path, int width, int height)
    {
        IntPtr hbitmap = App.ShellImage.Get(path, width, height);
        if (hbitmap == IntPtr.Zero)
            return null;
        try
        {
            var source = Imaging.CreateBitmapSourceFromHBitmap(hbitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        finally
        {
            App.ShellImage.Delete(hbitmap);
        }
    }
}
