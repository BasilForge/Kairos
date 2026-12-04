using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Kairos.Engine.Edit;
using Kairos.Engine.Share;

namespace Kairos.Ui.Edit;

/// <summary>What the preview plays: one sound track at a volume, or several mixed, each at its gain (0-based tracks).</summary>
public sealed record SoundPlan(IReadOnlyList<int> Tracks, IReadOnlyList<double> Gains)
{
    public bool Mixed => Tracks.Count > 1;

    /// <summary>The player's volume: one track's level, or 1 for tracks mixed at their own gains.</summary>
    public double Volume => Mixed ? 1 : Gains[0];

    public static SoundPlan One(int track, double volume) => new([track], [volume]);
}

/// <param name="OutputStart">Where the range starts in the edited clip.</param>
/// <param name="Part">The kept part it plays (its speed and sound).</param>
public sealed record PlayRange(double SourceStart, double SourceEnd, double Factor, double OutputStart, ClipSpan Part)
{
    /// <summary>The part's speed ramp (null: it plays at <see cref="Factor"/>).</summary>
    public SpeedRamp? Ramp { get; init; }

    /// <summary>The ramp and where the range starts in it, as the player takes them.</summary>
    public (SpeedRamp Ramp, double At)? RampFrom => Ramp is { } r ? (r, SourceStart - Part.Start) : null;

    /// <summary>Where source second <paramref name="t"/> plays in the edit.</summary>
    public double OutputAt(double t) => Ramp is { } r ? OutputStart + r.OutputAt(t - Part.Start) - r.OutputAt(SourceStart - Part.Start)
        : OutputStart + (t - SourceStart) / Factor;
}

/// <summary>
/// The editor's preview. Playing goes through the kept parts one after another (a cut is skipped), each at its speed and
/// its sound level (the sound at the part's speed, same pitch, as saved), with the colour look and the blurred boxes on
/// every picture; the next part is read ahead, so it goes on straight from the one before. Paused, it shows the picture
/// at the playhead the same way. A screenshot is its own picture. Runs only while the editor is open.
/// </summary>
public sealed class EditorPlayback : IDisposable
{
    /// <summary>The pictures' width: 1280, more on a large screen (a user's 1440p clips looked soft in a large window).</summary>
    readonly int _width;
    readonly EditorViewModel _vm;
    readonly Action<BitmapSource?> _show;
    readonly Action<bool> _showPlaying;
    readonly IPlayerSession _session;
    readonly DispatcherTimer _stillTimer = new() { Interval = TimeSpan.FromMilliseconds(60) };
    readonly int _height;
    FrameGrabber? _grabber;
    FrameFilter? _stillColour;
    /// <summary>
    /// Reads still pictures: decoding a moment takes tens of milliseconds, too long for the window's thread. One request
    /// at a time, a newer one replacing one not read yet. Once started it owns the frame reader and the still's colour filter.
    /// </summary>
    Thread? _stillThread;
    readonly AutoResetEvent _stillWanted = new(false);
    readonly object _stillLock = new();
    (EditProject Project, double Source, double Output, int Run)? _stillRequest;
    int _stillRun;
    volatile bool _stillStop;
    readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    byte[]? _picture;
    int _pictureWidth, _pictureHeight;
    List<PlayRange> _queue = [];
    int _run;
    bool _playing;
    /// <summary>It was playing when the user started moving the playhead: it plays on from there when they let go.</summary>
    bool _resume;
    string? _grabberSource;
    GpuVideo? _grabberOn;

    public EditorPlayback(EditorViewModel vm, Action<BitmapSource?> show, Action<bool> showPlaying)
        : this(vm, show, showPlaying, new PlayerSession(), PreviewWidth(vm.SourceWidth))
    {
    }

    /// <summary>The widest the preview gets on the primary screen (the inspector takes the rest), no wider than the clip, 1280 to 1920.</summary>
    static int PreviewWidth(int clipWidth) => WidthFor(System.Windows.Forms.Screen.PrimaryScreen?.Bounds.Width ?? 0, clipWidth);

    internal static int WidthFor(int screenWidth, int clipWidth) =>
        Math.Clamp(Math.Min(screenWidth * 3 / 4, clipWidth > 0 ? clipWidth : int.MaxValue), 1280, 1920) & ~1;

    internal EditorPlayback(EditorViewModel vm, Action<BitmapSource?> show, Action<bool> showPlaying, IPlayerSession session, int width = 1280)
    {
        _width = width;
        _session = session;
        _vm = vm;
        _show = show;
        _showPlaying = showPlaying;
        _height = Math.Max(2, (int)Math.Round(_width / Math.Max(0.1, vm.StoredAspect)) & ~1); // as the clip is stored: a turn comes after
        _stillTimer.Tick += (_, _) =>
        {
            _stillTimer.Stop();
            if (!_stillLate)
                return;
            if (_stillReading)
                _stillTimer.Start(); // the picture being read shows first; this moment is read after it
            else
                StillNow();
        };
        vm.PlayToggleRequested += Toggle;
        vm.PlayRequested += PlayOrPause;
        vm.ShowAsked += PlayOnce;
        vm.PropertyChanged += OnChanged;
        vm.SeekStarted += OnSeekStarted;
        vm.SeekEnded += OnSeekEnded;
        vm.BlendedMoved += OnBlendedMoved;
        if (vm.IsPicture)
            LoadPicture(vm.Project.Source);
        ScheduleStill(); // read once whoever made this has given it the card (the editor does at once), not first on the processor
    }

    // ---------------------------------------------------------------- on the graphics card

    GpuVideo? _video;
    /// <summary>The first and last pictures of parts that meet, on the card.</summary>
    readonly Dictionary<double, Engine.Gpu.FrameTexture> _cardEdges = [];
    string? _cardEdgesSource, _heldSource;

    /// <summary>Plays and shows on the card from now on (null: back to the processor's way, the card having gone).</summary>
    public void UseVideo(GpuVideo? video)
    {
        if (_disposed)
            return;
        DropCardEdges();
        DropLayers(); // they are the old card's
        _video = video;
        _session.Video = video;
        _grabberSource = null; // the frame reader is made again on the right device
        if (video != null)
            video.Recipe = RecipeAt;
        if (_playing)
            Pause();
        else
            ScheduleStill();
    }

    void DropCardEdges()
    {
        foreach (var edge in _cardEdges.Values)
            edge.Dispose();
        _cardEdges.Clear();
        _cardEdgesMissing.Clear();
        _cardEdgesSource = null;
    }

