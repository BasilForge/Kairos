using System.Text.Json;
using System.Windows.Automation;
using System.Windows.Controls;
using Kairos.App;
using Kairos.Engine.Edit;
using Kairos.Engine.Gpu;
using Kairos.Engine.Share;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

/// <summary>The colours moved by hand: the three first sliders and temperature, tint, highlights, shadows and sharpness.</summary>
public static class ColourTests
{
    static readonly (string Name, Func<double, ColourAdjust> Of)[] New =
    [
        ("Temperature", v => new ColourAdjust(Temperature: v)), ("Tint", v => new ColourAdjust(Tint: v)), ("Highlights", v => new ColourAdjust(Highlights: v)),
        ("Shadows", v => new ColourAdjust(Shadows: v)), ("Sharpness", v => new ColourAdjust(Sharpness: v)),
    ];

    [Test]
    public static void An_untouched_adjust_writes_what_it_always_did()
    {
        Assert.Equal(null, ColourLooks.Filter(default), "nothing moved: no filter");
        const string old = "eq=brightness=0.06:contrast=1.15:saturation=0.8";
        Assert.Equal(old, ColourLooks.Filter(new ColourAdjust(0.2, 0.3, -0.2)), "the three first sliders alone: the text an older edit made");
        Assert.Equal("eq=brightness=0.15:contrast=1:saturation=1", ColourLooks.Filter(new ColourAdjust(0.5)), "one of the three: the three, as before");
        Assert.Equal("colorbalance=rm=0.125:bm=-0.125:rh=0.125:bh=-0.125", ColourLooks.Filter(new ColourAdjust(Temperature: 0.5)), "warmer alone: red up and blue down, no eq");
        Assert.Equal("colorbalance=gm=-0.1:gh=-0.1", ColourLooks.Filter(new ColourAdjust(Tint: 0.5)), "a tint: less green is magenta");
        Assert.Equal("curves=all='0/0 0.25/0.25 0.5/0.5 0.75/0.825 1/1'", ColourLooks.Filter(new ColourAdjust(Highlights: 0.5)), "the curve's bright quarter");
        Assert.Equal("curves=all='0/0 0.25/0.1 0.5/0.5 0.75/0.75 1/1'", ColourLooks.Filter(new ColourAdjust(Shadows: -1)), "its dark quarter");
        Assert.Equal("unsharp=5:5:0.6:5:5:0", ColourLooks.Filter(new ColourAdjust(Sharpness: 0.5)), "sharper");
        Assert.Equal(old + ",colorbalance=rm=0.05:gm=0.04:bm=-0.05:rh=0.05:gh=0.04:bh=-0.05,curves=all='0/0 0.25/0.28 0.5/0.5 0.75/0.735 1/1',unsharp=5:5:-0.24:5:5:0",
            ColourLooks.Filter(new ColourAdjust(0.2, 0.3, -0.2, 0.2, -0.2, -0.1, 0.2, -0.2)), "all eight: the old text first, one balance, one curve, then the sharpening");
        foreach (var (name, of) in New)
            foreach (double v in new[] { -1, -0.3, 0.3, 1 })
                Assert.True(GpuLook.Parse(ColourLooks.Filter(of(v))) is { Count: 1 }, $"{name} {v}: one step the card knows");

        var p = EditProject.For(@"C:\Clips\a.mp4", 30) with { Adjust = new ColourAdjust(Shadows: 0.5), Look = ColourLook.Mono, LookStrength = 1 };
        Assert.Equal("curves=all='0/0 0.25/0.325 0.5/0.5 0.75/0.75 1/1',hue=s=0", p.ColourAt(1), "the hand-moved colours, then the look");
        Assert.True(!(p with { Look = ColourLook.None }).IsUnchanged && (p with { Look = ColourLook.None }).PlainTrim == null, "a new slider alone is an edit, and not a plain copy");
    }

