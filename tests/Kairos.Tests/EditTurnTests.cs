using System.Windows;
using Kairos.Engine;
using Kairos.Engine.Edit;
using Kairos.Engine.Gpu;
using Kairos.Engine.Share;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

/// <summary>
/// The clip flipped and turned: the saved clip, the card's picture and the processor's, and where the things laid over it
/// land. Its clips are made here from a fixture (a blue card with one white corner); no window is shown, nothing is heard.
/// </summary>
public static class EditTurnTests
{
    static Guid Id(int n) => new($"00000000-0000-0000-0000-{n:D12}");

    const int W = 640, H = 360;

    /// <summary>A blue card, its top-left quarter of each side white.</summary>
    const string Card = EditMaskTests.Blue + ",drawbox=x=0:y=0:w=iw/4:h=ih/4:color=white:t=fill";

    /// <summary>The corner of a picture that is white, the other three being blue ("none": not such a card).</summary>
    static string Corner(byte[] bgra, int w, int h)
    {
        string found = "";
        foreach (var (name, x, y) in new[] { ("top-left", w / 8, h / 8), ("top-right", w - w / 8, h / 8), ("bottom-left", w / 8, h - h / 8), ("bottom-right", w - w / 8, h - h / 8) })
        {
            int i = (y * w + x) * 4;
            bool white = bgra[i] > 200 && bgra[i + 1] > 200 && bgra[i + 2] > 200, blue = bgra[i] > 180 && bgra[i + 1] < 70 && bgra[i + 2] < 70;
            if (!white && !blue)
                return $"none ({name} is {bgra[i + 2]},{bgra[i + 1]},{bgra[i]})";
            if (white)
                found += (found.Length > 0 ? "+" : "") + name;
        }
        return found;
    }

    /// <summary>A picture's colour at a share of its width and height.</summary>
    static (int R, int G, int B) At(byte[] bgra, int w, int h, double x, double y)
    {
        int i = ((int)(y * h) * w + (int)(x * w)) * 4;
        return (bgra[i + 2], bgra[i + 1], bgra[i]);
    }

    static bool White((int R, int G, int B) c) => c is { R: > 200, G: > 200, B: > 200 };

    static bool Blue((int R, int G, int B) c) => c is { B: > 180, R: < 70, G: < 70 };

    static bool Red((int R, int G, int B) c) => c is { R: > 180, G: < 70, B: < 70 };

    /// <summary>Half a second of the clip, from its first second: a real save that takes a moment.</summary>
    static EditProject Short(string clip, double duration) => EditProject.For(clip, duration) with { Kept = [new ClipSpan(1, 1.5)] };

    /// <summary>The saved clip's picture at a moment of it, at its own size.</summary>
    static (byte[] Bgra, int W, int H) Saved(string source, EditProject p, string target, IReadOnlyDictionary<Guid, Overlay>? pngs = null, double at = 0.25)
    {
        string clip = EditExportTests.Export(source, p, target, pngs).Path;
        var info = ClipTranscoder.Probe(clip);
        using var grabber = new FrameGrabber(clip);
        var frame = grabber.Grab(at, info.Width, exact: true)!;
        return (frame.Bgra, frame.Width, frame.Height);
    }

    /// <summary>The processor's preview of the clip's picture at a source moment: its filter text, then what comes after it.</summary>
    static (byte[] Bgra, int W, int H) OnProcessor(string source, EditProject p, double at)
    {
        using var grabber = new FrameGrabber(source);
        var frame = grabber.Grab(at, W, exact: true)!;
        using var colour = new FrameFilter(frame.Width, frame.Height, EditorPlayback.LookFor(p, at));
        EditorPlayback.Filter(p, colour, frame.Bgra, frame.Width, frame.Height, at);
        var (w, h) = p.OutputSize(frame.Width, frame.Height);
        return (frame.Bgra, w, h);
    }

    /// <summary>The card's preview of it, at the turned picture's own size.</summary>
    static (byte[] Bgra, int W, int H) OnCard(GpuDevice gpu, string source, EditProject p, double at)
    {
        using var frame = GpuPictureTests.FrameAt(gpu, source, at);
        var (w, h) = p.OutputSize(frame.Width, frame.Height);
        return (GpuPictureTests.Draw(gpu, frame, EditorPlayback.RecipeOf(p, at, w / (double)h, false), w, h), w, h);
    }