    /// <summary>How the picture at a source moment is drawn, as the edit is now.</summary>
    (Engine.Gpu.PictureRecipe, Engine.Gpu.PictureCross?) RecipeAt(double source)
    {
        var p = _vm.Project;
        // A still is one picture for all its time: drawn as the playhead's moment in it, so its zoom eases in and out.
        if (p.PartAt(_vm.PlayheadOutput) is >= 0 and var part && p.Kept[part].Hold > 0 && p.ToSource(_vm.PlayheadOutput) is { } held)
            source = held;
        var recipe = WithLayers(RecipeOf(p, source));
        double output = p.ToOutput(source);
        if (TransitionPainter.At(p, output) is not { } now)
            return (recipe, null);
        var pieces = p.Pieces();
        bool first = output < now.Meeting.At;
        double other = first ? TransitionPainter.FirstOf(pieces[now.Meeting.Part + 1].Span) : TransitionPainter.LastOf(pieces[now.Meeting.Part].Span);
        return _cardEdges.TryGetValue(other, out var edge)
            ? (recipe, new Engine.Gpu.PictureCross(edge, RecipeOf(p, other), now.Meeting.Kind, now.Progress, OtherIsFirst: !first))
            : (recipe, null);
    }

    Engine.Gpu.PictureRecipe RecipeOf(EditProject p, double source) => RecipeOf(p, source, _vm.Aspect, _vm.IsZoomMode);

    /// <summary>The blended items' drawings on the card (none made while nothing is blended).</summary>
    CardLayers? _layers;

    /// <summary>
    /// The recipe with the blended items the card mixes in, as the canvas holds them at the playhead (it leaves exactly these
    /// out); with none, the recipe as it is and nothing kept on the card for them.
    /// </summary>
    Engine.Gpu.PictureRecipe WithLayers(Engine.Gpu.PictureRecipe recipe)
    {
        if (_video is not { } card || _vm.BlendedNow?.Invoke() is not { Count: > 0 } blended)
        {
            DropLayers();
            return recipe;
        }
        var (width, height) = card.Pixels;
        return recipe with { Layers = (_layers ??= new CardLayers(card.Gpu)).For(blended, _vm.Project.ToSource(_vm.PlayheadOutput) ?? 0, width, height) };
    }

    void DropLayers()
    {
        _layers?.Dispose();
        _layers = null;
    }

    /// <summary>A blended item dragged on the canvas (or the card just given): the picture on show is drawn again with it there.</summary>
    void OnBlendedMoved()
    {
        if (!_playing)
            _video?.Redraw(); // playing, the next picture brings it
    }

    /// <summary>
    /// How the card draws the clip's picture at a source moment, read from the edit as it is each time a picture is drawn
    /// (so a change shows on the next one, playing or not): its look, blurred boxes, zoomed area and effects.
    /// </summary>
    internal static Engine.Gpu.PictureRecipe RecipeOf(EditProject p, double source, double aspect, bool zoomTool)
    {
        var boxes = BlursOnSource(p, source, aspect).ToList();
        // A 9:16 edit zooms into its frame (the view scales it), not into the clip.
        System.Windows.Rect? area = p.HasZoom && !zoomTool && p.Frame == null ? p.ZoomAt(source) : null;
        return new Engine.Gpu.PictureRecipe(p.ColourAt(source), boxes, area) { Effects = Effects.Steps(p, source), Turn = p.Turned };
    }

    /// <summary>Reads the pictures that parts meeting need, in the background; the picture on show is drawn again as they come.</summary>
    void ReadCardEdges(EditProject project)
    {
        if (_video is not { } video)
            return;
        if (_cardEdgesSource != project.Source)
        {
            DropCardEdges();
            _cardEdgesSource = project.Source;
        }
        var needed = EdgesOf(project);
        // Pictures no crossing uses any more (a cut moved, a crossing taken off) go: each is a whole picture on the card.
        foreach (double old in _cardEdges.Keys.Where(s => !needed.Contains(s)).ToList())
            if (_cardEdges.Remove(old, out var edge))
                edge.Dispose();
        var wanted = needed.Where(s => !_cardEdges.ContainsKey(s) && !_cardEdgesMissing.Contains(s)).ToList();
        if (wanted.Count == 0 || _cardEdgesReading)
            return;
        _cardEdgesReading = true;
        Task.Run(() =>
        {
            try
            {
                using var grabber = new FrameGrabber(project.Source, video.Gpu);
                foreach (double source in wanted)
                {
                    if (_video != video)
                        break;
                    if (grabber.GrabOnCard(source, exact: true, null) is not { } frame)
                    {
                        _dispatcher.BeginInvoke(() => _cardEdgesMissing.Add(source));
                        continue;
                    }
                    _dispatcher.BeginInvoke(() =>
                    {
                        if (_video != video || _cardEdgesSource != project.Source || !_cardEdges.TryAdd(source, frame))
                        {
                            frame.Dispose();
                            return;
                        }
                        if (!_playing)
                            video.Redraw();
                    });
                }
            }
            catch (Exception e) when (e is ShareException or IOException or InvalidOperationException or SharpGen.Runtime.SharpGenException)
            {
                // Hard cuts in the preview (the saved clip has its crossing).
                _dispatcher.BeginInvoke(() => _cardEdgesMissing.UnionWith(wanted));
            }
            finally
            {
                _dispatcher.BeginInvoke(() => _cardEdgesReading = false);
            }
        });
    }

    readonly HashSet<double> _cardEdgesMissing = [];
    bool _cardEdgesReading;

    /// <summary>The source moments whose pictures the crossings need: each meeting's last picture before it and first after.</summary>
    internal static HashSet<double> EdgesOf(EditProject project)
    {
        var pieces = project.Pieces();
        return [.. project.Meetings().Where(m => m.Seconds > 0)
            .SelectMany(m => new[] { TransitionPainter.LastOf(pieces[m.Part].Span), TransitionPainter.FirstOf(pieces[m.Part + 1].Span) })];
    }

    /// <summary>A still or backwards part's pictures on the card, read in the background (none if it could not be read).</summary>
    static List<Engine.Gpu.FrameTexture> ReadOnCard(Func<bool> wanted, string source, PlayRange range, GpuVideo video, double fps)
    {
        var frames = new List<Engine.Gpu.FrameTexture>();
        try
        {
            if (range.Part.Hold > 0)
            {
                using var grabber = new FrameGrabber(source, video.Gpu);
                if (grabber.GrabOnCard(range.Part.Start, exact: true, null) is { } frame)
                    frames.Add(frame);
            }
            else
            {
                using var playback = new ClipPlayback(source, 2, 2, gpu: video.Gpu);
                playback.Seek(range.Part.Start);
                double next = range.Part.Start, step = 0;
                while (wanted() && playback.NextPicture() && playback.PictureTime <= range.Part.End)
                {
                    if (playback.PictureTime < next)
                        continue;
                    var frame = playback.CopyPicture((Engine.Gpu.FrameTexture?)null);
                    if (frames.Count == 0)
                        step = BackwardStep(range.Part.Length, frame.Bytes, fps);
                    frames.Add(frame);
                    next = playback.PictureTime + step;
                }
            }
        }
        catch (Exception e) when (e is ShareException or IOException or InvalidOperationException or SharpGen.Runtime.SharpGenException)
        {
            foreach (var frame in frames)
                frame.Dispose();
            frames.Clear();
        }
        return frames;
    }

