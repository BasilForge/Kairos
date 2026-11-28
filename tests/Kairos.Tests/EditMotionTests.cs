using System.Windows;
using Kairos.Engine;
using Kairos.Engine.Edit;
using Kairos.Engine.Share;
using Kairos.Settings;

namespace Kairos.Tests;

public static class EditMotionTests
{
    static string H264 => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Share", "clip-h264.mp4");

    static string Save(EditProject p, string dir, IReadOnlyDictionary<Guid, Overlay>? overlays = null)
    {
        var info = ClipTranscoder.Probe(p.Source);
        var graph = EditGraph.Build(p, info.Width, info.Height, info.Fps, info.AudioStreams, overlays ?? new Dictionary<Guid, Overlay>());
        var plan = EncoderPresets.Plan(VideoCodec.H264, QualityPreset.High, info.Width, info.Height, 60, 22, 40, nvencAvailable: true);
        return EditExporter.Export(p.Source, Path.Combine(dir, Guid.NewGuid().ToString("N") + ".mp4"), graph, plan, null, CancellationToken.None).Path;
    }

    static double Difference(GrabbedFrame a, GrabbedFrame b)
    {
        long sum = 0;
        for (int i = 0; i < a.Bgra.Length; i += 4)
            sum += Math.Abs(a.Bgra[i] - b.Bgra[i]) + Math.Abs(a.Bgra[i + 1] - b.Bgra[i + 1]) + Math.Abs(a.Bgra[i + 2] - b.Bgra[i + 2]);
        return sum / (a.Bgra.Length / 4.0 * 3);
    }

    static GrabbedFrame Frame(string file, double at)
    {
        using var grabber = new FrameGrabber(file);
        return grabber.Grab(at, 160, exact: true) ?? throw new InvalidOperationException("no picture");
    }

