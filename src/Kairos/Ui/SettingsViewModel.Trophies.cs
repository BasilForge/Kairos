using System.Windows.Input;

namespace Kairos.Ui;

/// <summary>
/// The Gaming page's Trophy notifications card: the switch, a clip of the moment, and a sample. The engine watches Steam
/// itself (<see cref="App.TrophyWatcher"/>) and takes the look and sounds the user set up in another trophy notifier
/// (<see cref="App.TrophyTheme"/>): nothing here to choose.
/// </summary>
public sealed partial class SettingsViewModel
{
    public bool TrophiesOn { get => _s.Trophies.On; set => Set(() => _s.Trophies.On = value); }
    public bool TrophyClip { get => _s.Trophies.SaveClip; set => Set(() => _s.Trophies.SaveClip = value); }

    /// <summary>The Gaming hub's line for it.</summary>
    public string TrophiesStatus => App.Text.Get(!_s.Trophies.On ? "gaming.off" : _s.Trophies.SaveClip ? "gaming.onClip" : "gaming.on");

    /// <summary>A sample trophy, then the platinum, where and as they will show.</summary>
    public ICommand TryTrophyCommand => field ??= new RelayCommand(_ => SendAsync("trophy-test"));

    bool _platinumLooked;
    System.Windows.Media.ImageSource? _platinum;

    /// <summary>
    /// The Gaming hub's trophy picture: the platinum trophy of the theme shown, the user's or the shipped one
    /// (<see cref="App.TrophyTheme.PlatinumPath"/>), as its picture ends; null (the star shows): none. Read off the UI thread once.
    /// </summary>
    public System.Windows.Media.ImageSource? TrophyPicture
    {
        get
        {
            if (_platinumLooked)
                return _platinum;
            _platinumLooked = true;
            var ui = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            Task.Run(() => App.TrophyTheme.PlatinumPath() is { } path ? LastFrame(path) : null).ContinueWith(made => ui.BeginInvoke(() =>
            {
                if (made.IsCompletedSuccessfully && made.Result != null)
                {
                    _platinum = made.Result;
                    PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(TrophyPicture)));
                }
            }));
            return null;
        }
    }

    /// <summary>A picture's last frame (an animated one as it ends), cut to what it covers; null: not a picture. Frozen.</summary>
    internal static System.Windows.Media.Imaging.BitmapSource? LastFrame(string path)
    {
        try
        {
            using var picture = System.Drawing.Image.FromFile(path);
            var time = System.Drawing.Imaging.FrameDimension.Time;
            if (picture.FrameDimensionsList.Contains(time.Guid))
                picture.SelectActiveFrame(time, picture.GetFrameCount(time) - 1);
            using var frame = new System.Drawing.Bitmap(picture);
            int left = frame.Width, top = frame.Height, right = -1, bottom = -1;
            for (int y = 0; y < frame.Height; y++)
                for (int x = 0; x < frame.Width; x++)
                    if (frame.GetPixel(x, y).A > 20)
                        (left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x), Math.Max(bottom, y));
            if (right < 0)
                return null;
            using var cut = frame.Clone(new System.Drawing.Rectangle(left, top, right - left + 1, bottom - top + 1), System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using var png = new MemoryStream();
            cut.Save(png, System.Drawing.Imaging.ImageFormat.Png);
            png.Position = 0;
            var made = new System.Windows.Media.Imaging.BitmapImage();
            made.BeginInit();
            made.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            made.StreamSource = png;
            made.EndInit();
            made.Freeze();
            return made;
        }
        // GDI+ says "not a picture" as an OutOfMemoryException or an ExternalException
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OutOfMemoryException or ArgumentException
                                       or System.Runtime.InteropServices.ExternalException)
        {
            return null;
        }
    }
}