    [Test]
    public static void A_flip_mirrors_the_saved_clip_and_the_preview()
    {
        TestFfmpeg.Load();
        string dir = TestKit.Folder();
        try
        {
            string clip = EditMaskTests.Clip(dir, "card.mp4", W, H, Card);
            var plain = Short(clip, ClipTranscoder.Probe(clip).Duration);
            Assert.Equal("top-left", Corner(OnProcessor(clip, plain, 1.2).Bgra, W, H), "the card as it was made");
            var cases = new (EditProject P, string Corner, string Name)[]
            {
                (plain with { FlipH = true }, "top-right", "flipped across"),
                (plain with { FlipV = true }, "bottom-left", "flipped down"),
                (plain with { FlipH = true, FlipV = true }, "bottom-right", "flipped both ways"),
                (plain with { Turn = 180 }, "bottom-right", "turned half round"),
                (plain with { Turn = 180, FlipH = true }, "bottom-left", "turned half round and flipped across"),
            };
            for (int n = 0; n < cases.Length; n++)
            {
                var (p, corner, name) = cases[n];
                Assert.True(!p.IsUnchanged && p.PlainTrim == null, $"{name}: an edit, and never a plain copy");
                Assert.Equal((W, H), p.OutputSize(W, H), $"{name}: the size stays");
                var saved = Saved(clip, p, Path.Combine(dir, $"flip-{n}.mp4"));
                Assert.Equal((W, H), (saved.W, saved.H), $"{name}: the saved clip's size");
                Assert.Equal(corner, Corner(saved.Bgra, W, H), $"{name}: the saved clip");
                Assert.Equal(corner, Corner(OnProcessor(clip, p, 1.2).Bgra, W, H), $"{name}: the processor's preview");
                Console.WriteLine($"TURN {name}: the white corner is {corner} in the saved clip and the processor's preview");
            }
            GpuPictureTests.WithGpu(gpu =>
            {
                foreach (var (p, corner, name) in cases)
                    Assert.Equal(corner, Corner(OnCard(gpu, clip, p, 1.2).Bgra, W, H), $"{name}: the card's preview");
                Console.WriteLine("TURN the card's preview shows the same five");
            });
        }
        finally
        {
            EditMaskTests.Remove(dir);
        }
    }

    [Test]
    public static void A_quarter_turn_swaps_the_saved_clips_width_and_height()
    {
        TestFfmpeg.Load();
        string dir = TestKit.Folder();
        try
        {
            string clip = EditMaskTests.Clip(dir, "card.mp4", W, H, Card);
            var plain = Short(clip, ClipTranscoder.Probe(clip).Duration);
            var cases = new (EditProject P, string Corner, string Name)[]
            {
                (plain with { Turn = 90 }, "top-right", "turned right"),
                (plain with { Turn = 270 }, "bottom-left", "turned left"),
                (plain with { Turn = 90, FlipH = true }, "bottom-right", "flipped across, then turned right"),
            };
            foreach (var (p, corner, name) in cases)
            {
                Assert.True(!p.IsUnchanged && p.PlainTrim == null, $"{name}: an edit, and never a plain copy");
                Assert.Equal((H, W), p.OutputSize(W, H), $"{name}: width and height change places");
                var saved = Saved(clip, p, Path.Combine(dir, $"turn-{p.Turn}-{p.FlipH}.mp4"));
                Assert.Equal((H, W), (saved.W, saved.H), $"{name}: the saved clip is {saved.W}x{saved.H}");
                Assert.Equal(corner, Corner(saved.Bgra, H, W), $"{name}: the saved clip");
                var shown = OnProcessor(clip, p, 1.2);
                Assert.Equal((H, W), (shown.W, shown.H), $"{name}: the processor's preview is as tall");
                Assert.Equal(corner, Corner(shown.Bgra, H, W), $"{name}: the processor's preview");
                Console.WriteLine($"TURN {name}: saved {saved.W}x{saved.H}, the white corner {corner} there and in the processor's preview");
            }
            GpuPictureTests.WithGpu(gpu =>
            {
                foreach (var (p, corner, name) in cases)
                    Assert.Equal(corner, Corner(OnCard(gpu, clip, p, 1.2).Bgra, H, W), $"{name}: the card's preview");
                Console.WriteLine("TURN the card's preview shows the same three, 360x640");
            });

            // A size asked for is the turned picture's short side, as a 9:16 frame's; an unturned clip's stays its height.
            var graph = EditGraph.Build(plain with { Turn = 90 }, H, W, 60, 1, new Dictionary<Guid, Overlay>());
            Assert.True(graph.Video.StartsWith("[vin]transpose=1[v0];[v0]trim="), $"the turn comes first: {graph.Video}");
            Assert.True(graph.WithOutput(180, 0).Video.EndsWith(",scale=180:-2:flags=bicubic[vout]"), "180 asked: 180 wide, the tall way");
            Assert.True(EditGraph.Build(plain, W, H, 60, 1, new Dictionary<Guid, Overlay>()).WithOutput(180, 0).Video.EndsWith(",scale=-2:180:flags=bicubic[vout]"), "unturned: 180 high");
            Assert.Equal("hflip,transpose=2", (plain with { Turn = 270, FlipH = true }).Turned.Filter, "mirrored first, then turned");
            Assert.Equal("hflip,vflip", (plain with { Turn = 180 }).Turned.Filter, "half round is both flips");
            Assert.True((EditProject.For(clip, 6) with { Turn = 180, FlipH = true, FlipV = true }).IsUnchanged, "half round and both flips is the clip as it was");
        }
        finally
        {
            EditMaskTests.Remove(dir);
        }
    }

