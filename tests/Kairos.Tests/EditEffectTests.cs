using System.Text.Json;
using System.Windows;
using FFmpeg.AutoGen;
using Kairos.Engine.Edit;
using Kairos.Engine.Share;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

/// <summary>
/// Effects on the clip's picture: the item, its tracks, its draft, and what each kind does, asked of the shipped FFmpeg
/// itself (the export's text and the preview's single pictures are one description).
/// </summary>
public static unsafe class EditEffectTests
{
    const int W = 320, H = 180, SquareLeft = 40, SquareTop = 60, SquareSide = 60;

    static EffectItem Effect(EffectKind kind, double start = 0.5, double end = 1, double strength = 1) => new(Guid.NewGuid(), start, end, kind, strength);

    static EditProject Clip(params EditItem[] items) => items.Aggregate(EditProject.For("clip.mp4", 30), (p, item) => p.With(item));

    static EditGraph Build(EditProject p, IReadOnlyDictionary<Guid, Overlay>? pngs = null) =>
        EditGraph.Build(p, 1920, 1080, 60, 3, pngs ?? new Dictionary<Guid, Overlay>());

    /// <summary>A grey picture with a bright square that goes two pixels to the right with each picture (greys only: no colour to lose on the way).</summary>
    static byte[] Card(int n, byte ground = 40, bool square = true)
    {
        var bgra = new byte[W * H * 4];
        for (int i = 0; i < bgra.Length; i += 4)
            (bgra[i], bgra[i + 1], bgra[i + 2], bgra[i + 3]) = (ground, ground, ground, 255);
        if (!square)
            return bgra;
        for (int y = SquareTop; y < SquareTop + SquareSide; y++)
            for (int x = SquareLeft + 2 * n; x < SquareLeft + 2 * n + SquareSide; x++)
                bgra[(y * W + x) * 4] = bgra[(y * W + x) * 4 + 1] = bgra[(y * W + x) * 4 + 2] = 220;
        return bgra;
    }

    /// <summary><paramref name="frames"/> pictures (60 a second, from time 0) run through <paramref name="text"/>, to the end (what is held back comes out).</summary>
    static List<byte[]> Run(string text, int frames, Func<int, byte[]> card)
    {
        TestFfmpeg.Load();
        var seen = new List<byte[]>();
        AVFilterGraph* graph = ffmpeg.avfilter_graph_alloc();
        AVFrame* picture = ffmpeg.av_frame_alloc();
        AVFrame* got = ffmpeg.av_frame_alloc();
        try
        {
            FilterChain.Build(graph, sound: false, $"video_size={W}x{H}:pix_fmt={(int)AVPixelFormat.AV_PIX_FMT_BGRA}:time_base=1/60:pixel_aspect=1/1:frame_rate=60/1",
                text + ",format=bgra", "Effect", out var source, out var sink);
            picture->width = W;
            picture->height = H;
            picture->format = (int)AVPixelFormat.AV_PIX_FMT_BGRA;
            ClipTranscoder.Check(ffmpeg.av_frame_get_buffer(picture, 0), "picture");
            for (int n = 0; n <= frames; n++)
            {
                if (n == frames)
                    ClipTranscoder.Check(ffmpeg.av_buffersrc_add_frame_flags(source, null, 0), "end");
                else
                {
                    ClipTranscoder.Check(ffmpeg.av_frame_make_writable(picture), "picture");
                    var pixels = card(n);
                    for (int y = 0; y < H; y++)
                        pixels.AsSpan(y * W * 4, W * 4).CopyTo(new Span<byte>(picture->data[0] + y * picture->linesize[0], W * 4));
                    picture->pts = n;
                    ClipTranscoder.Check(ffmpeg.av_buffersrc_add_frame_flags(source, picture, 8), "push");
                }
                while (ffmpeg.av_buffersink_get_frame(sink, got) >= 0)
                {
                    var made = new byte[W * H * 4];
                    for (int y = 0; y < H; y++)
                        new ReadOnlySpan<byte>(got->data[0] + y * got->linesize[0], W * 4).CopyTo(made.AsSpan(y * W * 4, W * 4));
                    seen.Add(made);
                    ffmpeg.av_frame_unref(got);
                }
            }
        }
        finally
        {
            ffmpeg.av_frame_free(&picture);
            ffmpeg.av_frame_free(&got);
            ffmpeg.avfilter_graph_free(&graph);
        }
        return seen;
    }

