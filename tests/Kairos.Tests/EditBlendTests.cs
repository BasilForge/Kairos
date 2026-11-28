using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Kairos.Engine.Edit;
using Kairos.Engine.Gpu;
using Kairos.Ui.Edit;
using TextEffect = Kairos.Engine.Edit.TextEffect;

namespace Kairos.Tests;

/// <summary>
/// Blends (Screen, Multiply, Add, Overlay) on what is drawn over the picture: the formulas, real exports read back, the
/// graphics card's step, and the page. Its pictures and clips are made here; no window is shown, nothing is heard.
/// </summary>
public static class EditBlendTests
{
    const int W = 640, H = 360;

    static readonly Blend[] Blends = [Blend.Screen, Blend.Multiply, Blend.Add, Blend.Overlay];

    /// <summary>The greys of the picture under (three bands across) and of the layer over it (three bands down).</summary>
    static readonly byte[] Under = [0x40, 0x80, 0xC0], Over = [0x30, 0x90, 0xE0];

    const string Greys = "drawbox=w=iw:h=ih:color=0x404040:t=fill,drawbox=x=iw/3:w=iw/3:h=ih:color=0x808080:t=fill,drawbox=x=2*iw/3:w=iw/3:h=ih:color=0xC0C0C0:t=fill";
    const string Colours = "drawbox=w=iw:h=ih:color=0xC04020:t=fill,drawbox=x=iw/3:w=iw/3:h=ih:color=0x20A040:t=fill,drawbox=x=2*iw/3:w=iw/3:h=ih:color=0x3060C0:t=fill";

    static Guid Id(int n) => new($"00000000-0000-0000-0000-{n:D12}");

    static Color Grey(byte level, byte alpha = 255) => Color.FromArgb(alpha, level, level, level);

    /// <summary>A picture's bytes (BGRA, its colours times its alpha as the card's layers hold them), each pixel from <paramref name="at"/>.</summary>
    static byte[] Bgra(int w, int h, Func<int, int, Color> at, bool premultiplied = true)
    {
        var pixels = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                var c = at(x, y);
                int i = (y * w + x) * 4, share = premultiplied ? c.A : 255;
                (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = ((byte)(c.B * share / 255), (byte)(c.G * share / 255), (byte)(c.R * share / 255), c.A);
            }
        return pixels;
    }

