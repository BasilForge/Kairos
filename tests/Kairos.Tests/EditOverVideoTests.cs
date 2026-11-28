using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Kairos.App;
using Kairos.Engine;
using Kairos.Engine.Audio;
using Kairos.Engine.Edit;
using Kairos.Engine.Share;
using Kairos.Settings;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

/// <summary>
/// A video over the video: in the model, the draft, the preview's reader and sound, and real exports. Its clips are made
/// here from the fixtures (one colour, or one colour then another), never the user's; no window is shown, nothing is heard.
/// </summary>
public static class EditOverVideoTests
{
    static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Share");
    /// <summary>640x360, 60 pictures a second, 6 seconds, one sound track.</summary>
    static string H264 => Path.Combine(Fixtures, "clip-h264.mp4");
    /// <summary>3 seconds; its mix is loud from 1.2 s to 2.5 s (the game's tone).</summary>
    static string Five => Path.Combine(Fixtures, "clip-h264-5tracks.mp4");

    static void Remove(string dir)
    {
        OverVideo.Clear();
        for (int i = 0; i < 60; i++)
            try
            {
                Directory.Delete(dir, true);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(50); // a reader still letting go of its file
            }
    }

    static EncoderPlan Plan(MediaInfo info) =>
        EncoderPresets.Plan(VideoCodec.Av1, QualityPreset.High, info.Width, info.Height, (int)Math.Round(info.Fps), 22, 40, nvencAvailable: true);

    /// <summary>
    /// A made-up clip: a fixture's length and sound, its picture all <paramref name="colour"/> (from <paramref name="turn"/>
    /// seconds on all <paramref name="then"/>), <paramref name="width"/> wide.
    /// </summary>
    static string Clip(string dir, string name, string from, string colour, int width, int height, string? then = null, double turn = 0)
    {
        var info = ClipTranscoder.Probe(from);
        var graph = EditGraph.Build(EditProject.For(from, info.Duration), info.Width, info.Height, info.Fps, info.AudioStreams, new Dictionary<Guid, Overlay>(), TrackLayout.Of(info));
        string turnAt = turn.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string paint = then == null ? $"drawbox=w=iw:h=ih:color={colour}:t=fill"
            : $"drawbox=w=iw:h=ih:color={colour}:t=fill:enable='lt(t,{turnAt})',drawbox=w=iw:h=ih:color={then}:t=fill:enable='gte(t,{turnAt})'";
        graph = graph with { Video = graph.Video.Replace("[vout]", $",scale={width}:{height},{paint}[vout]") };
        return EditExporter.Export(from, Path.Combine(dir, name), graph, Plan(info), null, default).Path;
    }

    static string Save(string source, EditProject p, string target) => EditExportTests.Export(source, p, target).Path;

    static string Name(int b, int g, int r) => r > 150 && g < 110 && b < 110 ? "red" : g > 150 && r < 110 && b < 110 ? "green" : b > 150 && r < 110 && g < 110 ? "blue" : $"other({r},{g},{b})";

    /// <summary>The colour of a saved clip's picture at a moment, at a point of it (shares of its sides).</summary>
    static string Saved(string clip, double at, double x, double y)
    {
        using var grabber = new FrameGrabber(clip);
        var frame = grabber.Grab(at, ClipTranscoder.Probe(clip).Width, exact: true)!;
        int i = ((int)(y * frame.Height) * frame.Width + (int)(x * frame.Width)) * 4;
        return Name(frame.Bgra[i], frame.Bgra[i + 1], frame.Bgra[i + 2]);
    }

    /// <summary>The colour of the middle of the picture the preview's reader gives for a source moment, once it has that one (it never waits).</summary>
    static string Shown(VideoItem item, double source, string expected)
    {
        string seen = "nothing";
        for (int i = 0; i < 200; i++)
        {
            if (OverVideo.FrameAt(item, source, new Size(160, 90)) is { } picture)
            {
                var pixel = new byte[4];
                picture.CopyPixels(new Int32Rect(picture.PixelWidth / 2, picture.PixelHeight / 2, 1, 1), pixel, 4, 0);
                seen = Name(pixel[0], pixel[1], pixel[2]);
                if (seen == expected)
                    break;
            }
            Thread.Sleep(25);
        }
        return seen;
    }

    static double Loudest(IEnumerable<double> samples) => samples.Select(Math.Abs).DefaultIfEmpty(0).Max();

    static VideoItem Item(string file, double start, double end, double from = 0) =>
        new(Guid.NewGuid(), start, end, file, from, new Rect(0.5, 0.25, 0.25, 0.25)) { HasSound = true, FileSeconds = 6 };