    /// <summary>The widest difference between two pictures in any colour.</summary>
    static int MaxDiff(byte[] a, byte[] b)
    {
        int most = 0;
        for (int i = 0; i < a.Length; i++)
            if (i % 4 != 3)
                most = Math.Max(most, Math.Abs(a[i] - b[i]));
        return most;
    }

    /// <summary>How many pixels differ by more than <paramref name="by"/> levels in some colour.</summary>
    static int Changed(byte[] a, byte[] b, int by)
    {
        int count = 0;
        for (int i = 0; i < a.Length; i += 4)
            if (Math.Abs(a[i] - b[i]) > by || Math.Abs(a[i + 1] - b[i + 1]) > by || Math.Abs(a[i + 2] - b[i + 2]) > by)
                count++;
        return count;
    }

    static double Mean(byte[] bgra)
    {
        long sum = 0;
        for (int i = 0; i < bgra.Length; i += 4)
            sum += bgra[i] + bgra[i + 1] + bgra[i + 2];
        return sum / (bgra.Length / 4 * 3.0);
    }

    /// <summary>How far to the right a colour's (0 blue, 1 green, 2 red) bright square starts from where the card has it, on the square's middle row.</summary>
    static int Shift(byte[] bgra, int colour)
    {
        int row = (SquareTop + SquareSide / 2) * W;
        for (int x = 0; x < W; x++)
            if (bgra[(row + x) * 4 + colour] > 130)
                return x - SquareLeft;
        return int.MinValue;
    }

    [Test]
    public static void Every_effect_kind_has_filter_text_the_shipped_ffmpeg_takes()
    {
        Assert.True(Effects.Filter(Effect(EffectKind.Shake), W, H) == null && Effects.Filter(Effect(EffectKind.ZoomPunch), W, H) == null,
            "a shake and a zoom punch move the zoomed area: no filter of their own");
        foreach (var kind in Enum.GetValues<EffectKind>().Where(k => !Effects.Moves(k)))
        {
            string? text = Effects.Filter(Effect(kind), W, H);
            Assert.True(text != null && text.Contains("between(t,0.5,1)", StringComparison.Ordinal), $"{kind}: on in its own time: {text}");
            var seen = Run(text!, 90, n => Card(n));
            Assert.Equal(90, seen.Count, $"{kind}: a picture out for each one in, none lost at the end");
            foreach (int n in Enumerable.Range(0, 27).Concat(Enumerable.Range(64, 26)))
                Assert.True(MaxDiff(seen[n], Card(n)) <= 4, $"{kind}: picture {n} is outside its time and is as it was (off by {MaxDiff(seen[n], Card(n))})");
            Assert.True(Enumerable.Range(31, 28).Any(n => Changed(seen[n], Card(n), 12) >= 30), $"{kind}: the picture changes in its time");
            Assert.Equal(null, Effects.Filter(Effect(kind, strength: 0), W, H), $"{kind}: no strength, nothing");
        }
    }

