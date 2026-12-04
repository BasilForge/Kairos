using Kairos.Engine.Edit;

namespace Kairos.Tests;

/// <summary>The FFmpeg filter text an edit becomes: colour looks, cuts, speed, blur, items and sound.</summary>
public static partial class EditGraphTests
{
    [Test]
    public static void Each_look_is_a_filter_and_none_is_nothing()
    {
        Assert.Equal(null, ColourLooks.Filter(ColourLook.None, 1), "none");
        Assert.Equal(null, ColourLooks.Filter(ColourLook.Vivid, 0), "no strength");
        Assert.Equal("eq=saturation=1.35:contrast=1.08", ColourLooks.Filter(ColourLook.Vivid, 1), "vivid");
        Assert.Equal("eq=saturation=1.175:contrast=1.04", ColourLooks.Filter(ColourLook.Vivid, 0.5), "half vivid");
        Assert.Equal("eq=contrast=1.12:saturation=0.85,colorbalance=rs=-0.05:bs=0.07:rh=0.06:bh=-0.04",
            ColourLooks.Filter(ColourLook.Cinematic, 1), "cinematic");
        Assert.Equal("colorbalance=rs=0.08:gs=0.02:bs=-0.08:rm=0.05:bm=-0.05", ColourLooks.Filter(ColourLook.Warm, 1), "warm");
        Assert.Equal("colorbalance=rs=-0.07:bs=0.08:bm=0.05", ColourLooks.Filter(ColourLook.Cool, 1), "cool");
        Assert.Equal("unsharp=5:5:0.9:5:5:0", ColourLooks.Filter(ColourLook.Sharp, 1), "sharp");
        Assert.Equal("hue=s=0", ColourLooks.Filter(ColourLook.Mono, 1), "mono");
    }

    [Test]
    public static void Mono_at_half_strength_keeps_half_the_colour()
    {
        Assert.Equal("hue=s=0.5", ColourLooks.Filter(ColourLook.Mono, 0.5), "half");
        Assert.Equal("unsharp=5:5:0.45:5:5:0", ColourLooks.Filter(ColourLook.Sharp, 0.5), "half sharp");
    }

    static readonly IReadOnlyDictionary<Guid, Overlay> NoPngs = new Dictionary<Guid, Overlay>();

    static EditGraph Build(EditProject p, int audioStreams = 3, IReadOnlyDictionary<Guid, Overlay>? pngs = null) =>
        EditGraph.Build(p, 1920, 1080, 60, audioStreams, pngs ?? NoPngs);

    [Test]
    public static void An_unedited_clip_passes_through()
    {
        var g = Build(EditProject.For("c.mp4", 30));
        Assert.True(g.Video.StartsWith("[vin]", StringComparison.Ordinal) && g.Video.EndsWith("[vout]", StringComparison.Ordinal), g.Video);
        Assert.True(g.Video.Contains("trim=start=0:end=30", StringComparison.Ordinal), g.Video);
        Assert.True(!g.Video.Contains("concat", StringComparison.Ordinal), "one piece: no concat");
        Assert.True(g.Audio.Contains("[aout]", StringComparison.Ordinal), g.Audio);
        Assert.Equal("aout,at0,at1", string.Join(",", g.AudioOutputs), "the mix, the game and the mic, like the clip");
        Assert.True(!g.Audio.Contains("amix", StringComparison.Ordinal) && g.Audio.Contains("[a0]", StringComparison.Ordinal),
            "nothing changed in the sound: track 1 is copied as recorded, not mixed again: " + g.Audio);
        Assert.Equal("0,1,2", string.Join(",", g.AudioStreams), "every track read");
    }

    [Test]
    public static void An_unchanged_sound_copies_every_track_cut_and_retimed()
    {
        var layout = Kairos.Engine.Audio.TrackLayout.Of(["Mix", "Game", "Discord", "Microphone", "Other sounds"], 5);
        var p = EditProject.For("c.mp4", 30).SplitAt(10).WithParts([0], k => k with { Speed = 2 });
        var g = EditGraph.Build(p, 1920, 1080, 60, 5, NoPngs, layout);
        Assert.True(!g.Audio.Contains("amix", StringComparison.Ordinal) && !g.Audio.Contains("volume=", StringComparison.Ordinal), "no mixing, no levels: " + g.Audio);
        Assert.True(g.Audio.Contains("[a0]asplit=2", StringComparison.Ordinal) && g.Audio.Contains("atempo=2", StringComparison.Ordinal), "cut and retimed: " + g.Audio);
        Assert.Equal(5, g.AudioOutputs.Count, "the mix and the four tracks");
        Assert.True(g.Audio.Contains("concat=n=2:v=0:a=1[aout]", StringComparison.Ordinal) && g.Audio.Contains("concat=n=2:v=0:a=1[at3]", StringComparison.Ordinal), g.Audio);
    }

