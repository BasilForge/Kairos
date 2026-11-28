using System.Windows;
using Kairos.Engine.Edit;

namespace Kairos.Tests;

/// <summary>
/// Edits that use nothing of the Advanced page (no track, no key, no new motion) are written as the graph text they were
/// before it: the text below was taken from the build before the page's export changes.
/// </summary>
public static partial class EditGraphTests
{
    static Guid Id(int n) => new($"00000000-0000-0000-0000-{n:D12}");

    static readonly Rect Box = new(0.25, 0.4, 0.5, 0.1);

    static (string Name, EditGraph Graph)[] Fixtures()
    {
        var text = new TextItem(Id(1), 2, 9, "GG", Box, "#FFFFFF", 0.06, TextEffect.Outline) { In = TextMotion.Rise, Out = TextMotion.Fade };
        var side = new TextItem(Id(2), 12, 25, "WP", Box, "#FFD166", 0.05, TextEffect.Box) { In = TextMotion.Side, Out = TextMotion.Side };
        var image = new ImageItem(Id(3), 4, 28, @"D:\Pictures\logo.png", new Rect(0.7, 0.05, 0.2, 0.2));
        var stroke = new StrokeItem(Id(4), 5, 8, [[new Point(0.1, 0.1), new Point(0.3, 0.3)]], "#FF0000", 0.01);
        var blur = new BlurItem(Id(5), 0, 30, new Rect(0.1, 0.1, 0.2, 0.2));
        var sound = new SoundItem(Id(6), 4, 6, @"C:\S\m.wav", 1, 0.8);
        var words = new TextItem(Id(7), 1, 4, "one two three", Box, "#FFFFFF", 0.06, TextEffect.Words);
        var gif = new ImageItem(Id(8), 3, 12, @"D:\Pictures\dance.gif", new Rect(0.1, 0.6, 0.25, 0.3));
        var shape = new ShapeItem(Id(9), 0, 6, ShapeKind.Arrow, new Point(0.2, 0.2), new Point(0.6, 0.5), "#00FF00", 0.012);
        var pngs = new Dictionary<Guid, Overlay>
        {
            [text.Id] = new(@"C:\o\text.png", 480, 432),
            [side.Id] = new(@"C:\o\side.png", 470, 420),
            [image.Id] = new(@"C:\o\image.png", 1344, 54),
            [stroke.Id] = new(@"C:\o\stroke.png", 180, 100),
            [shape.Id] = new(@"C:\o\shape.png", 380, 210),
            [gif.Id] = new(@"D:\Pictures\dance.gif", 0, 0) { Animated = true },
            [words.Id] = new(@"C:\o\w0.png", 480, 432)
            {
                States = [(1, 2, @"C:\o\w0.png", 480, 432), (2, 3, @"C:\o\w1.png", 480, 432), (3, 4, @"C:\o\w2.png", 480, 432)],
            },
        };
        var cuts = EditProject.For("c.mp4", 30).SplitAt(10).SplitAt(20).WithoutParts([1]).WithParts([0], k => k with { Speed = 2 })
            .With(text).With(side).With(image).With(stroke).With(blur).With(sound);
        var zoom = EditProject.For("c.mp4", 30).SplitAt(10).With(words).With(blur).With(shape).WithLook(ColourLook.Vivid)
            .WithParts([1], k => k with { Zoom = new Rect(0, 0, 0.5, 0.5), Look = ColourLook.Mono });
        var cross = EditProject.For("c.mp4", 30).SplitAt(3).SplitAt(12).WithTransition(0, TransitionKind.Fade)
            .WithParts([2], k => k with { Reversed = true }).FreezeAt(1, 2, 0.1).With(gif).With(text).With(blur);
        return
        [
            ("cuts", EditGraph.Build(cuts, 1920, 1080, 60, 3, pngs)),
            ("zoom", EditGraph.Build(zoom, 1920, 1080, 60, 3, pngs)),
            ("cross", EditGraph.Build(cross, 1920, 1080, 59.94, 1, pngs)),
        ];
    }

    static string Written(EditGraph g) => g.Video + "\n" + g.Audio + "\n" + string.Join(",", g.AudioOutputs);

    [Test]
    public static void An_edit_that_uses_nothing_new_writes_the_graph_it_always_did()
    {
        static string Was(string name) => name switch { "cuts" => GraphFixtures.Cuts, "zoom" => GraphFixtures.Zoom, _ => GraphFixtures.Cross };
        var all = Fixtures();
        foreach (var (name, graph) in all.Where(f => Written(f.Graph) != Was(f.Name))) // what it writes now, to read beside what it wrote
            File.WriteAllText(Path.Combine(Path.GetTempPath(), $"kairos-graph-{name}.txt"), Written(graph));
        foreach (var (name, graph) in all)
            Assert.Equal(Was(name), Written(graph), name);
    }
}