    [Test]
    public static void A_shake_moves_the_zoomed_area_and_the_rest_read_the_same_in_csharp_and_in_the_filter()
    {
        // A shake: the area the zoom shows (the export sets it on every picture, both previews draw it), a little inside the
        // picture and off its middle by ShakeAt.
        var shake = Effect(EffectKind.Shake, 2, 4);
        var p = Clip(shake);
        Assert.True(p.HasZoom, "a shake moves the picture");
        Assert.Equal(VideoZoom.Full, p.ZoomAt(1.9), "before it: the whole picture");
        var places = new List<double>();
        foreach (double t in new[] { 2.3, 2.61, 3, 3.37, 3.8 })
        {
            var (x, y) = Effects.ShakeAt(shake, t);
            var area = p.ZoomAt(t);
            Assert.True(area.X >= 0 && area.Y >= 0 && area.Right <= 1 && area.Bottom <= 1 && area.Width < 1, $"inside the picture at {t}: {area}");
            Assert.Near(x, area.X - (1 - area.Width) / 2, 1e-9, $"off its middle by the shake, across, at {t}");
            Assert.Near(y, area.Y - (1 - area.Height) / 2, 1e-9, $"and down, at {t}");
            Assert.True(Effects.ShakeAt(shake, t) == (x, y), "the same every time it is asked");
            places.Add(x);
        }
        Assert.True(places.Distinct().Count() == 5 && places.Any(x => Math.Abs(x) > 0.003), "it moves: " + string.Join(" ", places));
        Assert.True(Effects.ShakeAt(shake with { Speed = 2 }, 2.3) != Effects.ShakeAt(shake, 2.3), "faster is another shake");
        Assert.True(Math.Abs(Effects.ShakeAt(shake with { Strength = 2 }, 3).X) > Math.Abs(Effects.ShakeAt(shake, 3).X), "stronger goes further");

        // A flash: the level the filter adds follows FlashAt, and a single picture made for that moment is the same one.
        var flash = Effect(EffectKind.Flash, 0.5, 1.5, strength: 0.5);
        var flat = Card(0, ground: 60, square: false);
        var timed = Run(Effects.Filter(flash, W, H)!, 90, _ => flat);
        int[] moments = [30, 36, 45, 60, 80];
        double perLevel = (Mean(timed[30]) - 60) / Effects.FlashAt(flash, 0.5);
        Assert.True(perLevel is > 200 and < 330, $"a full flash is about the whole range: {perLevel}");
        foreach (int n in moments)
        {
            double level = Effects.FlashAt(flash, n / 60.0);
            Assert.Near(perLevel * level, Mean(timed[n]) - 60, 1.5, $"the picture at {n} is lit by FlashAt ({level})");
            var still = Run(Effects.Filter(flash, W, H, at: n / 60.0)!, 1, _ => flat)[0];
            Assert.True(MaxDiff(still, timed[n]) <= 1, $"one picture made for moment {n} is the export's");
        }
        Assert.True(Effects.FlashAt(flash, 0.5) > Effects.FlashAt(flash, 1) && Effects.FlashAt(flash, 1.5) < 0.001 && Effects.FlashAt(flash, 0.4) == 0, "bright at its start, gone by its end");

        // A glitch: red and blue jump apart by ShiftAt, step by step, the same in the export's text and in a single picture.
        var glitch = Effect(EffectKind.Glitch, 0.5, 1.5);
        timed = Run(Effects.Filter(glitch, W, H)!, 90, _ => Card(0));
        var shifts = new List<int>();
        for (int step = 0; step < 12; step++)
        {
            int n = 32 + 5 * step; // the middle of each twelfth of a second
            var (red, blue) = Effects.ShiftAt(glitch, n / 60.0);
            Assert.Equal((int)Math.Round(red * W), Shift(timed[n], 2), $"red at step {step}");
            Assert.Equal((int)Math.Round(blue * W), Shift(timed[n], 0), $"blue at step {step}");
            Assert.Equal(0, Shift(timed[n], 1), "green stays");
            var still = Run(Effects.Filter(glitch, W, H, at: n / 60.0)!, 1, _ => Card(0))[0];
            Assert.True(MaxDiff(still, timed[n]) <= 1, $"one picture made for step {step} is the export's");
            shifts.Add(Shift(timed[n], 2));
        }
        Assert.True(shifts.Contains(0) && shifts.Any(s => s > 0) && shifts.Any(s => s < 0), "calm steps and jumps both ways: " + string.Join(" ", shifts));
        Assert.True(Effects.ShiftAt(glitch, 0.4) == (0, 0) && Effects.ShiftAt(Effect(EffectKind.RgbSplit), 0.7).R > 0, "nothing outside its time; a split is steady");
    }

    [Test]
    public static void A_zoom_punch_adds_to_the_parts_zoom()
    {
        var punch = Effect(EffectKind.ZoomPunch, 14, 16);
        var alone = Clip(punch);
        Assert.True(alone.HasZoom && Build(alone).ZoomAt != null && Build(alone).Video.Contains("crop@zoom", StringComparison.Ordinal), "the export drives the area as for a part's zoom");
        Assert.Equal(VideoZoom.Full, alone.ZoomAt(13.9), "before it");
        var peak = alone.ZoomAt(14.4); // a fifth of the way in: as far in as it goes
        Assert.Near(1 / 1.35, peak.Width, 1e-9, "a third closer at full strength");
        Assert.Near(0.5, peak.X + peak.Width / 2, 1e-9, "about the middle");
        Assert.True(alone.ZoomAt(14.1).Width > peak.Width && alone.ZoomAt(15.2).Width > peak.Width && alone.ZoomAt(15.2).Width < 1, "in fast, out slowly");
        Assert.Near(1, alone.ZoomAt(16).Width, 1e-9, "back to the whole picture at its end");

        var zoomed = alone.WithParts([0], k => k with { Zoom = new Rect(0, 0, 0.5, 0.5) });
        Assert.Equal(new Rect(0, 0, 0.5, 0.5), zoomed.ZoomAt(10), "outside the punch: the part's own zoom");
        var both = zoomed.ZoomAt(14.4);
        Assert.Near(0.5 / 1.35, both.Width, 1e-9, "the punch goes into the area the part already shows");
        Assert.Near(0.25, both.X + both.Width / 2, 1e-9, "about that area's middle");
        Assert.Near(0.25, both.Y + both.Height / 2, 1e-9, "both ways");
        Assert.Near(0.5 / 1.7, zoomed.Without(punch.Id).With(punch with { Strength = 2 }).ZoomAt(14.4).Width, 1e-9, "stronger goes closer");
    }

