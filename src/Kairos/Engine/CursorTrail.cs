using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Kairos.Engine;

/// <summary>
/// Where the mouse pointer was, for the editor's zoom that follows it: ten times a second, only while the replay records a screen (not a hooked game)
/// (<see cref="Run"/>), kept in memory as long as the longest replay, and written inside a saved clip (<see cref="Write"/>:
/// no file of its own, so it is renamed, moved and deleted with the clip). Only positions on the screen, as shares of it,
/// and when; nothing about what was under the pointer. A hidden pointer (a game that locks it), or one on another screen
/// than the recorded <see cref="Screen"/>, leaves no point.
/// shortcut: positions are shares of the pointer's screen, right for a screen or a full-screen game; a window recorded on
/// its own (One app, a windowed game) would need the window's rectangle (upgrade when someone zooms such clips).
/// </summary>
public sealed class CursorTrail : IDisposable
{
    /// <summary>Points a second.</summary>
    public const int Rate = 10;

    /// <summary>The longest replay (20 minutes) and a little more.</summary>
    const int Seconds = 21 * 60;

    /// <summary>Made on the first replay (about 200 KB), never before.</summary>
    (long Ms, ushort X, ushort Y)[] _ring = [];
    readonly Lock _lock = new();
    readonly Func<(double X, double Y, string Screen)?> _read;
    readonly Func<long> _now;
    int _next, _count;
    Timer? _timer;

    public CursorTrail() : this(ReadPointer, () => Environment.TickCount64)
    {
    }

    internal CursorTrail(Func<(double X, double Y, string Screen)?> read, Func<long> now) => (_read, _now) = (read, now);

    /// <summary>The screen whose picture records now ("\\.\DISPLAY2"); null when not known (every point is kept).</summary>
    public volatile string? Screen;

    /// <summary>Samples while <paramref name="replaying"/>; stops otherwise (called each second by the scene timer).</summary>
    public void Run(bool replaying)
    {
        if (replaying && _timer == null)
        {
            lock (_lock)
                if (_ring.Length == 0)
                    _ring = new (long, ushort, ushort)[Seconds * Rate];
            _timer = new Timer(_ => Sample(), null, 0, 1000 / Rate);
        }
        else if (!replaying && _timer != null)
        {
            _timer.Dispose();
            _timer = null;
        }
    }

    internal void Sample()
    {
        if (_read() is not { } point || (Screen is { } screen && !screen.Equals(point.Screen, StringComparison.OrdinalIgnoreCase)))
            return;
        var (x, y, _) = point;
        lock (_lock)
        {
            if (_ring.Length == 0)
                _ring = new (long, ushort, ushort)[Seconds * Rate];
            _ring[_next] = (_now(), Share(x), Share(y));
            _next = (_next + 1) % _ring.Length;
            _count = Math.Min(_count + 1, _ring.Length);
        }
    }

    static ushort Share(double v) => (ushort)Math.Round(Math.Clamp(v, 0, 1) * ushort.MaxValue);

    /// <summary>The last <paramref name="seconds"/>: each point's seconds before now, and where (shares of the screen), oldest first.</summary>
    public IReadOnlyList<(double BeforeEnd, double X, double Y)> Last(double seconds)
    {
        long now = _now();
        var points = new List<(double, double, double)>();
        lock (_lock)
            for (int i = 0; i < _count; i++)
            {
                var (ms, x, y) = _ring[(_next - _count + i + _ring.Length) % _ring.Length];
                double before = (now - ms) / 1000.0;
                if (before <= seconds)
                    points.Add((before, x / (double)ushort.MaxValue, y / (double)ushort.MaxValue));
            }
        return points;
    }

    /// <summary>
    /// The trail's place in its clip: a box after the clip's own (an MP4 "uuid" box with Kairos's id; players and editors
    /// pass over a box they do not know), so it goes wherever the clip goes and nothing shows beside it.
    /// </summary>
    static readonly byte[] BoxId = "KairosPointer v1"u8.ToArray();

    const int Magic = 0x5243_4B31; // "KCR1"

    /// <summary>
    /// A clip's trail put inside it, in place of one already there; <paramref name="cut"/> seconds cut off the clip's end
    /// (Smart Save) come off it too. A file that is not an MP4 Kairos can read to its very end is left as it is.
    /// </summary>
    public static void Write(string clip, IReadOnlyList<(double BeforeEnd, double X, double Y)> points, double cut = 0)
    {
        var kept = points.Where(p => p.BeforeEnd >= cut).ToList();
        if (kept.Count == 0)
            return;
        var trail = new MemoryStream();
        using (var file = new BinaryWriter(trail, Encoding.UTF8, leaveOpen: true))
        {
            file.Write(Magic);
            file.Write(kept.Count);
            foreach (var (before, x, y) in kept)
            {
                file.Write((float)(before - cut));
                file.Write(Share(x));
                file.Write(Share(y));
            }
        }
        Put(clip, trail.ToArray());
    }