    [Test]
    public static void A_video_over_the_picture_is_in_the_saved_clip_in_its_box()
    {
        TestFfmpeg.Load();
        string dir = Folder();
        try
        {
            string blue = Clip(dir, "blue.mp4", H264, "blue", 640, 360), red = Clip(dir, "red.mp4", H264, "red", 160, 90);
            Assert.Equal("160x90", $"{ClipTranscoder.Probe(red).Width}x{ClipTranscoder.Probe(red).Height}", "the red clip's size");
            // From 1 s to 3 s, in a box a quarter of each side: 320..480 across, 90..180 down.
            var p = EditProject.For(blue, 6).With(Item(red, 1, 3));
            string saved = Save(blue, p, Path.Combine(dir, "over.mp4"));
            Assert.Equal("640x360", $"{ClipTranscoder.Probe(saved).Width}x{ClipTranscoder.Probe(saved).Height}", "the clip keeps its size");
            Assert.Equal("red", Saved(saved, 2, 0.625, 0.375), "the box's middle while it shows");
            Assert.Equal("red", Saved(saved, 2, 0.52, 0.27), "its top-left corner");
            Assert.Equal("red", Saved(saved, 2, 0.73, 0.48), "its bottom-right corner");
            Assert.Equal("blue", Saved(saved, 2, 0.45, 0.375), "left of the box");
            Assert.Equal("blue", Saved(saved, 2, 0.625, 0.56), "under the box");
            Assert.Equal("blue", Saved(saved, 2, 0.1, 0.9), "far from it");
            Assert.Equal("blue", Saved(saved, 0.5, 0.625, 0.375), "before its start");
            Assert.Equal("blue", Saved(saved, 4, 0.625, 0.375), "after its end");
            Assert.Equal("red", Saved(saved, 1.2, 0.625, 0.375), "soon after its start");
            Assert.Equal("red", Saved(saved, 2.8, 0.625, 0.375), "until near its end");

            // Half its size and moving left by its keys: the saved clip has it where the preview's pose puts it.
            var moving = (VideoItem)(Item(red, 1, 3) with { Scale = 0.5 })
                .WithKey(new PoseKey(0, KeyProp.Position, 0, 0, Ease.Linear)).WithKey(new PoseKey(2, KeyProp.Position, -0.25, 0, Ease.Linear));
            var pose = moving.PoseAt(2);
            Assert.True(Math.Abs(pose.Dx + 0.125) < 1e-9 && Math.Abs(pose.Scale - 0.5) < 1e-9, $"half way there after a second: {pose}");
            string moved = Save(blue, EditProject.For(blue, 6).With(moving), Path.Combine(dir, "moving.mp4"));
            // Its middle is then at half the width: 0.4375..0.5625 across, 0.3125..0.4375 down.
            Assert.Equal("red", Saved(moved, 2, 0.5, 0.375), "its middle after a second, an eighth of the width to the left");
            Assert.Equal("red", Saved(moved, 2, 0.45, 0.33), "inside its half-size box there");
            Assert.Equal("blue", Saved(moved, 2, 0.6, 0.375), "where it would be had it not moved");
            Assert.Equal("blue", Saved(moved, 2, 0.5, 0.28), "above its half-size box (a full-size one would cover that)");
            Assert.Equal("red", Saved(moved, 1.1, 0.625, 0.375), "at its start, at its own place");
            Assert.Equal("blue", Saved(moved, 1.1, 0.53, 0.375), "and no bigger than half its box there");

            // A hidden track's video is not saved.
            var tracked = Tracks.Packed(p);
            var hidden = Tracks.WithTrack(tracked, tracked.Tracks.Single() with { Hidden = true });
            Assert.Equal("blue", Saved(Save(blue, hidden, Path.Combine(dir, "hidden.mp4")), 2, 0.625, 0.375), "its track's eye closed: not in the clip");
        }
        finally
        {
            Remove(dir);
        }
    }

