using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Kairos.Engine.Audio;

namespace Kairos.Engine.Edit;

/// <summary>A drawn item's transparent picture, only as big as the item, and where its top-left goes in the frame.</summary>
public sealed record Overlay(string Path, int X, int Y)
{
    /// <summary>An animated GIF read as it is (<see cref="Path"/> is the GIF): it loops in its item's box.</summary>
    public bool Animated { get; init; }

    /// <summary>A "word by word" text: one picture per lit word, each laid only for its own time (source seconds); null: one picture.</summary>
    public IReadOnlyList<(double Start, double End, string Path, int X, int Y)>? States { get; init; }

    /// <summary>
    /// An item the graph places itself (<see cref="PoseExpr.InGraph"/>): where the picture's own middle goes in the frame,
    /// in pixels. Its picture is drawn about that middle and not cut at the frame's edges.
    /// </summary>
    public System.Windows.Point? Middle { get; init; }

    /// <summary>The size the picture was drawn at (an item with size keys: its largest, as far as a picture may grow).</summary>
    public double Scale { get; init; } = 1;

    /// <summary>
    /// A masked video or animated GIF (FFmpeg reads the file itself): its mask's shape as a picture the size of its box
    /// (<see cref="EditGraph.Pixels"/>), white and as solid as the mask lets it show. A video has only this (no <see cref="Path"/>).
    /// </summary>
    public string? Mask { get; init; }

    /// <summary>
    /// The part of the frame its picture covers, in pixels (a text's pictures one after another: all of them): a blended
    /// item at rest is mixed there alone. Null: not known, the whole frame is mixed.
    /// </summary>
    public System.Windows.Int32Rect? Area { get; init; }
}

/// <summary>
/// An edit as FFmpeg filter-graph text for the export. Video (<c>[vin]</c> → <c>[vout]</c>): the colour look, blurred
/// boxes and drawn items (transparent PNGs read by <c>movie</c>) laid over in their source times, then the kept pieces
/// trimmed, re-timed for their speed and joined, at the clip's frame rate. Audio (<c>[aN]</c> → <c>[aout]</c>): each of
/// the clip's own tracks at its level (or the mix of a one-track clip), cut and re-timed the same way (tempo, not pitch).
/// </summary>
/// <param name="AudioStreams">The audio streams (0-based) the graph reads, as inputs <c>[aN]</c>.</param>
public sealed record EditGraph(string Video, string Audio, IReadOnlyList<int> AudioStreams)
{
    /// <summary>The frames a second it is written at; 0: the clip's own.</summary>
    public double OutputFps { get; init; }

    /// <summary>The same edit at another height or frame rate (0: as it is).</summary>
    public EditGraph WithOutput(int height, double fps)
    {
        // A 9:16 frame: the asked size is its short side, as on phones.
        string filters = (height > 0 ? (Frame is { } f && f.H > f.W ? FormattableString.Invariant($",scale={height}:-2:flags=bicubic") : FormattableString.Invariant($",scale=-2:{height}:flags=bicubic")) : "") + (fps > 0 ? FormattableString.Invariant($",fps={fps}") : "");
        return this with { Video = Video.Replace("[vout]", filters + "[vout]"), OutputFps = fps };
    }

    /// <summary>The first source moment the edit keeps: the export starts reading near it, not at the clip's start.</summary>
    public double From { get; init; }

    /// <summary>The last source moment the edit keeps: the export stops reading soon after it.</summary>
    public double To { get; init; } = double.PositiveInfinity;

    /// <summary>
    /// The sound tracks the graph gives, in the MP4's order: <c>[aout]</c> (the mix), and for Kairos's clips also each
    /// of the clip's own tracks, so an edited clip keeps the clip's layout and can be edited again.
    /// </summary>
    public IReadOnlyList<string> AudioOutputs { get; init; } = ["aout"];

    /// <summary>The names the saved tracks carry (as the recorder writes them), one per <see cref="AudioOutputs"/>.</summary>
    public IReadOnlyList<string> AudioNames { get; init; } = ["Mix"];

    /// <summary>
    /// The area shown at each source moment, for the graph's <c>crop@zoom</c> (the export sets it on every picture); null
    /// when no part zooms (the graph then has no crop).
    /// </summary>
    public Func<double, System.Windows.Rect>? ZoomAt { get; init; }

    /// <summary>
    /// The stills that zoom (source start and end, seconds held): the export hands the graph their picture once for each
    /// moment they hold, each at its own area, so the zoom eases over the still before the texts and drawings go on (those stay put).
    /// </summary>
    public IReadOnlyList<(double Start, double End, double Seconds)> ZoomedStills { get; init; } = [];

    /// <summary>
    /// The source the edit reads, in source order: each part's own time and what its crossings borrow, those closer than
    /// 0.05 s joined. The export skips the pictures between them and jumps over long gaps; empty: all of it.
    /// </summary>
    public IReadOnlyList<(double From, double To)> Ranges { get; init; } = [];

    static List<(double From, double To)> Merge(IEnumerable<(double From, double To)> ranges)
    {
        var merged = new List<(double From, double To)>();
        foreach (var r in ranges.OrderBy(r => r.From))
            if (merged.Count > 0 && r.From <= merged[^1].To + 0.05)
                merged[^1] = (merged[^1].From, Math.Max(merged[^1].To, r.To));
            else
                merged.Add(r);
        return merged;
    }

    /// <summary>Only the mix (a copy made to a size has one sound track): the clip's own tracks end in nothing.</summary>
    public EditGraph MixOnly() => AudioOutputs.Count <= 1 ? this : this with
    {
        Audio = Audio + string.Concat(AudioOutputs.Skip(1).Select(o => $";[{o}]anullsink")),
        AudioOutputs = ["aout"],
        AudioNames = ["Mix"],
    };

    /// <summary>The preview's blur (radius 20 on a 720-line picture), kept at the clip's size.</summary>
    const double BlurPerLine = 20 / 720.0;

    /// <summary>
    /// The pixels of the frame taken around a blended item's own place when only that part is mixed: as far as the scaler
    /// reads to either side of a colour sample (two samples of half-size colours), so the item's edge mixes with the same
    /// colours as in the whole frame.
    /// </summary>
    const int BlendAround = 4;

