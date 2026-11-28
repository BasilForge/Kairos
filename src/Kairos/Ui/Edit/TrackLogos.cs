using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Kairos.Engine.Audio;
using Kairos.Settings;
using Microsoft.Win32;

namespace Kairos.Ui.Edit;

/// <summary>The real marks of apps people know by them: shown beside their tracks.</summary>
public static class TrackLogos
{
    /// <summary>A drawn logo: its shape (24 by 24), and that shape in its colour as a picture.</summary>
    public sealed record Logo(Geometry Shape, ImageSource Mark);

    static readonly Logo Discord = Make("#5865F2", "M20.317 4.3698a19.7913 19.7913 0 00-4.8851-1.5152.0741.0741 0 00-.0785.0371c-.211.3753-.4447.8648-.6083 1.2495-1.8447-.2762-3.68-.2762-5.4868 0-.1636-.3933-.4058-.8742-.6177-1.2495a.077.077 0 00-.0785-.037 19.7363 19.7363 0 00-4.8852 1.515.0699.0699 0 00-.0321.0277C.5334 9.0458-.319 13.5799.0992 18.0578a.0824.0824 0 00.0312.0561c2.0528 1.5076 4.0413 2.4228 5.9929 3.0294a.0777.0777 0 00.0842-.0276c.4616-.6304.8731-1.2952 1.226-1.9942a.076.076 0 00-.0416-.1057c-.6528-.2476-1.2743-.5495-1.8722-.8923a.077.077 0 01-.0076-.1277c.1258-.0943.2517-.1923.3718-.2914a.0743.0743 0 01.0776-.0105c3.9278 1.7933 8.18 1.7933 12.0614 0a.0739.0739 0 01.0785.0095c.1202.099.246.1981.3728.2924a.077.077 0 01-.0066.1276 12.2986 12.2986 0 01-1.873.8914.0766.0766 0 00-.0407.1067c.3604.698.7719 1.3628 1.225 1.9932a.076.076 0 00.0842.0286c1.961-.6067 3.9495-1.5219 6.0023-3.0294a.077.077 0 00.0313-.0552c.5004-5.177-.8382-9.6739-3.5485-13.6604a.061.061 0 00-.0312-.0286zM8.02 15.3312c-1.1825 0-2.1569-1.0857-2.1569-2.419 0-1.3332.9555-2.4189 2.157-2.4189 1.2108 0 2.1757 1.0952 2.1568 2.419 0 1.3332-.9555 2.4189-2.1569 2.4189zm7.9748 0c-1.1825 0-2.1569-1.0857-2.1569-2.419 0-1.3332.9554-2.4189 2.1569-2.4189 1.2108 0 2.1757 1.0952 2.1568 2.419 0 1.3332-.946 2.4189-2.1568 2.4189Z");

    static readonly Logo Spotify = Make("#1DB954", "M12 0C5.4 0 0 5.4 0 12s5.4 12 12 12 12-5.4 12-12S18.66 0 12 0zm5.521 17.34c-.24.359-.66.48-1.021.24-2.82-1.74-6.36-2.101-10.561-1.141-.418.122-.779-.179-.899-.539-.12-.421.18-.78.54-.9 4.56-1.021 8.52-.6 11.64 1.32.42.18.479.659.301 1.02zm1.44-3.3c-.301.42-.841.6-1.262.3-3.239-1.98-8.159-2.58-11.939-1.38-.479.12-1.02-.12-1.14-.6-.12-.48.12-1.021.6-1.141C9.6 9.9 15 10.561 18.72 12.84c.361.181.54.78.241 1.2zm.12-3.36C15.24 8.4 8.82 8.16 5.16 9.301c-.6.179-1.2-.181-1.38-.721-.18-.601.18-1.2.72-1.381 4.26-1.26 11.28-1.02 15.721 1.621.539.3.719 1.02.419 1.56-.299.421-1.02.599-1.559.3z");