    /// <summary>
    /// The item is on the source's time: where its footage is cut it is cut, where the part is faster so is it. The preview's
    /// reader gives the same picture for the same edit time.
    /// </summary>
    [Test]
    public static void It_follows_its_footage_through_a_cut_and_double_speed()
    {
        TestFfmpeg.Load();
        string dir = Folder();
        try
        {
            string blue = Clip(dir, "blue.mp4", H264, "blue", 640, 360), turning = Clip(dir, "turning.mp4", H264, "red", 160, 90, then: "lime", turn: 2);
            // Over the clip's 1 s to 5 s: red for two seconds, then green. Half a second is cut out at 2 s, and what follows plays twice as fast.
            var item = Item(turning, 1, 5);
            var p = EditProject.For(blue, 6) with { Kept = [new ClipSpan(0, 2), new ClipSpan(2.5, 6, 2)] };
            // A second one, silent, lower on the picture: from three and a half seconds into its file, so green from its first picture.
            var late = Item(turning, 1, 3, from: 3.5) with { Box = new Rect(0.1, 0.6, 0.25, 0.25), HasSound = false };
            p = p.With(item).With(late);
            Assert.Near(3.75, p.OutputDuration, 1e-9, "two seconds, then three and a half at double speed");
            string saved = Save(blue, p, Path.Combine(dir, "cut.mp4"));
            foreach (var (at, source, colour) in new[] { (0.5, 0.5, "blue"), (1.5, 1.5, "red"), (2.1, 2.7, "red"), (2.5, 3.5, "green"), (3.1, 4.7, "green"), (3.5, 5.5, "blue") })
            {
                Assert.Near(source, p.ToSource(at)!.Value, 1e-9, $"edit {at} s is the clip's {source} s");
                Assert.Equal(colour, Saved(saved, at, 0.625, 0.375), $"the saved clip at {at} s");
                if (colour != "blue")
                    Assert.Equal(colour, Shown(item, source, colour), $"the preview at {at} s");
                else
                    Assert.True(!EditGeometry.ShowsAt(p, item, source), $"the preview draws nothing at {at} s");
            }

            Assert.Equal("green", Saved(saved, 1.5, 0.225, 0.725), "the one that starts far into its file shows that part of it");
            Assert.Equal("green", Shown(late, 1.5, "green"), "in the preview too");
            Assert.Equal("blue", Saved(saved, 0.5, 0.225, 0.725), "and nothing of it before its start");

            // Its sound in the preview: a piece for each part it plays under, the second at that part's pace.
            var heard = EditorPlayback.AddedSounds(p, 1);
            Assert.Equal(2, heard.Count, "one piece a part");
            Assert.True(heard[0] is { Start: 1, End: 2, From: 0, Tempo: 1 } && heard[0].File == turning, $"under the first part as it is: {heard[0]}");
            Assert.Near(2, heard[1].Start, 1e-9, "the second from the cut on");
            Assert.Near(3.25, heard[1].End, 1e-9, "to its end, at double speed");
            Assert.Near(1.5, heard[1].From, 1e-9, "from where its file is by then");
            Assert.Near(2, heard[1].Tempo, 1e-9, "twice as fast");
        }
        finally
        {
            Remove(dir);
        }
    }

    [Test]
    public static void Its_sound_is_mixed_at_its_level_and_silent_when_muted()
    {
        TestFfmpeg.Load();
        string dir = Folder();
        try
        {
            string blue = Clip(dir, "blue.mp4", H264, "blue", 640, 360), tone = Clip(dir, "tone.mp4", Five, "red", 160, 90);
            // The clip's own sound off: what is heard is the video over it, from 1 s on (its tone from 2.2 s to 3.5 s).
            var quiet = EditProject.For(blue, 6) with { Sound = new SoundLevels(0) };
            var item = Item(tone, 1, 4) with { FileSeconds = 3 };
            double Heard(VideoItem over, string name, double from = 2.4, double to = 3.3) =>
                Loudest(EditExportTests.Samples(Save(blue, quiet.With(over), Path.Combine(dir, name)), 0, from, to));
            double full = Heard(item, "full.mp4"), half = Heard(item with { Level = 0.5 }, "half.mp4");
            Assert.True(full > 0.05, $"its tone is in the saved clip ({full:0.000})");
            Assert.Near(0.5, half / full, 0.08, "at half its level, half as loud");
            Assert.True(Heard(item with { Muted = true }, "muted.mp4") < 0.005, "muted: silent");
            Assert.True(Heard(item with { HasSound = false }, "none.mp4") < 0.005, "a file without sound adds none (and the save does not fail)");
            double before = Heard(item, "before.mp4", 0.1, 0.6), early = Heard(item, "early.mp4", 1.3, 1.8);
            Assert.True(before < 0.005, $"nothing before it starts ({before:0.0000})");
            Assert.True(early > 0.05, $"its first second's sound right after ({early:0.000})");
            // The same tenth of a second of both (the mix has more tones later on).
            double faded = Heard(item with { FadeIn = 3 }, "faded.mp4", 2.45, 2.55), unfaded = Heard(item, "unfaded.mp4", 2.45, 2.55);
            Assert.Near(0.5, faded / unfaded, 0.12, "a fade in of three seconds: half way up after a second and a half");

            // The preview mixes the same: one sound at its place, level and fades; none when it is muted or has none.
            var heard = EditorPlayback.AddedSounds(quiet.With(item with { Level = 0.5, FadeIn = 1, FadeOut = 0.5 }), 1);
            Assert.True(heard is [{ Start: 1, End: 4, From: 0, Level: 0.5, FadeIn: 1, FadeOut: 0.5, Tempo: 1 }], $"through the added sounds' player: {string.Join(";", heard)}");
            Assert.Equal(0, EditorPlayback.AddedSounds(quiet.With(item with { Muted = true }), 1).Count, "muted: not among them");
            Assert.Equal(0, EditorPlayback.AddedSounds(quiet.With(item with { HasSound = false }), 1).Count, "no sound: not among them");
            Assert.Equal(0, EditorPlayback.AddedSounds(quiet, 1).Count, "no video over the picture: no sound to play, as before");
            var sum = new float[48000 * 2 * 4];
            using (var mixer = new PlacedSoundMixer())
                mixer.Add(EditorPlayback.AddedSounds(quiet.With(item with { Level = 0.5 }), 1), 0, sum);
            double preview = Loudest(sum.Skip((int)(2.4 * 48000) * 2).Take((int)(0.9 * 48000) * 2).Select(s => s / 32768.0));
            Assert.Near(half, preview, 0.25 * half, "the preview's mix is as loud as the saved clip's");

            // The whole clip at double speed: its sound is read twice as fast, in the preview's mix as in the saved clip.
            // It plays from 0.5 s to 2 s of the edit, its tone from 1.1 s to 1.75 s.
            var fast = (quiet with { Kept = [new ClipSpan(0, 6, 2)] }).With(item);
            var sped = new float[48000 * 2 * 3];
            using (var mixer = new PlacedSoundMixer())
                mixer.Add(EditorPlayback.AddedSounds(fast, 1), 0, sped);
            double Mixed(double from, double to) => Loudest(sped.Skip((int)(from * 48000) * 2).Take((int)((to - from) * 48000) * 2).Select(s => s / 32768.0));
            string quick = Save(blue, fast, Path.Combine(dir, "fast.mp4"));
            double mixedTone = Mixed(1.25, 1.65), savedTone = Loudest(EditExportTests.Samples(quick, 0, 1.3, 1.6));
            Assert.True(mixedTone > 0.05 && savedTone > 0.05, $"its tone at the part's pace, in both ({mixedTone:0.000}, {savedTone:0.000})");
            Assert.True(mixedTone / savedTone is > 0.6 and < 1.6, $"about as loud in both ({mixedTone:0.000}, {savedTone:0.000})");
            Assert.True(Mixed(0, 0.45) == 0 && Mixed(2.05, 3) == 0, "and nothing of it before or after its place in the edit");
            Assert.True(Loudest(EditExportTests.Samples(quick, 0, 2.3, 2.9)) < 0.005, "nor in the saved clip after it ends");
        }
        finally
        {
            Remove(dir);
        }
    }