    const double BackwardBytes = 1e9;

    /// <summary>
    /// Between the pictures kept of a backwards part on the card: up to the clip's own rate (at least 24 a second), as
    /// many as a gigabyte of the card's memory holds across the part.
    /// </summary>
    internal static double BackwardStep(double length, long frameBytes, double fps) =>
        Math.Max(1 / Math.Max(BackwardFps, fps), length * frameBytes / BackwardBytes);

    void ShowOnCard(int run, int index, PlayRange range, List<Engine.Gpu.FrameTexture> frames, GpuVideo video)
    {
        ScreenPace? pace = null;
        void Free()
        {
            pace?.Dispose();
            foreach (var frame in frames)
                if (!ReferenceEquals(frame, video.Held))
                    frame.Dispose();
        }
        if (run != _run || _video != video || frames.Count == 0)
        {
            Free();
            if (run == _run)
                Pause();
            return;
        }
        double end = range.OutputStart + (range.SourceEnd - range.SourceStart) / range.Factor;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Engine.Gpu.FrameTexture? shown = null;
        System.Windows.Rect? shownArea = null;
        // One look a screen refresh, on this thread (a timer pulses about every 15.6 ms: uneven pictures).
        pace = new ScreenPace(() =>
        {
            if (run != _run || _video != video)
            {
                Free();
                return;
            }
            double output = range.OutputStart + clock.Elapsed.TotalSeconds;
            if (output >= end)
            {
                Free();
                _vm.PlayheadOutput = end;
                if (index + 1 < _queue.Count)
                    PlayRange(run, index + 1);
                else
                    Pause();
                return;
            }
            _vm.PlayheadOutput = output;
            ReadMemoryAhead(run, index, end - output);
            double source = _vm.Project.ToSource(output) ?? range.Part.Start;
            var nearest = frames.MinBy(f => Math.Abs(f.Time - source))!;
            if (ReferenceEquals(nearest, shown))
            {
                // A still's one picture is drawn again only while its zoom eases in or out.
                if (range.Part.Hold > 0 && _vm.Project.HasZoom && _vm.Project.ZoomAt(source) is var area && area != shownArea)
                {
                    shownArea = area;
                    video.Redraw();
                }
                return;
            }
            bool wasOurs = shown != null;
            shown = nearest;
            var before = video.Swap(nearest);
            if (!wasOurs)
                before?.Dispose(); // what showed before this part; the others are this part's own
        });
    }

    /// <summary>A still picture was read, as it is before any look or blur, shrunk for the look tiles.</summary>
    public event Action<byte[]>? StillRead;

    /// <summary>The thread the last still picture was read on (tests: never the window's).</summary>
    internal int StillReadOn { get; private set; }

    /// <summary>Pictures the player has shown, and how the last play went (the measuring harness).</summary>
    internal int FramesShown => _session.FramesShown;
    internal string PlayReport => _session.Report;

