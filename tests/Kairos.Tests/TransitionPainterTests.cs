using Kairos.Engine.Edit;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

public static class TransitionPainterTests
{
    static byte[] Solid(byte value) => Enumerable.Repeat(value, 4 * 4 * 2).ToArray();

    [Test]
    public static void A_meeting_lies_around_its_cut()
    {
        var p = EditProject.For("c.mp4", 10).SplitAt(5).WithTransition(0, TransitionKind.Fade);
        Assert.True(TransitionPainter.At(p, 4) == null, "before");
        Assert.Near(0.5, TransitionPainter.At(p, 5)!.Value.Progress, 1e-6, "half way at the cut");
        Assert.True(TransitionPainter.At(p, 5.3) == null, "after");
    }

    [Test]
    public static void Each_way_starts_on_the_first_picture_and_ends_on_the_next()
    {
        foreach (var kind in new[] { TransitionKind.Fade, TransitionKind.FadeBlack, TransitionKind.Wipe, TransitionKind.Slide })
        {
            foreach (bool intoFirst in new[] { true, false })
            {
                var a = Solid(200);
                var b = Solid(40);
                var into = intoFirst ? a : b;
                TransitionPainter.Paint(kind, 0, a, b, 4, 2, into);
                Assert.Equal(200, (int)into[0], $"{kind} starts on the first ({intoFirst})");
                a = Solid(200);
                b = Solid(40);
                into = intoFirst ? a : b;
                TransitionPainter.Paint(kind, 1, a, b, 4, 2, into);
                Assert.Equal(40, (int)into[4 * 3], $"{kind} ends on the next ({intoFirst})");
            }
        }
    }

    [Test]
    public static void Half_way_each_way_shows_what_it_should()
    {
        var a = Solid(200);
        var b = Solid(40);
        var into = new byte[a.Length];
        // Through black as the saved clip has it (FFmpeg's xfade fadeblack): darkest a fifth of the way, a third of the next
        // already showing half way.
        TransitionPainter.Paint(TransitionKind.FadeBlack, 0.2, a, b, 4, 2, into);
        Assert.True(into[0] <= 2, $"darkest a fifth of the way: {into[0]}");
        TransitionPainter.Paint(TransitionKind.FadeBlack, 0.5, a, b, 4, 2, into);
        Assert.Near(40 * 0.3418, into[0], 1.5, "half way: the next at a third");
        TransitionPainter.Paint(TransitionKind.Fade, 0.5, a, b, 4, 2, into);
        Assert.Equal(120, (int)into[0], "both in the middle");
        TransitionPainter.Paint(TransitionKind.Wipe, 0.5, a, b, 4, 2, into);
        Assert.True(into[0] == 200 && into[4 * 3] == 40, "the next from the right");
        TransitionPainter.Paint(TransitionKind.Slide, 0.5, a, b, 4, 2, into);
        Assert.True(into[0] == 200 && into[4 * 3] == 40, "pushed to the left");
    }
}