    [Test]
    public static void Items_keep_their_place_on_the_turned_picture() => TestKit.OnSta(() => LanguageTests.WithLanguage("en", () =>
    {
        TestFfmpeg.Load();
        string dir = TestKit.Folder();
        try
        {
            string clip = EditMaskTests.Clip(dir, "card.mp4", W, H, Card);
            double length = ClipTranscoder.Probe(clip).Duration;
            // Turned right the card is 360x640, its white corner top-right. A red picture in a box near the top-left of that,
            // and a second part zoomed onto the top-right quarter.
            var red = new ImageItem(Id(1), 0, length, EditMaskTests.Png(dir, "red.png", 40, 40, System.Windows.Media.Colors.Red), new Rect(0.1, 0.1, 0.4, 0.2));
            var p = (EditProject.For(clip, length) with { Kept = [new ClipSpan(1, 1.5), new ClipSpan(3, 3.5) { Zoom = new Rect(0.5, 0, 0.5, 0.5) }], Turn = 90 }).With(red);
            var overlay = ItemRenderer.RenderPng(red, H, W, dir);
            // Its box is 144x128 from (36, 64) of the 360x640 frame; the square picture sits in its middle, 128 a side.
            Assert.True(overlay.X is >= 40 and <= 46 && overlay.Y is >= 60 and <= 66, $"its picture is drawn for the turned frame: {overlay.X},{overlay.Y}");
            var saved = Saved(clip, p, Path.Combine(dir, "items.mp4"), new Dictionary<Guid, Overlay> { [red.Id] = overlay });
            Assert.Equal((H, W), (saved.W, saved.H), "the saved clip is the turned size");
            Assert.True(Red(At(saved.Bgra, H, W, 0.3, 0.2)), $"the picture is in its box on the turned frame: {At(saved.Bgra, H, W, 0.3, 0.2)}");
            Assert.True(White(At(saved.Bgra, H, W, 0.875, 0.125)), "the white corner is top-right beside it");
            Assert.True(Blue(At(saved.Bgra, H, W, 0.3, 0.6)), "under the box the card is blue");

            // The zoomed part: the turned picture's top-right quarter fills the frame, so its top-right quarter is white and
            // the rest blue; the picture over it stays in its box.
            using (var grabber = new FrameGrabber(Path.Combine(dir, "items.mp4")))
            {
                var zoomed = grabber.Grab(0.75, H, exact: true)!;
                Assert.True(White(At(zoomed.Bgra, H, W, 0.75, 0.25)), $"zoomed onto the turned picture: {At(zoomed.Bgra, H, W, 0.75, 0.25)}");
                Assert.True(Blue(At(zoomed.Bgra, H, W, 0.25, 0.75)), $"and blue beside the corner: {At(zoomed.Bgra, H, W, 0.25, 0.75)}");
                Assert.True(Red(At(zoomed.Bgra, H, W, 0.3, 0.2)), "the picture over it did not move");
            }
            GpuPictureTests.WithGpu(gpu =>
            {
                var card = OnCard(gpu, clip, p, 3.25);
                Assert.True(White(At(card.Bgra, H, W, 0.75, 0.25)) && Blue(At(card.Bgra, H, W, 0.25, 0.75)), "the card zooms onto the same quarter");
                Console.WriteLine("TURN the card zooms onto the turned picture's quarter as the saved clip does");
            });
            Console.WriteLine($"TURN items: a picture at 0.1,0.1 of the turned frame is at {overlay.X},{overlay.Y} of {saved.W}x{saved.H}; the zoom is of the turned picture");

            // In the editor: the picture things are placed on is the turned one, and what hides a spot of the clip goes with it.
            var vm = new EditorViewModel(EditProject.For(clip, length).With(new BlurItem(Id(2), 0, length, new Rect(0, 0, 0.25, 0.25))),
                isPicture: false, EditorMode.Library, aspect: W / (double)H, 1, sourceWidth: W) { EditorLayout = EditorLook.Advanced };
            Rect Blur() => vm.Project.Items.OfType<BlurItem>().Single().Box;
            bool Near(Rect a, Rect b) => Math.Abs(a.X - b.X) < 1e-9 && Math.Abs(a.Y - b.Y) < 1e-9 && Math.Abs(a.Width - b.Width) < 1e-9 && Math.Abs(a.Height - b.Height) < 1e-9;
            string Shown(int w, int h) => Corner(OnProcessor(clip, vm.Project with { Items = [] }, 1.2).Bgra, w, h);
            vm.TurnCommand.Execute("right");
            Assert.Equal(90, vm.Project.Turn, "turned right");
            Assert.True(Math.Abs(vm.FrameAspect - H / (double)W) < 1e-9 && Math.Abs(vm.Aspect - H / (double)W) < 1e-9, "the editor's picture is the turned shape");
            Assert.True(Near(new Rect(0.75, 0, 0.25, 0.25), Blur()), $"the blurred box stays over the white corner: {Blur()}");
            Assert.Equal("top-right", Shown(H, W), "where the corner now is");
            vm.FlipCommand.Execute("h");
            Assert.True(Near(new Rect(0, 0, 0.25, 0.25), Blur()), $"flipped across as it is seen: the box goes with the corner: {Blur()}");
            Assert.Equal("top-left", Shown(H, W), "the picture on show is mirrored left to right");
            vm.TurnCommand.Execute("left");
            Assert.True(Near(new Rect(0, 0.75, 0.25, 0.25), Blur()), $"turned back left: {Blur()}");
            Assert.Equal("bottom-left", Shown(W, H), "the corner is under where it was");
            vm.UndoCommand.Execute(null);
            vm.UndoCommand.Execute(null);
            vm.UndoCommand.Execute(null);
            Assert.True(vm.Project.Turned.IsPlain && Near(new Rect(0, 0, 0.25, 0.25), Blur()), "each press is one step to undo");
            Assert.True(InspectorSections.For(InspectorPage.Part, false, InspectorTab.Zoom, partZoomed: true).SequenceEqual(["PartZoomSection", "ClipPictureSection"]),
                "the Video page's Zoom tab ends with the picture's section");
            Assert.True(!SimpleSheet.Sections(SimpleTool.Zoom, InspectorPage.Part).Contains("ClipPictureSection"), "Simple has no such section");

            // Playing on the processor: a quarter-turned picture is asked of the player in its turned shape and decoded
            // sideways (the same bytes); a turn while it plays starts the part again in the new shape, a flip does not.
            var session = new EditorUiTests.FakeSession();
            using var playback = new EditorPlayback(vm, _ => { }, _ => { }, session);
            vm.KeyCommand("Space");
            Assert.True(session.Playing && session.Widths[^1] == 1280 && !session.Sideways[^1], "as stored: 1280 wide");
            int starts = session.Starts.Count;
            vm.TurnCommand.Execute("right");
            Assert.True(session.Playing && session.Starts.Count == starts + 1 && session.Widths[^1] == 720 && session.Sideways[^1],
                $"turned while playing: started again, {session.Widths[^1]} wide, decoded sideways");
            vm.FlipCommand.Execute("v");
            Assert.True(session.Playing && session.Starts.Count == starts + 1, "a flip keeps the shape: it plays on");
        }
        finally
        {
            EditMaskTests.Remove(dir);
        }
    }));