    /// <param name="layout">The clip's sound tracks (none: read from <paramref name="audioStreams"/> as a clip without names).</param>
    public static EditGraph Build(EditProject p, int width, int height, double fps, int audioStreams,
        IReadOnlyDictionary<Guid, Overlay> overlayPngs, TrackLayout? layout = null)
    {
        var pieces = p.Pieces();
        layout ??= TrackLayout.Of([], audioStreams);
        var borrowed = Enumerable.Range(0, pieces.Count).Select(p.Borrowed).ToList();
        string own = AudioGraph(p, pieces, borrowed, audioStreams, layout, out var streams, out var ownOutputs);
        var outputs = ownOutputs.ToList();
        var names = outputs.Count <= 1 ? ["Mix"] : new List<string> { "Mix" }.Concat(layout.PartitionTracks.Select(t => layout.Labels[t])).ToList();
        string audio = Faded(p, WithSounds(p, own, outputs, names, borrowed), outputs);
        var ranges = Merge(pieces.Select((piece, i) => (piece.Span.Start - borrowed[i].Before, piece.Span.End + borrowed[i].After)));
        return new EditGraph(VideoGraph(p, pieces, borrowed, width, height, fps, overlayPngs), audio, streams)
        {
            From = ranges[0].From,
            To = ranges[^1].To,
            Ranges = ranges,
            AudioOutputs = outputs,
            AudioNames = names,
            ZoomAt = p.HasZoom ? p.ZoomAt : null,
            ZoomedStills = [.. p.Kept.Where(k => k.Hold > 0 && k.Zoom != null).Select(k => (k.Start, k.End, k.Hold))],
            Frame = p.Frame != null || p.Turned.Quarter ? (width, height) : null,
        };
    }

    /// <summary>
    /// The frame's size when the picture is composed into a 9:16 frame or turned by a quarter (the zoom is then of it, and a
    /// size asked for is its short side when it is tall); null: the clip's own.
    /// </summary>
    public (int W, int H)? Frame { get; init; }

    /// <summary>The whole edit's own fade (<see cref="SoundFade.Whole"/>) on the mix and on every track beside it; none writes nothing.</summary>
    static string Faded(EditProject p, string audio, List<string> outputs)
    {
        double edit = p.OutputDuration;
        double rise = Math.Clamp(p.FadeIn, 0, edit), fall = Math.Clamp(p.FadeOut, 0, edit - rise);
        if (audio.Length == 0 || (rise <= 0 && fall <= 0))
            return audio;
        string fades = string.Join(",", new[] { rise > 0 ? $"afade=t=in:d={N(rise)}" : null, fall > 0 ? $"afade=t=out:st={N(edit - fall)}:d={N(fall)}" : null }.Where(f => f != null));
        foreach (string output in outputs)
            audio = audio.Replace($"[{output}]", $"[{output}w]") + $";[{output}w]{fades}[{output}]";
        return audio;
    }

    /// <summary>
    /// Added sounds mixed into the full mix, each at its place on the edit's time and at its own pace: music plays on through
    /// cuts, speeds, stills and backwards parts, and stops at the edit's end. A clip without sound of its own carries them on
    /// silence as long as the edit. A clip with its own tracks also gets them as a track of their own, or the tracks would no
    /// longer add up to the mix and editing the saved clip again would lose them.
    /// </summary>
    /// <param name="borrowed">Each part's <see cref="EditProject.Borrowed"/>.</param>
    static string WithSounds(EditProject p, string audio, List<string> outputs, List<string> names, IReadOnlyList<(double Before, double After)> borrowed)
    {
        var g = new StringBuilder();
        var labels = new List<string>();
        double edit = p.OutputDuration;
        foreach (var sound in p.Items.OfType<SoundItem>().Where(s => s.Level > 0 && Tracks.Heard(p, s)))
        {
            double length = Math.Min(sound.End, edit) - sound.Start;
            if (length <= 0)
                continue;
            string label = $"sn{labels.Count}";
            var (rise, fall) = SoundFade.Fit(length, sound.FadeIn, sound.FadeOut); // its own fades; without them its trimmed ends still do not click
            // Cleaned: the whole file through the filter first, then its piece from where the filter gives it (SoundCleaning.Delay).
            string? clean = SoundCleaning.Filter(sound.Clean);
            double from = sound.From + SoundCleaning.Delay(clean);
            g.Append($"amovie={MoviePath(KairosSounds.Resolve(sound.File))}:streams=da{(clean != null ? ",aresample=48000," + clean : "")},atrim=start={N(from)}:end={N(from + length)},asetpts=PTS-STARTPTS,aresample=48000,aformat=channel_layouts=stereo,volume={N(sound.Level)},");
            g.Append($"afade=t=in:d={N(rise)},afade=t=out:st={N(length - fall)}:d={N(fall)},adelay={N(sound.Start * 1000)}:all=1[{label}];");
            labels.Add(label);
        }
        // A video over the picture: its sound is one more track of the clip. First on the source's clock (its level and its own
        // fades, silence around it for as long as the clip), then cut and paced part by part by the very chain a one-track
        // clip's sound goes through (so silent under a still or a backwards part), under labels of its own.
        var over = p.Items.OfType<VideoItem>().Where(v => v.Heard && Tracks.Heard(p, v) && Tracks.Shown(p, v) && p.Visible(v).Any()).ToList();
        var plain = over.Count == 0 ? p : p with
        {
            Kept = [.. p.Kept.Select(k => k with { Levels = default })], Sound = new SoundLevels(), EvenLoudness = false, TrackCuts = [],
        };
        for (int i = 0; i < over.Count; i++)
        {
            var video = over[i];
            double length = Math.Min(video.End, p.Duration) - video.Start;
            if (length <= 0)
                continue;
            var (rise, fall) = SoundFade.Fit(length, video.FadeIn, video.FadeOut);
            g.Append($"amovie={MoviePath(video.File)}:streams=da,atrim=start={N(video.From)}:end={N(video.From + length)},asetpts=PTS-STARTPTS,aresample=48000,aformat=channel_layouts=stereo,volume={N(video.Level)},");
            // adelay moves its timestamps; the parts are cut by a clock that starts with the first sample, so the silence before it is made real.
            g.Append($"afade=t=in:d={N(rise)},afade=t=out:st={N(length - fall)}:d={N(fall)},adelay={N(video.Start * 1000)}:all=1,aresample=async=1:first_pts=0,apad=whole_dur={N(p.Duration)}[ov{i}a0];");
            g.Append(Label.Replace(AudioGraph(plain, plain.Pieces(), borrowed, 1, TrackLayout.Of([], 1), out _, out _), m => $"[ov{i}{m.Groups[1].Value}]")).Append(';');
            labels.Add($"ov{i}aout");
        }
        if (labels.Count == 0)
            return audio;
        if (audio.Length == 0)
        {
            audio = $"anullsrc=r=48000:cl=stereo,atrim=duration={N(edit)}[aout]";
            outputs.Add("aout");
        }
        string main = audio.Replace("[aout]", "[amain]") + ";" + g;
        string inputs = string.Concat(labels.Select(l => $"[{l}]"));
        if (outputs.Count <= 1 || outputs.Count > TrackLevels.Count)
            return main + $"[amain]{inputs}amix=inputs={labels.Count + 1}:normalize=0:duration=first[aout]";
        string together = labels.Count == 1 ? $"{inputs}asplit=2[sna][snb];" : $"{inputs}amix=inputs={labels.Count}:normalize=0:duration=longest,asplit=2[sna][snb];";
        string name = "Other sounds";
        for (int n = 2; names.Contains(name); n++)
            name = $"Other sounds {n}";
        outputs.Add("atadded");
        names.Add(name);
        return main + together + $"[amain][sna]amix=inputs=2:normalize=0:duration=first[aout];[snb]apad=whole_dur={N(p.OutputDuration)},atrim=duration={N(p.OutputDuration)}[atadded]";
    }