    public static Geometry DiscordShape => Discord.Shape;

    public static ImageSource DiscordMark => Discord.Mark;

    static Logo Make(string colour, string path)
    {
        var shape = Geometry.Parse(path);
        shape.Freeze();
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colour));
        // A clear 24 square under it: the picture keeps the logo's own box (a wide logo is not stretched to fill it).
        var drawing = new DrawingGroup();
        drawing.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 24, 24))));
        drawing.Children.Add(new GeometryDrawing(brush, null, shape));
        var mark = new DrawingImage(drawing);
        mark.Freeze();
        return new Logo(shape, mark);
    }

    /// <summary>The mark for a track by its own name; null: it has its icon.</summary>
    public static Logo? For(string label) =>
        label.Contains("discord", StringComparison.OrdinalIgnoreCase) ? Discord
        : label.Contains("spotify", StringComparison.OrdinalIgnoreCase) ? Spotify
        : null;

    /// <summary>
    /// A track's real mark: a known app's drawn logo, else (an added app's track) its program's own icon, from the app
    /// running now or registered with Windows (App Paths: browsers are); null: it shows its icon (the shared track too:
    /// several rows' sound). The app is found by the track's own name among the Audio rows (<paramref name="sources"/>),
    /// else by that name as its program's.
    /// </summary>
    public static ImageSource? Mark(TrackRole role, string label, IReadOnlyList<AudioSource> sources)
    {
        if (For(label) is { } logo)
            return logo.Mark;
        if (role != TrackRole.App)
            return null;
        var row = sources.FirstOrDefault(s => Names(label, s) || s.Kind == AudioSourceKind.App && string.Equals(s.Target, label, StringComparison.OrdinalIgnoreCase));
        if (row != null && row.Kind != AudioSourceKind.App)
            return null; // a device's track: its icon
        return ProgramFile(row?.Target ?? label) is { } path ? IconOf(path) : null;
    }

    /// <summary>An Audio row's real mark, as its track's: Discord's or Spotify's logo, an added app's own icon; null: its icon.</summary>
    public static ImageSource? Mark(AudioSource row) => Mark(TrackPlanner.Role(row.Kind), TrackPlanner.Name(row), [row]);

    /// <summary>
    /// The track's name in the file is the row's: whole, or cut to its slot as the file cut it (Mp4TrackNames: 12 bytes in
    /// Kairos's files, "SoundHandler"'s, so "Brave Browser" reads "Brave Browse" and an Arabic name keeps its whole letters).
    /// </summary>
    static bool Names(string label, AudioSource row) => TrackPlanner.Name(row) is var name && label.Length > 0
        && (string.Equals(name, label, StringComparison.OrdinalIgnoreCase) || string.Equals(Mp4TrackNames.Cut(name, 12), label, StringComparison.Ordinal));

    /// <summary>The program file of <paramref name="name"/> (no ".exe"): a running copy's, else the one Windows has registered; or null.</summary>
    internal static string? ProgramFile(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return null;
        try
        {
            foreach (var process in Process.GetProcessesByName(name))
                using (process)
                    if (App.ForegroundApp.ImagePath(process.Id) is { } running)
                        return running;
            foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                using var key = root.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\{name}.exe");
                if (key?.GetValue(null) is string registered && Environment.ExpandEnvironmentVariables(registered.Trim('"')) is var path && File.Exists(path))
                    return path;
            }
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or System.Security.SecurityException
                                       or UnauthorizedAccessException or IOException)
        {
            // Not to be read: the track keeps its icon, and the editor opens all the same.
        }
        return null;
    }

    /// <summary>A program's own icon (32 pixels, Windows' large icon) as a frozen picture; null: it has none to give.</summary>
    static ImageSource? IconOf(string path)
    {
        try
        {
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
            if (icon == null)
                return null;
            var image = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or System.Runtime.InteropServices.ExternalException)
        {
            return null; // gone or unreadable: its icon instead
        }
    }
}
