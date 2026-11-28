using Kairos.Engine.Edit;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

/// <summary>A part's ends dragged on the timeline: it is trimmed or gets back what was cut, up to its neighbours.</summary>
public static class PartTrimTests
{
    static EditProject Clip(params ClipSpan[] kept) => EditProject.For(@"C:\Clips\a.mp4", 30) with { Kept = kept };

    [Test]
    public static void Dragging_a_parts_end_later_brings_back_what_was_cut()
    {
        var p = Clip(new ClipSpan(0, 5), new ClipSpan(10, 20));
        Assert.Near(8, TimelineMath.WithPartEdge(p, 0, start: false, 3).Kept[0].End, 1e-9, "3 s of what was cut come back");
        Assert.Near(10, TimelineMath.WithPartEdge(p, 0, start: false, 10).Kept[0].End, 1e-9, "up to where the next part starts");
        Assert.Near(30, TimelineMath.WithPartEdge(p, 1, start: false, 50).Kept[1].End, 1e-9, "the last one up to the clip's end");
        Assert.Near(0, TimelineMath.WithPartEdge(p, 0, start: true, -4).Kept[0].Start, 1e-9, "the first one from the clip's start");
    }

    /// <summary>A backwards part holds all its frames in memory: dragged out, it stops at the longest that can be reversed.</summary>
    [Test]
    public static void A_backwards_part_never_grows_past_what_can_be_reversed()
    {
        var p = Clip(new ClipSpan(10, 20) { Reversed = true });
        var longer = TimelineMath.WithPartEdge(p, 0, start: false, 15, maxReversed: 12).Kept[0];
        Assert.Near(12, longer.Length, 1e-9, "10 s dragged 15 s longer: 12 s at most");
        var other = TimelineMath.WithPartEdge(p, 0, start: true, -15, maxReversed: 12).Kept[0];
        Assert.Near(12, other.Length, 1e-9, "from its other end too");
        var shorter = TimelineMath.WithPartEdge(p, 0, start: false, -3, maxReversed: 8).Kept[0];
        Assert.Near(7, shorter.Length, 1e-9, "one already longer than the limit still shrinks");
        Assert.Near(18, TimelineMath.WithPartEdge(Clip(new ClipSpan(10, 20)), 0, start: false, 8, maxReversed: 12).Kept[0].Length, 1e-9,
            "a forward part is not limited (only by the clip's end)");
    }

    [Test]
    public static void Dragging_a_parts_start_trims_it_and_the_rest_follows()
    {
        var p = Clip(new ClipSpan(0, 10, Speed: 2), new ClipSpan(10, 20));
        var trimmed = TimelineMath.WithPartEdge(p, 0, start: true, 2);
        Assert.Near(4, trimmed.Kept[0].Start, 1e-9, "2 edit seconds at 2x are 4 of the clip");
        Assert.Near(p.OutputDuration - 2, trimmed.OutputDuration, 1e-9, "the edit is 2 s shorter: what follows moves up");
        Assert.Near(3, TimelineMath.PartEdgeOutput(trimmed, 1, start: true), 1e-9, "the second part starts 2 s sooner");
    }

    [Test]
    public static void A_backwards_part_trims_from_its_source_end_when_its_start_is_dragged()
    {
        var p = Clip(new ClipSpan(5, 15) { Reversed = true });
        var start = TimelineMath.WithPartEdge(p, 0, start: true, 2).Kept[0];
        Assert.True(Math.Abs(start.End - 13) < 1e-9 && Math.Abs(start.Start - 5) < 1e-9, "its first picture is its source end");
        var end = TimelineMath.WithPartEdge(p, 0, start: false, 3).Kept[0];
        Assert.True(Math.Abs(end.Start - 2) < 1e-9 && Math.Abs(end.End - 15) < 1e-9, "dragged later, its end reaches earlier into the clip");
    }

    [Test]
    public static void A_still_part_holds_longer_when_its_end_is_dragged()
    {
        var p = Clip(new ClipSpan(0, 5), new ClipSpan(5, 5.05) { Hold = 2 }, new ClipSpan(5.05, 20));
        Assert.Near(3, TimelineMath.WithPartEdge(p, 1, start: false, 1).Kept[1].Hold, 1e-9, "its end a second later");
        Assert.Near(1.5, TimelineMath.WithPartEdge(p, 1, start: true, 0.5).Kept[1].Hold, 1e-9, "its start later: shorter");
        Assert.Near(ClipSpan.MinHold, TimelineMath.WithPartEdge(p, 1, start: false, -5).Kept[1].Hold, 1e-9, "never shorter than a still can be");
        Assert.Near(5.05, TimelineMath.WithPartEdge(p, 1, start: false, 1).Kept[1].End, 1e-9, "the same picture");
    }

    [Test]
    public static void A_part_keeps_a_tenth_of_a_second()
    {
        var p = Clip(new ClipSpan(0, 5), new ClipSpan(10, 20));
        Assert.Near(5 - TimelineMath.MinPartSeconds, TimelineMath.WithPartEdge(p, 0, start: true, 50).Kept[0].Start, 1e-9, "its start stops short of its end");
        Assert.Near(10 + TimelineMath.MinPartSeconds, TimelineMath.WithPartEdge(p, 1, start: false, -50).Kept[1].End, 1e-9, "its end short of its start");
        var tiny = Clip(new ClipSpan(0, 0.05), new ClipSpan(0.05, 20));
        Assert.Near(0.05, TimelineMath.WithPartEdge(tiny, 0, start: true, 1).Kept[0].End, 1e-9, "a part already shorter is not trimmed further");
    }
}