    [Test]
    public static void It_takes_keys_and_track_order_like_an_image()
    {
        var box = new Rect(0.5, 0.25, 0.25, 0.25);
        var image = new ImageItem(Guid.NewGuid(), 1, 5, @"C:\Clips\logo.png", new Rect(0.1, 0.1, 0.2, 0.2));
        var video = new VideoItem(Guid.NewGuid(), 1, 5, @"C:\Clips\b.mp4", 2, box);
        Assert.Equal(TrackFamily.Over, Tracks.FamilyOf(video), "on the tracks over the video, as a picture is");
        var p = Tracks.Packed(EditProject.For(@"C:\Clips\a.mp4", 30)).With(image).With(video);
        video = p.Items.OfType<VideoItem>().Single();
        Assert.Equal(2, p.Tracks.Count, "at the same time as the picture: a track above it");
        Assert.Equal(p.Tracks[0].Id, video.Track, "the newest on top");
        Assert.Equal("ImageItem,VideoItem", string.Join(",", Tracks.InDrawOrder(p).Select(i => i.GetType().Name)), "drawn after the picture under it");
        Assert.True(EditGeometry.Bounds(video) == box && EditCanvas.Poses(video), "it has a box, and is sized, turned and faded as a whole");
        Assert.True(EditGeometry.ShowsAt(p, video, 3) && !EditGeometry.ShowsAt(p, video, 6), "shown for its time");
        Assert.Equal(new Rect(0.6, 0.25, 0.25, 0.25), EditGeometry.Bounds(EditGeometry.Move(video, new Vector(0.1, 0))), "moved by its box");
        Assert.Equal(new Rect(0, 0, 0.5, 0.5), EditGeometry.Bounds(EditGeometry.WithBounds(video, new Rect(0, 0, 0.5, 0.5))), "resized by its box");
        Assert.Equal(new Point(0.625, 0.375), PoseExpr.Middle(video), "sized and turned about its box's middle");

        var pngs = new Dictionary<Guid, Overlay> { [image.Id] = new Overlay(@"C:\o\logo.png", 64, 36) };
        string Graph(EditProject edit) => EditGraph.Build(edit, 640, 360, 60, 1, pngs).Video;
        string plain = Graph(p);
        Assert.True(plain.Contains("movie='C\\:/Clips/b.mp4'"), "read by movie: " + plain);
        Assert.True(plain.Contains("setpts=PTS+(-1)/TB"), "on the source's time: two seconds into its file at the clip's 1 s: " + plain);
        Assert.True(plain.Contains("scale=160:90:force_original_aspect_ratio=decrease"), "in its own shape inside its box: " + plain);
        Assert.True(plain.Contains("overlay=x='320+(160-overlay_w)/2':y='90+(90-overlay_h)/2'") && plain.Contains("enable='between(t,1,5)'"), "in its box, for its time: " + plain);
        Assert.True(plain.IndexOf("logo.png", StringComparison.Ordinal) < plain.IndexOf("b.mp4", StringComparison.Ordinal), "over the picture on the track under it");
        string under = Graph(Tracks.Reordered(p, video.Track, 1));
        Assert.True(under.IndexOf("logo.png", StringComparison.Ordinal) > under.IndexOf("b.mp4", StringComparison.Ordinal), "its track moved under: drawn first");
        var hidden = Tracks.WithTrack(p, p.Tracks[0] with { Hidden = true });
        Assert.True(!Graph(hidden).Contains("b.mp4"), "its track's eye closed: not in the graph");
        Assert.Equal(Graph(p.Without(video.Id)), Graph(hidden), "and the graph is the one without it, to the letter");

        // Keys: placed, sized, turned and faded by the graph's clock, as the preview's pose is.
        var keyed = (VideoItem)video.WithKey(new PoseKey(0, KeyProp.Position, 0, 0, Ease.Linear)).WithKey(new PoseKey(2, KeyProp.Position, 0.2, 0.1, Ease.Linear))
            .WithKey(new PoseKey(0, KeyProp.Scale, 1, 0, Ease.Linear)).WithKey(new PoseKey(2, KeyProp.Scale, 2, 0, Ease.Linear))
            .WithKey(new PoseKey(0, KeyProp.Rotation, 0, 0, Ease.Linear)).WithKey(new PoseKey(2, KeyProp.Rotation, 90, 0, Ease.Linear))
            .WithKey(new PoseKey(0, KeyProp.Opacity, 1, 0, Ease.Linear)).WithKey(new PoseKey(2, KeyProp.Opacity, 0, 0, Ease.Linear));
        var pose = keyed.PoseAt(2);
        Assert.True(Math.Abs(pose.Dx - 0.1) < 1e-9 && Math.Abs(pose.Dy - 0.05) < 1e-9 && Math.Abs(pose.Scale - 1.5) < 1e-9 && Math.Abs(pose.Rotation - 45) < 1e-9 && Math.Abs(pose.Opacity - 0.5) < 1e-9,
            $"half way between its keys: {pose}");
        string moving = Graph(p.With(keyed));
        foreach (string part in new[] { "format=rgba", "sendcmd=c='", "colorchannelmixer@p0=aa=1", "rotate=a='(", "scale=w='max(2,iw*", "overlay=x='400+640*(", "-overlay_w/2", ":eval=frame" })
            Assert.True(moving.Contains(part), $"with keys the graph has {part}: {moving}");
        var still = video with { Opacity = 0.5, Rotation = 30, Scale = 1.5 };
        string posed = Graph(p.With(still));
        Assert.True(posed.Contains("colorchannelmixer=aa=0.5") && posed.Contains("rotate=a='(30)*PI/180'") && posed.Contains("iw*1.5"), "its own size, turn and opacity without keys: " + posed);

        // Its bar: lengthened no further than its file, and its start trimmed without moving its footage.
        var bar = video with { FileSeconds = 5 };
        Assert.Near(4, ((VideoItem)TimelineMath.WithBarEdge(p, bar, start: false, 20)).End, 1e-9, "its end stops where its file ends (3 s left from 2 s in)");
        var later = (VideoItem)TimelineMath.WithBarEdge(p, bar, start: true, 2);
        Assert.True(later is { Start: 2, From: 3 }, $"its start trimmed: the same footage at the same time ({later})");
        Assert.True(((VideoItem)TimelineMath.WithBarEdge(p, bar, start: true, 0)) is { Start: 0, From: 1 }, "and brought back, as far as its file's start");
    }