    static void Put(string clip, byte[] trail)
    {
        using var file = new FileStream(clip, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        if (Layout(file) is not { OpenEnd: false } layout)
            return;
        if (layout.Trail is { } old)
        {
            if (old.End == file.Length)
                file.SetLength(old.Body - 8); // the last box: the new one takes its place
            else
            {
                file.Position = old.Body - 4;
                file.Write("free"u8); // something came after it: it becomes space players skip
            }
        }
        var header = new byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)(header.Length + BoxId.Length + trail.Length));
        "uuid"u8.CopyTo(header.AsSpan(4));
        file.Position = file.Length;
        file.Write(header);
        file.Write(BoxId);
        file.Write(trail);
    }

    /// <summary>
    /// An MP4's top-level boxes read to its very end: its trail box (null: none), and whether its last box runs "to the
    /// end" (nothing may follow it then); null for any other file.
    /// </summary>
    static (Audio.Mp4TrackNames.Box? Trail, bool OpenEnd)? Layout(Stream file)
    {
        var boxes = Audio.Mp4TrackNames.Boxes(file, 0, file.Length).ToList();
        if (boxes.Count == 0 || boxes[0].Type != "ftyp" || boxes[^1].End != file.Length)
            return null;
        var size = new byte[4];
        file.Position = boxes.Count > 1 ? boxes[^2].End : 0;
        file.ReadExactly(size);
        Audio.Mp4TrackNames.Box? trail = null;
        var id = new byte[BoxId.Length];
        foreach (var box in boxes.Where(b => b.Type == "uuid" && b.End - b.Body >= id.Length))
        {
            file.Position = box.Body;
            file.ReadExactly(id);
            if (id.AsSpan().SequenceEqual(BoxId))
                trail = box;
        }
        return (trail, BinaryPrimitives.ReadUInt32BigEndian(size) == 0);
    }

    /// <summary>
    /// A clip's trail in its own seconds (<paramref name="duration"/> long, oldest first); null when it has none or it
    /// cannot be read.
    /// </summary>
    public static IReadOnlyList<(double T, double X, double Y)>? Read(string clip, double duration)
    {
        try
        {
            using var file = File.OpenRead(clip);
            if (Layout(file) is not { Trail: { } box })
                return null;
            file.Position = box.Body + BoxId.Length;
            using var reader = new BinaryReader(file, Encoding.UTF8, leaveOpen: true);
            if (reader.ReadInt32() != Magic)
                return null;
            int count = Math.Min(reader.ReadInt32(), Seconds * Rate);
            var points = new List<(double, double, double)>(count);
            for (int i = 0; i < count; i++)
            {
                double t = duration - reader.ReadSingle();
                double x = reader.ReadUInt16() / (double)ushort.MaxValue, y = reader.ReadUInt16() / (double)ushort.MaxValue;
                if (t >= 0)
                    points.Add((t, x, y));
            }
            return points.Count > 0 ? points.OrderBy(p => p.Item1).ToList() : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or EndOfStreamException)
        {
            return null;
        }
    }

    /// <summary>Where beta 58 kept a clip's trail, apart from it (read only to take it into the clip).</summary>
    static string OldCache => Path.Combine(Settings.SettingsStore.LocalDataDir, "Cursor");

    internal static string CachedOf(string clip)
    {
        string key = Path.GetFullPath(Path.ChangeExtension(clip, null)).ToUpperInvariant();
        return Path.Combine(OldCache, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)), 0, 16) + ".cursor");
    }

    /// <summary>
    /// When the window opens: trails the 1.2 betas kept apart from their clips under <paramref name="clipsRoot"/> (beside
    /// each, "….cursor", then in the local cache) put into the clips; one whose clip is gone is removed, and so is the cache.
    /// shortcut: only unpublished test betas made these; remove after 1.2.
    /// </summary>
    public static void Tidy(string clipsRoot)
    {
        if (Directory.Exists(clipsRoot))
        {
            var all = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
            foreach (string beside in Directory.EnumerateFiles(clipsRoot, "*.cursor", all).ToList())
                Try(() => TakeIn(Path.ChangeExtension(beside, ".mp4"), beside));
            if (Directory.Exists(OldCache))
                foreach (string clip in Directory.EnumerateFiles(clipsRoot, "*.mp4", all).ToList())
                    if (File.Exists(CachedOf(clip)))
                        Try(() => TakeIn(clip, CachedOf(clip)));
        }
        Try(() =>
        {
            if (Directory.Exists(OldCache))
                Directory.Delete(OldCache, recursive: true);
        });

        static void TakeIn(string clip, string apart)
        {
            byte[] trail = File.ReadAllBytes(apart);
            if (File.Exists(clip) && trail.Length >= 8 && BinaryPrimitives.ReadInt32LittleEndian(trail) == Magic)
                Put(clip, trail);
            File.Delete(apart);
        }

        static void Try(Action act)
        {
            try
            {
                act();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // held: next time
            }
        }
    }

    /// <summary>The pointer as a share of the screen it is on, and that screen's device; null while it is hidden.</summary>
    static (double X, double Y, string Screen)? ReadPointer()
    {
        var info = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        if (!GetCursorInfo(ref info) || (info.flags & 1 /* CURSOR_SHOWING */) == 0)
            return null;
        var monitor = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(MonitorFromPoint(info.pt, 2 /* MONITOR_DEFAULTTONEAREST */), ref monitor))
            return null;
        var r = monitor.rcMonitor;
        return ((info.pt.X - r.Left) / (double)Math.Max(1, r.Right - r.Left), (info.pt.Y - r.Top) / (double)Math.Max(1, r.Bottom - r.Top), monitor.szDevice);
    }

    public void Dispose() => Run(false);

    [StructLayout(LayoutKind.Sequential)]
    struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct CURSORINFO { public int cbSize, flags; public IntPtr hCursor; public POINT pt; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor, rcWork;
        public int dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
    }

    [DllImport("user32.dll")] static extern bool GetCursorInfo(ref CURSORINFO info);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(POINT pt, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
}