    [Test]
    public static void A_cut_concats_two_pieces()
    {
        var g = Build(EditProject.For("c.mp4", 30).SplitAt(5).SplitAt(20).DeleteSegmentAt(10));
        Assert.True(g.Video.Contains("concat=n=2:v=1:a=0", StringComparison.Ordinal), g.Video);
        Assert.True(g.Video.Contains("trim=start=20:end=30", StringComparison.Ordinal), g.Video);
        Assert.True(g.Audio.Contains("atrim=start=20:end=30", StringComparison.Ordinal), g.Audio);
        Assert.True(g.Audio.Contains("concat=n=2:v=0:a=1", StringComparison.Ordinal), g.Audio);
    }

    [Test]
    public static void Speed_two_uses_setpts_and_atempo()
    {
        var g = Build(EditProject.For("c.mp4", 30).SetSpeed(0, 10, 2));
        Assert.True(g.Video.Contains("setpts=(PTS-STARTPTS)/2", StringComparison.Ordinal), g.Video);
        Assert.True(g.Audio.Contains("atempo=2", StringComparison.Ordinal), g.Audio);
        Assert.True(g.Video.Contains("fps=60", StringComparison.Ordinal), "the clip's frame rate throughout");
    }

    [Test]
    public static void Quarter_speed_chains_atempo()
    {
        var g = Build(EditProject.For("c.mp4", 30).SetSpeed(0, 10, 0.25));
        Assert.True(g.Audio.Contains("atempo=0.5,atempo=0.5", StringComparison.Ordinal), g.Audio);
    }

    [Test]
    public static void A_blur_is_cropped_blurred_and_laid_over_in_its_time()
    {
        var blur = new BlurItem(Guid.NewGuid(), 3, 5, new System.Windows.Rect(0.5, 0.5, 0.25, 0.25));
        var g = Build(EditProject.For("c.mp4", 30).With(blur));
        Assert.True(g.Video.Contains("crop=480:270:960:540", StringComparison.Ordinal), g.Video);
        Assert.True(g.Video.Contains("boxblur", StringComparison.Ordinal), g.Video);
        Assert.True(g.Video.Contains("enable='between(t,3,5)'", StringComparison.Ordinal), g.Video);
    }

    [Test]
    public static void Game_and_mic_mix_with_their_levels()
    {
        var g = Build(EditProject.For("c.mp4", 30) with { Sound = Sounds.Clip(game: 0.5, micMuted: true) });
        Assert.Equal("1,2", string.Join(",", g.AudioStreams), "game and mic tracks");
        Assert.True(g.Audio.Contains("volume=0.5,asplit=2[", StringComparison.Ordinal), g.Audio);
        Assert.True(g.Audio.Contains("volume=0,asplit=2[", StringComparison.Ordinal), g.Audio);
        Assert.True(g.Audio.Contains("[t0o0]anull[at0]", StringComparison.Ordinal) && g.Audio.Contains("[t1o0]anull[at1]", StringComparison.Ordinal),
            "game and mic kept apart at their levels: " + g.Audio);
        Assert.True(g.Audio.Contains("amix=inputs=2", StringComparison.Ordinal), g.Audio);
    }