    [Test]
    public static void A_fifth_video_at_one_time_is_refused_with_a_note() => TestKit.OnSta(() => LanguageTests.WithLanguage("en", () =>
    {
        TestFfmpeg.Load();
        SectionStackTests.Theme();
        Assert.Equal(4, VideoItem.Max, "four at one time");
        var vm = Video();
        vm.EditorLayout = EditorLook.Advanced;

        // The Media pane's tile opens the in-app picker for it.
        var pane = LibraryPanes.For(vm, LibraryTab.Media);
        EditorUiTests.Shot(pane, 400, 700);
        var tile = pane.Tiles.Single(t => AutomationProperties.GetName(t) == Text.Get("editor.add.over"));
        PickKind? asked = null;
        vm.PickAsked += kind => asked = kind;
        tile.Command.Execute(tile.CommandParameter);
        Assert.Equal(PickKind.Over, asked, "Put over the video asks the picker for a video");
        Assert.True(PickerRules.Offers(@"C:\Clips\b.mp4", PickKind.Over) && !PickerRules.Offers(@"C:\Clips\b.png", PickKind.Over), "which offers videos");

        vm.PlayheadOutput = 4;
        vm.AddOverVideos([H264]);
        var first = (VideoItem)vm.Project.Items.Single();
        Assert.True(first is { Start: 4, From: 0, HasSound: true, Level: 1, Muted: false } && first.File == H264, $"from the playhead, from its file's start, with its sound: {first}");
        Assert.True(Math.Abs(first.End - 10) < 0.05 && Math.Abs(first.FileSeconds - 6) < 0.05, $"as long as its file ({first.End}, {first.FileSeconds})");
        Assert.Near(0.3, first.Box.Width, 1e-9, "30 % of the frame wide");
        Assert.Near(0.3, first.Box.Height, 1e-9, "in its own 16:9 shape");
        Assert.True(Math.Abs(first.Box.X - 0.35) < 1e-9 && Math.Abs(first.Box.Y - 0.35) < 1e-9, "in the middle");
        Assert.True(vm.SelectedItem == first && vm.Page == InspectorPage.VideoItem, "chosen, on its own page");
        Assert.Equal("TransformSection,VideoItemSection,KeySection,MaskSection,BlendSection", string.Join(",", vm.PageSections), "its place and size, its sound, a colour removed, a mask, its blend");
        Assert.Equal("clip-h264", vm.PageTitle, "named after its file");
        Assert.Equal(TrackFamily.Over, vm.Rows.Single(r => r.Items.Contains(first.Id)).Family, "on a track over the video");
        Assert.True(vm.ShowsOverSound, "its file has sound: level, mute and fades show");
        var made = SectionStackTests.Made(vm, "VideoItemSection");
        Assert.Equal(string.Join(",", new[] { "editor.track.level", "editor.fade.in", "editor.fade.out" }.Select(Text.Get)),
            string.Join(",", SectionStackTests.Under<Slider>(made).Where(s => s.ActualWidth > 0).Select(AutomationProperties.GetName)), "its sound's level and fades on its page");
        Assert.Equal(Text.Get("editor.track.mute"), string.Join(",", SectionStackTests.Under<CheckBox>(made).Where(c => c.ActualWidth > 0).Select(AutomationProperties.GetName)), "and its mute");

        vm.OverLevel = 0.5;
        vm.EndAmend();
        vm.OverMuted = true;
        vm.ChosenFadeIn = 1.5;
        vm.EndAmend();
        vm.ChosenFadeOut = 2;
        vm.EndAmend();
        Assert.True(vm.SelectedItem is VideoItem { Level: 0.5, Muted: true, FadeIn: 1.5, FadeOut: 2 }, $"its sound set from its page: {vm.SelectedItem}");
        vm.UndoCommand.Execute(null);
        Assert.True(vm.SelectedItem is VideoItem { FadeOut: 0, FadeIn: 1.5 }, "each one a step to undo");

        for (int i = 0; i < 3; i++)
            vm.AddOverVideos([H264]);
        Assert.Equal(4, vm.Project.Items.OfType<VideoItem>().Count(), "four at the same time");
        Assert.Equal(4, vm.Rows.Count(r => r.Family == TrackFamily.Over), "each on a track of its own");
        Assert.True(!vm.Project.CanAddVideoAt(4, 10) && !vm.Project.CanAddVideoAt(9, 12) && vm.Project.CanAddVideoAt(10.1, 16), "no fifth while the four show; after them, yes");
        Assert.Equal("", vm.CaptionsStatus, "nothing said so far");
        var before = vm.Project;
        vm.AddOverVideos([H264]);
        Assert.True(ReferenceEquals(before, vm.Project), "the fifth is refused: the edit as it was");
        Assert.Equal(Text.Get("editor.over.max"), vm.CaptionsStatus, "and the note says why");
        Assert.True(vm.CaptionsStatus.Contains('4'), "with the number: " + vm.CaptionsStatus);

        vm.PlayheadOutput = 12;
        vm.AddOverVideos([H264]);
        Assert.Equal(5, vm.Project.Items.OfType<VideoItem>().Count(), "at another time there is room");
        vm.PlayheadOutput = 27;
        vm.AddOverVideos([H264]);
        Assert.True(vm.SelectedItem is VideoItem { Start: 27, End: 30 }, "near the clip's end: as much as fits");
        vm.AddOverVideos([Path.Combine(Fixtures, "missing.mp4")]);
        Assert.Equal(6, vm.Project.Items.OfType<VideoItem>().Count(), "a file that cannot be read is skipped");

        // Simple shows no new sheet for it.
        Assert.Equal(0, SimpleSheet.Sections(SimpleTool.Item, InspectorPage.VideoItem).Count, "no sheet in Simple");
    }));

