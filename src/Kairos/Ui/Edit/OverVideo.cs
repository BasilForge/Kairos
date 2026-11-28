using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Kairos.Engine.Edit;
using Kairos.Engine.Share;

namespace Kairos.Ui.Edit;

/// <summary>
/// The videos put over the picture, in the preview: a reader for each item that shows, decoding on a below-normal thread of
/// its own at the size its box has on screen, with the decoder the clip's own pictures use (the graphics card when it can).
/// <see cref="FrameAt"/> never waits: it gives the picture it has for the moment asked, else the one it gave last, and the
/// reader fetches the asked one and a few after it. A colour removed from the item (its key) is taken out there, on the
/// reader's thread, so the picture handed over is ready to draw. A reader not asked for a while lets go of its file (its pictures stay);
/// an item that went, or the editor closing, ends it. An edit without such an item starts nothing here.
/// shortcut: thirty pictures a second at most, whatever the file's own rate (the saved clip is exact). Upgrade to the file's rate if a 60 fps video over the picture looks choppy.
/// </summary>
public static class OverVideo
{
    /// <summary>The preview's moments of a file, one a step.</summary>
    const double Step = 1 / 30.0;
    /// <summary>Ahead: the pictures read on after the one asked; Kept: the pictures a reader holds; IdleMs: how long unasked before it lets go of its file.</summary>
    const int Ahead = 3, Kept = 6, IdleMs = 2000;

    sealed class Reader(string file)
    {
        public string File => file;
        public readonly List<(long Slot, int Width, ColourKey? Key, BitmapSource Picture)> Frames = [];
        public readonly AutoResetEvent Wanted = new(false);
        /// <summary>The picture given last: shown until the one asked is read.</summary>
        public BitmapSource? Last;
        /// <summary>Ask: what its thread has yet to take; AskedSlot, AskedWidth and AskedKey: what was asked last (asked again, it is not read again).</summary>
        public (long Slot, int Width, ColourKey? Key)? Ask;
        public long AskedSlot = -1;
        public int AskedWidth;
        public ColourKey? AskedKey;
        public bool Running, Stop, Broken;
    }

    /// <summary>Everything here, the readers' own state too, is read and changed under this.</summary>
    static readonly object Lock = new();
    static readonly Dictionary<Guid, Reader> Readers = [];

    /// <summary>A picture that was asked for has been read (raised on a reader's thread): what shows it draws again.</summary>
    public static event Action? Arrived;

    /// <summary>The readers decoding or holding their file now.</summary>
    internal static int Open
    {
        get
        {
            lock (Lock)
                return Readers.Values.Count(r => r.Running);
        }
    }

    /// <summary>
    /// The item's picture at a source moment, <paramref name="shown"/> pixels big on screen, with the item's key's colour
    /// taken out of it (straight alpha; its own colours stay under what is gone): the one for that moment when it is read,
    /// else the last one given (null before the first; just after the key changed, the picture as it was until the reader has
    /// made it again). Never more than <see cref="VideoItem.Max"/> are read at a time.
    /// </summary>
    public static BitmapSource? FrameAt(VideoItem item, double source, Size shown)
    {
        long slot = (long)Math.Floor(Math.Max(0, item.From + source - item.Start) / Step + 1e-6);
        int width = Math.Clamp((int)Math.Ceiling(shown.Width / 16) * 16, 16, 1920);
        lock (Lock)
        {
            if (!Readers.TryGetValue(item.Id, out var reader) || reader.File != item.File)
            {
                if (reader != null)
                    End(reader);
                Readers[item.Id] = reader = new Reader(item.File);
            }
            // The moment's picture at this size; at another size (the box was resized) until that is read.
            var held = reader.Frames.Where(f => f.Slot == slot).OrderBy(f => f.Width == width ? 0 : 1).Select(f => f.Picture).FirstOrDefault();
            if (!reader.Broken && (reader.AskedSlot != slot || reader.AskedWidth != width || reader.AskedKey != item.Key))
            {
                if (!reader.Running)
                {
                    if (Readers.Values.Count(r => r.Running) >= VideoItem.Max)
                        return held ?? reader.Last;
                    reader.Running = true;
                    new Thread(() => Run(reader)) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Kairos video over video" }.Start();
                }
                (reader.AskedSlot, reader.AskedWidth, reader.AskedKey) = (slot, width, item.Key);
                reader.Ask = (slot, width, item.Key);
                reader.Wanted.Set();
            }
            return reader.Last = held ?? reader.Last;
        }
    }