    [Test]
    public static void A_clip_with_its_own_tracks_sets_each_one()
    {
        var layout = Kairos.Engine.Audio.TrackLayout.Of(["Mix", "Game", "Discord", "Microphone", "Other sounds"], 5);
        var p = EditProject.For("c.mp4", 30).SplitAt(10).WithParts([1], k => k with { Levels = k.Levels.With(0, 1.5) })
            with { Sound = new SoundLevels { Tracks = default(TrackLevels).WithMuted(1, true).With(2, 0.5) } };
        var g = EditGraph.Build(p, 1920, 1080, 60, 5, NoPngs, layout);
        Assert.Equal("1,2,3,4", string.Join(",", g.AudioStreams), "the four tracks that make the mix");
        Assert.Equal("Mix,Game,Discord,Microphone,Other sounds", string.Join(",", g.AudioNames), "named like the clip");
        Assert.Equal(5, g.AudioOutputs.Count, "the mix and each track");
        Assert.True(g.Audio.Contains("amix=inputs=4:normalize=0", StringComparison.Ordinal), g.Audio);
        Assert.True(g.Audio.Contains("atrim=start=0:end=10,asetpts=PTS-STARTPTS,volume=0,", StringComparison.Ordinal), "Discord muted: " + g.Audio);
        Assert.True(g.Audio.Contains("atrim=start=10:end=30,asetpts=PTS-STARTPTS,volume=1.5,", StringComparison.Ordinal), "the part's louder game: " + g.Audio);
        Assert.True(g.Audio.Contains("atrim=start=0:end=10,asetpts=PTS-STARTPTS,volume=0.5,", StringComparison.Ordinal), "the mic at half: " + g.Audio);
        Assert.Equal("Mix,System,Microphone", string.Join(",", Build(EditProject.For("c.mp4", 30)).AudioNames), "a 1.0.1 clip's tracks get their names");
        Assert.Equal("Mix", string.Join(",", Build(EditProject.For("c.mp4", 30), audioStreams: 1).AudioNames), "one track: the mix");
    }

    [Test]
    public static void One_stream_uses_the_all_level()
    {
        var g = Build(EditProject.For("c.mp4", 30) with { Sound = new SoundLevels(All: 0.7) }, audioStreams: 1);
        Assert.Equal("0", string.Join(",", g.AudioStreams), "the mix");
        Assert.True(g.Audio.Contains("volume=0.7[", StringComparison.Ordinal), g.Audio);
        Assert.True(!g.Audio.Contains("amix", StringComparison.Ordinal), g.Audio);
        var silent = Build(EditProject.For("c.mp4", 30), audioStreams: 0);
        Assert.True(silent.Audio == "" && silent.AudioStreams.Count == 0, "no sound: no audio graph");
    }

    [Test]
    public static void A_louder_part_has_its_own_volume()
    {
        var p = EditProject.For("c.mp4", 30).SplitAt(10).WithParts([1], k => k with { Levels = Sounds.Part(game: 1.5, mic: 0.5) })
            with { Sound = Sounds.Clip(game: 0.8) };
        var g = Build(p);
        Assert.True(g.Audio.Contains("atrim=start=0:end=10,asetpts=PTS-STARTPTS,volume=0.8,afade=t=out:st=9.995:d=0.005,asplit=2[", StringComparison.Ordinal), "first part's game: " + g.Audio);
        Assert.True(g.Audio.Contains("atrim=start=10:end=30,asetpts=PTS-STARTPTS,volume=1.2,afade=t=in:d=0.005,asplit=2[", StringComparison.Ordinal), "second part's game 0.8 x 1.5: " + g.Audio);
        Assert.True(g.Audio.Contains("atrim=start=10:end=30,asetpts=PTS-STARTPTS,volume=0.5,afade=t=in:d=0.005,asplit=2[", StringComparison.Ordinal), "second part's mic: " + g.Audio);
        Assert.True(g.Audio.Contains("concat=n=2:v=0:a=1[aout]", StringComparison.Ordinal), g.Audio);
        Assert.True(g.Audio.Contains("[t0q0][t0q1]concat=n=2:v=0:a=1[at0]", StringComparison.Ordinal)
                    && g.Audio.Contains("[t1q0][t1q1]concat=n=2:v=0:a=1[at1]", StringComparison.Ordinal), "game and mic joined apart: " + g.Audio);
        var one = Build(EditProject.For("c.mp4", 30).SplitAt(10).WithParts([0], k => k with { Levels = Sounds.Part(game: 2), Speed = 2 }), audioStreams: 1);
        Assert.True(one.Audio.Contains("atrim=start=0:end=10,asetpts=PTS-STARTPTS,volume=2,afade=t=out:st=9.99:d=0.01,atempo=2[", StringComparison.Ordinal), "a one-track clip: " + one.Audio);
    }

    [Test]
    public static void A_part_look_is_on_only_while_that_part_plays()
    {
        var p = EditProject.For("c.mp4", 30).SplitAt(10).WithParts([1], k => k with { Look = ColourLook.Mono });
        var g = Build(p);
        Assert.True(g.Video.Contains("hue=s=0:enable='between(t,10,30)'", StringComparison.Ordinal), g.Video);
        Assert.True(!g.Video.Contains("between(t,0,10)", StringComparison.Ordinal), "the first part has none: " + g.Video);
        var both = Build(p with { Look = ColourLook.Warm });
        Assert.True(both.Video.Contains("colorbalance=rs=0.08:gs=0.02:bs=-0.08:rm=0.05:bm=-0.05:enable='between(t,0,10)'", StringComparison.Ordinal),
            "the clip's look on the other part: " + both.Video);
        Assert.True(both.Video.IndexOf("hue=s=0", StringComparison.Ordinal) < both.Video.IndexOf("overlay", StringComparison.Ordinal)
                    || !both.Video.Contains("overlay", StringComparison.Ordinal), "looks come before texts, so texts keep their colour");
    }