    /// <summary>The note that a fifth was refused goes when a video is next put in; another note that shows is left alone.</summary>
    [Test]
    public static void The_note_of_a_refused_video_goes_when_one_is_added() => TestKit.OnSta(() => LanguageTests.WithLanguage("en", () =>
    {
        TestFfmpeg.Load();
        SectionStackTests.Theme();
        var vm = Video();
        vm.EditorLayout = EditorLook.Advanced;
        string refused = Text.Get("editor.over.max");
        vm.PlayheadOutput = 4;
        for (int i = 0; i < 5; i++)
            vm.AddOverVideos([H264]);
        Assert.True(vm.Project.Items.Count == 4 && vm.CaptionsStatus == refused, "the fifth at one time is refused, with the note");

        vm.PlayheadOutput = 12;
        vm.AddOverVideos([H264]);
        Assert.True(vm.Project.Items.Count == 5 && vm.CaptionsStatus == "", $"one put in where there is room: the note goes ('{vm.CaptionsStatus}')");

        // A copy that is left out says so; the next copy that goes in takes the note away.
        vm.Select(vm.Project.Items[0]);
        vm.KeyCommand("Ctrl+C");
        vm.PlayheadOutput = 5;
        Assert.True(vm.KeyCommand("Ctrl+V") && vm.Project.Items.Count == 5 && vm.CaptionsStatus == refused, $"pasted where four show, the copy is left out, with the note ({vm.Project.Items.Count}, '{vm.CaptionsStatus}')");
        vm.PlayheadOutput = 20;
        Assert.True(vm.KeyCommand("Ctrl+V") && vm.Project.Items.Count == 6 && vm.CaptionsStatus == "", $"pasted where there is room: no note ({vm.Project.Items.Count}, '{vm.CaptionsStatus}')");

        // Several at once, the last of them refused: the note stays (it is about this very add).
        vm.PlayheadOutput = 26.5;
        vm.AddOverVideos([H264, H264, H264, H264, H264]);
        Assert.True(vm.Project.Items.Count == 10 && vm.CaptionsStatus == refused, $"four of five go in, the note says the fifth did not ({vm.Project.Items.Count})");

        // Another note is not this one's to clear.
        typeof(EditorViewModel).GetProperty(nameof(EditorViewModel.CaptionsStatus))!.SetValue(vm, "Listening 40%");
        vm.PlayheadOutput = 18.5;
        vm.AddOverVideos([H264]);
        Assert.True(vm.Project.Items.Count == 11 && vm.CaptionsStatus == "Listening 40%", $"another note stays: '{vm.CaptionsStatus}'");
    }));