    /// <summary>A label in graph text.</summary>
    static readonly Regex Label = new(@"\[(\w+)\]", RegexOptions.Compiled);

    /// <param name="width">The size of the picture the edit is made on: the frame's, else the clip's as it is turned (<see cref="EditProject.OutputSize"/>).</param>
    /// <param name="borrowed">Each part's <see cref="EditProject.Borrowed"/>.</param>
    static string VideoGraph(EditProject p, IReadOnlyList<(ClipSpan Span, double Factor)> pieces, IReadOnlyList<(double Before, double After)> borrowed,
        int width, int height, double fps, IReadOnlyDictionary<Guid, Overlay> overlayPngs)
    {
        var g = new StringBuilder();
        string current = "vin";
        int n = 0;
        string Next() => $"v{n++}";
        var reach = Reach(p, borrowed);

        // Flipped and turned first: the frame, the looks, the zoom and everything laid over are on the picture that gives.
        if (p.Turned.Filter is { } turn)
        {
            string next = Next();
            g.Append($"[{current}]{turn}[{next}];");
            current = next;
        }
        if (ColourLooks.Filter(p.Adjust) is { } adjust)
        {
            string next = Next();
            g.Append($"[{current}]{adjust}[{next}];");
            current = next;
        }
        if (pieces.All(piece => piece.Span.Look == null))
        {
            if (ColourLooks.Filter(p.Look, p.LookStrength) is { } look)
            {
                string next = Next();
                g.Append($"[{current}]{look}[{next}];");
                current = next;
            }
        }
        else
        {
            // Parts with their own looks: each look on only while its parts play (before texts and drawings, which keep
            // their colours).
            foreach (var group in Enumerable.Range(0, pieces.Count).GroupBy(i => p.LookAt((pieces[i].Span.Start + pieces[i].Span.End) / 2)))
            {
                if (ColourLooks.Filter(group.Key.Look, group.Key.Strength) is not { } look)
                    continue;
                string enable = Enable(group.Select(i => reach[i]))!;
                string next = Next();
                g.Append($"[{current}]{string.Join(",", look.Split(',').Select(f => $"{f}:enable='{enable}'"))}[{next}];");
                current = next;
            }
        }

        if (p.Frame is { } frame)
        {
            // The 9:16 frame is made first: blur boxes, zoom and items after it are all on the frame, as the editor shows them.
            string next = Next();
            g.Append($"[{current}]{Compose(frame, width, height, p, Next)}[{next}];");
            current = next;
        }

        // A zoom takes the picture with its blurred boxes, never the texts and drawings over it (as the editor shows it).
        // An edit with tracks: the bottom track first, a hidden track's items left out.
        // Effects change that same picture (boxes, look and zoom), after the zoom and under everything drawn.
        var drawn = Tracks.InDrawOrder(p).Where(item => Tracks.Shown(p, item));
        var effects = Effects.Shown(p).Where(effect => !Effects.Moves(effect.Kind)).ToList();
        bool pictureFirst = p.HasZoom || effects.Count > 0;
        var items = (pictureFirst ? drawn.OrderBy(item => item is BlurItem ? 0 : 1) : drawn).Where(item => item is not (SoundItem or EffectItem)).ToList();
        bool zoomed = false;
        int posed = 0;
        // A video or an animated GIF, sized: its colour taken out (a GIF keeps what was see-through in it: chromakey writes the
        // alpha anew), then set in the middle of its box and its alpha multiplied by its mask's picture. Neither: nothing is written.
        void Look(EditItem item, Overlay? own, int w, int h, bool seeThrough)
        {
            var (key, mask, _) = LayerLook.Of(item);
            if (key != null && seeThrough)
            {
                string whole = Next(), cut = Next(), keyed = Next();
                g.Append($",format=yuva444p,split[{whole}][{cut}];[{cut}]{Keying.Filter(key)}[{keyed}];[{whole}][{keyed}]blend=c3_mode=multiply");
            }
            else if (key != null)
                g.Append($",{Keying.Filter(key)}");
            if (mask == MaskKind.None || own?.Mask is not { } shape)
                return;
            string format = seeThrough ? "yuva444p" : "yuva420p", boxed = Next(), shaped = Next();
            g.Append($",format={format},pad={w}:{h}:(ow-iw)/2:(oh-ih)/2:color=black@0[{boxed}];movie={MoviePath(shape)},format={format}[{shaped}];[{boxed}][{shaped}]blend=c3_mode=multiply");
        }
        // The part of the frame a blended item that lies still is mixed in: its picture's place and a few pixels more each
        // way (the frame's colours at its edge are then read as they are in the whole frame), on even pixels, inside the
        // frame. Null without a blend, and for one that takes the whole frame.
        (int X, int Y, int W, int H)? Part(EditItem item, int x, int y, int w, int h)
        {
            if (item.Blend == Blend.Normal)
                return null;
            int left = Math.Max(0, (x - BlendAround) & ~1), top = Math.Max(0, (y - BlendAround) & ~1);
            int right = Math.Min(width, (x + w + BlendAround + 1) & ~1), bottom = Math.Min(height, (y + h + BlendAround + 1) & ~1);
            return left == 0 && top == 0 && right == width && bottom == height ? null : (left, top, right - left, bottom - top);
        }
        // An item's pictures with when each shows: a text typed or lit word by word has one after another, anything else
        // its one picture for all its time; those all cut out are left out.
        List<(double From, double To, string Path, int X, int Y, string On)> Shows(EditItem item, Overlay own, string enable)
        {
            var shows = new List<(double, double, string, int, int, string)>();
            foreach (var (from, to, path, x, y) in own.States ?? [(item.Start, item.End, own.Path, own.X, own.Y)])
                if ((own.States == null ? enable : Enable(reach.Select(r => new ClipSpan(Math.Max(r.Start, from), Math.Min(r.End, to))).Where(v => v.End - v.Start > 1e-9))) is { } on)
                    shows.Add((from, to, path, x, y, on));
            return shows;
        }
        // An item's picture laid over the frame by its overlay's text: as it always was, or, with a blend, mixed with what is
        // under it. Its picture is then laid on a see-through copy of the frame in RGB (the same placing), mixed with the
        // frame's colours there (the alphas multiplied: the frame's is whole, so the layer's stays), and the mix laid over
        // the frame, which shows by the layer's own alpha: outside the layer's shape nothing changes, and the frame itself
        // never leaves its own format. What that costs is kept to what the item needs: the copy is only its part of the
        // frame when it lies still (the overlay's text then places it in that part); a text's pictures one after another
        // are all laid on one copy, mixed once after the last; and the copy is cleared, mixed and laid back only
        // while the item shows (on).
        (string Keep, string Under, string Copy)? mixing = null;
        void Lay(EditItem item, string picture, string next, string overlay, string on, (int X, int Y, int W, int H)? part = null, bool last = true)
        {
            if (item.Blend == Blend.Normal)
            {
                g.Append($"[{current}][{picture}]{overlay}[{next}];");
                current = next;
                return;
            }
            if (mixing == null)
            {
                string keep = Next(), rgb = Next(), under = Next(), clear = Next(), empty = Next();
                string crop = part is { } cut ? $"crop={cut.W}:{cut.H}:{cut.X}:{cut.Y}," : "";
                g.Append($"[{current}]split[{keep}][{rgb}];[{rgb}]{crop}format=gbrap,split[{under}][{clear}];[{clear}]colorchannelmixer=aa=0:enable='{on}'[{empty}];");
                mixing = (keep, under, empty);
            }
            var (kept, frame, copy) = mixing.Value;
            string laid = Next();
            g.Append($"[{copy}][{picture}]{overlay}:format=gbrp[{laid}];");
            mixing = (kept, frame, laid);
            if (!last)
                return;
            string mixed = Next(), mode = Blending.FilterMode(item.Blend);
            g.Append($"[{frame}][{laid}]blend=c0_mode={mode}:c1_mode={mode}:c2_mode={mode}:c3_mode=multiply:enable='{on}'[{mixed}];");
            g.Append($"[{kept}][{mixed}]overlay={part?.X ?? 0}:{part?.Y ?? 0}:enable='{on}'[{next}];");
            current = next;
            mixing = null;
        }
        foreach (var item in items)
        {
            if (pictureFirst && !zoomed && item is not BlurItem)
                Picture();
            string? enable = Enable(reach.Select(r => new ClipSpan(Math.Max(r.Start, item.Start), Math.Min(r.End, item.End))).Where(v => v.End - v.Start > 1e-9));
            if (enable == null)
                continue; // all of it is cut out
            if (item is BlurItem blur)
            {
                var (x, y, w, h) = Pixels(blur.Box, width, height);
                string baseLabel = Next(), source = Next(), blurred = Next(), next = Next();
                g.Append($"[{current}]split[{baseLabel}][{source}];");
                // FFmpeg's boxblur wants a radius under half of a plane's shorter side, and the colour planes are half
                // size (4:2:0); the planar format keeps NV12 (graphics-card decode) colours from being blurred together.
                int radius = Math.Max(1, (int)Math.Round(BlurPerLine * height));
                int side = Math.Min(w, h);
                int luma = Math.Clamp(side / 2 - 1, 0, radius), chroma = Math.Clamp((side + 1) / 2 / 2 - 1, 0, radius);
                g.Append($"[{source}]crop={w}:{h}:{x}:{y},format=yuv420p,");
                g.Append($"boxblur=luma_radius={luma}:luma_power=2:chroma_radius={chroma}:chroma_power=2[{blurred}];");
                g.Append($"[{baseLabel}][{blurred}]overlay={x}:{y}:enable='{enable}'[{next}];");
                current = next;
            }
            else if (item is VideoItem video)
            {
                // Its own pictures on the source's time (its file's From at its Start), in its own shape inside its box; where
                // its file ends early its last picture stays. Placed, sized, turned or faded: by its middle, see-through around it.
                var (x, y, w, h) = Pixels(video.Box, width, height);
                bool free = item.Moves || !PoseExpr.Baked(item).IsRest;
                double seek = video.From + Math.Max(0, reach.Min(r => r.Start) - video.Start) - 2; // not read from its start when it, or the edit, begins far in
                string picture = Next(), next = Next();
                g.Append($"movie={MoviePath(video.File)}{(seek > 0 ? $":seek_point={N(seek)}" : "")},setpts=PTS+({N(video.Start - video.From)})/TB,trim=end={N(video.End)},");
                g.Append($"scale={w}:{h}:force_original_aspect_ratio=decrease");
                Look(video, overlayPngs.GetValueOrDefault(item.Id), w, h, seeThrough: false);
                g.Append($"{(free ? ",format=rgba" + PoseExpr.Filters(item, posed++, drawn: false, 1) : "")}[{picture}];");
                var middle = PoseExpr.Middle(item);
                var part = free ? null : Part(item, x, y, w, h);
                Lay(item, picture, next, free
                    ? $"overlay=x='{PoseExpr.Place(item, 0, middle.X * width, width)}':y='{PoseExpr.Place(item, 1, middle.Y * height, height)}':eval=frame:eof_action=repeat:enable='{enable}'"
                    : $"overlay=x='{x - (part?.X ?? 0)}+({w}-overlay_w)/2':y='{y - (part?.Y ?? 0)}+({h}-overlay_h)/2':eof_action=repeat:enable='{enable}'", enable, part);
            }
            else if (overlayPngs.TryGetValue(item.Id, out var own) && (own.Animated ? item.Moves || !PoseExpr.Baked(item).IsRest : PoseExpr.InGraph(item) && own.Middle != null))
            {
                // Placed, sized, turned and faded by expressions of the clock (source seconds, as the edit's): its picture
                // repeated at the clip's pace from its start to its end, laid by its middle.
                var middle = own.Middle ?? new System.Windows.Point(PoseExpr.Middle(item).X * width, PoseExpr.Middle(item).Y * height);
                var shows = Shows(item, own, enable);
                foreach (var (from, to, path, _, _, on) in shows)
                {
                    string picture = Next(), next = Next();
                    if (own.Animated && item is ImageItem moving)
                    {
                        var (_, _, w, h) = Pixels(moving.Box, width, height);
                        g.Append($"movie={MoviePath(path)},format=rgba,scale={w}:{h}:force_original_aspect_ratio=decrease");
                        Look(moving, own, w, h, seeThrough: true);
                        g.Append($",loop=loop=-1:size=32767,setpts=PTS-STARTPTS+{N(item.Start)}/TB,trim=end={N(item.End + 1)}");
                    }
                    else
                        g.Append($"movie={MoviePath(path)},format=rgba,loop=loop=-1:size=1,setpts=(N/{N(fps)}+{N(from)})/TB,trim=start={N(from)}:end={N(to)}");
                    g.Append(PoseExpr.Filters(item, posed++, drawn: !own.Animated, own.Scale));
                    g.Append($"[{picture}];");
                    Lay(item, picture, next, $"overlay=x='{PoseExpr.Place(item, 0, middle.X, width)}':y='{PoseExpr.Place(item, 1, middle.Y, height)}':eval=frame:eof_action=pass:enable='{on}'",
                        enable, last: to == shows[^1].To);
                }
            }
            else if (item is ImageItem image && overlayPngs.TryGetValue(item.Id, out var gif) && gif.Animated)
            {
                // The GIF's own frames, in its own shape inside the box, looping from the item's start (source seconds).
                var (x, y, w, h) = Pixels(image.Box, width, height);
                string picture = Next(), next = Next();
                g.Append($"movie={MoviePath(gif.Path)},format=rgba,scale={w}:{h}:force_original_aspect_ratio=decrease");
                Look(image, gif, w, h, seeThrough: true);
                g.Append($",loop=loop=-1:size=32767,setpts=PTS-STARTPTS+{N(image.Start)}/TB,trim=end={N(image.End + 1)}[{picture}];");
                var part = Part(item, x, y, w, h);
                Lay(item, picture, next, $"overlay=x='{x - (part?.X ?? 0)}+({w}-overlay_w)/2':y='{y - (part?.Y ?? 0)}+({h}-overlay_h)/2':eof_action=pass:enable='{enable}'", enable, part);
            }
            else if (overlayPngs.TryGetValue(item.Id, out var png))
            {
                var text = item as TextItem;
                bool moves = text != null && (PoseExpr.Fades(text.In) || PoseExpr.Fades(text.Out)); // a typed text is its pictures one after another
                // A "word by word" text: each lit word's picture for its own time; else the one picture for all of it.
                var shows = Shows(item, png, enable);
                var part = moves || png.Area is not { } area ? null : Part(item, area.X, area.Y, area.Width, area.Height);
                foreach (var (from, to, path, px, py, on) in shows)
                {
                    string picture = Next(), next = Next();
                    bool last = to == shows[^1].To;
                    if (!moves)
                    {
                        g.Append($"movie={MoviePath(path)}[{picture}];");
                        Lay(item, picture, next, $"overlay={px - (part?.X ?? 0)}:{py - (part?.Y ?? 0)}:enable='{on}'", enable, part, last);
                        continue;
                    }
                    // One picture repeated from its start to its end, faded on the way, placed by the clock (source seconds, as the
                    // edit's); its coming in and going out keep the whole text's times.
                    double length = Math.Min(TextItem.MotionSeconds, (text!.End - text.Start) / 2);
                    g.Append($"movie={MoviePath(path)},format=rgba,loop=loop=-1:size=1,setpts=(N/30+{N(from)})/TB,trim=start={N(from)}:end={N(to)}");
                    if (PoseExpr.Fades(text.In))
                        g.Append($",fade=t=in:st={N(text.Start)}:d={N(length)}:alpha=1");
                    if (PoseExpr.Fades(text.Out))
                        g.Append($",fade=t=out:st={N(text.End - length)}:d={N(length)}:alpha=1");
                    g.Append($"[{picture}];");
                    string coming = $"(1-clip((t-{N(text.Start)})/{N(length)},0,1))", going = $"clip((t-{N(text.End - length)})/{N(length)},0,1)";
                    string Along(TextMotion wanted, int side, int start)
                    {
                        double travel = TextItem.MotionTravel * side;
                        return start.ToString(CultureInfo.InvariantCulture) + (text.In == wanted ? $"+{N(travel)}*{coming}" : "") + (text.Out == wanted ? $"-{N(travel)}*{going}" : "");
                    }
                    Lay(item, picture, next, $"overlay=x='{Along(TextMotion.Side, width, px)}':y='{Along(TextMotion.Rise, height, py)}':eval=frame:eof_action=pass:enable='{on}'", enable, last: last);
                }
            }
        }

        if (pictureFirst && !zoomed)
            Picture();

        // The picture is whole (its boxes are blurred): its zoom, then its effects, each on for what is kept of its time.
        void Picture()
        {
            if (p.HasZoom)
                Zoom();
            zoomed = true;
            foreach (var effect in effects)
            {
                string? on = Enable(reach.Select(r => new ClipSpan(Math.Max(r.Start, effect.Start), Math.Min(r.End, effect.End))).Where(v => v.End - v.Start > 1e-9));
                if (on == null || Effects.Filter(effect, width, height, on) is not { } text)
                    continue; // all of it is cut out, or it does nothing
                string next = Next();
                g.Append($"[{current}]{text}[{next}];");
                current = next;
            }
        }

        // Its area is set on every picture by the export (avfilter_graph_send_command); the size stays the clip's.
        void Zoom()
        {
            string next = Next();
            g.Append($"[{current}]crop@zoom=w=iw:h=ih:x=0:y=0,scale={width}:{height}[{next}];");
            current = next;
            zoomed = true;
        }

        string Piece(int i)
        {
            var piece = pieces[i];
            var (before, after) = borrowed[i]; // the real pictures past its cuts that it crosses with
            string trim = $"trim=start={N(piece.Span.Start - before)}:end={N(piece.Span.End + after)}";
            if (piece.Span.Hold > 0 && piece.Span.Zoom != null) // its picture comes once per moment held (ZoomedStills): stretched like a slow part
                return $"{trim},setpts=(PTS-STARTPTS)/{N(piece.Factor)},fps={N(fps)},tpad=stop_mode=clone:stop_duration={N(piece.Span.Hold)},trim=duration={N(piece.Span.Hold)}";
            if (piece.Span.Hold > 0)
                return $"{trim},setpts=PTS-STARTPTS,trim=end_frame=1,fps={N(fps)},tpad=stop_mode=clone:stop_duration={N(piece.Span.Hold)},trim=duration={N(piece.Span.Hold)}";
            if (p.RampAt(i) is { } ramp) // its speed moving: each picture placed on the ramp's curve (it borrows nothing)
                return $"{trim},setpts='({ramp.SetPts("T-STARTT")})/TB'";
            return piece.Span.Reversed
                ? $"{trim},setpts=PTS-STARTPTS,reverse,setpts=(PTS-STARTPTS)/{N(piece.Factor)}"
                : $"{trim},setpts=(PTS-STARTPTS)/{N(piece.Factor)}";
        }

        if (pieces.Count == 1)
        {
            g.Append($"[{current}]{Piece(0)},fps={N(fps)}[vout]");
            return g.ToString();
        }
        var outs = Enumerable.Range(0, pieces.Count).Select(_ => Next()).ToList();
        g.Append($"[{current}]split={pieces.Count}{string.Concat(outs.Select(o => $"[{o}]"))};");
        var parts = new List<string>();
        for (int i = 0; i < pieces.Count; i++)
        {
            string part = Next();
            g.Append($"[{outs[i]}]{Piece(i)}[{part}];");
            parts.Add(part);
        }
        var meetings = p.Meetings();
        if (meetings.All(m => m.Seconds <= 0))
        {
            g.Append($"{string.Concat(parts.Select(o => $"[{o}]"))}concat=n={pieces.Count}:v=1:a=0,fps={N(fps)}[vout]");
            return g.ToString();
        }
        // The parts meet without the edit getting shorter: each goes on for half the meeting past its cut with the pictures
        // beyond it (standing still only for what the file lacks, or a still or backwards part), and they cross around it.
        string joined = Pad(0);
        string Pad(int i)
        {
            double before = (i > 0 ? meetings[i - 1].Seconds / 2 : 0) - borrowed[i].Before / pieces[i].Factor;
            double after = (i < meetings.Count ? meetings[i].Seconds / 2 : 0) - borrowed[i].After / pieces[i].Factor;
            string padded = Next();
            string pad = (before > 1e-6 ? $",tpad=start_mode=clone:start_duration={N(before)}" : "") + (after > 1e-6 ? $",tpad=stop_mode=clone:stop_duration={N(after)}" : "");
            g.Append($"[{parts[i]}]fps={N(fps)},settb=AVTB{pad}[{padded}];");
            return padded;
        }
        foreach (var meeting in meetings)
        {
            string added = Pad(meeting.Part + 1), crossed = Next();
            if (meeting.Seconds > 0)
                g.Append($"[{joined}][{added}]xfade=transition={XfadeName(meeting.Kind)}:duration={N(meeting.Seconds)}:offset={N(meeting.At - meeting.Seconds / 2)}[{crossed}];");
            else
                g.Append($"[{joined}][{added}]concat=n=2:v=1:a=0,fps={N(fps)},settb=AVTB[{crossed}];");
            joined = crossed;
        }
        g.Append($"[{joined}]fps={N(fps)}[vout]");
        return g.ToString();
    }