    [Test]
    public static void A_frozen_moment_lengthens_the_edit_by_its_seconds_and_stands_still()
    {
        TestFfmpeg.Load();
        string dir = Folder();
        try
        {
            var info = ClipTranscoder.Probe(H264);
            var p = EditProject.For(H264, info.Duration).FreezeAt(1, 1.5, 2 / info.Fps);
            Assert.Equal(3, p.Kept.Count, "before, the still, after");
            Assert.True(p.Kept[1].Hold == 1.5, "the still");
            Assert.True(Math.Abs(p.OutputDuration - (info.Duration + 1.5 - 2 / info.Fps)) < 0.01, $"longer by its seconds ({p.OutputDuration})");
            string saved = Save(p, dir);
            var o = ClipTranscoder.Probe(saved);
            Assert.True(Math.Abs(o.Duration - p.OutputDuration) < 0.25, $"as long as the edit says ({o.Duration} / {p.OutputDuration})");
            Assert.True(Difference(Frame(saved, 1.2), Frame(saved, 2.3)) < 3, "the same picture all along");
            Assert.True(Difference(Frame(saved, 1.2), Frame(H264, 1.0)) < 12, "the playhead's picture");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void A_reversed_part_plays_backwards_in_the_same_time()
    {
        TestFfmpeg.Load();
        string dir = Folder();
        try
        {
            var info = ClipTranscoder.Probe(H264);
            var p = EditProject.For(H264, info.Duration);
            p = p with { Kept = [p.Kept[0] with { Reversed = true }] };
            Assert.True(Math.Abs(p.ToSource(0.5)!.Value - (info.Duration - 0.5)) < 1e-6, "half a second in: half a second from its end");
            Assert.True(Math.Abs(p.ToOutput(info.Duration - 0.5) - 0.5) < 1e-6, "and back");
            string saved = Save(p, dir);
            Assert.True(Math.Abs(ClipTranscoder.Probe(saved).Duration - info.Duration) < 0.25, "same length");
            var first = Frame(saved, 0.05);
            Assert.True(Difference(first, Frame(H264, info.Duration - 0.1)) < Difference(first, Frame(H264, 0.1)), "starts on the clip's end");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void Parts_that_meet_keep_the_edit_long_as_it_was()
    {
        TestFfmpeg.Load();
        string dir = Folder();
        try
        {
            var info = ClipTranscoder.Probe(H264);
            foreach (var kind in new[] { TransitionKind.Fade, TransitionKind.FadeBlack, TransitionKind.Wipe, TransitionKind.Slide })
            {
                var p = EditProject.For(H264, info.Duration).SplitAt(1.5).SplitAt(3);
                p = p.WithTransition(0, kind); // the second cut stays plain: both kinds of meeting in one edit
                var meetings = p.Meetings();
                Assert.Equal(2, meetings.Count, "two cuts");
                Assert.True(meetings[0].Seconds > 0 && meetings[1].Seconds == 0, "the first with a way across");
                string saved = Save(p, dir);
                Assert.True(Math.Abs(ClipTranscoder.Probe(saved).Duration - p.OutputDuration) < 0.25, $"{kind} ({ClipTranscoder.Probe(saved).Duration})");
            }
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void A_part_borrows_half_a_transition_from_beyond_its_cut()
    {
        var p = EditProject.For("c.mp4", 30).SplitAt(3).SplitAt(10).WithTransition(null, TransitionKind.Fade); // 0..3, 3..10, 10..30
        static void Same((double, double) want, (double Before, double After) got, string what) =>
            Assert.True(Math.Abs(want.Item1 - got.Before) < 1e-9 && Math.Abs(want.Item2 - got.After) < 1e-9, $"{what}: {got}");
        Same((0, 0.3), p.Borrowed(0), "the first: half the meeting after its cut");
        Same((0.3, 0.3), p.Borrowed(1), "the middle one: both sides");
        Same((0.3, 0), p.Borrowed(2), "the last: before its cut only");
        Same((0.6, 0.6), p.WithParts([1], k => k with { Speed = 2 }).Borrowed(1), "twice as fast: twice the footage in the same time");
        var edge = EditProject.For("c.mp4", 30).SplitAt(29.8).WithParts([0], k => k with { Speed = 4 }).WithParts([1], k => k with { Speed = 0.25 })
            .WithTransition(0, TransitionKind.Fade);
        Same((0, 0.2), edge.Borrowed(0), "no further than the file's end (it would take 1.2 s)");
        Same((0, 0), p.WithParts([1], k => k with { Reversed = true }).Borrowed(1), "a backwards part stands still past its ends");
        var still = p.FreezeAt(5, 2, 0.1).WithTransition(null, TransitionKind.Fade);
        Same((0, 0), still.Borrowed(still.Kept.ToList().FindIndex(k => k.Hold > 0)), "so does a still");
        Same((0, 0), EditProject.For("c.mp4", 30).SplitAt(3).Borrowed(1), "a plain cut borrows nothing");
    }

    [Test]
    public static void A_crossing_shows_the_real_pictures_past_the_cut()
    {
        TestFfmpeg.Load();
        string dir = Folder();
        try
        {
            var info = ClipTranscoder.Probe(H264);
            var cut = EditProject.For(H264, info.Duration).SplitAt(1.5).SplitAt(3);
            var p = cut.WithoutParts([1]).WithTransition(0, TransitionKind.Wipe); // 0..1.5 and 3..end, wiping across 1.2..1.8
            string saved = Save(p, dir);
            // 0.15 s past the cut the first part still has the left quarter: the clip's moment 1.65 there, not its last picture held.
            static double Left(GrabbedFrame a, GrabbedFrame b)
            {
                long sum = 0;
                int count = 0;
                for (int y = 0; y < a.Height; y++)
                    for (int x = 0; x < a.Width / 8; x++, count++)
                    {
                        int i = (y * a.Width + x) * 4;
                        sum += Math.Abs(a.Bgra[i] - b.Bgra[i]) + Math.Abs(a.Bgra[i + 1] - b.Bgra[i + 1]) + Math.Abs(a.Bgra[i + 2] - b.Bgra[i + 2]);
                    }
                return sum / (count * 3.0);
            }
            var crossing = Frame(saved, 1.65);
            double past = Left(crossing, Frame(H264, 1.65)), held = Left(crossing, Frame(H264, 1.48));
            Assert.True(past < held, $"the pictures past the cut ({past:0.0}), not the last one held ({held:0.0})");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void A_split_keeps_the_way_across_on_the_half_that_reaches_it()
    {
        var p = EditProject.For("c.mp4", 10).SplitAt(5).WithTransition(0, TransitionKind.Fade).SplitAt(2);
        Assert.Equal(TransitionKind.None, p.Kept[0].Transition, "the new cut is plain");
        Assert.Equal(TransitionKind.Fade, p.Kept[1].Transition, "the old one stays");
        var r = EditProject.For("c.mp4", 10);
        r = r with { Kept = [r.Kept[0] with { Reversed = true }] };
        Assert.True(ReferenceEquals(r, r.SplitAt(2)), "a backwards part stays whole");
        var still = EditProject.For("c.mp4", 10).FreezeAt(5, 2, 0.1);
        Assert.Equal(still.Kept.Count, still.SplitAt(5.5).Kept.Count, "a still stays whole");
        Assert.Near(2, still.Kept[1].Hold, 1e-9, "and as long");
        Assert.True(ReferenceEquals(still, still.TrimPartAt(5.5, true)), "and cannot be trimmed");
        Assert.Equal(0, r.PartAt(0), "its first moment is its own part");
        var trimmed = r.TrimPartAt(3, true);
        Assert.Near(7, trimmed.Kept[0].End, 1e-9, "what played before the playhead goes: the part's later side");
        Assert.Near(0, trimmed.Kept[0].Start, 1e-9, "the rest stays");
        var text = new TextItem(Guid.NewGuid(), 2, 4, "a", new Rect(0, 0, 0.1, 0.1), "#FFFFFF", 0.1, TextEffect.Plain);
        var bar = Kairos.Ui.Edit.TimelineMath.ItemBars(r.With(text)).Single();
        Assert.True(bar.Start == 6 && bar.End == 8, $"its bar reads left to right ({bar.Start}..{bar.End})");
    }

    [Test]
    public static void Colours_moved_by_hand_change_the_picture_and_stay_with_a_look()
    {
        TestFfmpeg.Load();
        string dir = Folder();
        try
        {
            var info = ClipTranscoder.Probe(H264);
            var p = EditProject.For(H264, info.Duration) with { Adjust = new ColourAdjust(0.5, 0, -1) };
            Assert.True(p.ColourAt(1)!.Contains("brightness"), "the filter");
            Assert.True((p with { Look = ColourLook.Warm }).ColourAt(1)!.Contains("colorbalance"), "with the look");
            Assert.True(!p.IsUnchanged && p.PlainTrim == null, "it counts as an edit");
            string saved = Save(p, dir);
            var frame = Frame(saved, 1);
            Assert.True(Difference(frame, Frame(H264, 1)) > 10, "another picture");
            Assert.True(Math.Abs(frame.Bgra[0] - frame.Bgra[2]) < 12, "no colour left at saturation -1");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void A_text_comes_in_and_goes_out_the_same_in_the_preview_and_the_export()
    {
        TestFfmpeg.Load();
        var text = new TextItem(Guid.NewGuid(), 1, 3, "a", new Rect(0.4, 0.4, 0.2, 0.2), "#FFFFFF", 0.1, TextEffect.Plain) { In = TextMotion.Rise, Out = TextMotion.Fade };
        Assert.True(text.MotionAt(1).Opacity == 0 && Math.Abs(text.MotionAt(1).Dy - TextItem.MotionTravel) < 1e-9, "below its place, unseen");
        Assert.True(text.MotionAt(2) == (1, 0, 0), "in its place");
        Assert.True(text.MotionAt(3).Opacity < 1e-6 && text.MotionAt(3).Dy == 0, "faded away where it stood");
        string dir = Folder();
        try
        {
            var info = ClipTranscoder.Probe(H264);
            string png = Path.Combine(dir, "t.png");
            int side = info.Height / 2;
            var white = System.Windows.Media.Imaging.BitmapSource.Create(side, side, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, Enumerable.Repeat((byte)255, side * side * 4).ToArray(), side * 4);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(white));
            using (var stream = File.Create(png))
                encoder.Save(stream);
            var p = EditProject.For(H264, info.Duration).With(text);
            string saved = Save(p, dir, new Dictionary<Guid, Overlay> { [text.Id] = new Overlay(png, 0, 0) });
            double Whiteness(double at)
            {
                var f = Frame(saved, at);
                int x = f.Width / 8, y = f.Height / 8, i = (y * f.Width + x) * 4;
                return f.Bgra[i + 1];
            }
            Assert.True(Whiteness(2) > 240, $"fully seen in the middle ({Whiteness(2)})");
            Assert.True(Whiteness(1.1) < 200, $"coming in ({Whiteness(1.1)})");
            Assert.True(Whiteness(3.5) < 200, $"gone after ({Whiteness(3.5)})");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