    [Test]
    public static void The_preview_reader_gives_the_frame_for_the_time_asked()
    {
        TestFfmpeg.Load();
        string dir = Folder();
        try
        {
            string turning = Clip(dir, "turning.mp4", H264, "red", 160, 90, then: "lime", turn: 2);
            Assert.Equal(0, OverVideo.Open, "no reader before a video is asked for (an edit without one starts no thread)");
            // Half a second into its file at the clip's 10 s: red until 11.5 s, then green.
            var item = Item(turning, 10, 14, from: 0.5);
            Assert.True(OverVideo.FrameAt(item, 10.5, new Size(160, 90)) == null, "the first ask does not wait for the decoder: nothing yet");
            Assert.Equal(1, OverVideo.Open, "one reader, on its own thread");
            Assert.Equal("red", Shown(item, 10.5, "red"), "a second into its file");
            Assert.Equal("green", Shown(item, 12.5, "green"), "three seconds into it");
            Assert.Equal("red", Shown(item, 11, "red"), "and back");
            var picture = OverVideo.FrameAt(item, 11, new Size(160, 90))!;
            Assert.True(picture.IsFrozen && picture.PixelWidth == 160 && picture.PixelHeight == 90, $"at the box's size on screen, ready for any thread ({picture.PixelWidth}x{picture.PixelHeight})");
            Assert.True(OverVideo.FrameAt(item, 11, new Size(80, 45)) != null, "a smaller box: the picture it has until the next is read");
            Assert.Equal(1, OverVideo.Open, "still one reader for the item");

            // The canvas draws the picture the reader hands it, in the item's box, and nothing around it.
            TestKit.OnSta(() =>
            {
                SectionStackTests.Theme();
                var vm = new EditorViewModel(EditProject.For(@"C:\Clips\a.mp4", 30).With(item), isPicture: false, EditorMode.Library, aspect: 16 / 9.0, 3) { PlayheadOutput = 11 };
                var canvas = new EditCanvas(vm);
                var pixels = EditorUiTests.Pixels(EditorUiTests.Shot(canvas, 640, 360));
                int inside = (135 * 640 + 400) * 4, outside = (300 * 640 + 100) * 4;
                Assert.Equal("red", Name(pixels[inside], pixels[inside + 1], pixels[inside + 2]), "its box on the canvas shows its picture");
                Assert.Equal(0, (int)pixels[outside + 3], "the canvas is clear around it");
            });

            // No more than four at one time, whatever asks.
            var others = Enumerable.Range(0, 4).Select(_ => Item(turning, 10, 14)).ToList();
            foreach (var other in others)
                OverVideo.FrameAt(other, 10.5, new Size(160, 90));
            Assert.Equal(VideoItem.Max, OverVideo.Open, "a fifth is not read");

            OverVideo.Clear();
            Assert.Equal(0, OverVideo.Open, "the editor closed: its readers go");
            bool free = false;
            for (int i = 0; i < 100 && !free; i++)
                try
                {
                    File.Delete(turning);
                    free = true;
                }
                catch (IOException)
                {
                    Thread.Sleep(30);
                }
            Assert.True(free, "and let go of the file");
        }
        finally
        {
            Remove(dir);
        }
    }