    /// <summary>
    /// The clip's picture made into the <paramref name="width"/>x<paramref name="height"/> frame, as one chain (labels from
    /// <paramref name="next"/>), written with the picture's own <c>iw</c>/<c>ih</c> so no source size is needed.
    /// </summary>
    static string Compose(FrameLayout f, int width, int height, EditProject p, Func<string> next)
    {
        // A window of the given shape out of the clip, slid by the position, scaled to w x h.
        string Window(double shape, int w, int h) =>
            $"crop=w='trunc(min(iw,ih*{N(shape)})/2)*2':h='trunc(min(ih,iw/{N(shape)})/2)*2':x='(iw-ow)*{N(Math.Clamp(f.Position, 0, 1))}':y='(ih-oh)/2',scale={w}:{h}:flags=bicubic,setsar=1";
        if (f.Kind == FrameKind.Blur)
            return Share.SharePlanner.BackgroundGraph(width, height) + ",setsar=1"; // the share panel's own look
        if (f.Kind == FrameKind.Fill || f.Camera == null)
            return Window(width / (double)height, width, height);
        var (camera, game) = CameraMath.Bands(width, height);
        string g = next(), c = next();
        // overlay, not vstack: before the camera's first picture the frame passes alone (vstack would wait for it).
        return $"{Window(game.W / (double)game.H, game.W, game.H)},pad={width}:{height}:0:{camera.H}:black[{g}];"
            + $"movie={MoviePath(f.Camera)}:seek_point={N(Math.Max(0, p.Kept.Min(k => k.Start) + f.CameraOffset - 2))},setpts=PTS-{N(f.CameraOffset)}/TB,"
            + $"scale={camera.W}:{camera.H}:force_original_aspect_ratio=increase:flags=bicubic,crop={camera.W}:{camera.H},setsar=1[{c}];"
            + $"[{g}][{c}]overlay=0:0:eof_action=pass";
    }

