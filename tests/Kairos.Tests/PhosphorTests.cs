using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Kairos.Ui;

namespace Kairos.Tests;

/// <summary>The editor's icons: Phosphor's own drawings, each one listed, drawn at its size, mirrored only when it points.</summary>
public static class PhosphorTests
{
    static string[] Listed() => File.ReadAllLines(EditorLayoutTests.SourceFile("Ui", "Icons", "phosphor-icons.txt"))
        .Select(line => line.Trim()).Where(line => line.Length > 0).ToArray();

    static bool InSquare(Rect r) => !r.IsEmpty && r.Width > 0 && r.Height > 0 && r.Left >= 0 && r.Top >= 0 && r.Right <= 256 && r.Bottom <= 256;

    [Test]
    public static void Every_listed_icon_has_its_geometry() => TestKit.OnSta(() =>
    {
        string[] names = Listed();
        // The listed icons come from Phosphor's own set; a few more are drawn in Phosphor.Drawn.cs until a real one replaces them.
        Assert.True(!Phosphor.DrawnNames.Intersect(names).Any(), "a drawn icon is not also listed (the listed one takes its place: delete the drawn one)");
        Assert.True(Phosphor.Names.Order().SequenceEqual(names.Concat(Phosphor.DrawnNames).Order()), "the icons made are the icons listed and the ones drawn");
        foreach (string name in Phosphor.Names)
        {
            var regular = Phosphor.Regular(name);
            Assert.True(InSquare(regular.Bounds), $"{name}: inside the 256 square ({regular.Bounds})");
            Assert.True(regular.IsFrozen && ReferenceEquals(regular, Phosphor.Regular(name)), $"{name}: parsed once and frozen");
            if (Phosphor.Back(name) is { } back)
                Assert.True(InSquare(back.Bounds) && back.IsFrozen, $"{name}: its back layer too ({back.Bounds})");
        }
        foreach (string name in new[] { "stack", "text-t", "scissors", "gauge" })
            Assert.True(Phosphor.Back(name) != null, $"{name} has a back layer");
    });

    [Test]
    public static void An_unknown_icon_names_itself() => TestKit.OnSta(() =>
    {
        try
        {
            Phosphor.Regular("no-such");
        }
        catch (KeyNotFoundException e)
        {
            Assert.True(e.Message.Contains("no-such", StringComparison.Ordinal), $"the message names it: {e.Message}");
            return;
        }
        throw new Exception("an unknown name throws");
    });

    [Test]
    public static void PhIcon_measures_to_its_size() => TestKit.OnSta(() =>
    {
        var icon = new PhIcon { Kind = "scissors", Size = 24 };
        icon.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Assert.Equal(new Size(24, 24), icon.DesiredSize, "the desired size");
    });

    [Test]
    public static void An_icon_takes_its_colour_from_its_parent() => TestKit.OnSta(() =>
    {
        var red = new SolidColorBrush(Colors.Red);
        var icon = new PhIcon { Kind = "closed-captioning", Size = 32 };
        byte[] pixels = EditorUiTests.Pixels(EditorUiTests.Shot(new ContentControl { Foreground = red, Content = icon }, 32, 32));
        Assert.True(ReferenceEquals(red, icon.Foreground), "the parent's brush");
        int i = Enumerable.Range(0, pixels.Length / 4).MaxBy(p => pixels[p * 4 + 3]) * 4;
        Assert.True(pixels[i + 3] > 200 && pixels[i + 2] == pixels[i + 3] && pixels[i + 1] == 0 && pixels[i] == 0, "drawn in red");
    });

    static byte[] InGrid(string kind, bool mirrors, FlowDirection flow, double size = 32)
    {
        var grid = new Grid { FlowDirection = flow };
        // Smoothed edges are not mirror-exact (up to 32 of 255 apart): whole pixels compare exactly.
        RenderOptions.SetEdgeMode(grid, EdgeMode.Aliased);
        grid.Children.Add(new PhIcon { Kind = kind, Size = size, Mirrors = mirrors, Foreground = Brushes.White });
        return EditorUiTests.Pixels(EditorUiTests.Shot(grid, 32, 32));
    }

    /// <summary>The box round the pixels drawn on.</summary>
    static Rect Painted(byte[] pixels, int width)
    {
        var drawn = Enumerable.Range(0, pixels.Length / 4).Where(p => pixels[p * 4 + 3] > 0).ToList();
        int left = drawn.Min(p => p % width), top = drawn.Min(p => p / width);
        return new Rect(left, top, drawn.Max(p => p % width) + 1 - left, drawn.Max(p => p / width) + 1 - top);
    }