    /// <summary>An edit with one of everything that changes the clip's own picture, and a text over it: two parts crossing.</summary>
    static EditProject Rich() =>
        (EditProject.For(@"C:\Clips\a.mp4", 10).SplitAt(5).WithParts([1], k => k with { Speed = 2, Zoom = new Rect(0.25, 0.25, 0.5, 0.5) })
            .WithTransition(0, TransitionKind.Fade).WithLook(ColourLook.Vivid)
            .With(new BlurItem(Id(1), 1, 4, new Rect(0.1, 0.2, 0.3, 0.2)))
            .With(new EffectItem(Id(2), 2, 3, EffectKind.Vignette))
            .With(new TextItem(Id(3), 1, 5, "Hi", new Rect(0.1, 0.1, 0.25, 0.1), "#FFFFFF", 0.05, TextEffect.Plain)))
        with { Adjust = new ColourAdjust(Brightness: 0.1) };

    static EditGraph Graph(EditProject p, int width = 1920, int height = 1080) =>
        EditGraph.Build(p, width, height, 60, 1, new Dictionary<Guid, Overlay> { [Id(3)] = new(@"C:\o\text.png", 192, 108) });

    // Written by the build before (1fe1624) from Rich(): the graph's picture and sound, the same edit on a 9:16 frame, an
    // untouched clip, and the look's text both previews are given.
    const string BeforeVideo = @"[vin]eq=brightness=0.03:contrast=1:saturation=1[v0];[v0]eq=saturation=1.35:contrast=1.08[v1];[v1]split[v2][v3];[v3]crop=576:216:192:216,format=yuv420p,boxblur=luma_radius=30:luma_power=2:chroma_radius=30:chroma_power=2[v4];[v2][v4]overlay=192:216:enable='between(t,1,4)'[v5];[v5]crop@zoom=w=iw:h=ih:x=0:y=0,scale=1920:1080[v6];[v6]vignette=angle=0.75:enable='between(t,2,3)'[v7];movie='C\:/o/text.png'[v8];[v7][v8]overlay=192:108:enable='between(t,1,5)'[v9];[v9]split=2[v10][v11];[v10]trim=start=0:end=5.3,setpts=(PTS-STARTPTS)/1[v12];[v11]trim=start=4.4:end=10,setpts=(PTS-STARTPTS)/2[v13];[v12]fps=60,settb=AVTB[v14];[v13]fps=60,settb=AVTB[v15];[v14][v15]xfade=transition=fade:duration=0.6:offset=4.7[v16];[v16]fps=60[vout]";
    const string BeforeAudio = @"[a0]asplit=2[s0][s1];[s0]atrim=start=0:end=5.3,asetpts=PTS-STARTPTS,volume=1[ap0];[s1]atrim=start=4.4:end=10,asetpts=PTS-STARTPTS,volume=1,atempo=2[ap1];[ap0][ap1]acrossfade=d=0.6:c1=tri:c2=tri[aout]";
    const string BeforeTall = @"[vin]eq=brightness=0.03:contrast=1:saturation=1[v0];[v0]eq=saturation=1.35:contrast=1.08[v1];[v1]crop=w='trunc(min(iw,ih*0.5625)/2)*2':h='trunc(min(ih,iw/0.5625)/2)*2':x='(iw-ow)*0.5':y='(ih-oh)/2',scale=1080:1920:flags=bicubic,setsar=1[v2];[v2]split[v3][v4];[v4]crop=324:384:108:384,format=yuv420p,boxblur=luma_radius=53:luma_power=2:chroma_radius=53:chroma_power=2[v5];[v3][v5]overlay=108:384:enable='between(t,1,4)'[v6];[v6]crop@zoom=w=iw:h=ih:x=0:y=0,scale=1080:1920[v7];[v7]vignette=angle=0.75:enable='between(t,2,3)'[v8];movie='C\:/o/text.png'[v9];[v8][v9]overlay=192:108:enable='between(t,1,5)'[v10];[v10]split=2[v11][v12];[v11]trim=start=0:end=5.3,setpts=(PTS-STARTPTS)/1[v13];[v12]trim=start=4.4:end=10,setpts=(PTS-STARTPTS)/2[v14];[v13]fps=60,settb=AVTB[v15];[v14]fps=60,settb=AVTB[v16];[v15][v16]xfade=transition=fade:duration=0.6:offset=4.7[v17];[v17]fps=60[vout]";
    const string BeforePlain = @"[vin]trim=start=0:end=10,setpts=(PTS-STARTPTS)/1,fps=60[vout]";
    const string BeforeLook = @"eq=brightness=0.03:contrast=1:saturation=1,eq=saturation=1.35:contrast=1.08";