    static string XfadeName(TransitionKind kind) => kind switch
    {
        TransitionKind.FadeBlack => "fadeblack",
        TransitionKind.Wipe => "wipeleft",
        TransitionKind.Slide => "slideleft",
        _ => "fade",
    };

    /// <summary>How long the sound eases in or out where it is cut (in the edit): a hard edge in a waveform is heard as a click.</summary>
    const double Fade = 0.005;

    /// <param name="borrowed">Each part's <see cref="EditProject.Borrowed"/>: its sound goes on as far as its picture.</param>
    static string AudioGraph(EditProject p, IReadOnlyList<(ClipSpan Span, double Factor)> pieces, IReadOnlyList<(double Before, double After)> borrowed,
        int audioStreams, TrackLayout layout, out IReadOnlyList<int> streams, out IReadOnlyList<string> outputs)
    {
        outputs = ["aout"];
        if (audioStreams <= 0)
        {
            streams = [];
            outputs = [];
            return "";
        }
        var g = new StringBuilder();
        var s = p.Sound;
        int n = pieces.Count;
        var meetings = p.Meetings();
        // Each track split into one copy per piece (a single piece reads the track itself).
        IReadOnlyList<string> Copies(string track, string prefix)
        {
            if (n == 1)
                return [track];
            var copies = Enumerable.Range(0, n).Select(i => $"{prefix}{i}").ToList();
            g.Append($"[{track}]asplit={n}{string.Concat(copies.Select(c => $"[{c}]"))};");
            return copies;
        }
        bool Silent(int i) => pieces[i].Span.Hold > 0 || pieces[i].Span.Reversed;
        // The sound goes on as it was across cut i (a plain split): joined sample for sample, nothing to ease.
        bool Continuous(int i) => meetings[i].Seconds <= 0 && !Silent(i) && !Silent(i + 1) && Math.Abs(pieces[i].Span.End - pieces[i + 1].Span.Start) < 1e-9
            && Math.Abs(pieces[i].Factor - pieces[i + 1].Factor) < 1e-9 && pieces[i].Span.Levels == pieces[i + 1].Span.Levels;
        // The silence a crossing needs where the file has no sound to borrow (the picture stands still there), in edit seconds.
        double PadBefore(int i) => i > 0 ? meetings[i - 1].Seconds / 2 - borrowed[i].Before / pieces[i].Factor : 0;
        double PadAfter(int i) => i < meetings.Count ? meetings[i].Seconds / 2 - borrowed[i].After / pieces[i].Factor : 0;
        // A cleaned track (the noise out, then the loudness evened) goes through its filters once, whole and on the source's
        // clock, before it is cut into the parts: a plain split in it is not heard, and the preview's reader hears the track
        // the same way. What the noise filter gives late (SoundCleaning.Delay) is cut out that much later.
        bool cleaned = p.EvenLoudness || !s.Clean.IsPlain;
        string? Chain(int track) => SoundCleaning.Chain(s.Clean[track], p.EvenLoudness);
        double Late(int track) => SoundCleaning.Delay(Chain(track));
        string Source(int stream, int track)
        {
            if (Chain(track) is not { } chain)
                return $"a{stream}";
            g.Append($"[a{stream}]aresample=48000,{chain}[ac{stream}];");
            return $"ac{stream}";
        }
        string Trim(int i, double late = 0) =>
            $"atrim=start={N(pieces[i].Span.Start - borrowed[i].Before + late)}:end={N(pieces[i].Span.End + borrowed[i].After + late)},asetpts=PTS-STARTPTS";
        // Eased in and out where it is cut hard, on the source's clock (exact lengths, before the tempo): at a cut that is no
        // plain split, at the edit's ends inside the file, and beside the silence a crossing adds (a crossing itself fades).
        string Fades(int i)
        {
            if (Silent(i))
                return "";
            var (span, factor) = pieces[i];
            double length = span.Length + borrowed[i].Before + borrowed[i].After, d = Math.Min(Fade * factor, length / 2);
            bool fadeIn = i == 0 ? span.Start > 1e-6 : meetings[i - 1].Seconds > 0 ? PadBefore(i) > 1e-6 : !Continuous(i - 1);
            bool fadeOut = i == n - 1 ? span.End < p.Duration - 1e-6 : meetings[i].Seconds > 0 ? PadAfter(i) > 1e-6 : !Continuous(i);
            return (fadeIn ? $",afade=t=in:d={N(d)}" : "") + (fadeOut ? $",afade=t=out:st={N(length - d)}:d={N(d)}" : "");
        }
        int ramps = 0; // each use of a ramp's steps labelled apart
        string Tempo(int i)
        {
            var (span, factor) = pieces[i];
            string tempo = span.Hold > 0 ? $",volume=0,apad=whole_dur={N(span.Hold)},atrim=duration={N(span.Hold)}"
                : p.RampAt(i) is { } ramp ? Ramped(ramp, $"r{ramps++}")
                : (span.Reversed ? ",volume=0" : "") + (Math.Abs(factor - 1) < 1e-9 ? "" : "," + TempoChain(factor));
            return tempo + (PadBefore(i) > 1e-6 ? $",adelay={N(PadBefore(i) * 1000)}:all=1" : "") + (PadAfter(i) > 1e-6 ? $",apad=pad_dur={N(PadAfter(i))}" : "");
        }
        // A sound track's own pieces, on its source times, before the part is cut out of it.
        string Pieces(int track) => string.Concat(p.TrackCuts.Where(c => c.Track == track)
            .Select(c => TrackPiece(c with { Start = c.Start + Late(track), End = c.End + Late(track) })));
        // The pieces one after another: crossing where their parts meet with a transition (as the picture's xfade, so both
        // stay as long), else joined.
        void Join(IReadOnlyList<string> labels, string output)
        {
            if (meetings.All(m => m.Seconds <= 0))
            {
                g.Append($"{string.Concat(labels.Select(o => $"[{o}]"))}concat=n={labels.Count}:v=0:a=1[{output}];");
                return;
            }
            string joined = labels[0];
            for (int i = 0; i < meetings.Count; i++)
            {
                string next = i + 1 == meetings.Count ? output : $"{output}j{i}";
                g.Append(meetings[i].Seconds > 0
                    ? $"[{joined}][{labels[i + 1]}]acrossfade=d={N(meetings[i].Seconds)}:c1=tri:c2=tri[{next}];"
                    : $"[{joined}][{labels[i + 1]}]concat=n=2:v=0:a=1[{next}];");
                joined = next;
            }
        }
        var outs = Enumerable.Range(0, n).Select(i => n == 1 ? "aout" : $"ap{i}").ToList();

        var tracks = layout.PartitionTracks;
        if (tracks.Count > 0 && s.Tracks.IsPlain && p.TrackCuts.Count == 0 && pieces.All(piece => piece.Span.Levels.IsPlain) && !cleaned)
        {
            // Nothing changed in the sound: every track, the mix first, cut and retimed as it was recorded (no mixing).
            streams = [0, .. tracks];
            int k = tracks.Count;
            outputs = ["aout", .. Enumerable.Range(0, k).Select(Output)];
            var all = streams.Select((t, j) => (Copies($"a{t}", j == 0 ? "s" : Prefix(j - 1)), j == 0 ? "aout" : Output(j - 1), j == 0 ? "s" : Prefix(j - 1))).ToList();
            foreach (var (copies, output, prefix) in all)
            {
                var pieceOuts = Enumerable.Range(0, n).Select(i => n == 1 ? output : $"{prefix}q{i}").ToList();
                for (int i = 0; i < n; i++)
                    g.Append($"[{copies[i]}]{Trim(i)}{Fades(i)}{Tempo(i)}[{pieceOuts[i]}];");
                if (n > 1)
                    Join(pieceOuts, output);
            }
            return g.ToString().TrimEnd(';');
        }
        if (tracks.Count > 0)
        {
            // Kairos's clips: track 1 is the mix, the others add up to it (1.0.1: the game and the mic); each piece at
            // the clip's level of each track times its own. The edit keeps that layout: the mix, and each track on its
            // own, cut and set the same way.
            streams = tracks;
            int k = tracks.Count;
            outputs = ["aout", .. Enumerable.Range(0, k).Select(Output)];
            var copies = tracks.Select((t, j) => Copies(Source(t, j), Prefix(j))).ToList();
            var trackOuts = Enumerable.Range(0, k).Select(j => Enumerable.Range(0, n).Select(i => n == 1 ? Output(j) : $"{Prefix(j)}q{i}").ToList()).ToList();
            for (int i = 0; i < n; i++)
            {
                var span = pieces[i].Span;
                for (int j = 0; j < k; j++)
                    g.Append($"[{copies[j][i]}]{Pieces(j)}{Trim(i, Late(j))},volume={N(s.Tracks.Heard(j) * span.Levels[j])}{Fades(i)},asplit=2[{Prefix(j)}p{i}][{Prefix(j)}o{i}];");
                g.Append($"{string.Concat(Enumerable.Range(0, k).Select(j => $"[{Prefix(j)}p{i}]"))}amix=inputs={k}:normalize=0{Tempo(i)}[{outs[i]}];");
                for (int j = 0; j < k; j++)
                    g.Append($"[{Prefix(j)}o{i}]anull{Tempo(i)}[{trackOuts[j][i]}];");
            }
            if (n > 1)
            {
                Join(outs, "aout");
                for (int j = 0; j < k; j++)
                    Join(trackOuts[j], Output(j));
            }
            return g.ToString().TrimEnd(';');
        }

        // One track (or a mix and one more): the mix, at the one-track level.
        streams = [0];
        var mix = Copies(Source(0, 0), "s");
        for (int i = 0; i < n; i++)
            g.Append($"[{mix[i]}]{Trim(i, Late(0))},volume={N(s.All * pieces[i].Span.Levels[0])}{Fades(i)}{Tempo(i)}[{outs[i]}];");
        if (n > 1)
            Join(outs, "aout");
        return g.ToString().TrimEnd(';');
    }