    static string Png(string dir, string name, int w, int h, Func<int, int, Color> at)
    {
        string path = Path.Combine(dir, name);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, Bgra(w, h, at, premultiplied: false), w * 4)));
        using var file = File.Create(path);
        encoder.Save(file);
        return path;
    }

    static int Off((int R, int G, int B) got, int r, int g, int b) => Math.Max(Math.Abs(got.R - r), Math.Max(Math.Abs(got.G - g), Math.Abs(got.B - b)));

    static int Off((int R, int G, int B) got, (int R, int G, int B) want) => Off(got, want.R, want.G, want.B);

    /// <summary>A colour mixed with a layer's by a blend, as much as the layer shows.</summary>
    static (int R, int G, int B) Mixed(Blend blend, (int R, int G, int B) under, Color over, double shows = 1)
    {
        int One(int u, byte o) => (int)Math.Round(u + (Blending.Mix(blend, (byte)u, o) - u) * shows);
        return (One(under.R, over.R), One(under.G, over.G), One(under.B, over.B));
    }

    [Test]
    public static void Each_blend_mixes_as_its_formula_says_in_the_saved_clip()
    {
        TestFfmpeg.Load();
        // The formulas, on a colour's 8 bits.
        Assert.True(Blending.Mix(Blend.Normal, 10, 200) == 200 && Blending.Mix(Blend.Screen, 128, 128) == 192 && Blending.Mix(Blend.Multiply, 128, 128) == 64,
            "normal covers, screen lightens, multiply darkens");
        Assert.True(Blending.Mix(Blend.Add, 200, 100) == 255 && Blending.Mix(Blend.Add, 20, 30) == 50, "add stops at white");
        Assert.True(Blending.Mix(Blend.Overlay, 64, 128) == 64 && Blending.Mix(Blend.Overlay, 192, 128) == 193, "overlay multiplies on the dark and screens on the light");
        Assert.True(Blending.Mix(Blend.Screen, 77, 0) == 77 && Blending.Mix(Blend.Add, 77, 0) == 77 && Blending.Mix(Blend.Multiply, 77, 255) == 77, "black, black and white change nothing");

        string dir = TestKit.Folder();
        try
        {
            // Three greys across under a picture of three greys down, 512x288 from (64, 36): each of the layer's lies over each of
            // the clip's. One picture for each blend, one after another.
            string greys = EditMaskTests.Clip(dir, "greys.mp4", W, H, Greys);
            string card = Png(dir, "card.png", 512, 288, (_, y) => Grey(Over[y / 96]));
            var p = EditProject.For(greys, 6);
            for (int m = 0; m < Blends.Length; m++)
                p = p.With(new ImageItem(Guid.NewGuid(), m * 1.5 + 0.2, m * 1.5 + 1.2, card, new Rect(0.1, 0.1, 0.8, 0.8)) { Blend = Blends[m] });
            string plain = EditMaskTests.Save(greys, EditProject.For(greys, 6), Path.Combine(dir, "plain.mp4"));
            string saved = EditMaskTests.Save(greys, p, Path.Combine(dir, "blended.mp4"));
            for (int m = 0; m < Blends.Length; m++)
            {
                double at = m * 1.5 + 0.7;
                int worst = 0;
                for (int u = 0; u < 3; u++)
                    for (int o = 0; o < 3; o++)
                    {
                        int x = 106 + u * 213, y = 84 + o * 96;
                        var under = EditMaskTests.Saved(plain, at, x, y);
                        Assert.True(Off(under, Under[u], Under[u], Under[u]) <= 6, $"the clip's grey at {x},{y}: {under}");
                        var got = EditMaskTests.Saved(saved, at, x, y);
                        int off = Off(got, Mixed(Blends[m], under, Grey(Over[o])));
                        worst = Math.Max(worst, off);
                        Assert.True(off <= 4, $"{Blends[m]}, {under} under {Over[o]}: the saved clip has {got}, the formula {Mixed(Blends[m], under, Grey(Over[o]))}");
                    }
                Console.WriteLine($"BLEND saved {Blends[m]}: nine greys, the furthest {worst} from the formula");
            }
            // Between two of them nothing is laid: the clip's own grey.
            Assert.True(Off(EditMaskTests.Saved(saved, 1.45, 319, 180), EditMaskTests.Saved(plain, 1.45, 319, 180)) <= 2, "between two layers the picture is the clip's");
        }
        finally
        {
            EditMaskTests.Remove(dir);
        }
    }

    [Test]
    public static void The_card_mixes_the_same() => TestKit.OnSta(() => GpuPictureTests.WithGpu(gpu =>
    {
        const int w = 320, h = 180;
        using var under = FrameTexture.Bgra(gpu, w, h);
        under.Fill(Bgra(w, h, (x, _) => Grey(Under[x * 3 / w])));
        using var over = FrameTexture.Bgra(gpu, 96, 96);
        over.Fill(Bgra(96, 96, (_, y) => Grey(Over[y / 32])));
        (int R, int G, int B) At(byte[] bgra, int x, int y) => (bgra[(y * w + x) * 4 + 2], bgra[(y * w + x) * 4 + 1], bgra[(y * w + x) * 4]);
        byte[] Drawn(params PictureLayer[] layers) => GpuPictureTests.Draw(gpu, under, new PictureRecipe { Layers = layers }, w, h);

        int passes = gpu.Renderer.LayerPasses;
        byte[] plain = GpuPictureTests.Draw(gpu, under, PictureRecipe.Plain, w, h);
        Assert.Equal(passes, gpu.Renderer.LayerPasses, "a picture without a blended item costs no step");
        Assert.True(plain.AsSpan().SequenceEqual(Drawn()), "an empty list of layers draws the same picture");
        Assert.Equal(passes, gpu.Renderer.LayerPasses, "and no step either");

        // The layer in a box of 256x144 from (32, 18): its three greys down over the picture's three across.
        var quad = new Rect(0.1, 0.1, 0.8, 0.8);
        foreach (var blend in Blends.Append(Blend.Normal))
        {
            byte[] drawn = Drawn(new PictureLayer(over, quad, 0, 1, blend));
            int worst = 0;
            for (int u = 0; u < 3; u++)
                for (int o = 0; o < 3; o++)
                {
                    int x = 53 + u * 107, y = 42 + o * 48;
                    int off = Off(At(drawn, x, y), Mixed(blend, (Under[u], Under[u], Under[u]), Grey(Over[o])));
                    worst = Math.Max(worst, off);
                    Assert.True(off <= 4, $"{blend}, {Under[u]} under {Over[o]}: the card has {At(drawn, x, y)}");
                }
            Console.WriteLine($"BLEND card {blend}: nine greys, the furthest {worst} from the formula");
            Assert.True(At(drawn, 5, 5) == At(plain, 5, 5) && At(drawn, 300, 170) == At(plain, 300, 170), $"{blend}: outside the layer's box the picture is untouched");
        }
        Assert.Equal(passes + 5, gpu.Renderer.LayerPasses, "one step for each layer drawn");

        // Half of it showing, by its opacity or by its own alpha: half way to the mix.
        byte[] half = Drawn(new PictureLayer(over, quad, 0, 0.5, Blend.Multiply));
        Assert.True(Off(At(half, 160, 90), Mixed(Blend.Multiply, (0x80, 0x80, 0x80), Grey(0x90), 0.5)) <= 4, $"half see-through: {At(half, 160, 90)}");
        using var thin = FrameTexture.Bgra(gpu, 96, 96);
        thin.Fill(Bgra(96, 96, (_, _) => Grey(0x90, 128)));
        byte[] soft = Drawn(new PictureLayer(thin, quad, 0, 1, Blend.Multiply));
        Assert.True(Off(At(soft, 160, 90), Mixed(Blend.Multiply, (0x80, 0x80, 0x80), Grey(0x90), 128 / 255.0)) <= 4, $"its own alpha: {At(soft, 160, 90)}");

        // Turned a quarter clockwise about its middle: what was on its left is on top. An 80 px square about (160, 90).
        using var sides = FrameTexture.Bgra(gpu, 96, 96);
        sides.Fill(Bgra(96, 96, (x, _) => x < 48 ? Colors.White : Colors.Black));
        var square = new Rect(120 / 320.0, 50 / 180.0, 80 / 320.0, 80 / 180.0);
        byte[] level = Drawn(new PictureLayer(sides, square, 0, 1, Blend.Normal)), turned = Drawn(new PictureLayer(sides, square, 90, 1, Blend.Normal));
        Assert.True(At(level, 140, 90).R > 250 && At(level, 180, 90).R < 5, "level: white on the left, black on the right");
        Assert.True(At(turned, 160, 70).R > 250 && At(turned, 160, 110).R < 5, $"turned: white on top ({At(turned, 160, 70)}), black below");

        // The editor's own layers: an item's drawing goes to the card once, and is placed by its pose each time after.
        string dir = TestKit.Folder();
        try
        {
            // A red picture in a box of 80x90 from (80, 45): it lies 80 px a side about (120, 90).
            string red = EditMaskTests.Png(dir, "red.png", 100, 100, Colors.Red);
            var item = new ImageItem(Guid.NewGuid(), 0, 30, red, new Rect(0.25, 0.25, 0.25, 0.5)) { Blend = Blend.Add };
            using var layers = new CardLayers(gpu);
            var made = layers.For([item], 1, w, h);
            Assert.True(made.Count == 1 && made[0] is { Blend: Blend.Add, Opacity: 1, Rotation: 0 }, "one layer, as the item is");
            Assert.Near(0.375, made[0].Quad.X + made[0].Quad.Width / 2, 1e-6, "about the item's middle");
            Assert.Near(0.5, made[0].Quad.Y + made[0].Quad.Height / 2, 1e-6, "about the item's middle, down");
            Assert.Equal(1, layers.Uploads, "drawn and sent once");
            byte[] added = GpuPictureTests.Draw(gpu, under, new PictureRecipe { Layers = made }, w, h);
            Assert.True(Off(At(added, 120, 90), 255, 0x80, 0x80) <= 4, $"red added to the grey under it: {At(added, 120, 90)}");
            Assert.True(At(added, 120, 20) == At(plain, 120, 20) && At(added, 200, 90) == At(plain, 200, 90), "beside it the picture is untouched");

            var again = layers.For([item], 2, w, h);
            Assert.True(layers.Uploads == 1 && ReferenceEquals(again[0].Texture, made[0].Texture), "the same drawing a moment later: nothing sent");
            var moved = item with { Box = new Rect(0.5, 0.25, 0.25, 0.5), Scale = 2, Rotation = 30, Opacity = 0.5 };
            var placed = layers.For([moved], 2, w, h);
            Assert.Equal(1, layers.Uploads, "moved, sized, turned and faded: the same drawing, only its place changes");
            Assert.True(placed[0] is { Rotation: 30, Opacity: 0.5 } && Math.Abs(placed[0].Quad.Width - 2 * made[0].Quad.Width) < 1e-6, "its pose on the layer");
            Assert.Near(0.625, placed[0].Quad.X + placed[0].Quad.Width / 2, 1e-6, "about its new middle");
            layers.For([moved with { Mask = MaskKind.Circle }], 2, w, h);
            Assert.Equal(2, layers.Uploads, "its drawing changed: sent again");
            Assert.Equal(0, layers.For([], 2, w, h).Count, "nothing blended: no layer");
        }
        finally
        {
            EditMaskTests.Remove(dir);
        }
    }));

    [Test]
    public static void Outside_the_layers_own_shape_the_picture_is_untouched()
    {
        TestFfmpeg.Load();
        string dir = TestKit.Folder();
        try
        {
            // Three colours across: 0xC04020 to 213, 0x20A040 to 426, 0x3060C0 after.
            string colours = EditMaskTests.Clip(dir, "colours.mp4", W, H, Colours), red = EditMaskTests.Clip(dir, "red.mp4", 160, 90, EditMaskTests.Red);
            string grey = Png(dir, "grey.png", 180, 180, (_, _) => Grey(0x80));
            // A grey picture cut to a circle, screened: 180 px a side from (230, 90), the circle about (320, 180).
            var circle = new ImageItem(Guid.NewGuid(), 0, 6, grey, new Rect(230.0 / W, 0.25, 180.0 / W, 0.5)) { Mask = MaskKind.Circle, Blend = Blend.Screen };
            // The same picture multiplied, half see-through by keys (the graph fades it): 100 px a side from (20, 20).
            var faint = new ImageItem(Guid.NewGuid(), 0, 6, grey, new Rect(20.0 / W, 20.0 / H, 100.0 / W, 100.0 / H)) { Blend = Blend.Multiply }
                .WithKey(new PoseKey(0, KeyProp.Opacity, 0.5)).WithKey(new PoseKey(5, KeyProp.Opacity, 0.5));
            // A red video added: 160x90 from (460, 20).
            var video = new VideoItem(Guid.NewGuid(), 0, 6, red, 0, new Rect(460.0 / W, 20.0 / H, 0.25, 0.25)) { Blend = Blend.Add };
            // A white rectangle's line added, 18 px thick: its left side is about x = 461, from 216 to 324 down; nothing is drawn inside it.
            var line = new ShapeItem(Guid.NewGuid(), 0, 6, ShapeKind.Rectangle, new Point(0.72, 0.6), new Point(0.95, 0.9), "#FFFFFF", 0.05) { Blend = Blend.Add };
            string plain = EditMaskTests.Save(colours, EditProject.For(colours, 6), Path.Combine(dir, "plain.mp4"));
            string saved = EditMaskTests.Save(colours, EditProject.For(colours, 6).With(circle).With(faint).With(video).With(line), Path.Combine(dir, "blended.mp4"));
            (int R, int G, int B) Was(int x, int y) => EditMaskTests.Saved(plain, 2, x, y);
            (int R, int G, int B) Now(int x, int y) => EditMaskTests.Saved(saved, 2, x, y);

            Assert.True(Off(Now(320, 180), Mixed(Blend.Screen, Was(320, 180), Grey(0x80))) <= 6, $"inside the circle the grey is screened on: {Now(320, 180)} over {Was(320, 180)}");
            Assert.True(Off(Now(70, 70), Mixed(Blend.Multiply, Was(70, 70), Grey(0x80), 0.5)) <= 6, $"half see-through: half way to the mix ({Now(70, 70)} over {Was(70, 70)})");
            var lit = Now(540, 65);
            Assert.True(lit.R > 245 && Math.Abs(lit.G - Was(540, 65).G) <= 8 && Math.Abs(lit.B - Was(540, 65).B) <= 8, $"the video's red is added: {lit} over {Was(540, 65)}");
            Assert.True(Off(Now(461, 270), 255, 255, 255) <= 6, $"on the rectangle's line: white ({Now(461, 270)})");

            var outside = new (int X, int Y, string Where)[]
            {
                (234, 94, "in the circle's box, outside the circle"), (406, 266, "in the circle's other corner"), (534, 270, "inside the rectangle, where nothing is drawn"),
                (30, 300, "far from all of them"), (320, 330, "under the circle"), (600, 160, "beside the video"), (150, 70, "beside the faint one"),
            };
            int worst = 0;
            foreach (var (x, y, where) in outside)
            {
                worst = Math.Max(worst, Off(Now(x, y), Was(x, y)));
                Assert.True(Off(Now(x, y), Was(x, y)) <= 2, $"{where} ({x},{y}): {Now(x, y)}, without the layers {Was(x, y)}");
            }
            Console.WriteLine($"BLEND outside the layers' shapes: seven places, the furthest {worst} from the clip saved without them");
        }
        finally
        {
            EditMaskTests.Remove(dir);
        }
    }

    /// <summary>What <see cref="Laid"/> wrote in the build before blends (HEAD e21387a).</summary>
    const string Before = @"movie='C\:/o/text.png'[v0];[vin][v0]overlay=192:108:enable='between(t,1,5)'[v1];movie='C\:/o/coming.png',format=rgba,loop=loop=-1:size=1,setpts=(N/30+2)/TB,trim=start=2:end=6,fade=t=in:st=2:d=0.4:alpha=1,fade=t=out:st=5.6:d=0.4:alpha=1[v2];[v1][v2]overlay=x='768-115.2*clip((t-5.6)/0.4,0,1)':y='108':eval=frame:eof_action=pass:enable='between(t,2,5)+between(t,5,6)'[v3];movie='C\:/o/shape.png'[v4];[v3][v4]overlay=1340:104:enable='between(t,0,4)'[v5];movie='C\:/o/keyed.png',format=rgba,loop=loop=-1:size=1,setpts=(N/60+1)/TB,trim=start=1:end=4[v6];[v5][v6]overlay=x='384+1920*((if(lt(t,3),0+0.3*(clip((t-1)/2,0,1)),0.3)))-overlay_w/2':y='540+1080*((if(lt(t,3),0+0.1*(clip((t-1)/2,0,1)),0.1)))-overlay_h/2':eval=frame:eof_action=pass:enable='between(t,1,4)'[v7];movie='C\:/Clips/spin.gif',format=rgba,scale=480:270:force_original_aspect_ratio=decrease,loop=loop=-1:size=32767,setpts=PTS-STARTPTS+2/TB,trim=end=7[v8];[v7][v8]overlay=x='1152+(480-overlay_w)/2':y='432+(270-overlay_h)/2':eof_action=pass:enable='between(t,2,5)+between(t,5,6)'[v9];movie='C\:/Clips/spin.gif',format=rgba,scale=384:216:force_original_aspect_ratio=decrease,loop=loop=-1:size=32767,setpts=PTS-STARTPTS+2/TB,trim=end=7,rotate=a='(20)*PI/180':ow='hypot(iw,ih)':oh=ow:c=black@0[v10];[v9][v10]overlay=x='384-overlay_w/2':y='864-overlay_h/2':eval=frame:eof_action=pass:enable='between(t,2,5)+between(t,5,6)'[v11];movie='C\:/Clips/over.mp4',setpts=PTS+(0.5)/TB,trim=end=4,scale=480:270:force_original_aspect_ratio=decrease[v12];[v11][v12]overlay=x='960+(480-overlay_w)/2':y='756+(270-overlay_h)/2':eof_action=repeat:enable='between(t,1,4)'[v13];movie='C\:/Clips/over.mp4',setpts=PTS+(3)/TB,trim=end=8,scale=576:324:force_original_aspect_ratio=decrease,format=rgba,colorchannelmixer=aa=0.5[v14];[v13][v14]overlay=x='1632-overlay_w/2':y='810-overlay_h/2':eval=frame:eof_action=repeat:enable='between(t,3,5)+between(t,5,8)'[v15];[v15]split=2[v16][v17];[v16]trim=start=0:end=5,setpts=(PTS-STARTPTS)/1[v18];[v17]trim=start=5:end=10,setpts=(PTS-STARTPTS)/2[v19];[v18][v19]concat=n=2:v=1:a=0,fps=60[vout]";

    /// <summary>
    /// An edit with one of everything that is laid over the picture, as graph text: a text, a text that fades in and slides
    /// out, a shape, a picture with keys, an animated GIF at rest and one turned, a video at rest and one half see-through;
    /// <paramref name="look"/> changes each before it is put in (none: as they were before blends).
    /// </summary>
    static string Laid(Func<EditItem, EditItem>? look = null)
    {
        look ??= item => item;
        var text = look(new TextItem(Id(1), 1, 5, "Hi", new Rect(0.1, 0.1, 0.25, 0.1), "#FFFFFF", 0.05, TextEffect.Plain));
        var coming = look(new TextItem(Id(2), 2, 6, "Go", new Rect(0.4, 0.1, 0.25, 0.1), "#FFFFFF", 0.05, TextEffect.Box) { In = TextMotion.Fade, Out = TextMotion.Side });
        var shape = look(new ShapeItem(Id(3), 0, 4, ShapeKind.Rectangle, new Point(0.7, 0.1), new Point(0.9, 0.3), "#FF5A5A", 0.01));
        var keyed = look(new ImageItem(Id(4), 1, 4, @"C:\Clips\logo.png", new Rect(0.1, 0.4, 0.2, 0.2))
            .WithKey(new PoseKey(0, KeyProp.Position, 0, 0, Ease.Linear)).WithKey(new PoseKey(2, KeyProp.Position, 0.3, 0.1)));
        var gif = look(new ImageItem(Id(5), 2, 6, @"C:\Clips\spin.gif", new Rect(0.6, 0.4, 0.25, 0.25)));
        var turning = look(new ImageItem(Id(6), 2, 6, @"C:\Clips\spin.gif", new Rect(0.1, 0.7, 0.2, 0.2)) with { Rotation = 20 });
        var video = look(new VideoItem(Id(7), 1, 4, @"C:\Clips\over.mp4", 0.5, new Rect(0.5, 0.7, 0.25, 0.25)));
        var faded = look(new VideoItem(Id(8), 3, 8, @"C:\Clips\over.mp4", 0, new Rect(0.7, 0.6, 0.3, 0.3)) with { Opacity = 0.5 });
        var pngs = new Dictionary<Guid, Overlay>
        {
            [text.Id] = new(@"C:\o\text.png", 192, 108),
            [coming.Id] = new(@"C:\o\coming.png", 768, 108),
            [shape.Id] = new(@"C:\o\shape.png", 1340, 104),
            [keyed.Id] = new(@"C:\o\keyed.png", 0, 0) { Middle = new Point(384, 540) },
            [gif.Id] = new(@"C:\Clips\spin.gif", 0, 0) { Animated = true },
            [turning.Id] = new(@"C:\Clips\spin.gif", 0, 0) { Animated = true },
        };
        var p = EditProject.For(@"C:\Clips\a.mp4", 10).SplitAt(5).WithParts([1], k => k with { Speed = 2 })
            .With(text).With(coming).With(shape).With(keyed).With(gif).With(turning).With(video).With(faded);
        return EditGraph.Build(p, 1920, 1080, 60, 1, pngs).Video;
    }

    [Test]
    public static void Normal_writes_what_it_always_did()
    {
        Assert.Equal(Before, Laid(), "texts, a shape, pictures, GIFs and videos without a blend: the graph text of the build before");
        Assert.Equal(Before, Laid(item => item with { Blend = Blend.Normal }), "Normal is no blend");
        Assert.True(new TextItem(Id(1), 0, 1, "a", new Rect(0, 0, 1, 1), "#FFFFFF", 0.05, TextEffect.Plain).Blend == Blend.Normal
            && new VideoItem(Id(2), 0, 1, "a.mp4", 0, new Rect(0, 0, 1, 1)).Blend == Blend.Normal, "an item starts with none");
        foreach (string filter in new[] { "gbrap", "gbrp", "blend=", "colorchannelmixer=aa=0:", "overlay=0:0", "crop=" })
            Assert.True(!Before.Contains(filter), $"without a blend nothing of it is written: {filter}");

        // With one: each of the eight is laid on a see-through copy of the frame in RGB, mixed there, and the mix laid over the
        // frame, for its own time alone. A GIF and a video at rest take only their boxes; a picture whose size is not told
        // (these) and one that moves, turns or fades take the whole frame.
        string screened = Laid(item => item with { Blend = Blend.Screen });
        Assert.Equal(8, Regex.Matches(screened, Regex.Escape("blend=c0_mode=screen:c1_mode=screen:c2_mode=screen:c3_mode=multiply:enable='")).Count, "each is mixed, its alpha kept");
        Assert.Equal(8, Regex.Matches(screened, Regex.Escape("format=gbrap,split[")).Count, "the frame under each goes to RGB once");
        Assert.Equal(8, Regex.Matches(screened, Regex.Escape("':format=gbrp[")).Count, "each is laid as it always was, on the see-through copy");
        Assert.Equal(2, Regex.Matches(screened, Regex.Escape("]crop=")).Count, "the GIF and the video at rest: their own parts of the frame");
        Assert.True(screened.StartsWith(@"movie='C\:/o/text.png'[v0];[vin]split[v2][v3];[v3]format=gbrap,split[v4][v5];[v5]colorchannelmixer=aa=0:enable='between(t,1,5)'[v6];"
            + @"[v6][v0]overlay=192:108:enable='between(t,1,5)':format=gbrp[v7];[v4][v7]blend=c0_mode=screen:c1_mode=screen:c2_mode=screen:c3_mode=multiply:enable='between(t,1,5)'[v8];"
            + @"[v2][v8]overlay=0:0:enable='between(t,1,5)'[v1];", StringComparison.Ordinal),
            "a text's chain: " + screened[..Math.Min(400, screened.Length)]);
        Assert.True(Blends.Select(Blending.FilterMode).SequenceEqual(["screen", "multiply", "addition", "overlay"]), "the blends' names in the filter");

        // One blended item changes its own chain alone: all before it is as it was.
        string one = Laid(item => item is VideoItem { Opacity: 1 } ? item with { Blend = Blend.Add } : item);
        string until = Before[..Before.IndexOf("[v11][v12]overlay", StringComparison.Ordinal)];
        Assert.True(one.StartsWith(until, StringComparison.Ordinal) && Regex.Matches(one, "c0_mode=addition").Count == 1 && Regex.Matches(one, "gbrap").Count == 1, "only the blended video's chain changes");

        // The card: an edit without a blended item asks it for no layer.
        var p = EditProject.For(@"C:\Clips\a.mp4", 10).With(new ImageItem(Id(1), 0, 5, @"C:\Clips\logo.png", new Rect(0.1, 0.1, 0.2, 0.2)));
        Assert.True(EditorPlayback.RecipeOf(p, 1, 16 / 9.0, false).Layers == null, "no layers in the recipe");

        // A draft keeps it; one from before blends opens as it was.
        string dir = TestKit.Folder();
        try
        {
            string clip = Path.Combine(dir, "Sam game 2026-11-10.mp4"), drafts = Path.Combine(dir, "Drafts");
            File.WriteAllBytes(clip, new byte[1000]);
            var image = new ImageItem(Guid.NewGuid(), 1, 4, @"C:\Clips\logo.png", new Rect(0.1, 0.1, 0.2, 0.2)) { Blend = Blend.Overlay };
            var text = new TextItem(Guid.NewGuid(), 0, 2, "Hi", new Rect(0.1, 0.5, 0.25, 0.1), "#FFFFFF", 0.05, TextEffect.Plain) { Blend = Blend.Multiply };
            var plain = new ShapeItem(Guid.NewGuid(), 0, 4, ShapeKind.Rectangle, new Point(0.7, 0.1), new Point(0.9, 0.3), "#FF5A5A", 0.01);
            EditDraft.Save(drafts, clip, EditProject.For(clip, 30).With(image).With(text).With(plain));
            string file = Directory.GetFiles(drafts, "*.json").Single();
            var back = EditDraft.Load(drafts, clip, 30);
            Assert.True(back is { Items.Count: 3 } && back.Items[0].Blend == Blend.Overlay && back.Items[1].Blend == Blend.Multiply && back.Items[2].Blend == Blend.Normal, "read back with their blends");
            string written = File.ReadAllText(file);
            string old = Regex.Replace(written, "\"blend\":[^,}]*,?", "").Replace(",}", "}");
            Assert.True(written.Contains("\"blend\"") && !old.Contains("\"blend\""), "the field is written, and taken out for the old draft");
            File.WriteAllText(file, old);
            var before = EditDraft.Load(drafts, clip, 30);
            Assert.True(before is { Items.Count: 3 } && before.Items.All(i => i.Blend == Blend.Normal), "an old draft opens, nothing blended");
        }
        finally
        {
            EditMaskTests.Remove(dir);
        }
    }

    [Test]
    public static void Without_a_card_the_item_shows_normal_and_says_so() => TestKit.OnSta(() => LanguageTests.WithLanguage("en", () =>
    {
        string dir = TestKit.Folder();
        try
        {
            SectionStackTests.Theme();
            // Five red pictures in a row on a 640x360 preview, 64 px a side about (64 + 120 n, 180), each screened.
            string red = EditMaskTests.Png(dir, "red.png", 100, 100, Colors.Red);
            var pictures = Enumerable.Range(0, 5)
                .Select(n => new ImageItem(Guid.NewGuid(), 0, 30, red, new Rect((32 + 120 * n) / 640.0, 148 / 360.0, 0.1, 64 / 360.0)) { Blend = Blend.Screen }).ToList();
            var vm = new EditorViewModel(EditProject.For(@"C:\Clips\a.mp4", 30).With(pictures[0]), isPicture: false, EditorMode.Library, aspect: 16 / 9.0, audioStreams: 3);
            var canvas = new EditCanvas(vm);
            int Alpha(int n) => EditorUiTests.Pixels(EditorUiTests.Shot(canvas, W, H))[(180 * W + 64 + 120 * n) * 4 + 3];
            ImageItem Now(int n) => vm.Project.Items.OfType<ImageItem>().Single(i => i.Id == pictures[n].Id);
            string note = Kairos.App.Text.Get("editor.hint.blend");
            Visibility Note() => SectionStackTests.Under<TextBlock>(SectionStackTests.Made(vm, "BlendSection")).Single(t => t.Text == note).Visibility;

            // No card (the processor draws the preview): the canvas draws it as it would any other, and its section says so.
            vm.Select(pictures[0]);
            Assert.Equal("TransformSection,ImageSection,KeySection,MaskSection,BlendSection", string.Join(",", vm.PageSections), "a picture's page ends with its blend");
            Assert.True(!vm.CardMixes && canvas.ForCard().Count == 0 && Alpha(0) > 235, "without a card the item is drawn over the picture, as Normal");
            Assert.True(vm.ItemBlend == Blend.Screen && vm.ShowsBlendNote && Note() == Visibility.Visible, "and its section says the preview shows it so");
            var section = SectionStackTests.Made(vm, "BlendSection");
            var box = SectionStackTests.Under<ComboBox>(section).Single();
            Assert.True(System.Windows.Automation.AutomationProperties.GetName(box) == Kairos.App.Text.Get("editor.blend") && box.Items.Count == 5 && Equals(box.SelectedValue, Blend.Screen),
                "the five blends in a list, the item's chosen");

            // With one: the card mixes it into the picture, the canvas leaves it out, nothing to say.
            int told = 0;
            vm.BlendedMoved += () => told++;
            vm.CardMixes = true;
            Assert.True(told == 1 && canvas.ForCard().Single().Id == pictures[0].Id && Alpha(0) < 20, "with a card it goes to the card, and the canvas does not draw it");
            Assert.True(!vm.ShowsBlendNote && Note() == Visibility.Collapsed, "the note goes");
            // Dragged, the card gets it where it is held.
            Assert.True(canvas.Press(new Point(64, 180)), "held");
            canvas.Drag(new Point(104, 200));
            Assert.True(told == 2 && Math.Abs(((ImageItem)canvas.ForCard().Single()).Box.X - (32 + 40) / 640.0) < 1e-6, "while it is dragged the card draws it where it is held");
            canvas.Release(new Point(104, 200));
            Assert.True(told == 3 && Math.Abs(Now(0).Box.X - 72 / 640.0) < 1e-6 && canvas.ForCard().Single() == Now(0), "let go: it is there");
            vm.UndoCommand.Execute(null);

            // The card takes four at one time: a fifth is drawn by the canvas as Normal, with the note.
            var all = vm.Project;
            foreach (var picture in pictures.Skip(1))
                all = all.With(picture);
            vm.Apply(all);
            Assert.Equal(Blending.MostOnCard, canvas.ForCard().Count, "four go to the card");
            Assert.True(Alpha(1) < 20 && Alpha(3) < 20 && Alpha(4) > 235, "the fifth is drawn over the picture");
            vm.Select(Now(4));
            Assert.True(vm.ShowsBlendNote, "and its section says so");
            vm.Select(Now(1));
            Assert.True(!vm.ShowsBlendNote, "one the card mixes has nothing to say");

            // The list sets every chosen one's, as one step; Normal has no note, and under a blended one (the fourth) it is still the card's.
            vm.Select(Now(2), add: true);
            vm.ItemBlend = Blend.Multiply;
            Assert.True(Now(1).Blend == Blend.Multiply && Now(2).Blend == Blend.Multiply && Now(0).Blend == Blend.Screen, "both chosen ones change, no other");
            vm.ItemBlend = Blend.Normal;
            Assert.True(Now(1).Blend == Blend.Normal && !vm.ShowsBlendNote && canvas.ForCard().Select(i => i.Blend).SequenceEqual([Blend.Screen, Blend.Normal, Blend.Normal, Blend.Screen]) && Alpha(1) < 20,
                "Normal under a blended one: drawn by the card with it, no note");
            vm.Apply(vm.Project.With(Now(3) with { Blend = Blend.Normal }).With(Now(4) with { Blend = Blend.Normal }));
            Assert.True(canvas.ForCard().Single().Id == pictures[0].Id && Alpha(1) > 235 && Alpha(3) > 235, "with nothing blended above it: on the canvas");
            vm.UndoCommand.Execute(null);
            vm.UndoCommand.Execute(null);
            Assert.True(Now(1).Blend == Blend.Multiply && Now(2).Blend == Blend.Multiply, "one step to undo");

            // A 9:16 frame is put together by the page, not on the card: its blended items show as Normal, with the note.
            vm.Apply(vm.Project with { Frame = new FrameLayout(FrameKind.Fill) });
            Assert.True(canvas.ForCard().Count == 0 && vm.ShowsBlendNote, "in a 9:16 frame nothing goes to the card");
            vm.UndoCommand.Execute(null);
            vm.CardMixes = false;
            Assert.True(canvas.ForCard().Count == 0 && vm.ShowsBlendNote && Alpha(1) > 235, "the card gone: Normal again, with the note");

            // Simple has no such section; a screenshot's edit neither (it is saved as a picture, with no blends).
            vm.EditorLayout = EditorLook.Simple;
            Assert.True(!vm.SheetSections.Contains("BlendSection"), "Simple: no blend");
            var shot = new EditorViewModel(EditProject.For(@"C:\Clips\b.png", 0).With(pictures[0] with { End = 0 }), isPicture: true, EditorMode.Library, aspect: 2, audioStreams: 0);
            shot.EditorLayout = EditorLook.Advanced;
            shot.Select(shot.Project.Items[0]);
            Assert.True(shot.PageSections.Contains("ImageSection") && !shot.PageSections.Contains("BlendSection"), "a screenshot: no blend: " + string.Join(",", shot.PageSections));
        }
        finally
        {
            EditMaskTests.Remove(dir);
        }
    }));

    /// <summary>
    /// The preview mixes a blended item with what lies under it, as the saved clip does: the card gets every item from the
    /// bottom up to the top-most blended one. What is above stays on the canvas; more than the card takes show as Normal, with the note.
    /// </summary>
    [Test]
    public static void The_card_draws_all_that_lies_under_a_blended_item() => TestKit.OnSta(() => LanguageTests.WithLanguage("en", () =>
    {
        string dir = TestKit.Folder();
        try
        {
            SectionStackTests.Theme();
            // Red pictures in a row on a 640x360 preview, 64 px a side about (64 + 120 n, 180).
            string red = EditMaskTests.Png(dir, "red.png", 100, 100, Colors.Red);
            ImageItem Picture(int n, Blend blend = Blend.Normal) => new(Id(n + 1), 0, 30, red, new Rect((32 + 120 * n) / 640.0, 148 / 360.0, 0.1, 64 / 360.0)) { Blend = blend };
            (EditorViewModel Vm, EditCanvas Canvas) Editor(params EditItem[] items)
            {
                var p = EditProject.For(@"C:\Clips\a.mp4", 30);
                foreach (var item in items)
                    p = p.With(item);
                var vm = new EditorViewModel(p, isPicture: false, EditorMode.Library, aspect: 16 / 9.0, audioStreams: 3) { CardMixes = true };
                return (vm, new EditCanvas(vm));
            }
            string Card(EditCanvas canvas) => string.Join(",", canvas.ForCard().Select(i => $"{i.Id.ToString()[^1]}:{i.Blend}"));
            int Alpha(EditCanvas canvas, int x, int y = 180) => EditorUiTests.Pixels(EditorUiTests.Shot(canvas, W, H))[(y * W + x) * 4 + 3];

            // A title (Normal) under a light leak (Screen): both are the card's, the bottom one first.
            var title = Picture(0);
            var leak = Picture(1, Blend.Screen);
            var (vm, canvas) = Editor(title, leak);
            Assert.Equal("1:Normal,2:Screen", Card(canvas), "Normal under blended: the card gets both, bottom first");
            Assert.True(Alpha(canvas, 64) < 20 && Alpha(canvas, 184) < 20, "and the canvas draws neither");
            vm.Select(title);
            Assert.True(Alpha(canvas, 32) > 60 && Alpha(canvas, 64) < 20, "the chosen one's frame is still the canvas's");
            vm.Select(vm.Project.Items[1]);
            Assert.True(!vm.ShowsBlendNote, "the blend shows: nothing to say");

            // The title over the leak: the leak alone is mixed in, the title is drawn over it by the canvas.
            (vm, canvas) = Editor(leak, title);
            Assert.Equal("2:Screen", Card(canvas), "Normal over blended: the blended one alone");
            Assert.True(Alpha(canvas, 64) > 235 && Alpha(canvas, 184) < 20, "what is above it stays on the canvas");

            // Between two blended ones: all three, in order.
            (vm, canvas) = Editor(leak, title, Picture(2, Blend.Add));
            Assert.Equal("2:Screen,1:Normal,3:Add", Card(canvas), "up to the top-most blended one");

            // More under it than the card takes: it shows as Normal on the canvas, and its section says so.
            (vm, canvas) = Editor(Picture(0), Picture(1), Picture(2), Picture(3), Picture(4, Blend.Screen));
            Assert.Equal("", Card(canvas), "five do not fit the card's four: none goes");
            Assert.True(Alpha(canvas, 64 + 480) > 235 && Alpha(canvas, 64) > 235, "all are drawn by the canvas");
            vm.Select(vm.Project.Items[4]);
            Assert.True(vm.ShowsBlendNote, "and the blended one's section says the preview shows it as Normal");
            // A blended one low enough still goes, with what is under it.
            (vm, canvas) = Editor(Picture(0), Picture(1, Blend.Multiply), Picture(2), Picture(3), Picture(4, Blend.Screen));
            Assert.Equal("1:Normal,2:Multiply", Card(canvas), "the one that fits with all under it");
            vm.Select(vm.Project.Items[1]);
            Assert.True(!vm.ShowsBlendNote, "it is mixed: no note");
            vm.Select(vm.Project.Items[4]);
            Assert.True(vm.ShowsBlendNote && Alpha(canvas, 64 + 480) > 235, "the one past the card's four: Normal, with the note");

            // A text under the blended one is the card's too; while it is typed in, the card leaves it to the box it is typed in.
            var words = new TextItem(Id(7), 0, 30, "Hi", new Rect(0.1, 0.7, 0.25, 0.1), "#FFFFFF", 0.05, TextEffect.Plain);
            (vm, canvas) = Editor(words, leak);
            EditorUiTests.Shot(canvas, W, H);
            int told = 0;
            vm.BlendedMoved += () => told++;
            Assert.Equal("7:Normal,2:Screen", Card(canvas), "a text under it");
            Assert.True(!canvas.Press(new Point(0.1 * W + 60, 0.7 * H + 18), clicks: 2) && told == 1, "typed in: the card is told to draw again");
            Assert.Equal("2:Screen", Card(canvas), "without the text, which its box shows");
            canvas.CloseEditor();
            Assert.True(told == 2 && Card(canvas) == "7:Normal,2:Screen", "typed: the card draws it again");

            // Nothing blended: nothing is the card's (no layer, no texture, no pass).
            (vm, canvas) = Editor(Picture(0), Picture(1));
            Assert.True(canvas.ForCard().Count == 0 && Alpha(canvas, 64) > 235 && Alpha(canvas, 184) > 235, "no blended item: the canvas draws all, as it always did");
        }
        finally
        {
            EditMaskTests.Remove(dir);
        }
    }));

    /// <summary>
    /// A video's layer on the card is its reader's own picture, sent as it is (no drawing by the processor first), placed
    /// where the canvas would fit it; one with a mask is still drawn first.
    /// </summary>
    [Test]
    public static void A_videos_own_picture_goes_to_the_card_as_it_is() => TestKit.OnSta(() => GpuPictureTests.WithGpu(gpu =>
    {
        string dir = TestKit.Folder();
        try
        {
            // Red, 160x90, in a box that size from (320, 90) on a 640x360 picture; from 2 s a white square in its middle third and green over its top third.
            string red = EditMaskTests.Clip(dir, "red.mp4", 160, 90, EditMaskTests.Red + ":enable='lt(t,2)',drawbox=x=iw/3:y=ih/3:w=iw/3:h=ih/3:color=white:t=fill:enable='gte(t,2)',drawbox=w=iw:h=ih/3:color=lime:t=fill:enable='gte(t,2)'");
            var video = new VideoItem(Guid.NewGuid(), 0, 5, red, 0, new Rect(0.5, 0.25, 0.25, 0.25)) { Blend = Blend.Add };
            using var layers = new CardLayers(gpu);
            using var under = FrameTexture.Bgra(gpu, W, H);
            under.Fill(Bgra(W, H, (_, _) => Grey(0x40)));
            (int R, int G, int B) At(byte[] bgra, int x, int y) => (bgra[(y * W + x) * 4 + 2], bgra[(y * W + x) * 4 + 1], bgra[(y * W + x) * 4]);
            // Its reader never waits: asked until the picture for the moment has come (another than the last one given).
            BitmapSource? last = null;
            IReadOnlyList<PictureLayer> Layers(VideoItem item, double at)
            {
                for (int i = 0; i < 400; i++)
                {
                    if (OverVideo.FrameAt(item, at, new Size(160, 90)) is { } picture && !ReferenceEquals(picture, last))
                    {
                        last = picture;
                        return layers.For([item], at, W, H);
                    }
                    Thread.Sleep(25);
                }
                throw new InvalidOperationException($"no picture for {at}");
            }

            var first = Layers(video, 1);
            Assert.Equal(0, layers.Rendered, "its own picture is sent: the processor draws nothing first");
            Assert.True(first.Count == 1 && first[0] is { Blend: Blend.Add, Opacity: 1, Rotation: 0 } && first[0].Texture is { Width: 160, Height: 90 }, "one layer, the reader's picture at its own size");
            Assert.True(Math.Abs(first[0].Quad.X - 0.5) < 1e-6 && Math.Abs(first[0].Quad.Y - 0.25) < 1e-6 && Math.Abs(first[0].Quad.Width - 0.25) < 1e-6 && Math.Abs(first[0].Quad.Height - 0.25) < 1e-6,
                $"where the canvas fits it: {first[0].Quad}");
            byte[] drawn = GpuPictureTests.Draw(gpu, under, new PictureRecipe { Layers = first }, W, H);
            Assert.True(At(drawn, 400, 135).R > 240 && Math.Abs(At(drawn, 400, 135).G - 0x40) <= 8, $"its red added to the grey under it: {At(drawn, 400, 135)}");
            Assert.True(Off(At(drawn, 300, 135), 0x40, 0x40, 0x40) <= 2 && Off(At(drawn, 400, 200), 0x40, 0x40, 0x40) <= 2, "beside it the picture is untouched");
            var texture = first[0].Texture;
            var next = Layers(video, 1.5);
            Assert.True(layers.Rendered == 0 && ReferenceEquals(next[0].Texture, texture), "the next picture goes into the same texture, still not drawn first");

            // Twice as big and turned: the same picture, only its place changes.
            int sent = layers.Uploads;
            var posed = layers.For([video with { Scale = 2, Rotation = 30 }], 1.5, W, H);
            Assert.True(layers.Uploads == sent && Math.Abs(posed[0].Quad.Width - 0.5) < 1e-6 && Math.Abs(posed[0].Quad.X - 0.375) < 1e-6 && posed[0].Rotation == 30, $"posed about its middle: {posed[0].Quad}");

            // A colour removed (by its reader): what is gone adds nothing, what stays is whole.
            var keyed = Layers(video with { Key = new ColourKey("#00FF00") }, 3);
            drawn = GpuPictureTests.Draw(gpu, under, new PictureRecipe { Layers = keyed }, W, H);
            Assert.True(layers.Rendered == 0 && Off(At(drawn, 400, 100), 0x40, 0x40, 0x40) <= 6, $"the green is gone, the grey under it shows: {At(drawn, 400, 100)}");
            Assert.True(At(drawn, 400, 135) is { R: > 240, G: > 240, B: > 240 }, $"the white square is added whole: {At(drawn, 400, 135)}");

            // With a mask the canvas's own drawing is what the card gets, as before.
            layers.For([video with { Mask = MaskKind.Circle }], 3, W, H);
            Assert.Equal(1, layers.Rendered, "a masked one is drawn first");
        }
        finally
        {
            EditMaskTests.Remove(dir);
        }
    }));

    /// <summary>The graph of one item with a blend (and what it is laid from) on a 1920x1080 frame.</summary>
    static string GraphOf(EditItem item, Overlay? overlay) =>
        EditGraph.Build(EditProject.For(@"C:\Clips\a.mp4", 10).With(item), 1920, 1080, 60, 1, overlay == null ? new Dictionary<Guid, Overlay>() : new Dictionary<Guid, Overlay> { [item.Id] = overlay }).Video;

    [Test]
    public static void A_blended_item_at_rest_is_mixed_in_its_own_part_of_the_frame()
    {
        // A text's picture, 200x60 from (192, 108): its part is that and four pixels around, on even pixels.
        var text = new TextItem(Id(1), 1, 5, "Hi", new Rect(0.1, 0.1, 0.25, 0.1), "#FFFFFF", 0.05, TextEffect.Plain) { Blend = Blend.Screen };
        string still = GraphOf(text, new Overlay(@"C:\o\text.png", 192, 108) { Area = new Int32Rect(192, 108, 200, 60) });
        Assert.True(still.StartsWith(@"movie='C\:/o/text.png'[v0];[vin]split[v2][v3];[v3]crop=208:68:188:104,format=gbrap,split[v4][v5];[v5]colorchannelmixer=aa=0:enable='between(t,1,5)'[v6];"
            + @"[v6][v0]overlay=4:4:enable='between(t,1,5)':format=gbrp[v7];[v4][v7]blend=c0_mode=screen:c1_mode=screen:c2_mode=screen:c3_mode=multiply:enable='between(t,1,5)'[v8];"
            + @"[v2][v8]overlay=188:104:enable='between(t,1,5)'[v1];", StringComparison.Ordinal), "only its part goes to RGB, and the mix is laid back at the part's corner: " + still);
        // At the frame's corner the part stops at the frame; an odd place is taken from the even pixel before it.
        string corner = GraphOf(text, new Overlay(@"C:\o\text.png", 1, 0) { Area = new Int32Rect(1, 0, 201, 61) });
        Assert.True(corner.Contains("crop=206:66:0:0,") && corner.Contains("overlay=1:0:enable=") && corner.Contains("]overlay=0:0:enable="), "kept inside the frame: " + corner);
        // A picture as big as the frame, or one whose size nobody told: the whole frame, as it was.
        string whole = GraphOf(text, new Overlay(@"C:\o\text.png", 0, 0) { Area = new Int32Rect(0, 0, 1920, 1080) }), unknown = GraphOf(text, new Overlay(@"C:\o\text.png", 192, 108));
        Assert.True(!whole.Contains("crop=") && !unknown.Contains("crop=") && unknown.Contains("[v3]format=gbrap,split[") && unknown.Contains("overlay=192:108:enable="), "the whole frame: " + unknown);

        // A video and an animated GIF at rest: their boxes (480x270 from (960, 756); 480x270 from (1152, 432)).
        var video = new VideoItem(Id(2), 1, 4, @"C:\Clips\over.mp4", 0.5, new Rect(0.5, 0.7, 0.25, 0.25)) { Blend = Blend.Add };
        string over = GraphOf(video, null);
        Assert.True(over.Contains("crop=488:278:956:752,format=gbrap") && over.Contains("overlay=x='4+(480-overlay_w)/2':y='4+(270-overlay_h)/2':eof_action=repeat:enable='between(t,1,4)':format=gbrp")
            && over.Contains("overlay=956:752:enable='between(t,1,4)'["), "a video at rest: " + over);
        var gif = new ImageItem(Id(3), 2, 6, @"C:\Clips\spin.gif", new Rect(0.6, 0.4, 0.25, 0.25)) { Blend = Blend.Multiply };
        string spin = GraphOf(gif, new Overlay(@"C:\Clips\spin.gif", 0, 0) { Animated = true });
        Assert.True(spin.Contains("crop=488:278:1148:428,format=gbrap") && spin.Contains("overlay=x='4+(480-overlay_w)/2':y='4+(270-overlay_h)/2':eof_action=pass:"), "a GIF at rest: " + spin);

        // One that moves, turns or fades as it plays has no part of its own: the whole frame, for its time alone.
        var moving = new ImageItem(Id(4), 1, 4, @"C:\Clips\logo.png", new Rect(0.1, 0.4, 0.2, 0.2)) { Blend = Blend.Overlay }
            .WithKey(new PoseKey(0, KeyProp.Position, 0, 0, Ease.Linear)).WithKey(new PoseKey(2, KeyProp.Position, 0.3, 0.1));
        string moved = GraphOf(moving, new Overlay(@"C:\o\keyed.png", 0, 0) { Middle = new Point(384, 540), Area = new Int32Rect(284, 440, 200, 200) });
        Assert.True(!moved.Contains("crop=") && moved.Contains("c3_mode=multiply:enable='between(t,1,4)'[") && moved.Contains("]overlay=0:0:enable='between(t,1,4)'["), "a moving one: " + moved);
        string turning = GraphOf(video with { Rotation = 20 }, null);
        Assert.True(!turning.Contains("crop=") && turning.Contains("]overlay=0:0:enable='between(t,1,4)'["), "a turned video: " + turning);

        // A text typed or lit word by word: its pictures are laid one after another on ONE see-through copy, mixed once.
        var states = new Overlay(@"C:\o\w-0.png", 200, 100)
        {
            States = [(1, 2, @"C:\o\w-0.png", 200, 100), (2, 3.5, @"C:\o\w-1.png", 196, 100), (3.5, 5, @"C:\o\w-2.png", 190, 98)],
            Area = new Int32Rect(190, 98, 300, 64),
        };
        string words = GraphOf(text, states);
        Assert.True(Regex.Matches(words, "gbrap").Count == 1 && Regex.Matches(words, "c0_mode=screen").Count == 1 && Regex.Matches(words, "colorchannelmixer=aa=0").Count == 1,
            "three pictures, one copy of the frame and one mix: " + words);
        Assert.Equal(3, Regex.Matches(words, Regex.Escape(":format=gbrp[")).Count, "each laid on the copy");
        Assert.True(words.Contains("crop=308:72:186:94,") && words.Contains("overlay=14:6:enable='between(t,1,2)':format=gbrp") && words.Contains("overlay=10:6:enable='between(t,2,3.5)':format=gbrp")
            && words.Contains("overlay=4:4:enable='between(t,3.5,5)':format=gbrp") && words.Contains("]overlay=186:94:enable='between(t,1,5)'["), "each at its own place in the part, for its own time: " + words);
        // Without a blend the same text is laid as it always was.
        string plain = GraphOf(text with { Blend = Blend.Normal }, states);
        Assert.Equal(@"movie='C\:/o/w-0.png'[v0];[vin][v0]overlay=200:100:enable='between(t,1,2)'[v1];movie='C\:/o/w-1.png'[v2];[v1][v2]overlay=196:100:enable='between(t,2,3.5)'[v3];"
            + @"movie='C\:/o/w-2.png'[v4];[v3][v4]overlay=190:98:enable='between(t,3.5,5)'[v5];", plain[..plain.IndexOf("[v5]trim", StringComparison.Ordinal)], "Normal: no change");
    }

    /// <summary>
    /// A real save of a 640x360 clip with one small picture shown for half a second: its times without a blend, mixed on the
    /// whole frame (a picture whose size the graph is not told) and on its own part. The same pixels both ways.
    /// </summary>
    [Test]
    public static void A_small_blended_picture_is_saved_as_fast_as_its_size_allows()
    {
        TestFfmpeg.Load();
        string dir = TestKit.Folder();
        try
        {
            string greys = EditMaskTests.Clip(dir, "greys.mp4", W, H, Greys);
            var info = Kairos.Engine.Share.ClipTranscoder.Probe(greys);
            string card = Png(dir, "card.png", 64, 64, (_, _) => Grey(0x90));
            // 64 px a side from (288, 148), on the middle grey, from 1 s to 1.5 s.
            var small = new ImageItem(Guid.NewGuid(), 1, 1.5, card, new Rect(288.0 / W, 148.0 / H, 64.0 / W, 64.0 / H)) { Blend = Blend.Screen };
            Overlay? png = null;
            TestKit.OnSta(() => png = ItemRenderer.RenderPng(small, info.Width, info.Height, dir));
            var project = EditProject.For(greys, info.Duration);
            (string Path, long Ms) Timed(string name, EditProject p, Overlay overlay)
            {
                long best = long.MaxValue;
                string path = "";
                for (int n = 0; n < 2; n++) // the faster of two: the PC does other things too
                {
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    path = EditExportTests.Export(greys, p, Path.Combine(dir, $"{name}-{n}.mp4"), new Dictionary<Guid, Overlay> { [small.Id] = overlay }).Path;
                    best = Math.Min(best, watch.ElapsedMilliseconds);
                }
                return (path, best);
            }
            var normal = Timed("normal", project.With(small with { Blend = Blend.Normal }), png!);
            var whole = Timed("whole", project.With(small), png! with { Area = null });
            var part = Timed("part", project.With(small), png!);
            Console.WriteLine($"BLEND save {info.Width}x{info.Height}, {info.Fps:0.#} fps, {info.Duration:0.#} s, a 64 px picture screened for 0.5 s: "
                + $"not blended {normal.Ms} ms, mixed on the whole frame {whole.Ms} ms, on its own part {part.Ms} ms");

            var plain = EditMaskTests.Saved(normal.Path, 3, 320, 180);
            foreach (var (path, how) in new[] { (whole.Path, "the whole frame"), (part.Path, "its part") })
            {
                var lit = EditMaskTests.Saved(path, 1.25, 320, 180);
                Assert.True(Off(lit, Mixed(Blend.Screen, plain, Grey(0x90))) <= 4, $"{how}: the picture is screened on while it shows ({lit} over {plain})");
                Assert.True(Off(EditMaskTests.Saved(path, 1.25, 280, 180), plain) <= 2 && Off(EditMaskTests.Saved(path, 1.25, 320, 140), plain) <= 2, $"{how}: beside it the clip's own grey");
                Assert.True(Off(EditMaskTests.Saved(path, 3, 320, 180), plain) <= 2 && Off(EditMaskTests.Saved(path, 0.5, 320, 180), plain) <= 2, $"{how}: before and after it the clip's own grey");
            }
            foreach (var (x, y) in new[] { (320, 180), (289, 149), (350, 210), (288, 180), (351, 180) })
                Assert.True(Off(EditMaskTests.Saved(part.Path, 1.25, x, y), EditMaskTests.Saved(whole.Path, 1.25, x, y)) <= 2, $"at {x},{y} (its middle, corners and edges) both ways save the same pixel");
            // Not slower, a fifth allowed for what else the PC is doing (it is about a fifth faster on a quiet one).
            Assert.True(part.Ms <= whole.Ms * 1.2, $"mixing its own part is not slower than the whole frame: {part.Ms} ms, {whole.Ms} ms");
        }
        finally
        {
            EditMaskTests.Remove(dir);
        }
    }

    /// <summary>A thin arrow's head is the same share of the picture in the preview and in the export (no fixed pixel size).</summary>
    [Test]
    public static void A_thin_arrows_head_is_the_same_share_of_the_picture_at_any_size()
    {
        double Share(double width, double height)
        {
            double share = 0;
            TestKit.OnSta(() =>
            {
                var arrow = new ShapeItem(Guid.NewGuid(), 0, 5, ShapeKind.Arrow, new Point(0.2, 0.5), new Point(0.8, 0.5), "#FFFFFF", 0.003);
                var visual = new DrawingVisual();
                using (var dc = visual.RenderOpen())
                    ItemRenderer.Draw(dc, arrow, new Size(width, height));
                share = visual.ContentBounds.Height / height;
            });
            return share;
        }
        double preview = Share(960, 540), export = Share(2560, 1440);
        Assert.True(Math.Abs(preview - export) < 1e-3, $"the preview and the export draw the same head ({preview:F4} against {export:F4})");
    }
}