    [Test]
    public static void No_flip_and_no_turn_write_what_they_always_did()
    {
        var rich = Rich();
        Assert.Equal(BeforeVideo, Graph(rich).Video, "the picture's graph, as the build before wrote it");
        Assert.Equal(BeforeAudio, Graph(rich).Audio, "the sound's graph");
        Assert.Equal(BeforeTall, Graph(rich with { Frame = new FrameLayout(FrameKind.Fill) }, 1080, 1920).Video, "on a 9:16 frame");
        Assert.Equal(BeforePlain, Graph(EditProject.For(@"C:\Clips\a.mp4", 10)).Video, "an untouched clip");
        Assert.Equal(BeforeVideo, Graph(rich with { FlipH = false, FlipV = false, Turn = 0 }).Video, "none said is none");
        foreach (string filter in new[] { "hflip", "vflip", "transpose" })
            Assert.True(!BeforeVideo.Contains(filter) && !BeforeTall.Contains(filter), $"nothing of it is written: {filter}");
        Assert.True(Graph(rich).Frame == null && Graph(rich).ZoomAt != null, "the zoom is still of the clip's own picture");
        Assert.True(rich.Turned.IsPlain && rich.Turned.Filter == null && rich.OutputSize(1920, 1080) == (1920, 1080), "an edit starts unturned, at the clip's size");
        Assert.True(EditProject.For(@"C:\Clips\a.mp4", 10).IsUnchanged && (EditProject.For(@"C:\Clips\a.mp4", 10) with { Kept = [new ClipSpan(2, 6)] }).PlainTrim != null, "untouched, and a trim alone still copies");

        // The processor's preview: the look's text and nothing before it; none at all for an untouched clip.
        Assert.Equal(BeforeLook, EditorPlayback.LookFor(rich, 2.5), "the processor's filter text");
        Assert.True(EditorPlayback.LookFor(EditProject.For(@"C:\Clips\a.mp4", 10), 2.5) == null, "no look: no filter at all");
        // The card's: the same recipe, its picture not turned (the first step is the one it always was).
        var recipe = EditorPlayback.RecipeOf(rich, 2.5, 16 / 9.0, false);
        Assert.Equal(BeforeLook, recipe.Look, "the card's look");
        Assert.True(recipe.Boxes!.SequenceEqual([new Rect(0.1, 0.2, 0.3, 0.2)]) && recipe.Area == new Rect(0, 0, 1, 1) && recipe.Effects!.Count == 1 && recipe.Layers == null,
            "its boxes, its area, its effect, no layers");
        Assert.True(recipe.Turn.IsPlain && recipe.Turn == default && PictureRecipe.Plain.Turn == default, "and no turn");
        Assert.Equal(new PictureRecipe("a", null, null), new PictureRecipe("a", null, null) { Turn = default }, "a recipe without one is the recipe it was");

        // Turned, the same edit writes the turn first and everything after it as before, a label later.
        string turned = Graph(rich with { Turn = 90 }, 1080, 1920).Video;
        Assert.True(turned.StartsWith("[vin]transpose=1[v0];[v0]eq=brightness=0.03:contrast=1:saturation=1[v1];"), $"the turn is the first filter: {turned[..80]}");
        Assert.Equal("transpose=1," + BeforeLook, EditorPlayback.LookFor(rich with { Turn = 90 }, 2.5), "and the processor's text starts with it");
        Assert.True(Graph(rich with { Turn = 90 }, 1080, 1920).Frame == (1080, 1920), "a turned picture's zoom is of the turned size");

        // A draft keeps them; one written before they were opens unturned.
        string dir = TestKit.Folder();
        try
        {
            string clip = Path.Combine(dir, "Sam game 2026-11-10.mp4"), drafts = Path.Combine(dir, "Drafts");
            File.WriteAllBytes(clip, new byte[1000]);
            EditDraft.Save(drafts, clip, EditProject.For(clip, 30) with { FlipH = true, Turn = 270 });
            var back = EditDraft.Load(drafts, clip, 30)!;
            Assert.True(back.FlipH && !back.FlipV && back.Turn == 270, "a draft keeps the flip and the turn");
            string file = Directory.GetFiles(drafts, "*.json").Single();
            string old = File.ReadAllText(file);
            foreach (string field in new[] { "FlipH", "FlipV", "Turn" })
                old = System.Text.RegularExpressions.Regex.Replace(old, $"\"{field}\"\\s*:\\s*[a-z0-9]+\\s*,?", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            Assert.True(!old.Contains("FlipH", StringComparison.OrdinalIgnoreCase) && !old.Contains("Turn\"", StringComparison.OrdinalIgnoreCase), "the fields are out of the old draft");
            File.WriteAllText(file, old);
            Assert.True(EditDraft.Load(drafts, clip, 30) is { FlipH: false, FlipV: false, Turn: 0 }, "a draft from before opens unturned");
        }
        finally
        {
            EditMaskTests.Remove(dir);
        }
    }
}