    /// <summary>
    /// A piece of a track at its own level, eased in and out over <see cref="Fade"/>: a pair of fades that both give its level
    /// around its middle, each on for its half (so switching from one to the other is not heard). afade's gains go up to 1,
    /// so a louder piece raises the whole track and fades the rest of it back down.
    /// </summary>
    static string TrackPiece(TrackCut c)
    {
        string a = N(c.Start), b = N(c.End - Fade), d = N(Fade), mid = N((c.Start + c.End) / 2);
        return c.Level <= 1
            ? $"afade=t=out:st={a}:d={d}:silence={N(c.Level)}:unity=1:enable='lt(t,{mid})',afade=t=in:st={b}:d={d}:silence={N(c.Level)}:unity=1:enable='gte(t,{mid})',"
            : $"volume={N(c.Level)},afade=t=in:st={a}:d={d}:silence={N(1 / c.Level)}:unity=1:enable='lt(t,{mid})',afade=t=out:st={b}:d={d}:silence={N(1 / c.Level)}:unity=1:enable='gte(t,{mid})',";
    }

    /// <summary>A track's labels in the graph: its pieces', and its output's.</summary>
    static string Prefix(int track) => $"t{track}";

    static string Output(int track) => $"at{track}";

    /// <summary>
    /// A ramped part's sound (on its own clock from 0) in its steps of one speed each, joined again and exactly as long as
    /// its pictures; labels start with <paramref name="name"/>.
    /// </summary>
    static string Ramped(SpeedRamp ramp, string name)
    {
        var steps = ramp.Steps();
        var g = new StringBuilder($",asplit={steps.Count}{string.Concat(steps.Select((_, j) => $"[{name}i{j}]"))};");
        for (int j = 0; j < steps.Count; j++)
        {
            var (from, to, rate) = steps[j];
            double start = Math.Max(0, from - SpeedRamp.StepOverlap), skip = (from - start) / rate;
            g.Append($"[{name}i{j}]atrim=start={N(start)}:end={N(to + SpeedRamp.StepOverlap)},asetpts=PTS-STARTPTS,{TempoChain(rate)},");
            g.Append($"atrim=start={N(skip)}:end={N(skip + (to - from) / rate)},asetpts=PTS-STARTPTS[{name}o{j}];");
        }
        g.Append($"{string.Concat(steps.Select((_, j) => $"[{name}o{j}]"))}concat=n={steps.Count}:v=0:a=1");
        return g + $",apad=whole_dur={N(ramp.OutputLength)},atrim=duration={N(ramp.OutputLength)}";
    }