    [Test]
    public static void Overlay_paths_are_escaped()
    {
        var item = new TextItem(Guid.NewGuid(), 1, 2, "GG", new System.Windows.Rect(0.1, 0.1, 0.2, 0.1), "#FFFFFF", 0.06, TextEffect.Box);
        var g = Build(EditProject.For("c.mp4", 30).With(item), pngs: new Dictionary<Guid, Overlay> { [item.Id] = new(@"C:\T\a.png", 128, 72) });
        Assert.True(g.Video.Contains(@"movie='C\:/T/a.png'", StringComparison.Ordinal), g.Video);
        Assert.True(g.Video.Contains("overlay=128:72:enable='between(t,1,2)'", StringComparison.Ordinal), "laid where the item is: " + g.Video);
    }

    [Test]
    public static void A_zoom_crops_after_the_looks_and_blurs_and_before_the_drawings()
    {
        var plain = EditProject.For("clip.mp4", 30).SplitAt(10);
        Assert.True(!Build(plain).Video.Contains("zoom"), "no zoom: no crop");
        Assert.Equal(null, Build(plain).ZoomAt, "nothing to drive");
        var blur = new BlurItem(Guid.NewGuid(), 0, 30, new System.Windows.Rect(0.1, 0.1, 0.2, 0.2));
        var text = new TextItem(Guid.NewGuid(), 0, 30, "hi", new System.Windows.Rect(0.4, 0.4, 0.2, 0.1), "#FFFFFF", 0.05, TextEffect.Plain);
        var zoomed = plain.With(text).With(blur).WithParts([1], k => k with { Zoom = new System.Windows.Rect(0, 0, 0.5, 0.5) });
        var g = Build(zoomed, pngs: new Dictionary<Guid, Overlay> { [text.Id] = new Overlay(@"C:		ext.png", 10, 10) });
        int crop = g.Video.IndexOf("crop@zoom=w=iw:h=ih:x=0:y=0,scale=1920:1080", StringComparison.Ordinal);
        Assert.True(crop > 0, g.Video);
        Assert.True(g.Video.IndexOf("boxblur", StringComparison.Ordinal) < crop, "the blur is zoomed with the picture");
        Assert.True(g.Video.IndexOf("movie=", StringComparison.Ordinal) > crop, "texts and drawings stay put");
        Assert.True(g.ZoomAt != null, "the export drives it");
    }

    [Test]
    public static void An_effect_sits_after_the_look_and_under_the_items()
    {
        var blur = new BlurItem(Guid.NewGuid(), 0, 30, new System.Windows.Rect(0.1, 0.1, 0.2, 0.2));
        var text = new TextItem(Guid.NewGuid(), 0, 30, "hi", new System.Windows.Rect(0.4, 0.4, 0.2, 0.1), "#FFFFFF", 0.05, TextEffect.Plain);
        var effect = new EffectItem(Guid.NewGuid(), 5, 8, EffectKind.Vignette);
        var pngs = new Dictionary<Guid, Overlay> { [text.Id] = new Overlay("text.png", 10, 10) };
        // The blur box is added last: without the effect it would be made after the text.
        var p = EditProject.For("clip.mp4", 30).WithLook(ColourLook.Vivid).With(text).With(effect).With(blur);
        var g = Build(p, pngs: pngs);
        int At(string what) => g.Video.IndexOf(what, StringComparison.Ordinal);
        Assert.True(At("eq=saturation") >= 0 && At("eq=saturation") < At("boxblur"), "the look first: " + g.Video);
        Assert.True(At("boxblur") < At("vignette="), "the effect changes the picture with its blurred boxes");
        Assert.True(At("vignette=") < At("movie="), "texts and drawings stay steady over it");
        Assert.True(g.Video.Contains("vignette=angle=0.75:enable='between(t,5,8)'", StringComparison.Ordinal), "on in its own time: " + g.Video);
        Assert.True(!g.Video.Contains("zoom", StringComparison.Ordinal) && g.ZoomAt == null, "a vignette moves nothing");

        g = Build(p.WithParts([0], k => k with { Zoom = new System.Windows.Rect(0, 0, 0.5, 0.5) }), pngs: pngs);
        Assert.True(At("boxblur") < At("crop@zoom") && At("crop@zoom") < At("vignette=") && At("vignette=") < At("movie="), "after the zoom, so its corners are the picture's: " + g.Video);

        g = Build(EditProject.For("clip.mp4", 30).With(text).With(new EffectItem(Guid.NewGuid(), 5, 8, EffectKind.Shake)), pngs: pngs);
        Assert.True(At("crop@zoom") >= 0 && At("crop@zoom") < At("movie=") && g.ZoomAt != null, "a shake is the zoomed area moving, under the text: " + g.Video);
        Assert.Equal(Build(EditProject.For("clip.mp4", 30).With(text).WithParts([0], k => k with { Zoom = new System.Windows.Rect(0, 0, 0.5, 0.5) }), pngs: pngs).Video, g.Video,
            "with no filter of its own");
    }