    [Test]
    public static void Effects_follow_their_footage_through_a_cut_and_a_speed()
    {
        var flash = Effect(EffectKind.Flash, 10, 12);
        var p = Clip(flash);
        const string whole = "enable='between(t,10,12)'";
        Assert.True(Build(p).Video.Contains("eq=brightness", StringComparison.Ordinal) && Build(p).Video.Contains(whole, StringComparison.Ordinal), Build(p).Video);

        // The first five seconds cut away and the rest twice as fast: the effect is on the same footage, earlier in the edit.
        var faster = p.SplitAt(5).WithoutParts([0]).WithParts([0], k => k with { Speed = 2 });
        Assert.True(Build(faster).Video.Contains(whole, StringComparison.Ordinal), "the source's time, whatever the edit does: " + Build(faster).Video);
        Assert.Near(2.5, faster.ToOutput(10), 1e-9, "its bar starts two and a half seconds into the edit now");
        Assert.Equal(1, Effects.At(faster, 11).Count, "showing on its footage");

        // Its second half cut away: on for what is left; all of it cut away: not in the graph at all.
        var half = p.SplitAt(11).WithoutParts([1]);
        Assert.True(Build(half).Video.Contains("enable='between(t,10,11)'", StringComparison.Ordinal), Build(half).Video);
        var none = p.SplitAt(9).SplitAt(13).WithoutParts([1]);
        Assert.True(!Build(none).Video.Contains("eq=brightness", StringComparison.Ordinal), "its footage is gone: " + Build(none).Video);
    }

    [Test]
    public static void Effects_have_their_own_tracks_and_apply_bottom_track_first()
    {
        var title = new TextItem(Guid.NewGuid(), 0, 1, "GG", new Rect(0.4, 0.4, 0.2, 0.1), "#FFFFFF", 0.06, TextEffect.Box);
        var flash = Effect(EffectKind.Flash, 2, 4);
        Assert.Equal(TrackFamily.Effects, Tracks.FamilyOf(flash), "its own family");
        var p = Tracks.Packed(Clip(title)).With(flash);
        Assert.Equal("Effects,Text", string.Join(",", p.Tracks.Select(t => t.Family)), "a new effects track, on top as every new track");
        var glow = Effect(EffectKind.Glow, 5, 6);
        p = p.With(glow);
        Assert.Equal(1, p.Tracks.Count(t => t.Family == TrackFamily.Effects), "free at that time: the same track");
        var vignette = Effect(EffectKind.Vignette, 3, 5.5);
        p = p.With(vignette);
        Assert.Equal("Effects,Effects,Text", string.Join(",", p.Tracks.Select(t => t.Family)), "over the two at its time: a track above");
        Assert.Equal("Flash,Vignette", string.Join(",", Effects.At(p, 3.5).Select(e => e.Kind)), "the bottom track's effect first");

        // What is drawn and what changes the picture do not cover each other: a text under an effects track still shares
        // its track, an effect under a text still shares its own.
        var later = title with { Id = Guid.NewGuid(), Start = 2, End = 3 };
        p = p.With(later);
        Assert.Equal(1, p.Tracks.Count(t => t.Family == TrackFamily.Text), "the text's track is free then; the effects over it hide nothing");
        var over = title with { Id = Guid.NewGuid(), Start = 0, End = 30 };
        p = p.With(over);
        Assert.Equal(TrackFamily.Text, p.Tracks[0].Family, "a text over the other texts: a new track on top of all");
        p = p.With(Effect(EffectKind.RgbSplit, 10, 11));
        Assert.Equal(2, p.Tracks.Count(t => t.Family == TrackFamily.Effects), "a text over an effects track covers no effect: no new track");
        Assert.Equal(0, EditCanvas.Showing(p, 3.5).Count(i => i is EffectItem), "an effect is not a thing drawn over the picture");
    }