    /// <summary>atempo takes 0.5..100 per filter: slower than half speed is a chain of halves.</summary>
    internal static string TempoChain(double factor)
    {
        var parts = new List<string>();
        double left = factor;
        while (left < 0.5 - 1e-9)
        {
            parts.Add("atempo=0.5");
            left /= 0.5;
        }
        parts.Add($"atempo={N(left)}");
        return string.Join(",", parts);
    }

    /// <summary>
    /// The source time each part brings to the edit: its own and, past a cut, the pictures it borrows while crossing into the
    /// part beside it, up to halfway there (so each moment is one part's). Looks and drawn items go onto what it borrows too.
    /// </summary>
    static IReadOnlyList<ClipSpan> Reach(EditProject p, IReadOnlyList<(double Before, double After)> borrowed)
    {
        var reach = new ClipSpan[p.Kept.Count];
        for (int i = 0; i < reach.Length; i++)
        {
            var span = p.Kept[i];
            double from = span.Start - borrowed[i].Before, to = span.End + borrowed[i].After;
            if (i > 0)
                from = Math.Max(from, Math.Min(span.Start, (p.Kept[i - 1].End + span.Start) / 2));
            if (i + 1 < reach.Length)
                to = Math.Min(to, Math.Max(span.End, (span.End + p.Kept[i + 1].Start) / 2));
            reach[i] = new ClipSpan(from, to);
        }
        return reach;
    }