    void OnChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(EditorViewModel.Project))
        {
            if (_playing)
                PlayOnWith(_vm.Project);
            else
                ScheduleStill();
        }
        else if (e.PropertyName == nameof(EditorViewModel.PlayheadOutput) && !_playing)
            ScheduleStill();
        else if (e.PropertyName == nameof(EditorViewModel.PlayheadOutput))
        {
            if (_showUntil is { } until && _vm.PlayheadOutput >= until)
            {
                // Stopped once the picture in hand is done with (this runs while the playing hands the playhead on).
                _showUntil = null;
                System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(() =>
                {
                    if (!_playing)
                        return; // paused or moved meanwhile: where the user left it
                    Pause();
                    _vm.PlayheadOutput = _showBack;
                });
            }
            FollowAdded(_vm.PlayheadOutput);
            if (_vm.Project.FadeIn > 0 || _vm.Project.FadeOut > 0)
                _session.Volume = _heard * _listening * Faded; // the clip's own sound follows the edit's fade as it plays
        }
        else if (e.PropertyName == nameof(EditorViewModel.IsRecordingVoice))
            Listening = _volume; // turned down as a voice-over starts, back as it ends
    }

    /// <summary>A click, drag or arrow key on the playhead: while it moves, the preview shows still pictures.</summary>
    void OnSeekStarted()
    {
        if (!_playing)
            return;
        _resume = true;
        Pause();
    }

    void OnSeekEnded()
    {
        if (!_resume)
            return;
        _resume = false;
        // Already playing again (Space during the drag), or let go at the very end: nothing to resume.
        if (_playing || _vm.PlayheadOutput >= _vm.Project.OutputDuration - 0.05)
            return;
        Play();
    }

    // ---------------------------------------------------------------- pure parts (tested)

    /// <summary>The kept parts from the playhead on, each with where it plays and how fast.</summary>
    public static IReadOnlyList<PlayRange> Ranges(EditProject p, double fromOutput)
    {
        var ranges = new List<PlayRange>();
        double at = 0;
        var pieces = p.Pieces();
        for (int i = 0; i < pieces.Count; i++)
        {
            var (span, factor) = pieces[i];
            double length = span.Length / factor;
            if (at + length > fromOutput + 1e-9)
            {
                double skip = Math.Max(0, fromOutput - at);
                var ramp = p.RampAt(i);
                ranges.Add(new PlayRange(span.Start + (ramp?.SourceAt(skip) ?? skip * factor), span.End, factor, at + skip, span) { Ramp = ramp });
            }
            at += length;
        }
        return ranges;
    }

    /// <summary>
    /// The colour look (through <paramref name="colour"/>), the blurred boxes showing at <paramref name="source"/>, then the
    /// effects on then (through its <see cref="FrameFilter.After"/>): the saved clip's order. A shake and a zoom punch are
    /// not here: they move the zoomed area, which the view shows. <paramref name="colour"/>'s text is <see cref="LookFor"/>'s:
    /// it begins with the clip's flips and turn, so after a quarter turn the picture is <paramref name="height"/> wide.
    /// </summary>
    public static void Filter(EditProject p, FrameFilter? colour, byte[] bgra, int width, int height, double source)
    {
        colour?.Apply(bgra);
        if (colour != null)
            (width, height) = p.OutputSize(width, height);
        foreach (var box in BlursOnSource(p, source, width / (double)Math.Max(1, height)))
            FrameFilter.Blur(bgra, width, height, new Int32Rect((int)(box.X * width), (int)(box.Y * height),
                (int)(box.Width * width), (int)(box.Height * height)));
        if (colour == null)
            return;
        colour.After.SetFilter(p.Duration > 0 ? Effects.StillFilter(p, source, width, height) : null);
        colour.After.Apply(bgra);
    }

    /// <summary>
    /// The blurred boxes showing at <paramref name="source"/>, on the clip's picture: a 9:16 edit's boxes are on its frame, so
    /// only their part over the clip is blurred in it.
    /// shortcut: a box over the camera band or the blurred background is not blurred in the preview (the export blurs it), until someone needs it.
    /// </summary>
    internal static IEnumerable<System.Windows.Rect> BlursOnSource(EditProject p, double source, double sourceAspect)
    {
        foreach (var blur in p.Items.OfType<BlurItem>())
            if (EditGeometry.ShowsAt(p, blur, source) && Tracks.Shown(p, blur)) // a hidden track's: not in the saved video either
            {
                if (p.Frame == null)
                    yield return blur.Box;
                else if (p.Frame.SourceBox(blur.Box, sourceAspect) is { } box)
                    yield return box;
            }
    }

    /// <summary>
    /// What the preview plays for a part: the clip's own tracks mixed as the saved clip mixes them, each at the clip's level
    /// times the part's (a muted one at 0), so any level is heard at once without starting again; a one-track clip: its
    /// sound at its level.
    /// </summary>
    public static SoundPlan PreviewSound(SoundLevels s, ClipSpan part, Engine.Audio.TrackLayout layout, EditProject? project = null, double at = 0)
    {
        var tracks = layout.PartitionTracks;
        return tracks.Count == 0 ? SoundPlan.One(0, s.All * part.Levels[0])
            : new SoundPlan(tracks, [.. Enumerable.Range(0, tracks.Count).Select(j => s.Tracks.Heard(j) * part.Levels[j] * (project?.TrackLevelAt(j, at) ?? 1))]);
    }

    /// <summary>
    /// Each played track's cleaning as the saved clip writes it (<see cref="SoundCleaning.Chain"/>), in the order
    /// <see cref="PreviewSound"/> plays them; none at all: empty.
    /// </summary>
    internal static IReadOnlyList<string?> PreviewFilters(EditProject p, Engine.Audio.TrackLayout layout)
    {
        string?[] filters = [.. Enumerable.Range(0, Math.Max(1, layout.PartitionTracks.Count)).Select(j => SoundCleaning.Chain(p.Sound.Clean[j], p.EvenLoudness))];
        return filters.All(f => f == null) ? [] : filters;
    }

    /// <summary>
    /// What a part's player reads: several tracks mixed, or one that is cleaned (at gain 1: its level stays the player's
    /// volume); null: one track as it is.
    /// </summary>
    internal static TrackMix? MixOf(SoundPlan sound, IReadOnlyList<string?> filters) =>
        sound.Mixed || filters.Count > 0 ? new TrackMix(sound.Tracks, sound.Mixed ? sound.Gains : [1.0]) { Filters = filters } : null;

    /// <summary>The playing range's part as it is in <paramref name="p"/> (its sound may have changed).</summary>
    static ClipSpan PartIn(EditProject p, PlayRange range) =>
        p.Kept.FirstOrDefault(k => Math.Abs(k.Start - range.Part.Start) < 1e-9 && Math.Abs(k.End - range.Part.End) < 1e-9) ?? range.Part;

    // ---------------------------------------------------------------- playing

    public void Toggle()
    {
        _resume = false; // the user chose: play or pause stays as they said
        if (_playing)
            Pause();
        else
            Play();
    }

    /// <summary>K and L: pause or play, only when it does not already.</summary>
    void PlayOrPause(bool play)
    {
        if (play != _playing)
            Toggle();
    }

    /// <summary>Where a stretch played for what a tile put on stops (<see cref="EditorViewModel.ShowAsked"/>), and where the playhead goes back to.</summary>
    double? _showUntil;
    double _showBack;

    /// <summary>That stretch played once, then the playhead back where it stood; a pause, a seek or a play of the user's own ends it there.</summary>
    void PlayOnce(double from, double to)
    {
        if (_vm.IsPicture || to <= from)
            return;
        _showBack = _vm.PlayheadOutput;
        if (_playing)
            Pause();
        _vm.PlayheadOutput = from;
        Play();
        if (_playing)
            _showUntil = to;
    }

    void Play()
    {
        if (_vm.IsPicture)
            return;
        double from = _vm.PlayheadOutput >= _vm.Project.OutputDuration - 0.05 ? 0 : _vm.PlayheadOutput;
        _queue = Ranges(_vm.Project, from).ToList();
        if (_queue.Count == 0)
            return;
        _playing = true;
        _showPlaying(true);
        if (_video != null)
            ReadCardEdges(_vm.Project);
        else
            ReadEdges(_vm.Project);
        _added?.Dispose();
        _added = AddedSounds(_vm.Project) is { Count: > 0 } sounds ? new AddedSoundPlayer(sounds, from) : null; // heard once the picture moves
        PlayRange(++_run, 0);
    }

    /// <summary>The added sounds heard while playing (null: none, or not playing).</summary>
    AddedSoundPlayer? _added;

    internal AddedSoundPlayer? Added => _added;

    /// <summary>The added sounds as the preview plays them, on the edit's time, as loud as the listener has it.</summary>
    IReadOnlyList<PlacedSound> AddedSounds(EditProject p) => AddedSounds(p, _listening);

    /// <summary>A muted track's sounds are not among them; the sound of a video over the picture is (<see cref="OverVideo.Sounds"/>).</summary>
    internal static IReadOnlyList<PlacedSound> AddedSounds(EditProject p, double listening) =>
        [.. p.Items.OfType<SoundItem>().Where(s => Tracks.Heard(p, s)).Select(s => new PlacedSound(s.File, s.Start, s.End, s.From, s.Level * listening)
            { FadeIn = s.FadeIn, FadeOut = s.FadeOut, Edit = p.FadeIn > 0 || p.FadeOut > 0 ? (p.FadeIn, p.FadeOut, p.OutputDuration) : default, Filter = SoundCleaning.Filter(s.Clean) }),
            .. OverVideo.Sounds(p, listening)];

    /// <summary>The whole edit's own fade where the playhead is (1: none or outside it).</summary>
    double Faded => SoundFade.Whole(_vm.PlayheadOutput, _vm.Project.OutputDuration, _vm.Project.FadeIn, _vm.Project.FadeOut);

    /// <summary>
    /// How loud the preview is heard, 0 to 1: the listener's own (the play bar's volume), over the edit's levels and never in
    /// the edit or the saved clip. Heard at once: the playing part's, and the added sounds' from their next piece on.
    /// </summary>
    public double Listening
    {
        get => _volume;
        set
        {
            _volume = value;
            _listening = value * (_vm.IsRecordingVoice ? EditorViewModel.RecordListening : 1); // under a voice-over the edit is heard at a fifth
            _session.Volume = _heard * _listening * Faded;
            if (_added != null)
                _added.Sounds = AddedSounds(_vm.Project);
        }
    }

    /// <summary>
    /// The listener's loudness as chosen and as heard now (turned down under a voice-over), and the playing part's own volume
    /// (<see cref="SoundPlan.Volume"/>) before it.
    /// </summary>
    double _volume = 1, _listening = 1, _heard = 1;

    /// <summary>
    /// The playhead moved while playing: the added sounds start with the picture, and start again from the playhead when
    /// they have drifted from it (after a part that was slow to open).
    /// </summary>
    void FollowAdded(double now)
    {
        if (_added is not { } added)
            return;
        if (added.Going ? added.Started && Math.Abs(added.Heard - now) > 0.15 : Math.Abs(added.From - now) > 0.03)
        {
            added.Dispose();
            _added = added = new AddedSoundPlayer(added.Sounds, now);
        }
        added.Go();
    }

    /// <summary>The edit the playing pictures are made with (read by the player's decoding thread).</summary>
    EditProject? _live;

    /// <summary>
    /// An edit while playing keeps it playing: texts and drawings are drawn over the picture as they are, a colour look or
    /// blur box is in the next picture, a sound level is heard at once. Only new cuts, speeds, another sound track or
    /// another cleaning of the clip's sound start the parts again, from the playhead.
    /// </summary>
    void PlayOnWith(EditProject next)
    {
        var playing = _live;
        Volatile.Write(ref _live, next);
        bool replan = playing == null || _part == null
            || !playing.Kept.Select(k => (k.Start, k.End, k.Speed, k.Hold, k.Reversed, k.Ramp)).SequenceEqual(next.Kept.Select(k => (k.Start, k.End, k.Speed, k.Hold, k.Reversed, k.Ramp)))
            || !PreviewFilters(playing, _vm.Layout).SequenceEqual(PreviewFilters(next, _vm.Layout))
            || (_video == null && playing.Turned.Quarter != next.Turned.Quarter); // the processor's pictures take another shape
        // Added sounds: a level or a place is heard a moment later; the first one added starts at the playhead, the last one gone stops.
        var added = AddedSounds(next);
        if (added.Count == 0)
        {
            _added?.Dispose();
            _added = null;
        }
        else if (_added != null)
            _added.Sounds = added;
        else
        {
            _added = new AddedSoundPlayer(added, _vm.PlayheadOutput);
            _added.Go();
        }
        if (!replan)
        {
            var before = SoundOf(playing!, _part!.Index);
            var now = SoundOf(next, _part.Index);
            if (before.Tracks.SequenceEqual(now.Tracks))
            {
                Hear(now); // the part read ahead takes its levels as they are when it goes on (GoneOn)
                return;
            }
        }
        _run++;
        Play();
    }

    /// <summary>
    /// A part given to the player: its tracks mixed, and the colour look its pictures are made with on that player's
    /// decoding thread (the part playing and the one read ahead never share one: a look takes one caller at a time).
    /// </summary>
    sealed class Part(int index, TrackMix? mix, bool sideways) : IDisposable
    {
        public int Index { get; } = index;
        /// <summary>Its player decodes for a quarter turn (<see cref="IPlayerSession.Start"/>'s sideways).</summary>
        public bool Sideways { get; } = sideways;
        /// <summary>The tracks mixed (their gains change while they play), or null for one track as it is (<see cref="MixOf"/>).</summary>
        public TrackMix? Mix { get; } = mix;
        public FrameFilter? Colour;

        public void Dispose()
        {
            Colour?.Dispose(); // its player has stopped (Stop waits for its decoding thread)
            Colour = null;
        }
    }

    /// <summary>The part playing, and the one read ahead to go on from it.</summary>
    Part? _part, _nextPart;

    /// <summary>Seconds before a part ends that the next one is read ahead (opening the clip and reading up to the cut
    /// take up to half a second).</summary>
    const double ReadAhead = 2;

    /// <summary>The levels of what plays now: one track's volume, or each mixed track's gain.</summary>
    void Hear(SoundPlan sound)
    {
        if (_part?.Mix is { } mix && sound.Mixed)
            mix.Gains = sound.Gains;
        _heard = sound.Volume;
        _session.Volume = _heard * _listening * Faded;
    }

    SoundPlan SoundOf(EditProject p, int index) => PreviewSound(p.Sound, PartIn(p, _queue[index]), _vm.Layout);

    /// <summary>A playing picture of <paramref name="part"/> with the edit as it is now (on its player's decoding thread).</summary>
    void FilterLive(Part part, byte[] pixels, double time)
    {
        var project = Volatile.Read(ref _live);
        if (project == null || project.Turned.Quarter != part.Sideways)
            return; // none, or turned since this part's player was made: the parts are starting again
        part.Colour ??= new FrameFilter(_width, _height, null); // always there: an edit without a look may have effects
        part.Colour.SetFilter(LookFor(project, time));
        Filter(project, part.Colour, pixels, _width, _height, time);
        if (project.Meetings().Any(m => m.Seconds > 0))
            Cross(project, pixels, _width, _height, project.ToOutput(time), ref part.Colour, s => _edges.GetValueOrDefault(s));
    }

    /// <summary>The first and last pictures of parts that cross, read when playing starts (the decoding threads only look at them).</summary>
    readonly System.Collections.Concurrent.ConcurrentDictionary<double, byte[]> _edges = new();
    string? _edgesSource;

    void ReadEdges(EditProject project)
    {
        if (_edgesSource != project.Source)
        {
            _edges.Clear();
            _edgesSource = project.Source;
        }
        var needed = EdgesOf(project);
        foreach (double old in _edges.Keys.Where(s => !needed.Contains(s)).ToList())
            _edges.TryRemove(old, out _); // a cut moved or a crossing taken off: its pictures go
        var wanted = needed.Where(s => !_edges.ContainsKey(s)).ToList();
        if (wanted.Count == 0)
            return;
        int width = _width, height = _height;
        Task.Run(() =>
        {
            try
            {
                using var grabber = new FrameGrabber(project.Source);
                foreach (double source in wanted)
                    if (grabber.Grab(source, width, exact: true) is { } frame && frame.Width == width && frame.Height == height)
                        _edges[source] = frame.Bgra;
            }
            catch (Exception e) when (e is ShareException or IOException or InvalidOperationException)
            {
                // No crossing shown in the preview (the saved clip has it).
            }
        });
    }

    // shortcut: the other side is its edge picture standing still (the export crosses with the real pictures past the cut),
    // since a moving one needs a second decoder for each crossing; upgrade if the difference is noticed.
    /// <summary>The picture at an edit time crossed with the other part's edge, when two parts are meeting there.</summary>
    static void Cross(EditProject p, byte[] pixels, int width, int height, double output, ref FrameFilter? colour, Func<double, byte[]?> pictureAt)
    {
        if (TransitionPainter.At(p, output) is not { } now)
            return;
        var pieces = p.Pieces();
        bool first = output < now.Meeting.At;
        double other = first ? TransitionPainter.FirstOf(pieces[now.Meeting.Part + 1].Span) : TransitionPainter.LastOf(pieces[now.Meeting.Part].Span);
        if (pictureAt(other) is not { } raw || raw.Length != pixels.Length)
            return;
        var copy = (byte[])raw.Clone();
        colour ??= new FrameFilter(width, height, null);
        colour.SetFilter(LookFor(p, other));
        Filter(p, colour, copy, width, height, other);
        (width, height) = p.OutputSize(width, height); // both pictures are turned by now
        TransitionPainter.Paint(now.Meeting.Kind, now.Progress, first ? pixels : copy, first ? copy : pixels, width, height, pixels);
    }

    /// <summary>A part the player cannot play forward at a pace: it stands still, or goes backwards.</summary>
    static bool FromMemory(PlayRange range) => range.Part.Hold > 0 || range.Part.Reversed;

    /// <summary>The smallest pictures a backwards preview holds, few enough to stay small in memory while it plays.</summary>
    const int BackwardWidth = 640;
    const double BackwardFps = 24;

    /// <summary>A still or backwards part's pictures, read: on the card for <see cref="Video"/>, else in memory.</summary>
    sealed record MemoryPart(GpuVideo? Video, List<Engine.Gpu.FrameTexture> Textures, List<(double Time, byte[] Pixels)> Pixels, int Width, int Height)
    {
        /// <summary>Read and never shown (the play moved on): its card pictures go.</summary>
        public void Free()
        {
            foreach (var texture in Textures)
                if (!ReferenceEquals(texture, Video?.Held))
                    texture.Dispose();
        }
    }

    /// <summary>A still or backwards part read ahead while the part before it plays, for that play.</summary>
    (int Run, int Index, Task<MemoryPart> Frames)? _ahead;

    /// <summary>How many still or backwards parts were read (tests: the next one is read while one plays).</summary>
    internal int MemoryReadsStarted { get; private set; }

    /// <summary>
    /// A still or backwards part: its pictures read in the background (on the card when the preview draws there), to be
    /// shown by the clock, silent as it saves.
    /// shortcut: no crossing is shown at its ends here (the saved clip has it), until someone asks to see it.
    /// shortcut: the forward part after one opens cold (a short pause): the player reads a part ahead only while one of
    /// its own plays; worth changing if people notice it.
    /// </summary>
    Task<MemoryPart> ReadMemory(int run, int index)
    {
        MemoryReadsStarted++;
        var range = _queue[index];
        string source = _vm.Project.Source;
        var video = _video;
        double fps = _vm.SourceFps;
        int width = range.Part.Hold > 0 ? _width : BackwardWidth, height = Math.Max(2, (int)Math.Round(width / Math.Max(0.1, _vm.StoredAspect)) & ~1);
        bool Wanted() => run == _run;
        return Task.Run(() =>
        {
            if (video != null)
                return new MemoryPart(video, ReadOnCard(Wanted, source, range, video, fps), [], 0, 0);
            var frames = new List<(double Time, byte[] Pixels)>();
            try
            {
                if (range.Part.Hold > 0)
                {
                    using var grabber = new FrameGrabber(source);
                    if (grabber.Grab(range.Part.Start, width, exact: true) is { } frame)
                    {
                        (width, height) = (frame.Width, frame.Height);
                        frames.Add((range.Part.Start, frame.Bgra));
                    }
                }
                else
                {
                    using var playback = new ClipPlayback(source, width, height);
                    playback.Seek(range.Part.Start);
                    // Within the card's budget too: a long part kept at the clip's rate would fill the memory (2.6 GB for 2 minutes)
                    double next = range.Part.Start, step = BackwardStep(range.Part.Length, (long)width * height * 4, BackwardFps);
                    while (Wanted() && playback.NextPicture() && playback.PictureTime <= range.Part.End)
                    {
                        if (playback.PictureTime < next)
                            continue;
                        var pixels = new byte[width * height * 4];
                        playback.CopyPicture(pixels);
                        frames.Add((playback.PictureTime, pixels));
                        next = playback.PictureTime + step;
                    }
                }
            }
            catch (Exception e) when (e is ShareException or IOException or InvalidOperationException)
            {
                frames.Clear();
            }
            return new MemoryPart(null, [], frames, width, height);
        });
    }

    /// <summary>Within <see cref="ReadAhead"/> of a part's end, a still or backwards part after it is read already, so it starts at once.</summary>
    void ReadMemoryAhead(int run, int index, double secondsLeft)
    {
        if (_ahead == null && index + 1 < _queue.Count && FromMemory(_queue[index + 1]) && secondsLeft <= ReadAhead)
            _ahead = (run, index + 1, ReadMemory(run, index + 1));
    }

    /// <summary>A part read ahead that will not be shown: its card pictures go once it is read.</summary>
    void DropAhead()
    {
        if (_ahead is not { } ahead)
            return;
        _ahead = null;
        ahead.Frames.ContinueWith(t => _dispatcher.BeginInvoke(t.Result.Free), TaskContinuationOptions.OnlyOnRanToCompletion);
    }

    void ShowFromMemory(int run, int index, PlayRange range, List<(double Time, byte[] Pixels)> frames, int width, int height)
    {
        if (run != _run)
            return;
        if (frames.Count == 0)
        {
            Pause();
            return;
        }
        double end = range.OutputStart + (range.SourceEnd - range.SourceStart) / range.Factor;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        FrameFilter? colour = null;
        int shown = -1;
        ScreenPace? pace = null;
        void Done()
        {
            pace?.Dispose();
            colour?.Dispose();
        }
        pace = new ScreenPace(() =>
        {
            if (run != _run)
            {
                Done();
                return;
            }
            double output = range.OutputStart + clock.Elapsed.TotalSeconds;
            if (output >= end)
            {
                Done();
                _vm.PlayheadOutput = end;
                if (index + 1 < _queue.Count)
                    PlayRange(run, index + 1);
                else
                    Pause();
                return;
            }
            var project = _vm.Project;
            _vm.PlayheadOutput = output;
            ReadMemoryAhead(run, index, end - output);
            double source = project.ToSource(output) ?? range.Part.Start;
            int nearest = frames.BinarySearch((source, []), Comparer<(double Time, byte[] Pixels)>.Create((a, b) => a.Time.CompareTo(b.Time)));
            nearest = Math.Clamp(nearest < 0 ? ~nearest : nearest, 0, frames.Count - 1);
            if (nearest == shown)
                return; // each picture is made once (a look change shows with the part's next picture)
            shown = nearest;
            MemoryPicturesMade++;
            var pixels = (byte[])frames[nearest].Pixels.Clone();
            colour ??= new FrameFilter(width, height, null);
            colour.SetFilter(LookFor(project, source));
            Filter(project, colour, pixels, width, height, source);
            var (shownWidth, shownHeight) = project.OutputSize(width, height);
            _show(Bitmap(pixels, shownWidth, shownHeight));
        });
    }

    /// <summary>Pictures made for still and backwards parts shown from memory (tests: each once).</summary>
    internal int MemoryPicturesMade { get; private set; }

    /// <summary>Tests: part <paramref name="index"/> shown from these pictures, as playing it does once they are read.</summary>
    internal void ShowFromMemory(int index, List<(double Time, byte[] Pixels)> frames, int width, int height)
    {
        _queue = Ranges(_vm.Project, 0).ToList();
        ShowFromMemory(++_run, index, _queue[index], frames, width, height);
    }

    void PlayRange(int run, int index)
    {
        if (FromMemory(_queue[index]))
        {
            _session.Stop();
            DisposeParts();
            Volatile.Write(ref _live, _vm.Project);
            Task<MemoryPart> read;
            if (_ahead is { } ahead && ahead.Run == run && ahead.Index == index)
                (read, _ahead) = (ahead.Frames, null);
            else
            {
                DropAhead();
                read = ReadMemory(run, index);
            }
            var range = _queue[index];
            read.ContinueWith(t => _dispatcher.BeginInvoke(() =>
            {
                var part = t.Result;
                if (part.Video is { } video)
                    ShowOnCard(run, index, range, part.Textures, video);
                else
                    ShowFromMemory(run, index, range, part.Pixels, part.Width, part.Height);
            }), TaskContinuationOptions.OnlyOnRanToCompletion);
            return;
        }
        DropAhead();
        _session.Stop(); // the old players' decoding threads may be using their colour looks: stop them before freeing those
        DisposeParts();
        Volatile.Write(ref _live, _vm.Project);
        _part = Give(run, index, next: false);
        if (_part == null)
            Pause();
    }

    /// <summary>
    /// Gives part <paramref name="index"/> to the player: to play now, or (<paramref name="next"/>) read ahead to go on when
    /// the playing one ends. Null when the player cannot take it.
    /// </summary>
    Part? Give(int run, int index, bool next)
    {
        var project = _vm.Project;
        var range = _queue[index];
        var sound = SoundOf(project, index);
        // The processor's way: a quarter-turned picture is decoded as stored and comes out of its filter turned, the same bytes.
        bool sideways = _video == null && project.Turned.Quarter;
        var (width, height) = sideways ? (_height, _width) : (_width, _height);
        var part = new Part(index, MixOf(sound, PreviewFilters(project, _vm.Layout)), sideways);
        Action<WriteableBitmap> show = picture =>
        {
            if (run == _run)
                _show(picture);
        };
        Action<double> position = t =>
        {
            if (run != _run)
                return;
            _vm.PlayheadOutput = range.OutputAt(t);
            if (_vm.Project.TrackCuts.Count > 0) // a muted piece of a track is silent as it plays by
                Hear(PreviewSound(_vm.Project.Sound, PartIn(_vm.Project, range), _vm.Layout, _vm.Project, t));
            if (_nextPart == null && index + 1 < _queue.Count && !FromMemory(_queue[index + 1]) && (range.SourceEnd - t) / range.Factor <= ReadAhead)
                _nextPart = Give(run, index + 1, next: true);
            ReadMemoryAhead(run, index, (range.SourceEnd - t) / range.Factor);
        };
        Action<string?> ended = failure =>
        {
            if (run != _run)
                return;
            if (failure != null)
                Pause();
            else if (_nextPart != null)
                GoneOn();
            else if (index + 1 < _queue.Count)
                PlayRange(run, index + 1);
            else
                Pause();
        };
        Action<byte[], double>? filter = _video != null ? null : (pixels, time) => FilterLive(part, pixels, time);
        bool given;
        if (next)
            given = _session.Queue(project.Source, range.SourceStart, range.SourceEnd, width, height, show, position, ended, range.Factor, filter, part.Mix, sound.Volume * _listening, range.RampFrom, sideways);
        else
        {
            _heard = sound.Volume;
            _session.Volume = _heard * _listening * Faded; // before it starts: its first sound is read at once
            given = _session.Start(project.Source, range.SourceStart, range.SourceEnd, width, height, show, position, ended, range.Factor, filter, part.Mix, range.RampFrom, sideways);
        }
        if (given)
            return part;
        part.Dispose();
        return null;
    }

    /// <summary>The playing part ended and the one read ahead went on (the player switched to it), at its levels as they are now.</summary>
    void GoneOn()
    {
        _part?.Dispose();
        (_part, _nextPart) = (_nextPart, null);
        Hear(SoundOf(_vm.Project, _part!.Index));
    }

    void Pause()
    {
        _showUntil = null;
        _run++;
        _session.Stop();
        DisposeParts();
        _added?.Dispose();
        _added = null;
        DropAhead();
        if (_playing)
        {
            _playing = false;
            _showPlaying(false);
            if (_vm.IsRecordingVoice)
                _vm.StopRecording(); // a voice-over ends with the playing: at the edit's end, a pause, a move of the playhead
        }
        ScheduleStill();
    }

    /// <summary>Frees the parts' colour looks once their players have stopped.</summary>
    void DisposeParts()
    {
        _part?.Dispose();
        _nextPart?.Dispose();
        _part = _nextPart = null;
    }

    // ---------------------------------------------------------------- the still picture

    /// <summary>
    /// A change after a quiet moment shows as soon as what changed it is done (a seek pauses and plays on: one outcome, one picture);
    /// a burst of them (a slider, a drag) every 60 ms, the newest when it settles.
    /// </summary>
    void ScheduleStill()
    {
        if (_stillTimer.IsEnabled)
        {
            _stillLate = true;
            return;
        }
        if (_stillPosted)
            return;
        _stillPosted = true;
        _dispatcher.BeginInvoke(() =>
        {
            _stillPosted = false;
            if (!_disposed)
                StillNow();
        });
    }

    void StillNow()
    {
        _stillLate = false;
        ShowStill();
        _stillTimer.Start(); // more may come
    }

    /// <summary>A change came while the timer ran: shown when it ticks.</summary>
    bool _stillLate;
    /// <summary>A still is asked for at the end of what is being done now.</summary>
    bool _stillPosted;
    /// <summary>The reading thread is decoding a picture (it is shown before the next moment is asked for).</summary>
    volatile bool _stillReading;

    void ShowStill()
    {
        if (_playing)
            return;
        var p = _vm.Project;
        if (_vm.IsPicture)
        {
            if (_picture == null)
                return;
            var pixels = (byte[])_picture.Clone();
            StillRead?.Invoke(LookThumbs.Shrink(pixels, _pictureWidth, _pictureHeight));
            Colour(_pictureWidth, _pictureHeight, LookFor(p, 0));
            Filter(p, _stillColour, pixels, _pictureWidth, _pictureHeight, 0);
            _show(Bitmap(pixels, _pictureWidth, _pictureHeight));
            return;
        }
        try
        {
            ClipTranscoder.RequireLoaded();
        }
        catch (ShareException)
        {
            return; // FFmpeg is missing: the picture the editor opened with stays
        }
        if (_video is { } card)
        {
            ReadCardEdges(p);
            // Only the look or the blur changed: the picture is on the card already.
            double here = p.ToSource(_vm.PlayheadOutput) ?? 0;
            if (card.Held is { } held && _heldSource == p.Source && Math.Abs(held.Time - here) < 1e-6)
            {
                lock (_stillLock)
                {
                    _stillRequest = null;
                    _stillRun++; // a moment asked for before this is no longer wanted
                }
                card.Redraw();
                return;
            }
        }
        // Read on its own thread (decoding a moment takes tens of milliseconds); the newest moment asked for wins.
        lock (_stillLock)
            _stillRequest = (p, p.ToSource(_vm.PlayheadOutput) ?? 0, _vm.PlayheadOutput, ++_stillRun);
        if (_stillThread == null)
        {
            _stillThread = new Thread(ReadStills) { IsBackground = true, Name = "Kairos editor still" };
            _stillThread.Start();
        }
        _stillWanted.Set();
    }

    bool NewerAsked()
    {
        lock (_stillLock)
            return _stillRequest != null;
    }

    /// <summary>
    /// The processor's filter text for the clip's picture at a source moment: its flips and turn first (the saved clip's own
    /// text, <see cref="ClipTurn.Filter"/>), then its colours (a part may have its own look); null: none.
    /// </summary>
    internal static string? LookFor(EditProject p, double source) => (p.Turned.Filter, p.ColourAt(source)) switch
    {
        ({ } turn, { } colour) => turn + "," + colour,
        ({ } turn, null) => turn,
        (null, var colour) => colour,
    };

    /// <summary>The still-reading thread: each moment's picture read, coloured and blurred; the window's thread shows it.</summary>
    void ReadStills()
    {
        try
        {
            while (true)
            {
                _stillWanted.WaitOne();
                if (_stillStop)
                    return;
                (EditProject Project, double Source, double Output, int Run) request;
                lock (_stillLock)
                {
                    if (_stillRequest is not { } wanted)
                        continue;
                    request = wanted;
                    _stillRequest = null;
                }
                _stillReading = true;
                try
                {
                    var video = _video;
                    if (_grabberSource != request.Project.Source || _grabberOn != video)
                    {
                        // Clips were joined (another file under the same edit), or the card came or went.
                        _grabber?.Dispose();
                        _grabber = null;
                        _grabberSource = request.Project.Source;
                        _grabberOn = video;
                    }
                    _grabber ??= new FrameGrabber(request.Project.Source, video?.Gpu);
                    if (video != null)
                    {
                        if (_grabber.GrabOnCard(request.Source, exact: true, null) is not { } onCard)
                            continue;
                        StillReadOn = Environment.CurrentManagedThreadId;
                        byte[]? tiles = null;
                        if (StillRead != null && !NewerAsked()) // a newer moment's read brings the look tiles
                        {
                            try
                            {
                                var tile = _grabber.Small(320);
                                tiles = LookThumbs.Shrink(tile.Bgra, tile.Width, tile.Height);
                            }
                            catch (ShareException)
                            {
                                // The tiles stay as they are; the picture shows.
                            }
                        }
                        int stillRun = request.Run;
                        string source = request.Project.Source;
                        _dispatcher.BeginInvoke(() =>
                        {
                            if (stillRun != _stillRun || _playing || _stillStop || _video != video)
                            {
                                onCard.Dispose();
                                return;
                            }
                            if (tiles != null)
                                StillRead?.Invoke(tiles);
                            _heldSource = source;
                            video.Swap(onCard)?.Dispose();
                        });
                        continue;
                    }
                    if (_grabber.Grab(request.Source, _width, exact: true) is not { } frame)
                        continue;
                    StillReadOn = Environment.CurrentManagedThreadId;
                    var small = LookThumbs.Shrink(frame.Bgra, frame.Width, frame.Height);
                    Colour(frame.Width, frame.Height, LookFor(request.Project, request.Source));
                    Filter(request.Project, _stillColour, frame.Bgra, frame.Width, frame.Height, request.Source);
                    var grabbing = _grabber;
                    int wide = _width;
                    Cross(request.Project, frame.Bgra, frame.Width, frame.Height, request.Output, ref _stillColour, s => grabbing.Grab(s, wide, exact: true)?.Bgra);
                    var (shownWidth, shownHeight) = request.Project.OutputSize(frame.Width, frame.Height);
                    var picture = Bitmap(frame.Bgra, shownWidth, shownHeight);
                    int run = request.Run;
                    _dispatcher.BeginInvoke(() =>
                    {
                        if (run != _stillRun || _playing || _stillStop)
                            return; // another moment was asked for since, or it is playing: not this one
                        StillRead?.Invoke(small);
                        _show(picture);
                    });
                }
                catch (Exception e) when (e is ShareException or IOException or InvalidOperationException or SharpGen.Runtime.SharpGenException)
                {
                    // The file is gone or cannot be read: the picture shown stays.
                }
                finally
                {
                    _stillReading = false;
                }
            }
        }
        finally
        {
            _grabber?.Dispose();
            _grabber = null;
            _stillColour?.Dispose();
            _stillColour = null;
            _stillWanted.Dispose();
        }
    }

    void Colour(int width, int height, string? look)
    {
        if (_stillColour == null)
            _stillColour = new FrameFilter(width, height, look);
        else
            _stillColour.SetFilter(look);
    }

    void LoadPicture(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
            var converted = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
            _pictureWidth = converted.PixelWidth;
            _pictureHeight = converted.PixelHeight;
            _picture = new byte[_pictureWidth * _pictureHeight * 4];
            converted.CopyPixels(_picture, _pictureWidth * 4, 0);
        }
        catch (Exception e) when (e is IOException or NotSupportedException or FileFormatException)
        {
            _picture = null;
        }
    }

    static BitmapSource Bitmap(byte[] bgra, int width, int height)
    {
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, bgra, width * 4);
        bitmap.Freeze();
        return bitmap;
    }

    bool _disposed;

    public void Dispose()
    {
        if (_disposed)
            return; // saving lets go of the preview, then the editor closing does again
        _disposed = true;
        _run++;
        _stillTimer.Stop();
        _vm.PlayToggleRequested -= Toggle;
        _vm.PlayRequested -= PlayOrPause;
        _vm.ShowAsked -= PlayOnce;
        _vm.PropertyChanged -= OnChanged;
        _vm.SeekStarted -= OnSeekStarted;
        _vm.SeekEnded -= OnSeekEnded;
        _vm.BlendedMoved -= OnBlendedMoved;
        DropLayers();
        _session.Stop();
        DisposeParts();
        _added?.Dispose();
        _added = null;
        DropAhead();
        DropCardEdges();
        if (_video != null)
            _video.Recipe = null;
        _video = null;
        _session.Video = null;
        _stillStop = true;
        _stillRun++; // a still read after this is not shown
        if (_stillThread != null)
        {
            _stillWanted.Set(); // the reading thread ends and lets go of the frame reader and the still's filter
            return;
        }
        _stillColour?.Dispose();
        _stillColour = null;
        _grabber?.Dispose();
        _grabber = null;
        _stillWanted.Dispose();
    }
}