    const int W = 100, H = 36;
    static readonly byte[] Greys = [20, 70, 128, 180, 235];

    /// <summary>Five grey bands, dark to bright, each 20 wide.</summary>
    static byte[] Bands()
    {
        var p = new byte[W * H * 4];
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                int i = (y * W + x) * 4;
                p[i] = p[i + 1] = p[i + 2] = Greys[x / 20];
                p[i + 3] = 255;
            }
        return p;
    }

    static byte[] Run(ColourAdjust a)
    {
        var p = Bands();
        using var filter = new FrameFilter(W, H, ColourLooks.Filter(a));
        filter.Apply(p);
        return p;
    }

    /// <summary>A band's middle (away from its edges), as blue, green, red.</summary>
    static (double B, double G, double R) Band(byte[] p, int band)
    {
        double b = 0, g = 0, r = 0;
        int n = 0;
        for (int y = 8; y < H - 8; y++)
            for (int x = band * 20 + 7; x < band * 20 + 13; x++, n++)
            {
                int i = (y * W + x) * 4;
                b += p[i];
                g += p[i + 1];
                r += p[i + 2];
            }
        return (b / n, g / n, r / n);
    }

    static string Said(byte[] p) => string.Join(" ", Enumerable.Range(0, 5).Select(k => Band(p, k)).Select(c => $"{c.R:F0}/{c.G:F0}/{c.B:F0}"));

    [Test]
    public static void Each_new_slider_changes_the_picture_its_way()
    {
        TestFfmpeg.Load();
        var plain = Run(new ColourAdjust(Brightness: 1e-9)); // through the same conversions, nothing moved
        string was = Said(plain);

        // Warmer: red over blue on every tone but the darkest; cooler the other way; the green stays.
        var warm = Run(new ColourAdjust(Temperature: 1));
        var cool = Run(new ColourAdjust(Temperature: -1));
        foreach (int band in new[] { 1, 2, 3 })
        {
            var (w, c, o) = (Band(warm, band), Band(cool, band), Band(plain, band));
            Assert.True(w.R > o.R + 8 && w.B < o.B - 8 && Math.Abs(w.G - o.G) < 3, $"warmer, band {band}: {Said(warm)} (plain {was})");
            Assert.True(c.R < o.R - 8 && c.B > o.B + 8 && Math.Abs(c.G - o.G) < 3, $"cooler, band {band}: {Said(cool)} (plain {was})");
        }
        Assert.True(Math.Abs(Band(warm, 0).R - Band(plain, 0).R) < 3 && Math.Abs(Band(cool, 0).B - Band(plain, 0).B) < 3, $"the darkest stays as dark: {Said(warm)} {Said(cool)}");

        // A tint: towards magenta takes green away, towards green adds it.
        var magenta = Run(new ColourAdjust(Tint: 1));
        var green = Run(new ColourAdjust(Tint: -1));
        foreach (int band in new[] { 1, 2, 3 })
        {
            Assert.True(Band(magenta, band).G < Band(plain, band).G - 8 && Math.Abs(Band(magenta, band).R - Band(plain, band).R) < 3, $"magenta, band {band}: {Said(magenta)} (plain {was})");
            Assert.True(Band(green, band).G > Band(plain, band).G + 8, $"green, band {band}: {Said(green)} (plain {was})");
        }

        // Shadows lift only the dark half, highlights move only the bright half.
        var lifted = Run(new ColourAdjust(Shadows: 1));
        var crushed = Run(new ColourAdjust(Shadows: -0.3));
        Assert.True(Band(lifted, 0).G > Band(plain, 0).G + 8 && Band(lifted, 1).G > Band(plain, 1).G + 20, $"shadows up: {Said(lifted)} (plain {was})");
        Assert.True(Math.Abs(Band(lifted, 4).G - Band(plain, 4).G) < 3 && Math.Abs(Band(lifted, 3).G - Band(plain, 3).G) < 3 && Math.Abs(Band(lifted, 2).G - Band(plain, 2).G) < 3,
            $"shadows up leave the middle and the bright half: {Said(lifted)} (plain {was})");
        Assert.True(Band(crushed, 1).G < Band(plain, 1).G - 5, $"shadows down: {Said(crushed)} (plain {was})");
        var dimmed = Run(new ColourAdjust(Highlights: -1));
        var brighter = Run(new ColourAdjust(Highlights: 0.3));
        Assert.True(Band(dimmed, 3).G < Band(plain, 3).G - 20 && Band(dimmed, 4).G < Band(plain, 4).G - 5, $"highlights down: {Said(dimmed)} (plain {was})");
        Assert.True(Math.Abs(Band(dimmed, 0).G - Band(plain, 0).G) < 3 && Math.Abs(Band(dimmed, 1).G - Band(plain, 1).G) < 3 && Math.Abs(Band(dimmed, 2).G - Band(plain, 2).G) < 3,
            $"highlights down leave the middle and the dark half: {Said(dimmed)} (plain {was})");
        Assert.True(Band(brighter, 3).G > Band(plain, 3).G + 5, $"highlights up: {Said(brighter)} (plain {was})");

        // Sharper: more contrast across an edge (it overshoots on both sides); softer: less of a step.
        static (int Reach, int Step) Edge(byte[] p)
        {
            int row = (H / 2 * W) * 4, lo = 255, hi = 0;
            for (int x = 32; x < 48; x++) // around the edge between the second and the third band
            {
                lo = Math.Min(lo, p[row + x * 4 + 1]);
                hi = Math.Max(hi, p[row + x * 4 + 1]);
            }
            return (hi - lo, p[row + 40 * 4 + 1] - p[row + 39 * 4 + 1]);
        }
        var (reach, step) = Edge(plain);
        var sharp = Edge(Run(new ColourAdjust(Sharpness: 1)));
        var soft = Edge(Run(new ColourAdjust(Sharpness: -1)));
        Assert.True(sharp.Reach > reach + 10 && sharp.Step > step + 10, $"sharper: {sharp} against {(reach, step)}");
        Assert.True(soft.Step < step - 10, $"softer: {soft} against {(reach, step)}");
        Assert.True(Math.Abs(Band(Run(new ColourAdjust(Sharpness: 1)), 2).G - Band(plain, 2).G) < 2, "away from an edge nothing changes");
    }

    [Test]
    public static void The_card_and_the_filter_agree_on_every_slider()
    {
        GpuPictureTests.WithGpu(gpu =>
        {
            string clip = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Share", "clip-h264.mp4");
            var info = ClipTranscoder.Probe(clip);
            int w = info.Width, h = info.Height;
            using var frame = GpuPictureTests.FrameAt(gpu, clip, 1);
            var plain = GpuPictureTests.Draw(gpu, frame, PictureRecipe.Plain, w, h);
            var results = new List<string>();
            foreach (var (name, of) in New)
                foreach (double v in new[] { -0.7, 0.7 })
                {
                    string text = ColourLooks.Filter(of(v))!;
                    var onCard = GpuPictureTests.Draw(gpu, frame, new PictureRecipe(text), w, h);
                    var filtered = (byte[])plain.Clone();
                    using (var filter = new FrameFilter(w, h, text))
                        filter.Apply(filtered);
                    double off = GpuPictureTests.MeanDiff(onCard, filtered), changed = GpuPictureTests.MeanDiff(onCard, plain);
                    results.Add($"{name} {v:+0.0;-0.0} {off:F1} (changes {changed:F1})");
                    Assert.True(changed > 0.5, $"{name} {v} changes the card's picture: {string.Join(", ", results)}");
                    Assert.True(off < 4, $"{name} {v} on the card against its filter: {string.Join(", ", results)}");
                }
            Console.WriteLine("SLIDERS " + string.Join(", ", results));
        });
    }

    [Test]
    public static void The_new_sliders_round_trip_in_a_draft()
    {
        var p = EditProject.For(@"C:\Clips\a.mp4", 30) with { Adjust = new ColourAdjust(0.1, -0.2, 0.3, 0.4, -0.5, 0.6, -0.7, 0.8) };
        var back = JsonSerializer.Deserialize<EditProject>(JsonSerializer.Serialize(p, EditDraft.Options), EditDraft.Options)!;
        Assert.Equal(p.Adjust, back.Adjust, "the eight values as they were");
        var old = JsonSerializer.Deserialize<ColourAdjust>("{\"Brightness\":0.1,\"Contrast\":-0.2,\"Saturation\":0.3}", EditDraft.Options);
        Assert.Equal(new ColourAdjust(0.1, -0.2, 0.3), old, "a draft from before them: the three it has, the rest untouched");
        Assert.Equal("eq=brightness=0.03:contrast=0.9:saturation=1.3", ColourLooks.Filter(old), "and it reads as it did");
    }

    [Test]
    public static void The_colour_section_has_the_eight_sliders_in_advanced_and_the_three_in_simple() => TestKit.OnSta(() =>
    {
        SectionStackTests.Theme();
        var vm = new EditorViewModel(EditProject.For(@"C:\Clips\a.mp4", 30), isPicture: false, EditorMode.Library, aspect: 16 / 9.0, 3);
        List<Slider> Shown() => [.. SectionStackTests.Under<Slider>(SectionStackTests.Made(vm, "ClipColourSection")).Where(s => s.ActualWidth > 0 && !FitPanel.IsLeftOut(s))];
        string[] three = ["editor.brightness", "editor.contrast", "editor.saturation"];
        string[] five = ["editor.temperature", "editor.tint", "editor.highlights", "editor.shadows", "editor.sharpness"];

        var sliders = Shown();
        Assert.Equal(string.Join(",", three.Concat(five).Select(Text.Get)), string.Join(",", sliders.Select(AutomationProperties.GetName)), "Advanced: the three, then the five");
        Assert.True(sliders.All(s => s.Minimum == -1 && s.Maximum == 1 && s.Value == 0), "each from -1 to 1, in the middle");
        Assert.True(!vm.HasAdjust, "nothing to reset yet");
        sliders[3].Value = 0.3;
        sliders[3].Value = 0.5;
        sliders[7].Value = -0.25;
        Assert.Equal(new ColourAdjust(Temperature: 0.5, Sharpness: -0.25), vm.Project.Adjust, "what the sliders say");
        Assert.Equal("+50,-25,0", string.Join(",", vm.TemperatureLabel, vm.SharpnessLabel, vm.TintLabel), "the numbers beside them");
        Assert.True(vm.HasAdjust, "the reset shows");
        vm.UndoCommand.Execute(null);
        Assert.Equal(default(ColourAdjust), vm.Project.Adjust, "the colour sliders' moves are one step to undo, as the three always were");
        vm.RedoCommand.Execute(null);
        vm.ResetColoursCommand.Execute(null);
        Assert.Equal(default(ColourAdjust), vm.Project.Adjust, "Reset puts all eight back");

        vm.Highlights = 0.4;
        vm.EditorLayout = EditorLook.Simple;
        Assert.Equal(string.Join(",", three.Select(Text.Get)), string.Join(",", Shown().Select(AutomationProperties.GetName)), "Simple keeps its three");
        Assert.True(vm.HasAdjust, "and its reset still clears what Advanced set");

        foreach (var language in Text.Languages)
            LanguageTests.WithLanguage(language.Code, () =>
            {
                var words = three.Concat(five).Select(Text.Get).ToList();
                Assert.True(words.All(w => w.Length > 0 && !w.StartsWith("editor.", StringComparison.Ordinal)) && words.Distinct().Count() == 8, language.Code + ": " + string.Join(" | ", words));
            });
    });
}