    [Test]
    public static void A_small_icon_sits_in_the_middle_of_its_slot_both_ways() => TestKit.OnSta(() =>
    {
        // closed-captioning at 18 in a 32 square: its glyph's box, 7 in from each side.
        var glyph = Phosphor.Regular("closed-captioning").Bounds;
        glyph.Scale(18 / 256.0, 18 / 256.0);
        glyph.Offset(7, 7);
        byte[] ltr = InGrid("closed-captioning", false, FlowDirection.LeftToRight, 18);
        foreach (var (flow, pixels) in new[] { ("left-to-right", ltr), ("right-to-left", InGrid("closed-captioning", false, FlowDirection.RightToLeft, 18)) })
        {
            var painted = Painted(pixels, 32);
            Assert.True(Math.Abs(painted.Left - glyph.Left) <= 1 && Math.Abs(painted.Right - glyph.Right) <= 1
                && Math.Abs(painted.Top - glyph.Top) <= 1 && Math.Abs(painted.Bottom - glyph.Bottom) <= 1, $"{flow}: drawn at {painted}, centred is {glyph}");
            Assert.True(pixels.SequenceEqual(ltr), $"{flow}: the same pixels both ways");
        }
    });

    static byte[] Mirrored(byte[] pixels, int width)
    {
        var flipped = new byte[pixels.Length];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            int x = i / 4 % width, rowStart = i - x * 4;
            Array.Copy(pixels, i, flipped, rowStart + (width - 1 - x) * 4, 4);
        }
        return flipped;
    }

    [Test]
    public static void A_plain_icon_never_mirrors_and_a_pointing_one_does() => TestKit.OnSta(() =>
    {
        byte[] captions = InGrid("closed-captioning", false, FlowDirection.LeftToRight);
        Assert.True(!captions.SequenceEqual(Mirrored(captions, 32)), "closed-captioning is drawn, and a mirror of it would show");
        Assert.True(InGrid("closed-captioning", false, FlowDirection.RightToLeft).SequenceEqual(captions), "closed-captioning is the same in right-to-left");
        byte[] arrow = InGrid("arrow-left", true, FlowDirection.LeftToRight), arrowRtl = InGrid("arrow-left", true, FlowDirection.RightToLeft);
        Assert.True(!arrowRtl.SequenceEqual(arrow), "arrow-left turns in right-to-left");
        Assert.True(arrowRtl.SequenceEqual(Mirrored(arrow, 32)), "arrow-left in right-to-left is its left-to-right picture mirrored");
    });

    [Test]
    public static void Duotone_draws_the_back_layer_faintly() => TestKit.OnSta(() =>
    {
        const int size = 64;
        const double unit = 256.0 / size;
        var icon = new PhIcon { Kind = "stack", Weight = PhWeight.Duotone, Size = size, Foreground = Brushes.White };
        byte[] pixels = EditorUiTests.Pixels(EditorUiTests.Shot(icon, size, size));
        Geometry back = Phosphor.Back("stack")!, regular = Phosphor.Regular("stack");
        // The pixel with half a pixel round it, in the icon's 256 square: away from the edges' smoothing.
        IntersectionDetail Covers(Geometry g, int x, int y) =>
            g.FillContainsWithDetail(new RectangleGeometry(new Rect((x - 0.5) * unit, (y - 0.5) * unit, 2 * unit, 2 * unit)));
        var all = from y in Enumerable.Range(0, size) from x in Enumerable.Range(0, size) select (x, y);
        var backOnly = all.FirstOrDefault(p => Covers(back, p.x, p.y) == IntersectionDetail.FullyContains && Covers(regular, p.x, p.y) == IntersectionDetail.Empty, (x: -1, y: -1));
        Assert.True(backOnly.x >= 0, "stack has a pixel only its back layer covers");
        Assert.Near(51, pixels[(backOnly.y * size + backOnly.x) * 4 + 3], 12, $"the back layer at {backOnly}: white at 20 %");
        var line = all.FirstOrDefault(p => Covers(regular, p.x, p.y) == IntersectionDetail.FullyContains, (x: -1, y: -1));
        Assert.True(line.x >= 0 && pixels[(line.y * size + line.x) * 4 + 3] >= 250, $"the regular lines stay solid ({line})");
    });
}