    static void Run(Reader reader)
    {
        FrameGrabber? grabber = null;
        try
        {
            while (true)
            {
                (long Slot, int Width, ColourKey? Key)? ask;
                lock (Lock)
                {
                    if (reader.Stop)
                        return;
                    (ask, reader.Ask) = (reader.Ask, null);
                }
                if (ask is not { } now)
                {
                    if (reader.Wanted.WaitOne(IdleMs))
                        continue;
                    lock (Lock)
                    {
                        if (reader.Ask != null || reader.Stop)
                            continue;
                        reader.Running = false; // not asked for a while: its file is let go; another moment asked, a thread starts again
                        return;
                    }
                }
                for (int i = 0; i <= Ahead; i++)
                {
                    long slot = now.Slot + i;
                    BitmapSource? read;
                    lock (Lock)
                    {
                        if (reader.Stop || (i > 0 && reader.Ask != null))
                            break; // a newer moment comes before reading ahead
                        var have = reader.Frames.FirstOrDefault(f => f.Slot == slot && f.Width == now.Width);
                        if (have.Picture != null && have.Key == now.Key)
                            continue;
                        read = have.Picture;
                    }
                    byte[] bgra;
                    int w, h;
                    if (read != null)
                    {
                        // Read already, with another key (or none): its own colours are all there, so the file is not read again.
                        // shortcut: made whole again as the grabber gives every picture (solid all over). Upgrade (keep what was read) when a file's own alpha is kept in the preview.
                        (w, h) = (read.PixelWidth, read.PixelHeight);
                        bgra = new byte[w * h * 4];
                        read.CopyPixels(bgra, w * 4, 0);
                        for (int a = 3; a < bgra.Length; a += 4)
                            bgra[a] = 255;
                    }
                    else if ((grabber ??= new FrameGrabber(reader.File)).Grab(slot * Step, now.Width, exact: true) is { } frame)
                        (bgra, w, h) = (frame.Bgra, frame.Width, frame.Height);
                    else
                        break;
                    if (now.Key != null)
                        Keying.Apply(bgra, now.Key); // here, not on the window's thread
                    var picture = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, bgra, w * 4);
                    picture.Freeze();
                    lock (Lock)
                    {
                        reader.Frames.RemoveAll(f => f.Slot == slot && f.Width == now.Width); // the same picture under another key
                        reader.Frames.Add((slot, now.Width, now.Key, picture));
                        if (reader.Frames.Count > Kept)
                            reader.Frames.RemoveAt(0);
                    }
                    if (i == 0)
                        Arrived?.Invoke();
                }
            }
        }
        catch (Exception e) when (e is ShareException or IOException or InvalidOperationException)
        {
            lock (Lock)
                (reader.Broken, reader.Running) = (true, false); // a file that cannot be read shows nothing (the save says why)
        }
        finally
        {
            grabber?.Dispose();
        }
    }

    static void End(Reader reader)
    {
        reader.Stop = true;
        reader.Running = false;
        reader.Wanted.Set();
    }

    /// <summary>The edit changed: the readers of items that are no longer in it end.</summary>
    public static void Keep(EditProject p)
    {
        lock (Lock)
        {
            if (Readers.Count == 0)
                return;
            foreach (var gone in Readers.Keys.Where(id => p.Items.All(i => i.Id != id)).ToList())
            {
                End(Readers[gone]);
                Readers.Remove(gone);
            }
        }
    }

    /// <summary>The editor closed (or saves): every reader ends and lets go of its file.</summary>
    public static void Clear()
    {
        lock (Lock)
        {
            foreach (var reader in Readers.Values)
                End(reader);
            Readers.Clear();
        }
    }

    /// <summary>
    /// The sound of each video over the picture as the preview's added-sounds player takes it (on the edit's time): a piece
    /// for each part it plays under, at that part's pace, silent under a still or a backwards part as the clip's own sound
    /// is; its fades are the whole item's. None when no such item is heard.
    /// shortcut: under a part whose speed ramps it plays at the part's mean speed (the saved clip follows the ramp). Upgrade with SoundTempo's ramp if that is heard.
    /// </summary>
    internal static IEnumerable<PlacedSound> Sounds(EditProject p, double listening)
    {
        var videos = p.Items.OfType<VideoItem>().Where(v => v.Heard && Tracks.Heard(p, v) && Tracks.Shown(p, v)).ToList();
        if (videos.Count == 0)
            yield break;
        var edit = p.FadeIn > 0 || p.FadeOut > 0 ? (p.FadeIn, p.FadeOut, p.OutputDuration) : default;
        double at = 0; // where the part starts in the edit
        foreach (var (span, factor) in p.Pieces())
        {
            if (span.Hold == 0 && !span.Reversed)
                foreach (var video in videos)
                {
                    double a = Math.Max(span.Start, video.Start), b = Math.Min(span.End, video.End);
                    if (b - a <= 1e-9)
                        continue;
                    double start = at + (a - span.Start) / factor, end = at + (b - span.Start) / factor;
                    yield return new PlacedSound(video.File, start, end, video.From + a - video.Start, video.Level * listening)
                    {
                        Tempo = factor, FadeIn = video.FadeIn / factor, FadeOut = video.FadeOut / factor, Edit = edit,
                        Span = (start - (a - video.Start) / factor, end + (video.End - b) / factor),
                    };
                }
            at += span.Length / factor;
        }
    }
}
