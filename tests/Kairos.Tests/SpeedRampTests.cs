using Kairos.Engine;
using Kairos.Engine.Audio;
using Kairos.Engine.Edit;
using Kairos.Engine.Share;
using Kairos.Settings;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

public static class SpeedRampTests
{
    /// <summary>Three parts, 1× / <paramref name="speed"/> / 1×, the middle one ramped.</summary>
    static EditProject Three(double speed = 0.25, double middle = 2, string clip = "c.mp4", double duration = 30)
    {
        var p = EditProject.For(clip, duration).SplitAt(1).SplitAt(1 + middle);
        return p.WithParts([1], k => k with { Speed = speed, Ramp = true });
    }

    [Test]
    public static void A_ramp_goes_both_ways()
    {
        var ramp = Three().RampAt(1)!;
        for (int i = 0; i <= 200; i++)
        {
            double t = ramp.OutputLength * i / 200;
            Assert.Near(t, ramp.OutputAt(ramp.SourceAt(t)), 1e-9, $"edit second {t}");
        }
        foreach (double x in new[] { 0.3125, 2 - 0.3125 })
            Assert.Near(ramp.RateAt(x - 1e-6), ramp.RateAt(x + 1e-6), 1e-3, $"no jump in speed where a ramp meets the rest ({x})");
        Assert.Near(1, ramp.RateAt(0), 1e-6, "starts at the speed before");
        Assert.Near(0.25, ramp.RateAt(1), 1e-6, "its own speed in the middle");
    }

    [Test]
    public static void A_ramp_keeps_the_parts_length_as_planned()
    {
        var p = Three();
        var ramp = p.RampAt(1)!;
        Assert.Near(0.5 + 0.5 + (2 - 0.3125 * 2) / 0.25, ramp.OutputLength, 1e-9, "half a second each way, the rest at a quarter");
        Assert.Near(1 + ramp.OutputLength + 27, p.OutputDuration, 1e-9, "the edit lasts as its parts play");
        Assert.True(p.RampAt(0) == null && p.RampAt(2) == null, "only the part marked");
        Assert.True(p.WithParts([1], k => k with { Ramp = false }).RampAt(1) == null, "switched off: one speed");
    }

    [Test]
    public static void A_short_part_shortens_its_ramps()
    {
        var p = EditProject.For("c.mp4", 30).SplitAt(1).SplitAt(1.3);
        p = p.WithParts([0, 2], k => k with { Speed = 4 }).WithParts([1], k => k with { Ramp = true });
        var ramp = p.RampAt(1)!;
        double used = ramp.SourceAt(ramp.RampIn) + (0.3 - ramp.SourceAt(ramp.OutputLength - ramp.RampOut));
        Assert.True(used <= 0.8 * 0.3 + 1e-9, $"its ramps take at most 80 % of it ({used})");
        Assert.Near(0.3, ramp.SourceAt(ramp.OutputLength), 1e-9, "and it still plays all of it");
    }

    [Test]
    public static void Two_ramped_neighbours_ease_once()
    {
        var p = EditProject.For("c.mp4", 30).SplitAt(2).SplitAt(4);
        p = p.WithParts([1], k => k with { Speed = 2 }).WithParts([0, 1, 2], k => k with { Ramp = true });
        Assert.True(p.RampAt(0) is { RampIn: 0, RampOut: 0 } or null, "the first eases into nothing: the next one eases in itself");
        Assert.True(p.RampAt(1) is { RampIn: > 0, RampOut: 0 }, "the middle eases in only");
        Assert.True(p.RampAt(2) is { RampIn: > 0 }, "the last eases in from it");
        var faded = p.WithTransition(1, TransitionKind.Fade);
        Assert.True(faded.RampAt(2) == null, "across a transition: no ramp (the crossing is the change)");
        var reversed = p.WithParts([0], k => k with { Reversed = true });
        Assert.True(reversed.RampAt(1) == null || reversed.RampAt(1)!.RampIn == 0, "a backwards part counts as its own speed");
    }

    [Test]
    public static void Ramped_parts_map_time_both_ways()
    {
        var p = Three();
        for (double s = 0; s <= 30; s += 0.137)
            Assert.Near(s, p.ToSource(p.ToOutput(s))!.Value, 1e-6, $"source {s}");
        Assert.Near(p.OutputDuration, p.Pieces().Sum(x => x.Span.Length / x.Factor), 1e-9, "parts add up");
        Assert.Near(1 + p.RampAt(1)!.OutputLength, p.ToOutput(3), 1e-9, "the part after starts where the ramp ends");
        Assert.True(p.Borrowed(1) == (0, 0), "it borrows nothing past its cuts");
        var ranges = EditorPlayback.Ranges(p, 1.2);
        Assert.Near(1 + p.RampAt(1)!.SourceAt(0.2), ranges[0].SourceStart, 1e-9, "playing from inside the ramp starts on its curve");
        Assert.Near(1.2, ranges[0].OutputAt(ranges[0].SourceStart), 1e-9, "and its playhead follows the curve");
        Assert.Near(p.ToOutput(2.5), ranges[0].OutputAt(2.5), 1e-9, "anywhere in it");
    }

    [Test]
    public static void A_ramped_parts_edge_follows_the_drag()
    {
        var p = Three();
        foreach (bool start in new[] { false, true })
        {
            var dragged = TimelineMath.WithPartEdge(p, 1, start, start ? 0.5 : -0.5); // its neighbours touch it: dragged in
            Assert.True(dragged.RampAt(1) != null, "still ramped");
            Assert.Near(p.OutputDuration - 0.5, dragged.OutputDuration, 1e-6, (start ? "its start" : "its end") + " dragged half a second in: half a second shorter");
        }
    }