    [Test]
    public static void A_zoom_in_pixels_is_even_and_inside_the_picture()
    {
        Assert.Equal((960, 540, 0, 0), VideoZoom.Crop(new System.Windows.Rect(0, 0, 0.5, 0.5), 1920, 1080), "the top-left quarter");
        var (w, h, x, y) = VideoZoom.Crop(new System.Windows.Rect(0.333, 0.777, 0.3, 0.3), 1920, 1080);
        Assert.True(w % 2 == 0 && h % 2 == 0 && x % 2 == 0 && y % 2 == 0, "even (4:2:0)");
        Assert.True(x + w <= 1920 && y + h <= 1080, "inside");
        Assert.Equal((1920, 1080, 0, 0), VideoZoom.Crop(VideoZoom.Full, 1920, 1080), "the whole picture");
    }

    static string N(double v) => Math.Round(v, 6).ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);

    [Test]
    public static void An_item_added_in_a_still_starts_with_the_still()
    {
        var frozen = EditProject.For("c.mp4", 30).FreezeAt(10, 2, 2 / 60.0);
        var still = frozen.Kept.Single(k => k.Hold > 0);
        var (start, end) = Kairos.Ui.Edit.EditGeometry.NewItemTime(frozen, frozen.ToOutput(still.Start) + 1);
        Assert.Equal(still.Start, start, "the saved video holds the still's first picture only: from there");
        Assert.True(end > still.End, "its seconds go on after the still");
        var (after, _) = Kairos.Ui.Edit.EditGeometry.NewItemTime(frozen, frozen.ToOutput(still.Start) + 3);
        Assert.Near(still.End + 1, after, 1e-6, "after the still: the playhead's moment, as before");
    }

    [Test]
    public static void A_frozen_zoom_has_its_picture_once_for_each_moment_it_holds()
    {
        var frozen = EditProject.For("c.mp4", 30).FreezeAt(10, 2, 2 / 60.0);
        int still = frozen.Kept.ToList().FindIndex(k => k.Hold > 0);
        var plain = Build(frozen);
        Assert.True(plain.ZoomedStills.Count == 0 && plain.Video.Contains("trim=end_frame=1", StringComparison.Ordinal), "no zoom: one picture cloned, as before");
        var p = frozen.WithParts([still], k => k with { Zoom = new System.Windows.Rect(0, 0, 0.5, 0.5) });
        var s = p.Kept[still];
        var g = Build(p);
        Assert.Equal((s.Start, s.End, 2.0), g.ZoomedStills.Single(), "the export hands it its picture for every moment");
        Assert.True(g.Video.Contains($"trim=start={N(s.Start)}:end={N(s.End)},setpts=(PTS-STARTPTS)/{N(s.Length / 2)},fps=60,tpad=stop_mode=clone:stop_duration=2,trim=duration=2",
            StringComparison.Ordinal), "stretched over its seconds like a slow part: " + g.Video);
        Assert.True(!g.Video.Contains("end_frame=1", StringComparison.Ordinal), "not one picture cloned: " + g.Video);
        Assert.Near(0.5, g.ZoomAt!(s.Start + s.Length / 2).Width, 1e-6, "half way through the still it is zoomed in");
        Assert.True(g.Video.IndexOf("crop@zoom", StringComparison.Ordinal) >= 0, "zoomed with the rest, before any drawing");
    }

    [Test]
    public static void A_transition_trims_real_pictures_and_clones_only_at_the_files_edge()
    {
        var g = Build(EditProject.For("c.mp4", 30).SplitAt(3).WithTransition(0, TransitionKind.Fade));
        Assert.True(g.Video.Contains("trim=start=0:end=3.3,", StringComparison.Ordinal), "the first part goes on past its cut: " + g.Video);
        Assert.True(g.Video.Contains("trim=start=2.7:end=30,", StringComparison.Ordinal), "the second starts before its cut: " + g.Video);
        Assert.True(!g.Video.Contains("tpad", StringComparison.Ordinal), "nothing stands still: " + g.Video);
        Assert.True(g.Video.Contains("xfade=transition=fade:duration=0.6:offset=2.7", StringComparison.Ordinal), "they cross where they did: " + g.Video);
        Assert.True(g.From == 0 && g.To == 30, $"read as before ({g.From}..{g.To})");
        // Four times as fast up to 0.2 s before the file's end: it has only 0.2 s past its cut (1.2 s wanted), the rest stands still.
        var edge = EditProject.For("c.mp4", 30).SplitAt(29.8).WithParts([0], k => k with { Speed = 4 }).WithParts([1], k => k with { Speed = 0.25 })
            .WithTransition(0, TransitionKind.Fade);
        var e = Build(edge);
        Assert.True(e.Video.Contains("trim=start=0:end=30,setpts=(PTS-STARTPTS)/4", StringComparison.Ordinal), "up to the file's end: " + e.Video);
        Assert.True(e.Video.Contains("tpad=stop_mode=clone:stop_duration=0.25", StringComparison.Ordinal), "0.3 s less what it had (0.05 s at 4x): " + e.Video);
        Assert.True(e.Video.Contains("trim=start=29.725:end=30,", StringComparison.Ordinal) && !e.Video.Contains("start_mode", StringComparison.Ordinal),
            "the slow part borrows 0.075 s and needs no still: " + e.Video);
    }

    [Test]
    public static void What_a_part_borrows_keeps_its_look_its_drawings_and_its_zoom()
    {
        // 0..3 and 5..30 (3..5 cut out), crossing at the cut; the first part in mono, both zoomed the same, a text over the whole clip.
        var cut = EditProject.For("c.mp4", 30).SplitAt(3).SplitAt(5);
        var zoom = new System.Windows.Rect(0, 0, 0.5, 0.5);
        var p = cut.WithoutParts([1]).WithTransition(0, TransitionKind.Fade).WithParts([0, 1], k => k with { Zoom = zoom })
            .WithParts([0], k => k with { Look = ColourLook.Mono });
        var text = new TextItem(Guid.NewGuid(), 0, 30, "GG", new System.Windows.Rect(0.1, 0.1, 0.2, 0.1), "#FFFFFF", 0.06, TextEffect.Box);
        var g = Build(p.With(text), pngs: new Dictionary<Guid, Overlay> { [text.Id] = new(@"C:\T\a.png", 10, 10) });
        Assert.True(g.Video.Contains("hue=s=0:enable='between(t,0,3.3)'", StringComparison.Ordinal), "its look goes on with it past the cut: " + g.Video);
        Assert.True(g.Video.Contains("overlay=10:10:enable='between(t,0,3.3)+between(t,4.7,30)'", StringComparison.Ordinal),
            "the text stays on the pictures each part borrows: " + g.Video);
        Assert.Equal(zoom, g.ZoomAt!(3.2), "cut-out footage is zoomed as the nearest edge, not the whole picture");
        Assert.Equal(zoom, g.ZoomAt!(4.9), "on either side");
    }

    [Test]
    public static void An_added_sound_has_no_tempo_and_starts_at_its_edit_time()
    {
        // 0..10 at twice the speed (5 s of the edit), then 10..30: a sound at 4..6 of the edit, from a second into its file.
        var sound = new SoundItem(Guid.NewGuid(), 4, 6, @"C:\S\m.wav", 1);
        var p = EditProject.For("c.mp4", 30).SplitAt(10).WithParts([0], k => k with { Speed = 2 }).With(sound);
        var g = Build(p, audioStreams: 1);
        string chain = @"amovie='C\:/S/m.wav':streams=da,atrim=start=1:end=3,asetpts=PTS-STARTPTS,aresample=48000,aformat=channel_layouts=stereo,volume=1,afade=t=in:d=0.005,afade=t=out:st=1.995:d=0.005,adelay=4000:all=1[sn0]";
        Assert.True(g.Audio.Contains(chain, StringComparison.Ordinal), "one stretch at its own pace, placed at its edit time: " + g.Audio);
        Assert.True(!g.Audio.Contains("[sn1]", StringComparison.Ordinal) && g.Audio.Contains("atempo=2", StringComparison.Ordinal),
            "the clip's own sound keeps its part's speed, the added one does not: " + g.Audio);
        var frozen = Build(EditProject.For("c.mp4", 30).FreezeAt(5, 2, 0.1).With(sound), audioStreams: 1);
        Assert.True(frozen.Audio.Contains("adelay=4000:all=1[sn0]", StringComparison.Ordinal) && !frozen.Audio.Contains("[sn1]", StringComparison.Ordinal),
            "a still under it does not cut it: " + frozen.Audio);
        var silent = Build(EditProject.For("c.mp4", 30).With(sound), audioStreams: 0);
        Assert.True(silent.Audio.StartsWith("anullsrc=r=48000:cl=stereo,atrim=duration=30[amain];", StringComparison.Ordinal)
                    && silent.Audio.EndsWith("amix=inputs=2:normalize=0:duration=first[aout]", StringComparison.Ordinal), "a clip without sound carries it on silence: " + silent.Audio);
        Assert.True(silent.AudioStreams.Count == 0 && string.Join(",", silent.AudioOutputs) == "aout" && string.Join(",", silent.AudioNames) == "Mix", "one track, read from no stream");
        var past = Build(EditProject.For("c.mp4", 30).With(sound with { Start = 31, End = 33 }), audioStreams: 1);
        Assert.True(!past.Audio.Contains("amovie", StringComparison.Ordinal), "past the edit's end it is not read");
    }

    [Test]
    public static void A_cut_fades_its_sound_but_a_plain_split_does_not()
    {
        var split = Build(EditProject.For("c.mp4", 30).SplitAt(10), audioStreams: 1);
        Assert.True(!split.Audio.Contains("afade", StringComparison.Ordinal), "a plain split stays sample-exact: " + split.Audio);
        var cut = Build(EditProject.For("c.mp4", 30).SplitAt(10).SplitAt(20).DeleteSegmentAt(15), audioStreams: 1);
        Assert.True(cut.Audio.Contains("[s0]atrim=start=0:end=10,asetpts=PTS-STARTPTS,volume=1,afade=t=out:st=9.995:d=0.005[ap0]", StringComparison.Ordinal),
            "the part before the cut eases out (the clip's start stays as it is): " + cut.Audio);
        Assert.True(cut.Audio.Contains("[s1]atrim=start=20:end=30,asetpts=PTS-STARTPTS,volume=1,afade=t=in:d=0.005[ap1]", StringComparison.Ordinal),
            "the one after eases in (the clip's end stays as it is): " + cut.Audio);
        var inside = Build(EditProject.For("c.mp4", 30) with { Kept = [new ClipSpan(5, 10)] }, audioStreams: 1);
        Assert.True(inside.Audio.Contains("afade=t=in:d=0.005,afade=t=out:st=4.995:d=0.005", StringComparison.Ordinal), "an edit inside the file eases at both ends: " + inside.Audio);
        var still = Build(EditProject.For("c.mp4", 30).FreezeAt(5, 2, 0.1), audioStreams: 1);
        Assert.True(still.Audio.Contains("volume=0,apad=whole_dur=2,atrim=duration=2[ap1]", StringComparison.Ordinal), "a still is silent, with no fades: " + still.Audio);
    }

    [Test]
    public static void A_transition_crosses_the_sound_too()
    {
        var g = Build(EditProject.For("c.mp4", 30).SplitAt(10).WithTransition(0, TransitionKind.Fade), audioStreams: 1);
        Assert.True(g.Audio.Contains("[s0]atrim=start=0:end=10.3,asetpts=PTS-STARTPTS,volume=1[ap0]", StringComparison.Ordinal)
                    && g.Audio.Contains("[s1]atrim=start=9.7:end=30,asetpts=PTS-STARTPTS,volume=1[ap1]", StringComparison.Ordinal),
            "each part's sound goes on as far as its picture: " + g.Audio);
        Assert.True(g.Audio.EndsWith("[ap0][ap1]acrossfade=d=0.6:c1=tri:c2=tri[aout]", StringComparison.Ordinal) && !g.Audio.Contains("concat", StringComparison.Ordinal),
            "and they cross as long as the pictures do: " + g.Audio);
        var still = Build(EditProject.For("c.mp4", 30) with { Kept = [new ClipSpan(0, 10) { Transition = TransitionKind.Fade }, new ClipSpan(10, 10.1) { Hold = 2 }] }, audioStreams: 1);
        Assert.True(still.Audio.Contains("volume=0,apad=whole_dur=2,atrim=duration=2,adelay=300:all=1[ap1]", StringComparison.Ordinal),
            "a still has silence for its half of the crossing: " + still.Audio);
    }

    [Test]
    public static void A_muted_track_piece_ramps_in_and_out()
    {
        var g = Build(EditProject.For("c.mp4", 30).SplitTrack(0, 1).SplitTrack(0, 2).WithTrackPieceLevel(0, 1, 2, 0));
        Assert.True(g.Audio.Contains("afade=t=out:st=1:d=0.005:silence=0:unity=1:enable='lt(t,1.5)',afade=t=in:st=1.995:d=0.005:silence=0:unity=1:enable='gte(t,1.5)',", StringComparison.Ordinal),
            "a pair of 5 ms ramps, each on for its half: " + g.Audio);
        Assert.True(!g.Audio.Contains("enable='between", StringComparison.Ordinal), "no hard switch: " + g.Audio);
        var loud = Build(EditProject.For("c.mp4", 30).SplitTrack(0, 1).SplitTrack(0, 2).WithTrackPieceLevel(0, 1, 2, 2));
        Assert.True(loud.Audio.Contains("volume=2,afade=t=in:st=1:d=0.005:silence=0.5:unity=1:enable='lt(t,1.5)',afade=t=out:st=1.995:d=0.005:silence=0.5:unity=1:enable='gte(t,1.5)',", StringComparison.Ordinal),
            "a louder piece raises the track and fades the rest back: " + loud.Audio);
    }

    [Test]
    public static unsafe void The_shipped_ffmpeg_has_the_sound_filters_an_edit_uses()
    {
        TestFfmpeg.Load();
        foreach (string name in new[] { "afade", "acrossfade", "anullsink" })
            Assert.True(FFmpeg.AutoGen.ffmpeg.avfilter_get_by_name(name) != null, name);
        // The track pieces' ramps are on only for their half: the framework passes the sound through while enable is false.
        int flags = FFmpeg.AutoGen.ffmpeg.avfilter_get_by_name("afade")->flags;
        Assert.True((flags & FFmpeg.AutoGen.ffmpeg.AVFILTER_FLAG_SUPPORT_TIMELINE_GENERIC) != 0, "afade's timeline: " + flags);
    }

    [Test]
    public static void Only_the_mix_ends_the_other_tracks_in_nothing()
    {
        var g = Build(EditProject.For("c.mp4", 30).SplitAt(10).WithParts([1], k => k with { Levels = Sounds.Part(game: 0.5) }));
        Assert.True(g.AudioOutputs.Count > 1, "the clip's own tracks are kept: " + string.Join(",", g.AudioOutputs));
        var mix = g.MixOnly();
        Assert.Equal("aout", string.Join(",", mix.AudioOutputs), "only the mix is written");
        Assert.Equal("Mix", string.Join(",", mix.AudioNames), "named as the mix");
        foreach (string other in g.AudioOutputs.Skip(1))
            Assert.True(mix.Audio.Contains($"[{other}]anullsink", StringComparison.Ordinal), other + ": " + mix.Audio);
        var one = Build(EditProject.For("c.mp4", 30), audioStreams: 1);
        Assert.True(ReferenceEquals(one, one.MixOnly()), "a one-track edit is as it was");
    }

    [Test]
    public static void The_source_read_is_the_parts_and_what_they_borrow()
    {
        var p = EditProject.For("c.mp4", 60) with { Kept = [new ClipSpan(0, 1), new ClipSpan(1.02, 2), new ClipSpan(29, 30) { Transition = TransitionKind.Fade }, new ClipSpan(58, 59)] };
        var g = Build(p, audioStreams: 1);
        Assert.Equal("0-2|29-30.3|57.7-59", string.Join("|", g.Ranges.Select(r => FormattableString.Invariant($"{Math.Round(r.From, 3)}-{Math.Round(r.To, 3)}"))),
            "the first two joined (closer than 0.05 s); the crossing's borrowed pictures read too: " + string.Join(",", g.Ranges));
        Assert.True(g.From == 0 && Math.Abs(g.To - 59) < 1e-9, "from the first to the last");
    }
}