    [Test]
    public static void A_hidden_effects_track_changes_nothing()
    {
        var shake = Effect(EffectKind.Shake, 2, 4);
        var glow = Effect(EffectKind.Glow, 2, 4);
        var p = Tracks.Packed(Clip(shake, glow));
        Assert.Equal("Shake,Glow", string.Join(",", Effects.At(p, 3).Select(e => e.Kind)), "both showing");
        Assert.True(p.HasZoom && Build(p).Video.Contains("blend", StringComparison.Ordinal), "and in the saved clip");
        var hidden = p.Tracks.Aggregate(p, (edit, track) => Tracks.WithTrack(edit, track with { Hidden = true }));
        Assert.Equal(0, Effects.At(hidden, 3).Count, "eyes closed: none showing");
        Assert.True(!hidden.HasZoom && hidden.ZoomAt(3) == VideoZoom.Full, "the picture stays still");
        Assert.Equal(Build(EditProject.For("clip.mp4", 30)).Video, Build(hidden).Video, "the saved clip is the plain clip's");
        Assert.Equal(null, Effects.StillFilter(hidden, 3, W, H), "and the preview's picture is left alone");
    }

    [Test]
    public static void Effects_round_trip_in_a_draft()
    {
        var p = Tracks.Packed(Clip(Effect(EffectKind.Glitch, 2, 4, strength: 1.5) with { Speed = 2 }, Effect(EffectKind.OldFilm, 5, 9)));
        string text = JsonSerializer.Serialize(p, EditDraft.Options);
        Assert.True(text.Contains("\"$kind\":\"effect\"", StringComparison.Ordinal) || text.Contains("\"$kind\": \"effect\"", StringComparison.Ordinal), text);
        var back = JsonSerializer.Deserialize<EditProject>(text, EditDraft.Options)!;
        Assert.Equal(text, JsonSerializer.Serialize(back, EditDraft.Options), "the same edit");
        var effects = back.Items.OfType<EffectItem>().ToList();
        Assert.True(effects is [{ Kind: EffectKind.Glitch, Strength: 1.5, Speed: 2, Start: 2, End: 4 }, { Kind: EffectKind.OldFilm, Strength: 1, Speed: 1 }], "kind, strength, speed and time");
        Assert.True(effects.All(e => back.Tracks.Any(t => t.Id == e.Track && t.Family == TrackFamily.Effects)), "on their tracks");
    }

    [Test]
    public static void The_cpu_preview_shows_an_effect_in_its_time_only()
    {
        TestFfmpeg.Load();
        var vignette = Effect(EffectKind.Vignette, 2, 4);
        var flash = Effect(EffectKind.Flash, 10, 12);
        var p = Clip(vignette, flash);
        using var filters = new FrameFilter(W, H, null);
        byte[] Shown(double source)
        {
            var pixels = Card(0);
            EditorPlayback.Filter(p, filters, pixels, W, H, source);
            return pixels;
        }
        Assert.True(Shown(1).SequenceEqual(Card(0)), "outside every effect the picture is as it was, to the bit");
        Assert.True(Changed(Shown(3), Card(0), 12) >= 30, "in the vignette's time its corners darken");
        Assert.True(Mean(Shown(10.1)) > Mean(Shown(11.5)) + 20 && Mean(Shown(11.5)) > Mean(Card(0)), "a flash fades as the playhead goes through it");
        Assert.True(Shown(1).SequenceEqual(Card(0)), "and back outside: as it was again");
        Assert.Equal(Effects.Filter(vignette, W, H, at: 3), Effects.StillFilter(p, 3, W, H), "the same text the export's is made from, for one moment");

        // With a blurred box: the effect comes after it, as in the saved clip (a glow spreads the blurred box too).
        var boxed = Clip(new BlurItem(Guid.NewGuid(), 0, 30, new Rect(0.1, 0.3, 0.3, 0.4)), Effect(EffectKind.Glow, 2, 4));
        var plain = Card(0);
        EditorPlayback.Filter(boxed.Without(boxed.Items[1].Id), filters, plain, W, H, 3);
        var glowing = Card(0);
        EditorPlayback.Filter(boxed, filters, glowing, W, H, 3);
        Assert.True(Mean(glowing) > Mean(plain) + 5, "lit over the blurred picture");
    }
}