    static string? Enable(IEnumerable<ClipSpan> visible)
    {
        var parts = visible.Select(v => $"between(t,{N(v.Start)},{N(v.End)})").ToList();
        return parts.Count == 0 ? null : string.Join("+", parts);
    }

    /// <summary>A box in whole pixels, even sizes (what the encoders want), inside the picture.</summary>
    internal static (int X, int Y, int W, int H) Pixels(System.Windows.Rect box, int width, int height)
    {
        int x = Math.Clamp((int)Math.Round(box.X * width), 0, width - 2);
        int y = Math.Clamp((int)Math.Round(box.Y * height), 0, height - 2);
        int w = Math.Clamp((int)Math.Round(box.Width * width), 2, width - x) & ~1;
        int h = Math.Clamp((int)Math.Round(box.Height * height), 2, height - y) & ~1;
        return (x, y, Math.Max(w, 2), Math.Max(h, 2));
    }

    /// <summary>
    /// A file for the <c>movie</c> source: forward slashes, the drive colon escaped for the option parser, quoted for
    /// the graph parser (a user's sound file can hold an apostrophe: it is read twice, by the graph and by the option).
    /// </summary>
    internal static string MoviePath(string path) => "'" + path.Replace('\\', '/').Replace(":", "\\:").Replace("'", "\\'\\''") + "'";

    static string N(double value) => Math.Round(value, 6).ToString("0.######", CultureInfo.InvariantCulture);
}