    [Test]
    public static void A_ramped_part_uses_one_curve_and_moving_tempo()
    {
        var p = Three(duration: 6);
        var graph = EditGraph.Build(p, 1920, 1080, 60, 1, new Dictionary<Guid, Overlay>());
        Assert.True(graph.Video.Contains("sqrt(") && graph.Video.Contains("STARTT"), "its pictures on the curve");
        Assert.True(graph.Audio.Contains("[r0i0]") && graph.Audio.Contains("[r0o0]"), "its sound in steps, each at its own tempo");
        var plain = EditGraph.Build(p.WithParts([1], k => k with { Ramp = false }), 1920, 1080, 60, 1, new Dictionary<Guid, Overlay>());
        Assert.True(!plain.Video.Contains("sqrt(") && !plain.Audio.Contains("[r0i0]"), "switched off: as before");
        var three = EditGraph.Build(p, 1920, 1080, 60, 3, new Dictionary<Guid, Overlay>(), TrackLayout.Of([], 3));
        var defined = System.Text.RegularExpressions.Regex.Matches(three.Audio, @"\[(r\d+)i0\]atrim").Select(m => m.Groups[1].Value).ToList();
        Assert.True(defined.Count > 1 && defined.Distinct().Count() == defined.Count, "each chain's steps labelled apart");
    }

    [Test]
    public static void A_ramped_slow_part_lasts_as_planned()
    {
        TestFfmpeg.Load();
        string clip = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Share", "clip-h264-5tracks.mp4"); // several tracks: each its own steps
        string dir = Path.Combine(Path.GetTempPath(), "kairos-ramp-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var info = ClipTranscoder.Probe(clip);
            var p = EditProject.For(clip, info.Duration).SplitAt(1.5).SplitAt(3).WithParts([1], k => k with { Speed = 0.5, Ramp = true });
            Assert.True(p.RampAt(1) != null, "a ramped part (the clip is long enough)");
            var graph = EditGraph.Build(p, info.Width, info.Height, info.Fps, info.AudioStreams, new Dictionary<Guid, Overlay>(), TrackLayout.Of(info));
            var plan = EncoderPresets.Plan(VideoCodec.H264, QualityPreset.High, info.Width, info.Height, (int)Math.Round(info.Fps), 22, 40, nvencAvailable: true);
            string saved = EditExporter.Export(clip, Path.Combine(dir, "o.mp4"), graph, plan, null, CancellationToken.None).Path;
            var o = ClipTranscoder.Probe(saved);
            double frame = 1 / info.Fps;
            Assert.True(Math.Abs(o.Duration - p.OutputDuration) <= 2 * frame + 0.03, $"as long as the edit ({o.Duration} / {p.OutputDuration})");
            double sound = 0;
            using (var playback = new ClipPlayback(saved, 64, 36))
                while (playback.NextSound())
                    sound += playback.Sound.Length / (double)(ClipPlayback.SampleRate * ClipPlayback.BytesPerFrame);
            Assert.True(Math.Abs(sound - p.OutputDuration) < 0.1, $"its sound as long ({sound:0.000} / {p.OutputDuration:0.000})");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void A_ramps_sound_plays_as_long_as_its_pictures()
    {
        TestFfmpeg.Load();
        var ramp = Three(speed: 0.5).RampAt(1)!;
        var pcm = new byte[(int)(ramp.Length * 48000) * 4];
        using var tempo = new SoundTempo(ramp, 0);
        int got = 0;
        for (int at = 0; at < pcm.Length; at += 4096)
            got += tempo.Push(pcm.AsSpan(at, Math.Min(4096, pcm.Length - at))).Length;
        got += tempo.Flush().Length;
        double seconds = got / (48000.0 * 4);
        Assert.True(Math.Abs(seconds - ramp.OutputLength) < 0.06, $"{seconds:0.000} s for {ramp.OutputLength:0.000}");
        using var later = new SoundTempo(ramp, 1.0); // played from inside it: the tempo starts where the curve is
        int mid = later.Push(pcm.AsSpan(0, 48000 * 4)).Length;
        Assert.True(mid + later.Flush().Length > 0, "starts mid-part: a second of sound gives sound");
    }

    [Test]
    public static void The_ramp_switch_shows_only_beside_another_speed()
    {
        var one = new EditorViewModel(EditProject.For("c.mp4", 10), isPicture: false, EditorMode.Library, 16 / 9.0, audioStreams: 1);
        one.SelectPart(0);
        Assert.True(!one.CanRampPart, "a clip of one part");
        var p = EditProject.For("c.mp4", 10).SplitAt(3).SplitAt(6);
        var vm = new EditorViewModel(p, isPicture: false, EditorMode.Library, 16 / 9.0, audioStreams: 1);
        vm.SelectPart(1);
        Assert.True(!vm.CanRampPart, "neighbours at the same speed");
        vm.Apply(vm.Project.WithParts([0], k => k with { Speed = 2 }));
        vm.SelectPart(1);
        Assert.True(vm.CanRampPart && !vm.PartRamp, "beside a faster part");
        vm.PartRamp = true;
        Assert.True(vm.Project.RampAt(1) != null, "switched on");
        vm.UndoCommand.Execute(null);
        Assert.True(!vm.Project.Kept[1].Ramp, "one undo turns it off");
        vm.Apply(vm.Project.WithParts([1], k => k with { Reversed = true }));
        vm.SelectPart(1);
        Assert.True(!vm.CanRampPart, "a backwards part plays no ramp");
    }
}