    /// <summary>
    /// The preview standing still on a video over the picture (the playhead on its first frame, as right after it is added):
    /// the canvas, once in a window, draws again by itself when the reader has the picture, and its box then shows it.
    /// </summary>
    [Test]
    public static void A_paused_preview_draws_the_picture_when_it_arrives()
    {
        TestFfmpeg.Load();
        try
        {
            TestKit.OnSta(() =>
            {
                SectionStackTests.Theme();
                var item = Item(H264, 10, 14);
                var vm = new EditorViewModel(EditProject.For(@"C:\Clips\a.mp4", 30).With(item), isPicture: false, EditorMode.Library, aspect: 16 / 9.0, 3) { PlayheadOutput = 10 };
                var canvas = new EditCanvas(vm);
                canvas.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent)); // as in a window
                int inside = (135 * 640 + 400) * 4;
                Assert.Equal(0, (int)EditorUiTests.Pixels(EditorUiTests.Shot(canvas, 640, 360))[inside + 3], "asked for the first time: nothing to draw yet");
                int renders = canvas.Renders;
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (canvas.Renders == renders && clock.Elapsed < TimeSpan.FromSeconds(10))
                {
                    // The window's own turns: the reader's news comes through them.
                    var turn = new System.Windows.Threading.DispatcherFrame();
                    System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() => turn.Continue = false));
                    System.Windows.Threading.Dispatcher.PushFrame(turn);
                    canvas.UpdateLayout();
                    Thread.Sleep(10);
                }
                Assert.Equal(renders + 1, canvas.Renders, "the picture came: the canvas drew again, once, with nothing else changed");
                Assert.True(EditorUiTests.Pixels(EditorUiTests.Shot(canvas, 640, 360))[inside + 3] > 200, "and its box shows the picture");
                canvas.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            });
        }
        finally
        {
            OverVideo.Clear();
        }
    }

    [Test]
    public static void It_round_trips_in_a_draft()
    {
        string dir = Folder();
        try
        {
            string clip = Path.Combine(dir, "Sam game 2026-11-10.mp4"), drafts = Path.Combine(dir, "Drafts");
            File.WriteAllBytes(clip, new byte[1000]);
            var video = new VideoItem(Guid.NewGuid(), 2, 9.5, @"D:\Videos\reaction.mp4", 1.25, new Rect(0.6, 0.05, 0.35, 0.35))
            {
                Level = 0.6, Muted = true, FadeIn = 1, FadeOut = 2.5, FileSeconds = 12.25, HasSound = true, Scale = 1.2, Rotation = -8, Opacity = 0.9,
                Keys = [new PoseKey(0, KeyProp.Position, 0, 0), new PoseKey(3, KeyProp.Position, -0.2, 0.1, Ease.EaseOut)],
            };
            var p = Tracks.Packed(EditProject.For(clip, 30)).With(video);
            video = (VideoItem)p.Items.Single();
            EditDraft.Save(drafts, clip, p);
            string text = File.ReadAllText(Directory.GetFiles(drafts, "*.json").Single());
            Assert.True(text.Contains("\"$kind\":\"video\""), "written as a video: " + text[..Math.Min(300, text.Length)]);
            var back = EditDraft.Load(drafts, clip, 30);
            Assert.True(back is { Items.Count: 1 }, "read back");
            var read = (VideoItem)back!.Items[0];
            Assert.True(read.Keys.SequenceEqual(video.Keys), "its keys");
            Assert.Equal(video, read with { Keys = video.Keys }, "and everything else: its file, where it starts in it, its box, its sound, its track");

            Assert.True(back.Tracked && back.Tracks.Count == 1, "on its track");
            Assert.True(new VideoItem(Guid.NewGuid(), 0, 1, "x.mp4", 0, new Rect(0, 0, 1, 1)) is { Level: 1, Muted: false, HasSound: false, FadeIn: 0, FadeOut: 0, FileSeconds: 0 }, "the defaults mean nothing new");
        }
        finally
        {
            Remove(dir);
        }
    }
}
