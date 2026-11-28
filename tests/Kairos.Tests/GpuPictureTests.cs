using System.Windows;
using Kairos.Engine;
using Kairos.Engine.Edit;
using Kairos.Engine.Gpu;
using Kairos.Engine.Share;
using Kairos.Settings;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Kairos.Tests;

/// <summary>The picture on the graphics card, on real frames, against what FFmpeg gives. Skipped on a machine with no usable card.</summary>
public static class GpuPictureTests
{
    static string H264 => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Share", "clip-h264.mp4");

    static double Psnr(byte[] a, byte[] b)
    {
        long sum = 0, n = 0;
        for (int i = 0; i < a.Length; i += 4)
            for (int c = 0; c < 3; c++)
            {
                int d = a[i + c] - b[i + c];
                sum += d * d;
                n++;
            }
        return sum == 0 ? 99 : 10 * Math.Log10(255.0 * 255 * n / sum);
    }

    sealed class Target : IDisposable
    {
        public readonly ID3D11Texture2D Texture;
        public readonly ID3D11RenderTargetView View;
        public readonly int Width, Height;

        public Target(GpuDevice gpu, int width, int height)
        {
            (Width, Height) = (width, height);
            Texture = gpu.Device.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)width,
                Height = (uint)height,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.RenderTarget,
            });
            View = gpu.Device.CreateRenderTargetView(Texture);
        }

        public void Dispose()
        {
            View.Dispose();
            Texture.Dispose();
        }
    }

    internal static byte[] Draw(GpuDevice gpu, FrameTexture frame, PictureRecipe recipe, int w, int h, PictureCross? cross = null)
    {
        using var target = new Target(gpu, w, h);
        Assert.True(gpu.Renderer.Render(frame, recipe, target.View, w, h, cross), "drawn");
        return gpu.Renderer.Read(target.Texture, w, h);
    }

    internal static FrameTexture FrameAt(GpuDevice gpu, string clip, double at, bool software = false)
    {
        var info = ClipTranscoder.Probe(clip);
        using var playback = new ClipPlayback(clip, info.Width, info.Height, gpu: gpu, softwareDecode: software);
        playback.Seek(at);
        Assert.True(playback.NextPicture(), "a picture");
        return playback.CopyPicture((FrameTexture?)null);
    }

    /// <summary>The same picture the processor's way, with the best filters.</summary>
    static byte[] Reference(string clip, double at, int w, int h)
    {
        var info = ClipTranscoder.Probe(clip);
        using var playback = new ClipPlayback(clip, w, h);
        playback.Seek(at);
        playback.NextPicture();
        var bytes = new byte[w * h * 4];
        playback.CopyBest(bytes);
        return bytes;
    }

    internal static void WithGpu(Action<GpuDevice> test)
    {
        TestFfmpeg.Load();
        using var gpu = GpuDevice.Acquire();
        if (gpu != null)
            test(gpu);
        else
            Assert.Skip("no usable graphics card");
    }

    /// <summary>A file that does not open as a clip gives the card's use back: it was kept, so the device was never let go.</summary>
    [Test]
    public static void A_clip_that_does_not_open_gives_the_card_back() => WithGpu(gpu =>
    {
        string broken = Path.GetTempFileName(); // empty: no clip
        try
        {
            int before = gpu.Uses;
            foreach (var (name, open) in new (string, Action)[] { ("grabber", () => new FrameGrabber(broken, gpu).Dispose()),
                         ("player", () => new ClipPlayback(broken, 64, 64, gpu: gpu).Dispose()) })
            {
                bool refused = false;
                try
                {
                    open();
                }
                catch (ShareException)
                {
                    refused = true;
                }
                Assert.True(refused, $"{name}: an empty file is no clip");
                Assert.Equal(before, gpu.Uses, $"{name}: its use given back");
            }
        }
        finally
        {
            File.Delete(broken);
        }
    });

    [Test]
    public static void The_picture_matches_the_best_conversion_at_its_own_size_and_smaller()
    {
        WithGpu(gpu =>
        {
            var info = ClipTranscoder.Probe(H264);
            using var frame = FrameAt(gpu, H264, 1);
            double own = Psnr(Draw(gpu, frame, PictureRecipe.Plain, info.Width, info.Height), Reference(H264, 1, info.Width, info.Height));
            Assert.True(own > 30, $"its own size ({own:F1} dB)"); // a test pattern's pure colour edges: a real clip reaches 55
            int w = info.Width / 2 & ~1, h = info.Height / 2 & ~1;
            double half = Psnr(Draw(gpu, frame, PictureRecipe.Plain, w, h), Reference(H264, 1, w, h));
            Assert.True(half > 25, $"half size ({half:F1} dB)");
        });
    }

    [Test]
    public static void A_picture_the_card_did_not_decode_draws_the_same()
    {
        WithGpu(gpu =>
        {
            var info = ClipTranscoder.Probe(H264);
            using var hardware = FrameAt(gpu, H264, 1);
            using var software = FrameAt(gpu, H264, 1, software: true);
            Assert.Equal(Format.B8G8R8A8_UNorm, software.Format, "uploaded");
            double same = Psnr(Draw(gpu, hardware, PictureRecipe.Plain, info.Width, info.Height), Draw(gpu, software, PictureRecipe.Plain, info.Width, info.Height));
            Assert.True(same > 30, $"the same picture ({same:F1} dB)");
        });
    }

    [Test]
    public static void Every_look_on_the_card_matches_the_saved_clip()
    {
        WithGpu(gpu =>
        {
            var info = ClipTranscoder.Probe(H264);
            string dir = Path.Combine(Path.GetTempPath(), "kairos-gpu-looks", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                using var frame = FrameAt(gpu, H264, 1);
                var results = new List<string>();
                var plainPlan = EncoderPresets.Plan(VideoCodec.H264, QualityPreset.Ultra, info.Width, info.Height, 60, 22, 40, nvencAvailable: true);
                var plainGraph = EditGraph.Build(EditProject.For(H264, info.Duration) with { Look = ColourLook.None }, info.Width, info.Height, info.Fps, info.AudioStreams, new Dictionary<Guid, Overlay>());
                string plainSaved = EditExporter.Export(H264, Path.Combine(dir, "plain.mp4"), plainGraph, plainPlan, null, CancellationToken.None).Path;
                double plain = Psnr(Draw(gpu, frame, PictureRecipe.Plain, info.Width, info.Height), Reference(plainSaved, frame.Time, info.Width, info.Height));
                results.Add($"plain {plain:F1}");
                foreach (var look in Enum.GetValues<ColourLook>())
                {
                    if (look == ColourLook.None)
                        continue;
                    string text = ColourLooks.Filter(look, 1)!;
                    Assert.True(GpuLook.Parse(text) != null, $"{look} reads as steps");
                    var p = EditProject.For(H264, info.Duration) with { Look = look, LookStrength = 1 };
                    var graph = EditGraph.Build(p, info.Width, info.Height, info.Fps, info.AudioStreams, new Dictionary<Guid, Overlay>());
                    var plan = EncoderPresets.Plan(VideoCodec.H264, QualityPreset.Ultra, info.Width, info.Height, 60, 22, 40, nvencAvailable: true);
                    string saved = EditExporter.Export(H264, Path.Combine(dir, look + ".mp4"), graph, plan, null, CancellationToken.None).Path;
                    var onCard = Draw(gpu, frame, new PictureRecipe(text), info.Width, info.Height);
                    double close = Psnr(onCard, Reference(saved, frame.Time, info.Width, info.Height));
                    results.Add($"{look} {close:F1}");
                    if (look != ColourLook.Grain)
                        Assert.True(close > plain - 6, $"{look} against the saved clip: {string.Join(", ", results)}");
                }
                Console.WriteLine("LOOKS " + string.Join(", ", results));
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        });
    }

    [Test]
    public static void A_look_the_card_refuses_runs_on_the_processor_alone()
    {
        WithGpu(gpu =>
        {
            var info = ClipTranscoder.Probe(H264);
            using var frame = FrameAt(gpu, H264, 1);
            int w = info.Width, h = info.Height;
            const string look = "eq=saturation=0";
            var onCard = Draw(gpu, frame, new PictureRecipe(look), w, h);
            gpu.Renderer.RefusedForTest.Add("Eq");
            try
            {
                var there = Draw(gpu, frame, new PictureRecipe(look), w, h);
                Assert.True(Psnr(there, onCard) > 30, $"the same look ({Psnr(there, onCard):F1} dB)");
                var plain = Draw(gpu, frame, PictureRecipe.Plain, w, h);
                Assert.True(Psnr(plain, onCard) < 30, "and the look shows");
                var unknown = Draw(gpu, frame, new PictureRecipe("hflip"), w, h);
                Assert.True(Psnr(unknown, plain) < 40, "a filter the card has no step for runs too");
            }
            finally
            {
                gpu.Renderer.RefusedForTest.Clear();
            }
        });
    }

    [Test]
    public static void A_blurred_box_changes_only_its_box()
    {
        WithGpu(gpu =>
        {
            var info = ClipTranscoder.Probe(H264);
            using var frame = FrameAt(gpu, H264, 1);
            int w = info.Width, h = info.Height;
            var plain = Draw(gpu, frame, PictureRecipe.Plain, w, h);
            var box = new Rect(0.25, 0.25, 0.5, 0.5);
            var blurred = Draw(gpu, frame, new PictureRecipe(Boxes: [box]), w, h);
            long Difference(int x0, int y0, int x1, int y1)
            {
                long sum = 0;
                for (int y = y0; y < y1; y++)
                    for (int x = x0; x < x1; x++)
                        sum += Math.Abs(plain[(y * w + x) * 4 + 1] - blurred[(y * w + x) * 4 + 1]);
                return sum;
            }
            Assert.True(Difference(w / 3, h / 3, w * 2 / 3, h * 2 / 3) > 1000, "blurred inside");
            Assert.Equal(0L, Difference(0, 0, w, h / 5), "untouched above it");
        });
    }

    [Test]
    public static void A_zoomed_part_shows_that_area_at_full_size()
    {
        WithGpu(gpu =>
        {
            var info = ClipTranscoder.Probe(H264);
            using var frame = FrameAt(gpu, H264, 1);
            int w = info.Width, h = info.Height;
            var whole = Draw(gpu, frame, PictureRecipe.Plain, w, h);
            var zoomed = Draw(gpu, frame, new PictureRecipe(Area: new Rect(0.5, 0.5, 0.5, 0.5)), w, h);
            int Green(byte[] p, int x, int y) => p[(y * w + x) * 4 + 1];
            Assert.True(Math.Abs(Green(zoomed, w / 4, h / 4) - Green(whole, w * 5 / 8, h * 5 / 8)) < 40, "the area's middle");
        });
    }

    [Test]
    public static void Parts_meet_from_the_first_to_the_next()
    {
        WithGpu(gpu =>
        {
            var info = ClipTranscoder.Probe(H264);
            int w = info.Width, h = info.Height;
            using var a = FrameAt(gpu, H264, 0.5);
            using var b = FrameAt(gpu, H264, 3);
            var first = Draw(gpu, a, PictureRecipe.Plain, w, h);
            var next = Draw(gpu, b, PictureRecipe.Plain, w, h);
            foreach (var kind in new[] { TransitionKind.Fade, TransitionKind.FadeBlack, TransitionKind.Wipe, TransitionKind.Slide })
            {
                var start = Draw(gpu, a, PictureRecipe.Plain, w, h, new PictureCross(b, PictureRecipe.Plain, kind, 0, false));
                var end = Draw(gpu, a, PictureRecipe.Plain, w, h, new PictureCross(b, PictureRecipe.Plain, kind, 1, false));
                Assert.True(Psnr(start, first) > 40, $"{kind} starts on the first");
                Assert.True(Psnr(end, next) > 40, $"{kind} ends on the next");
            }
            // Through black half way, as the saved clip has it (FFmpeg's xfade fadeblack): the next at a third, none of the first.
            var half = Draw(gpu, a, PictureRecipe.Plain, w, h, new PictureCross(b, PictureRecipe.Plain, TransitionKind.FadeBlack, 0.5, false));
            var third = next.Select((v, i) => i % 4 == 3 ? v : (byte)Math.Round(v * 0.3418)).ToArray();
            Assert.True(MeanDiff(half, third) < 3, $"through black half way: the next at a third ({MeanDiff(half, third):F1} levels off)");
        });
    }

    /// <summary>A motion blur under both sides of a transition: the held other side never restarts this side's trail.</summary>
    [Test]
    public static void A_motion_blur_keeps_its_trail_through_a_transition()
    {
        WithGpu(gpu =>
        {
            var info = ClipTranscoder.Probe(H264);
            int w = info.Width, h = info.Height;
            var edit = EditProject.For(H264, info.Duration).With(new EffectItem(Guid.NewGuid(), 0.5, 2.5, EffectKind.MotionBlur));
            using var held = FrameAt(gpu, H264, 2.2);
            var heldRecipe = new PictureRecipe { Effects = Effects.Steps(edit, 2.2) };
            byte[] Run(bool blur, bool crossed)
            {
                gpu.Renderer.Trim(); // no trail from before
                byte[] last = [];
                for (int n = 0; n < 4; n++)
                {
                    double at = 1 + n / info.Fps;
                    using var frame = FrameAt(gpu, H264, at);
                    last = Draw(gpu, frame, blur ? new PictureRecipe { Effects = Effects.Steps(edit, at) } : PictureRecipe.Plain, w, h,
                        crossed ? new PictureCross(held, heldRecipe, TransitionKind.Fade, 0, false) : null);
                }
                return last;
            }
            byte[] alone = Run(blur: true, crossed: false), crossed = Run(blur: true, crossed: true), plain = Run(blur: false, crossed: false);
            Assert.True(MeanDiff(alone, plain) > 0.1, $"the blur shows ({MeanDiff(alone, plain):F2} levels)");
            Assert.True(MeanDiff(alone, crossed) < 0.05, $"the meeting's start shows this side with its trail, as without it ({MeanDiff(alone, crossed):F2} levels off)");
        });
    }

    /// <summary>How far apart two pictures are, in levels, on average.</summary>
    internal static double MeanDiff(byte[] a, byte[] b)
    {
        long sum = 0;
        for (int i = 0; i < a.Length; i += 4)
            sum += Math.Abs(a[i] - b[i]) + Math.Abs(a[i + 1] - b[i + 1]) + Math.Abs(a[i + 2] - b[i + 2]);
        return sum / (a.Length / 4 * 3.0);
    }

    /// <summary>
    /// Each effect drawn on the card against the card's plain picture run through the effect's own filter text (what the
    /// preview without a card shows, and the text the saved clip's is written from).
    /// </summary>
    [Test]
    public static void Each_effect_looks_the_same_on_the_card_as_in_the_filter()
    {
        WithGpu(gpu =>
        {
            var info = ClipTranscoder.Probe(H264);
            int w = info.Width, h = info.Height;
            using var frame = FrameAt(gpu, H264, 1);
            var plain = Draw(gpu, frame, PictureRecipe.Plain, w, h);
            var results = new List<string>();
            foreach (var kind in Enum.GetValues<EffectKind>().Where(k => !Effects.Moves(k) && k != EffectKind.MotionBlur))
            {
                var effect = new EffectItem(Guid.NewGuid(), 0.5, 2.5, kind);
                // A moment the effect does something at (a glitch is calm for some of its steps).
                double at = Enumerable.Range(0, 24).Select(k => 0.5 + (k + 0.5) / 12).First(t => kind != EffectKind.Glitch || Effects.ShiftAt(effect, t).R != 0);
                var p = EditProject.For(H264, info.Duration).With(effect);
                var steps = Effects.Steps(p, at);
                Assert.Equal(1, steps.Count, $"{kind}: one step for the card");
                var onCard = Draw(gpu, frame, new PictureRecipe { Effects = steps }, w, h);
                var filtered = (byte[])plain.Clone();
                using (var filter = new FrameFilter(w, h, Effects.StillFilter(p, at, w, h)))
                    filter.Apply(filtered);
                double off = MeanDiff(onCard, filtered), changed = MeanDiff(onCard, plain);
                results.Add($"{kind} {off:F1} (changes {changed:F1})");
                Assert.True(changed > 1, $"{kind} changes the card's picture: {string.Join(", ", results)}");
                Assert.True(off < 6, $"{kind} on the card against its filter: {string.Join(", ", results)}");
            }

            // A motion blur mixes pictures: four in a row, the card's kept trail against the filter's.
            var blur = new EffectItem(Guid.NewGuid(), 0.5, 2.5, EffectKind.MotionBlur);
            var edit = EditProject.For(H264, info.Duration).With(blur);
            using var mix = new FrameFilter(w, h, Effects.StillFilter(edit, 1, w, h));
            byte[] card = [], text = [], last = [];
            for (int n = 0; n < 4; n++)
            {
                double at = 1 + n / info.Fps;
                using var next = FrameAt(gpu, H264, at);
                last = Draw(gpu, next, PictureRecipe.Plain, w, h);
                text = (byte[])last.Clone();
                mix.Apply(text);
                card = Draw(gpu, next, new PictureRecipe { Effects = Effects.Steps(edit, at) }, w, h);
            }
            results.Add($"MotionBlur {MeanDiff(card, text):F1} (changes {MeanDiff(card, last):F1})");
            Console.WriteLine("EFFECTS " + string.Join(", ", results));
            Assert.True(MeanDiff(card, last) > 0.2, "the trail changes the card's picture: " + results[^1]);
            Assert.True(MeanDiff(card, text) < 14, "a motion blur on the card against its filter: " + results[^1]);
        });
    }

    [Test]
    public static void A_look_text_reads_as_steps_or_says_it_cannot()
    {
        Assert.Equal(0, GpuLook.Parse(null)!.Count, "no look");
        var steps = GpuLook.Parse("eq=saturation=1.35:contrast=1.08,colorbalance=rs=-0.05:bh=0.1")!;
        Assert.True(steps[0] is EqStep { Saturation: 1.35f, Contrast: 1.08f, Brightness: 0 }, "eq");
        Assert.True(steps[1] is BalanceStep b && b.Shadows[0] == -0.05f && b.Highlights[2] == 0.1f, "balance");
        Assert.True(GpuLook.Parse("vignette=0.5") == null, "a filter it does not know");
        var curve = GpuLook.Parse("curves=all='0/0.07 0.5/0.5 1/0.94'")![0] as CurveStep;
        Assert.Near(0.07, curve!.Table[0], 1e-3, "starts where told");
        Assert.Near(0.94, curve.Table[255], 1e-3, "ends where told");
        Assert.Near(0.5, curve.Table[128], 0.02, "passes through the middle");
    }
}
