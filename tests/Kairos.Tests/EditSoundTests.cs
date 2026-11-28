using System.Windows;
using Kairos.Engine;
using Kairos.Engine.Audio;
using Kairos.Engine.Edit;
using Kairos.Engine.Share;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

/// <summary>Advanced's sound tools: fades, less noise and an even loudness (made-up tones and hiss, never the user's files).</summary>
public static class EditSoundTests
{
    static readonly string Five = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Share", "clip-h264-5tracks.mp4");
    static readonly string One = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Share", "clip-h264.mp4");

    static string Audio(EditProject p, int streams = 1) => EditGraph.Build(p, 1280, 720, 30, streams, new Dictionary<Guid, Overlay>()).Audio;

    static double Rms(IReadOnlyList<double> samples) => samples.Count == 0 ? 0 : Math.Sqrt(samples.Sum(s => s * s) / samples.Count);

    [Test]
    public static void A_sound_without_fades_writes_what_it_always_did()
    {
        var sound = new SoundItem(Guid.NewGuid(), 1, 3, @"C:\Music\tune.wav");
        var p = EditProject.For(@"C:\Clips\a.mp4", 10).With(sound);
        string plain = Audio(p);
        const string ends = "afade=t=in:d=0.005,afade=t=out:st=1.995:d=0.005,adelay=1000:all=1[sn0]";
        Assert.True(plain.Contains(ends), "the 5 ms at its ends, as before: " + plain);
        Assert.Equal(plain.Replace(ends, "afade=t=in:d=0.5,afade=t=out:st=1:d=1,adelay=1000:all=1[sn0]"), Audio(p.With(sound with { FadeIn = 0.5, FadeOut = 1 })),
            "with fades only its two afades differ");
        Assert.True(!plain.Contains("[aoutw]"), "no fade of the whole edit is written when it has none");
    }

    [Test]
    public static void A_faded_sound_rises_and_falls_in_the_preview_mix_and_in_the_saved_clip()
    {
        TestFfmpeg.Load();
        string dir = Folder();
        try
        {
            string tone = Path.Combine(dir, "tone.wav");
            AddMediaTests.Tone(tone, 4);
            var info = ClipTranscoder.Probe(Five);
            double start = 0.2, end = Math.Min(3.4, info.Duration - 0.2);
            Assert.True(end - start >= 2.4, $"the fixture is long enough for two 1 s fades ({info.Duration:0.00} s)");
            var sound = new SoundItem(Guid.NewGuid(), start, end, tone) { FadeIn = 1, FadeOut = 1 };

            // The preview's mix.
            var sum = new float[(int)(48000 * (end + 0.2)) * 2];
            using (var mixer = new PlacedSoundMixer())
                mixer.Add([new PlacedSound(tone, sound.Start, sound.End, 0, 1) { FadeIn = sound.FadeIn, FadeOut = sound.FadeOut }], 0, sum);
            List<double> Mixed(double from, double to) => [.. sum.AsSpan((int)(from * 48000) * 2, (int)((to - from) * 48000) * 2).ToArray().Select(s => s / 32768.0)];
            Check(Mixed, "the preview", 0.02);

            // The saved clip: the added sounds' own track (the last one).
            var p = EditProject.For(Five, info.Duration).With(sound);
            string saved = EditExportTests.Export(Five, p, Path.Combine(dir, "faded.mp4")).Path;
            int track = ClipTranscoder.Probe(saved).AudioStreams - 1;
            // The saved clip's sound clock is its own (the encoder's first packet): the fade is looked for where its middle is heard.
            Check((from, to) => EditExportTests.Samples(saved, track, Math.Max(0, from), to), "the saved clip", 0.25);

            void Check(Func<double, double, List<double>> read, string where, double slack)
            {
                double middle = Rms(read(start + 1.2, end - 1.2));
                Assert.True(middle > 0.1, $"{where}: the tone at its level in the middle ({middle:0.000})");
                double shift = double.NaN;
                for (double t = start; t < start + 1 && double.IsNaN(shift); t += 0.01)
                    if (Rms(read(t, t + 0.02)) / middle >= 0.5)
                        shift = t + 0.01 - (start + 0.5);
                Assert.True(Math.Abs(shift) <= slack, $"{where}: half way up half a second in ({shift:0.000} s off)");
                double first = Rms(read(start + shift, start + shift + 0.1)) / middle, half = Rms(read(start + shift + 0.45, start + shift + 0.55)) / middle,
                    last = Rms(read(end + shift - 0.1, end + shift)) / middle, before = Rms(read(end + shift - 1.05, end + shift - 0.95)) / middle;
                Assert.True(before > 0.9, $"{where}: whole until its fade out starts ({before:0.000})");
                string seen = string.Join(" ", Enumerable.Range(-2, 14).Select(i => (Rms(read(Math.Max(0, start + i * 0.1), start + (i + 1) * 0.1)) / middle).ToString("0.00")));
                Assert.True(first < 0.12, $"{where}: it comes in from silence ({first:0.000}; each 100 ms from 0.2 s before: {seen})");
                Assert.True(half is > 0.38 and < 0.62, $"{where}: half way up after half its fade ({half:0.000})");
                Assert.True(last < 0.12, $"{where}: it goes out to silence ({last:0.000})");
            }
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void The_edits_own_fade_covers_every_track()
    {
        TestFfmpeg.Load();
        Assert.Near(0, SoundFade.Whole(0, 10, 2, 1), 1e-9, "silent at the start");
        Assert.Near(0.5, SoundFade.Whole(1, 10, 2, 1), 1e-9, "half way up");
        Assert.Near(1, SoundFade.Whole(5, 10, 2, 1), 1e-9, "whole in the middle");
        Assert.Near(0.5, SoundFade.Whole(9.5, 10, 2, 1), 1e-9, "half way down");
        Assert.Near(1, SoundFade.Whole(0, 10, 0, 0), 1e-9, "no fade: as it is from the first sample");
        string dir = Folder();
        try
        {
            var info = ClipTranscoder.Probe(Five);
            var p = EditProject.For(Five, info.Duration) with { FadeIn = 1, FadeOut = 0.5 };
            var graph = EditGraph.Build(p, info.Width, info.Height, info.Fps, info.AudioStreams, new Dictionary<Guid, Overlay>(), TrackLayout.Of(info));
            Assert.True(graph.AudioOutputs.Count > 1, "the fixture keeps its tracks");
            foreach (string output in graph.AudioOutputs)
                Assert.True(graph.Audio.Contains($"[{output}w]afade=t=in:d=1,afade=t=out:st=") && graph.Audio.Contains($":d=0.5[{output}]"), $"the mix and every track fade: {output}");
            string plain = EditExportTests.Export(Five, p with { FadeIn = 0, FadeOut = 0 }, Path.Combine(dir, "plain.mp4")).Path;
            string faded = EditExportTests.Export(Five, p, Path.Combine(dir, "faded.mp4")).Path;
            int heard = 0;
            for (int track = 0; track < ClipTranscoder.Probe(plain).AudioStreams; track++)
            {
                double was = Rms(EditExportTests.Samples(plain, track, 0.02, 0.1)), now = Rms(EditExportTests.Samples(faded, track, 0.02, 0.1));
                if (was < 0.01)
                    continue; // a track silent there says nothing
                heard++;
                Assert.True(now < was * 0.2, $"track {track} comes in from silence ({now:0.0000} against {was:0.0000})");
                double after = Rms(EditExportTests.Samples(plain, track, 1.1, 1.3)), whole = Rms(EditExportTests.Samples(faded, track, 1.1, 1.3)) / after;
                Assert.True(after < 0.01 || whole is > 0.9 and < 1.1, $"track {track} is itself after the fade ({whole:0.00})");
            }
            Assert.True(heard >= 2, $"the mix and at least one track beside it were heard ({heard})");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void Dragging_a_fade_handle_sets_the_fade_and_is_one_undo_step() => TestKit.OnSta(() =>
    {
        var tune = new SoundItem(Guid.NewGuid(), 2, 12, @"D:\Music\tune.wav");
        var vm = new EditorViewModel(EditProject.For(@"C:\Clips\a.mp4", 30).With(tune), isPicture: false, EditorMode.Library, aspect: 16 / 9.0, audioStreams: 3);
        var timeline = new EditTimeline(vm);
        EditorUiTests.Shot(timeline, 1100, 320);
        Assert.Equal(0, timeline.FadeMarks(timeline.Layout()).Count, "no handles until the sound is chosen");
        vm.Select(vm.Project.Items.Single());
        EditorUiTests.Shot(timeline, 1100, 320);
        var layout = timeline.Layout();
        var marks = timeline.FadeMarks(layout);
        Assert.Equal(2, marks.Count, "a handle at each end of the chosen sound");
        Assert.True(!marks[0].End && marks[1].End && marks[0].Centre.X < marks[1].Centre.X, "the fade in's first");

        timeline.Press(marks[0].Centre);
        timeline.Drag(new Point(layout.XOf(3), marks[0].Centre.Y));
        timeline.Drag(new Point(layout.XOf(5), marks[0].Centre.Y));
        timeline.Release();
        var faded = (SoundItem)vm.Project.Items.Single();
        Assert.Near(3, faded.FadeIn, 0.05, "the fade in ends where the handle was let go");
        Assert.True(faded.Start == 2 && faded.End == 12 && faded.FadeOut == 0, "nothing else of it changed");
        Assert.Near(layout.XOf(5), timeline.FadeMarks(timeline.Layout())[0].Centre.X, 1, "the handle is where the fade ends");

        var end = timeline.FadeMarks(timeline.Layout())[1].Centre;
        timeline.Press(end);
        timeline.Drag(new Point(layout.XOf(10), end.Y));
        timeline.Release();
        Assert.Near(2, ((SoundItem)vm.Project.Items.Single()).FadeOut, 0.05, "the fade out starts where its handle was let go");

        vm.UndoCommand.Execute(null);
        faded = (SoundItem)vm.Project.Items.Single();
        Assert.True(Math.Abs(faded.FadeIn - 3) < 0.05 && faded.FadeOut == 0, "one undo takes the whole second drag back");
        vm.UndoCommand.Execute(null);
        Assert.Equal(0.0, ((SoundItem)vm.Project.Items.Single()).FadeIn, "and one more the whole first drag");
    });

    [Test]
    public static void A_fade_is_never_longer_than_its_sound()
    {
        var sound = new SoundItem(Guid.NewGuid(), 1, 3, @"C:\Music\tune.wav");
        var long_ = sound.Faded(5, 0);
        Assert.Equal(2.0, long_.FadeIn, "a fade in as long as the sound at most");
        var both = sound.Faded(1.5, 1.5);
        Assert.True(both.FadeIn == 1.5 && both.FadeOut == 0.5, "the fade out takes what the fade in leaves");
        Assert.True(sound.Faded(-1, -1) is { FadeIn: 0, FadeOut: 0 }, "never under nothing");
        // A sound made shorter after its fades were set: they give way where they are used.
        var (fadeIn, fadeOut) = SoundFade.Fit(1, 1.5, 0.5);
        Assert.True(fadeIn + fadeOut <= 1 + 1e-9 && fadeIn > 0.9, $"fitted to a 1 s sound ({fadeIn}, {fadeOut})");
        for (double at = 1; at <= 3; at += 0.25)
            Assert.True(SoundFade.Gain(at, 1, 3, 5, 5) is >= 0 and <= 1, "a gain is 0..1 whatever is asked");
        Assert.Near(0.5, SoundFade.Gain(1.0025, 1, 3, 0, 0), 1e-6, "without a fade: the 5 ms every sound has");
        string text = EditGraph.Build(EditProject.For(@"C:\Clips\a.mp4", 10).With(sound with { FadeIn = 5, FadeOut = 5 }), 1280, 720, 30, 1, new Dictionary<Guid, Overlay>()).Audio;
        Assert.True(text.Contains("afade=t=in:d=1.995,afade=t=out:st=1.995:d=0.005"), "the saved clip's fades fit too: " + text);
    }

    // ---------------------------------------------------------------- less noise, an even loudness

    const string Light = "afftdn=nr=12:nf=-40", Strong = "afftdn=nr=24:nf=-35", Even = "dynaudnorm=f=250:g=15:p=0.89:b=1";

    static double Db(double now, double was) => 20 * Math.Log10(Math.Max(now, 1e-9) / Math.Max(was, 1e-9));

    /// <summary>The 440 Hz tone's height in a stretch of sound (interleaved stereo: its left side), and the RMS of everything else in it (the hiss).</summary>
    static (double Tone, double Hiss) Parts(IReadOnlyList<double> stereo)
    {
        int n = stereo.Count / 2;
        double s = 0, c = 0, rest = 0;
        for (int i = 0; i < n; i++)
        {
            double w = 2 * Math.PI * 440 * i / 48000.0;
            s += stereo[i * 2] * Math.Sin(w);
            c += stereo[i * 2] * Math.Cos(w);
        }
        (s, c) = (s * 2 / n, c * 2 / n);
        for (int i = 0; i < n; i++)
        {
            double w = 2 * Math.PI * 440 * i / 48000.0, left = stereo[i * 2] - s * Math.Sin(w) - c * Math.Cos(w);
            rest += left * left;
        }
        return (Math.Sqrt(s * s + c * c), Math.Sqrt(rest / n));
    }

    /// <summary>A clip whose one sound is <paramref name="wav"/>: the fixture's pictures with its own sound off.</summary>
    static string ClipOf(string wav, string target)
    {
        var info = ClipTranscoder.Probe(One);
        Assert.Equal(1, info.AudioStreams, "the fixture has one sound");
        var p = (EditProject.For(One, info.Duration) with { Sound = new SoundLevels(0) }).With(new SoundItem(Guid.NewGuid(), 0, info.Duration, wav));
        return EditExportTests.Export(One, p, target).Path;
    }

    /// <summary>What the preview's player reads of an edit's first part from <paramref name="seek"/> on: the samples between two moments.</summary>
    static List<double> Previewed(EditProject p, double seek, double from, double to)
    {
        var layout = TrackLayout.Of(ClipTranscoder.Probe(p.Source));
        var mix = EditorPlayback.MixOf(EditorPlayback.PreviewSound(p.Sound, p.Kept[0], layout), EditorPlayback.PreviewFilters(p, layout));
        Assert.True(mix != null, "a cleaned sound is read through its filter");
        using var playback = new ClipPlayback(p.Source, 64, 36, mix: mix);
        playback.Seek(seek);
        var samples = new List<double>();
        while (playback.NextSound() && playback.SoundTime < to)
        {
            var pcm = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(playback.Sound);
            for (int i = 0; i < pcm.Length; i++)
                if (playback.SoundTime + i / 2 / 48000.0 is var t && t >= from && t < to)
                    samples.Add(pcm[i] / 32768.0);
        }
        return samples;
    }

    [Test]
    public static unsafe void The_shipped_ffmpeg_has_the_cleaning_filters()
    {
        TestFfmpeg.Load();
        Assert.Equal(Light, SoundCleaning.Filter(SoundClean.Light), "light");
        Assert.Equal(Strong, SoundCleaning.Filter(SoundClean.Strong), "strong");
        Assert.Equal(null, SoundCleaning.Filter(SoundClean.Off), "off is no filter");
        Assert.Equal(Even, SoundCleaning.Even, "even loudness");
        Assert.Equal(Strong + "," + Even, SoundCleaning.Chain(SoundClean.Strong, true), "the noise goes first, then the loudness");
        Assert.Equal(null, SoundCleaning.Chain(SoundClean.Off, false), "nothing asked: no filter");
        foreach (string name in new[] { "afftdn", "dynaudnorm" })
            Assert.True(FFmpeg.AutoGen.ffmpeg.avfilter_get_by_name(name) != null, $"the FFmpeg that ships has {name}");

        // Each runs on the preview's sound (16-bit stereo at 48 kHz, in the 20 ms pieces a player reads) and gives every
        // sample back where it went in, once what the noise filter gives late is left out: a second of silence, one of a
        // tone, one of silence.
        var pcm = new short[48000 * 3 * 2];
        for (int i = 48000; i < 96000; i++)
            pcm[i * 2] = pcm[i * 2 + 1] = (short)(8000 * Math.Sin(2 * Math.PI * 997 * i / 48000.0));
        var bytes = System.Runtime.InteropServices.MemoryMarshal.AsBytes(pcm.AsSpan());
        Assert.True(SoundCleaning.Delay(Light) == 0.025 && SoundCleaning.Delay(Strong + "," + Even) == 0.025 && SoundCleaning.Delay(Even) == 0 && SoundCleaning.Delay(null) == 0,
            "the noise filter is 25 ms late, the loudness is not");
        foreach (string text in new[] { Light, Strong, Even, Strong + "," + Even })
        {
            var got = new List<byte>();
            using (var filter = new SoundFilter(text, (long)Math.Round(SoundCleaning.Delay(text) * 48000)))
            {
                for (int at = 0; at < bytes.Length; at += 3840)
                    got.AddRange(filter.Push(bytes.Slice(at, Math.Min(3840, bytes.Length - at))));
                got.AddRange(filter.Flush());
            }
            Assert.True(Math.Abs(got.Count - bytes.Length) <= 4 * 2400, $"{text}: as much comes out as went in ({got.Count / 4} of {bytes.Length / 4} samples)");
            var heard = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(got));
            int first = 0, last = heard.Length / 2 - 1;
            while (first < last && Math.Abs((int)heard[first * 2]) < 2000)
                first++;
            while (last > first && Math.Abs((int)heard[last * 2]) < 2000)
                last--;
            Assert.True(Math.Abs(first - 48000) <= 48 && Math.Abs(last - 96000) <= 48, $"{text}: the tone is where it was, to a millisecond (samples {first} to {last}, not 48000 to 96000)");
        }
        // What comes before a moment can be left out (a player that starts in the middle reads a lead before it).
        using (var late = new SoundFilter(Light, 48000 + 1200))
        {
            var got = new List<byte>(late.Push(bytes));
            got.AddRange(late.Flush());
            Assert.True(Math.Abs(got.Count - bytes.Length * 2 / 3) <= 4 * 2400, $"from the second second on: two seconds ({got.Count / 4} samples)");
            Assert.True(Math.Abs((int)System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(got))[2 * 300]) > 1000, "which start with the tone");
        }
    }

    [Test]
    public static void Reduce_noise_lowers_hiss_and_keeps_a_tone()
    {
        TestFfmpeg.Load();
        string dir = Folder();
        try
        {
            // White noise at -40 dBFS under a 440 Hz tone (a one-channel file is heard 3 dB lower on each side: made that much higher).
            string hiss = Path.Combine(dir, "hiss.wav");
            AddMediaTests.Tone(hiss, 12, _ => 0.25 * Math.Sqrt(2), 0.01 * Math.Sqrt(2));
            var info = ClipTranscoder.Probe(Five);
            double start = 0.2, end = Math.Min(3.2, info.Duration - 0.2);
            Assert.True(end - start >= 2, $"the fixture is long enough ({info.Duration:0.00} s)");

            // An added sound: the preview's mix and the saved clip's own track of added sounds (its last one).
            List<double> Mixed(SoundItem sound)
            {
                var sum = new float[(int)(48000 * (end + 0.2)) * 2];
                using (var mixer = new PlacedSoundMixer())
                    mixer.Add(EditorPlayback.AddedSounds(EditProject.For(Five, info.Duration).With(sound), 1), 0, sum);
                return [.. sum.AsSpan((int)((start + 0.5) * 48000) * 2, (int)((end - start - 1) * 48000) * 2).ToArray().Select(s => s / 32768.0)];
            }
            var was = Parts(Mixed(new SoundItem(Guid.NewGuid(), start, end, hiss)));
            Assert.Near(0.25, was.Tone, 0.01, "the tone as made");
            Assert.Near(0.01, was.Hiss, 0.002, "the hiss as made: -40 dBFS");
            foreach (var (clean, least) in new[] { (SoundClean.Light, 6.0), (SoundClean.Strong, 10.0) })
            {
                var sound = new SoundItem(Guid.NewGuid(), start, end, hiss) { Clean = clean };
                var p = EditProject.For(Five, info.Duration).With(sound);
                Assert.True(Audio(p, info.AudioStreams).Contains($":streams=da,aresample=48000,{SoundCleaning.Filter(clean)},atrim=start=0.025:end="),
                    $"{clean}: its file is cleaned before it is cut, and cut 25 ms later: " + Audio(p, info.AudioStreams));
                var preview = Parts(Mixed(sound));
                string saved = EditExportTests.Export(Five, p, Path.Combine(dir, $"added-{clean}.mp4")).Path;
                var clip = Parts(EditExportTests.Samples(saved, ClipTranscoder.Probe(saved).AudioStreams - 1, start + 0.7, end - 0.7));
                foreach (var (now, where) in new[] { (preview, "the preview"), (clip, "the saved clip") })
                {
                    Assert.True(Db(now.Hiss, was.Hiss) <= -least, $"{clean}, {where}: the hiss is down by {least} dB or more ({Db(now.Hiss, was.Hiss):0.0} dB)");
                    Assert.True(Math.Abs(Db(now.Tone, was.Tone)) <= 1, $"{clean}, {where}: the tone is within 1 dB ({Db(now.Tone, was.Tone):0.00} dB)");
                }
                Assert.True(Math.Abs(Db(preview.Hiss, clip.Hiss)) <= 3, $"{clean}: the preview's hiss is the saved clip's ({Db(preview.Hiss, clip.Hiss):0.0} dB apart)");
            }

            // The clip's own sound: the same hiss as a clip's one track, read as the preview's player reads a part and saved. It
            // has been through the sound coder once: what lies under its tone is no longer plain hiss, and less of it goes
            // (about 8 dB with Strong).
            string noisy = ClipOf(hiss, Path.Combine(dir, "noisy.mp4"));
            double length = ClipTranscoder.Probe(noisy).Duration;
            Assert.True(length >= 2.5, $"the fixture is long enough ({length:0.00} s)");
            var own = Parts(EditExportTests.Samples(noisy, 0, 0.7, length - 0.7));
            Assert.True(own.Tone > 0.2 && own.Hiss is > 0.005 and < 0.02, $"the clip hisses under its tone ({own.Tone:0.000}, {own.Hiss:0.0000})");
            var q = EditProject.For(noisy, length) with { Sound = new SoundLevels { Clean = default(TrackCleans).With(0, SoundClean.Strong) } };
            Assert.True(Audio(q).StartsWith($"[a0]aresample=48000,{Strong}[ac0];[ac0]atrim=start=0.025:end="), "the clip's sound is cleaned before it is cut: " + Audio(q));
            var played = Parts(Previewed(q, 0, 0.5, length - 0.7));
            var middle = Parts(Previewed(q, 1.2, 1.2, length - 0.7));
            var kept = Parts(EditExportTests.Samples(EditExportTests.Export(noisy, q, Path.Combine(dir, "clean.mp4")).Path, 0, 0.7, length - 0.7));
            foreach (var (now, where) in new[] { (played, "the preview"), (middle, "the preview from its middle"), (kept, "the saved clip") })
            {
                Assert.True(Db(now.Hiss, own.Hiss) <= -6, $"the clip's sound, {where}: the hiss is down by 6 dB or more ({Db(now.Hiss, own.Hiss):0.0} dB)");
                Assert.True(Math.Abs(Db(now.Tone, own.Tone)) <= 1, $"the clip's sound, {where}: the tone is within 1 dB ({Db(now.Tone, own.Tone):0.00} dB)");
            }
            Assert.True(Math.Abs(Db(played.Hiss, kept.Hiss)) <= 3 && Math.Abs(Db(middle.Hiss, played.Hiss)) <= 1,
                $"the clip's sound: the preview's hiss is the saved clip's, wherever the playing starts ({Db(played.Hiss, kept.Hiss):0.0} dB and {Db(middle.Hiss, played.Hiss):0.0} dB apart)");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    /// <summary>The RMS of a stretch of a sound read from its start (interleaved stereo at 48 kHz), between two of its moments.</summary>
    static double Rms(List<double> stereo, double from, double to)
    {
        int a = Math.Clamp((int)Math.Round(from * 48000) * 2, 0, stereo.Count), b = Math.Clamp((int)Math.Round(to * 48000) * 2, a, stereo.Count);
        return Rms(stereo.GetRange(a, b - a));
    }

    /// <summary>
    /// Where a tone in it starts (or stops): the middle of the first 10 ms at or over (or under) half of <paramref name="full"/>,
    /// looked for from a moment on in steps of 5 ms.
    /// </summary>
    static double Edge(List<double> stereo, double from, double full, bool rising)
    {
        for (double t = from; (t + 0.01) * 96000 < stereo.Count; t += 0.005)
            if (Rms(stereo, t, t + 0.01) >= full / 2 == rising)
                return t + 0.005;
        return double.NaN;
    }

    [Test]
    public static void A_cleaned_sound_stays_in_time_with_the_picture()
    {
        TestFfmpeg.Load();
        string dir = Folder();
        try
        {
            // A clip whose one sound is a tone from 4.6 s to 5.6 s over a faint hiss, with less noise and an even loudness.
            string wav = Path.Combine(dir, "beep.wav");
            AddMediaTests.Tone(wav, 8, t => t is >= 4.6 and < 5.6 ? 0.3 : 0, 0.003);
            string clip = ClipOf(wav, Path.Combine(dir, "beep.mp4"));
            double length = ClipTranscoder.Probe(clip).Duration;
            Assert.True(length >= 5.9, $"the fixture is long enough ({length:0.00} s)");
            EditProject Cleaned(EditProject p) => p with { Sound = new SoundLevels { Clean = default(TrackCleans).With(0, SoundClean.Strong) }, EvenLoudness = true };
            // A saved edit's tone: where it starts and stops, and its lowest 20 ms (of its level) in a stretch that lies inside it.
            (double On, double Off, double Dip) Ends(EditProject p, string name, double inside, double dipFrom, double dipTo)
            {
                var sound = EditExportTests.Samples(EditExportTests.Export(p.Source, p, Path.Combine(dir, name)).Path, 0, 0, p.OutputDuration);
                double full = Rms(sound, inside, inside + 0.25), on = Edge(sound, 0.1, full, rising: true);
                return (on, Edge(sound, on + 0.3, full, rising: false), Enumerable.Range(0, (int)((dipTo - dipFrom) * 100)).Min(i => Rms(sound, dipFrom + i * 0.01, dipFrom + 0.02 + i * 0.01)) / full);
            }

            // Kept from 4.1 s on (the export starts reading in the middle of the file), in two parts that meet at 5 s, inside
            // the tone: it must start half a second in, stop a second later and go on through the split as if it were not
            // there. Against the uncleaned edit's own ends (the same clock, whatever it is).
            var plain = EditProject.For(clip, length) with { Kept = [new ClipSpan(4.1, 5), new ClipSpan(5, length)] };
            var cleaned = Cleaned(plain);
            var was = Ends(plain, "plain.mp4", 0.85, 0.75, 1.15);
            var now = Ends(cleaned, "cleaned.mp4", 0.85, 0.75, 1.15);
            Assert.True(Math.Abs(was.On - 0.5) < 0.3 && Math.Abs(was.Off - was.On - 1) < 0.03 && was.Dip > 0.8,
                $"the edit as it is: the tone from about 0.5 s for a second, whole through the split ({was.On:0.000} to {was.Off:0.000}, {was.Dip:0.00})");
            Assert.True(Math.Abs(now.On - was.On) <= 0.012 && Math.Abs(now.Off - was.Off) <= 0.012,
                $"the saved clip: the cleaned tone starts and stops where it did ({now.On - was.On:0.000} s and {now.Off - was.Off:0.000} s off)");
            Assert.True(now.Dip > 0.8, $"the saved clip: the tone goes on through the split ({now.Dip:0.00} of its level at its lowest there)");

            // The preview, part by part as the player reads them: the first from the edit's start, the second from the split.
            var first = Previewed(cleaned, 4.1, 4.1, 5);
            var second = Previewed(cleaned, 5, 5, length);
            double on = 4.1 + Edge(first, 0.1, Rms(first, 0.6, 0.85), rising: true), off = 5 + Edge(second, 0.2, Rms(second, 0.05, 0.35), rising: false);
            Assert.True(Math.Abs(on - 4.6) <= 0.012 && Math.Abs(off - 5.6) <= 0.012, $"the preview: the cleaned tone starts at 4.6 s and stops at 5.6 s of the clip ({on:0.000}, {off:0.000})");
            double last = Rms(first, 0.88, 0.9), next = Rms(second, 0, 0.02);
            Assert.True(Math.Abs(Db(next, last)) < 0.5, $"the preview: the second part goes on at the level the first ended at ({Db(next, last):0.00} dB apart)");

            // Two parts far apart, in the clip twice over (the export jumps over what lies between them, so the filters hear a
            // break in the track): the second, which begins inside the second tone, is still cut where it was.
            string twice = ClipJoiner.Join(clip, clip, dir, null, CancellationToken.None).Path;
            var apart = EditProject.For(twice, ClipTranscoder.Probe(twice).Duration) with { Kept = [new ClipSpan(0.2, 0.8), new ClipSpan(length + 4.9, length + 6)] };
            was = Ends(apart, "apart.mp4", 0.85, 0.85, 1.1);
            now = Ends(Cleaned(apart), "apart-cleaned.mp4", 0.85, 0.85, 1.1);
            Assert.True(EditExporter.LastSeeks >= 1, "the gap was jumped over");
            Assert.True(Math.Abs(was.On - 0.6) < 0.3 && Math.Abs(was.Off - was.On - 0.7) < 0.1, $"the edit as it is: the tone from the cut at 0.6 s for about 0.7 s ({was.On:0.000} to {was.Off:0.000})");
            Assert.True(Math.Abs(now.On - was.On) <= 0.012 && Math.Abs(now.Off - was.Off) <= 0.012 && now.Dip > 0.8,
                $"after a jump: the cleaned tone starts and stops where it did ({now.On - was.On:0.000} s and {now.Off - was.Off:0.000} s off, {now.Dip:0.00})");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void Even_loudness_brings_a_quiet_half_towards_a_loud_half()
    {
        TestFfmpeg.Load();
        string dir = Folder();
        try
        {
            // A clip whose one sound is a tone, loud in its first half and a tenth as high in its second.
            double length = ClipTranscoder.Probe(One).Duration, half = length / 2;
            Assert.True(length >= 5.5, $"the fixture is long enough for the loudness to settle ({length:0.00} s)");
            string wav = Path.Combine(dir, "halves.wav");
            AddMediaTests.Tone(wav, length + 1, t => (t < half ? 0.3 : 0.03) * Math.Sqrt(2), 0);
            string clip = ClipOf(wav, Path.Combine(dir, "halves.mp4"));
            length = ClipTranscoder.Probe(clip).Duration;
            // Heard well inside each half (the saved clip's sound clock is a little ahead of the edit's).
            (double Loud, double Quiet) Halves(Func<double, double, List<double>> read) => (Rms(read(0.3, 0.8)), Rms(read(length - 0.8, length - 0.3)));
            var was = Halves((from, to) => EditExportTests.Samples(clip, 0, from, to));
            Assert.True(was.Loud / was.Quiet is > 8 and < 12, $"a tenth as loud in its second half ({was.Loud / was.Quiet:0.0})");

            var p = EditProject.For(clip, length) with { EvenLoudness = true };
            Assert.True(Audio(p).StartsWith($"[a0]aresample=48000,{Even}[ac0];[ac0]atrim=start=0:end="), "evened before it is cut and levelled: " + Audio(p));
            var preview = Halves((from, to) => Previewed(p, 0, from, to));
            string saved = EditExportTests.Export(clip, p, Path.Combine(dir, "even.mp4")).Path;
            var kept = Halves((from, to) => EditExportTests.Samples(saved, 0, from, to));
            foreach (var (now, where) in new[] { (preview, "the preview"), (kept, "the saved clip") })
            {
                Assert.True(now.Quiet > was.Quiet * 2, $"{where}: the quiet half is brought up ({now.Quiet:0.000} from {was.Quiet:0.000})");
                Assert.True(now.Loud / now.Quiet < was.Loud / was.Quiet / 2, $"{where}: the halves are nearer each other ({now.Loud / now.Quiet:0.0} from {was.Loud / was.Quiet:0.0})");
            }
            Assert.True(Math.Abs(Db(preview.Quiet, kept.Quiet)) <= 1.5 && Math.Abs(Db(preview.Loud, kept.Loud)) <= 1.5,
                $"the preview is as loud as the saved clip ({Db(preview.Loud, kept.Loud):0.0} dB and {Db(preview.Quiet, kept.Quiet):0.0} dB apart)");
            // Played from a moment where the loudness is still coming up, it sounds as it does played through to there: the
            // reader has heard what comes before (without that it would be at full gain at once, some 5 dB louder).
            double at = half + 1.4, through = Rms(Previewed(p, 0, at, at + 0.4)), fromThere = Rms(Previewed(p, at, at, at + 0.4));
            Assert.True(Math.Abs(Db(fromThere, through)) <= 1.5, $"from the middle as played through ({Db(fromThere, through):0.00} dB apart)");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void Off_writes_what_it_always_did()
    {
        var plain = EditProject.For(@"C:\Clips\a.mp4", 10);
        Assert.Equal("[a0]atrim=start=0:end=10,asetpts=PTS-STARTPTS,volume=1[aout]", Audio(plain), "a one-track clip, as before");
        Assert.True(plain is { EvenLoudness: false, IsUnchanged: true } && plain.Sound.Clean.IsPlain && plain.Sound.Clean[0] == SoundClean.Off, "nothing is cleaned until asked");
        Assert.Equal(new SoundLevels(), new SoundLevels { Clean = default(TrackCleans).With(2, SoundClean.Light).With(2, SoundClean.Off) }, "off again is as never set");

        // One track: it goes through its filters once, whole (the noise first, then the loudness), then is cut as it always was,
        // 25 ms later (what the noise filter gives late).
        var one = plain.SplitAt(4) with { Sound = new SoundLevels(0.5) };
        var cleaned = one with { Sound = one.Sound with { Clean = one.Sound.Clean.With(0, SoundClean.Light) }, EvenLoudness = true };
        string first = $"[a0]aresample=48000,{Light},{Even}[ac0];";
        Assert.True(Audio(cleaned).StartsWith(first + "[ac0]asplit=2"), "cleaned before it is split into its parts: " + Audio(cleaned));
        Assert.Equal(Audio(one), Audio(cleaned).Replace(first, "").Replace("[ac0]", "[a0]").Replace("start=0.025:end=4.025", "start=0:end=4").Replace("start=4.025:end=10.025", "start=4:end=10"),
            "nothing else moves");
        Assert.True(!cleaned.IsUnchanged && (plain with { EvenLoudness = true }) is { IsUnchanged: false, PlainTrim: null }
            && (plain with { Sound = cleaned.Sound with { All = 1 } }) is { IsUnchanged: false, PlainTrim: null }, "a cleaned sound is an edit, and is not copied as a trim");
        Assert.True((plain with { FadeIn = 1 }) is { IsUnchanged: false, PlainTrim: null } && (plain with { FadeOut = 1 }) is { IsUnchanged: false, PlainTrim: null },
            "nor is an edit whose sound only fades in or out");

        // A clip with its own tracks: untouched they are kept as recorded; one cleaned and they are mixed again, that one through its filter.
        string tracks = Audio(plain, 3);
        Assert.True(!tracks.Contains("amix") && !tracks.Contains("afftdn") && !tracks.Contains("dynaudnorm") && !tracks.Contains("aresample"), "as recorded: " + tracks);
        var mic = plain with { Sound = new SoundLevels { Clean = default(TrackCleans).With(1, SoundClean.Strong) } };
        string mixed = Audio(mic, 3), micFirst = $"[a2]aresample=48000,{Strong}[ac2];";
        Assert.True(mixed.Contains(micFirst) && mixed.Contains("[ac2]atrim=start=0.025:end=10.025,asetpts=PTS-STARTPTS,volume=1,")
            && mixed.Contains("[a1]atrim=start=0:end=10,asetpts=PTS-STARTPTS,volume=1,") && mixed.Contains("amix=inputs=2"),
            "the second track is cleaned, the first is not, and the mix is made of both: " + mixed);
        var levelled = plain with { Sound = new SoundLevels { Tracks = default(TrackLevels).With(0, 0.5) } };
        Assert.Equal(Audio(levelled, 3), Audio(levelled with { Sound = levelled.Sound with { Clean = mic.Sound.Clean } }, 3)
            .Replace(micFirst, "").Replace("[ac2]", "[a2]").Replace("start=0.025:end=10.025", "start=0:end=10"), "tracks already mixed: only the filter is new");
        string even = Audio(plain with { EvenLoudness = true }, 3);
        Assert.True(even.StartsWith($"[a1]aresample=48000,{Even}[ac1];[a2]aresample=48000,{Even}[ac2];"), "even loudness is on each of the clip's own tracks: " + even);

        // A piece of a track at its own level is levelled after the track is cleaned (or an even loudness would undo it), where the cleaned sound is.
        var piece = (plain with { Kept = [new ClipSpan(2, 10)], EvenLoudness = true }).SplitTrack(1, 4).SplitTrack(1, 6).WithTrackPieceLevel(1, 4, 6, 0);
        string muted = "afade=t=out:st=4:d=0.005:silence=0:unity=1:enable='lt(t,5)',afade=t=in:st=5.995:d=0.005:silence=0:unity=1:enable='gte(t,5)',atrim=start=2:end=10,";
        Assert.True(Audio(piece with { EvenLoudness = false }, 3).Contains("[a2]" + muted), "a muted piece, as before");
        Assert.True(Audio(piece, 3).Contains("[ac2]" + muted), "evened first, then the same piece: " + Audio(piece, 3));
        string late = Audio(piece with { EvenLoudness = false, Sound = mic.Sound }, 3);
        Assert.True(late.Contains("[ac2]afade=t=out:st=4.025:d=0.005:silence=0:unity=1:enable='lt(t,5.025)',") && late.Contains("atrim=start=2.025:end=10.025,"),
            "with less noise the piece and the cut are 25 ms later, where that sound is: " + late);

        // An added sound.
        var sound = new SoundItem(Guid.NewGuid(), 1, 3, @"C:\Music\tune.wav");
        Assert.Equal(Audio(plain.With(sound)), Audio(plain.With(sound with { Clean = SoundClean.Light })).Replace($",aresample=48000,{Light},atrim=start=0.025:end=2.025,", ",atrim=start=0:end=2,"),
            "an added sound: only its filter is new");
        Assert.True(!Audio(plain.With(sound) with { EvenLoudness = true }).Contains("streams=da,aresample"), "added sounds are not evened");

        // The preview reads the same filters.
        var layout = TrackLayout.Of([], 3);
        Assert.Equal(0, EditorPlayback.PreviewFilters(plain, layout).Count, "none: the tracks are read as they are");
        Assert.True(EditorPlayback.PreviewFilters(mic with { EvenLoudness = true }, layout) is [Even, Strong + "," + Even], "each track's own, in the saved clip's order");
        Assert.True(EditorPlayback.PreviewFilters(cleaned, TrackLayout.Of([], 1)) is [Light + "," + Even], "a one-track clip: its one sound");
        Assert.True(EditorPlayback.MixOf(EditorPlayback.PreviewSound(plain.Sound, plain.Kept[0], TrackLayout.Of([], 1)), []) == null, "one track untouched plays as it always did");
        Assert.True(EditorPlayback.MixOf(EditorPlayback.PreviewSound(cleaned.Sound, cleaned.Kept[0], TrackLayout.Of([], 1)), [Light]) is { Gains: [1.0], Filters: [Light] },
            "one track cleaned: read through its filter at gain 1 (its level stays the player's volume)");
        Assert.Equal(Light, EditorPlayback.AddedSounds(plain.With(sound with { Clean = SoundClean.Light }), 1).Single().Filter, "an added sound's");
        Assert.Equal(null, EditorPlayback.AddedSounds(plain.With(sound), 1).Single().Filter, "and none");
    }

    [Test]
    public static void The_choices_round_trip_in_a_draft()
    {
        string drafts = Folder();
        try
        {
            string clip = Path.Combine(drafts, "a.mp4");
            File.WriteAllBytes(clip, [1, 2, 3]);
            var sound = new SoundItem(Guid.NewGuid(), 1, 3, @"C:\Music\tune.wav") { Clean = SoundClean.Strong };
            var p = EditProject.For(clip, 30).With(sound) with
            {
                Sound = new SoundLevels { Clean = default(TrackCleans).With(0, SoundClean.Light).With(3, SoundClean.Strong) },
                EvenLoudness = true,
            };
            EditDraft.Save(drafts, clip, p);
            var back = EditDraft.Load(drafts, clip, 30);
            Assert.True(back != null, "the draft opens");
            Assert.True(back!.EvenLoudness, "even loudness");
            Assert.Equal(p.Sound, back.Sound, "each track's cleaning");
            Assert.True(back.Sound.Clean[0] == SoundClean.Light && back.Sound.Clean[1] == SoundClean.Off && back.Sound.Clean[3] == SoundClean.Strong, "track by track");
            Assert.Equal(SoundClean.Strong, ((SoundItem)back.Items.Single()).Clean, "an added sound's");
            // A draft without any of it: nothing is cleaned.
            EditDraft.Save(drafts, clip, EditProject.For(clip, 30).SplitAt(4));
            var old = EditDraft.Load(drafts, clip, 30);
            Assert.True(old is { EvenLoudness: false } && old.Sound.Clean.IsPlain, "a plain draft has no cleaning");
        }
        finally
        {
            Directory.Delete(drafts, true);
        }
    }

    [Test]
    public static void The_cleaning_controls_set_the_chosen_track_and_sound() => TestKit.OnSta(() =>
    {
        var tune = new SoundItem(Guid.NewGuid(), 2, 12, @"D:\Music\tune.wav");
        var vm = new EditorViewModel(EditProject.For(@"C:\Clips\a.mp4", 30).With(tune), isPicture: false, EditorMode.Library, aspect: 16 / 9.0, audioStreams: 3)
        {
            EditorLayout = EditorLook.Advanced,
        };
        Assert.True(!vm.ShowsClean, "nothing chosen: no noise choice yet");
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        vm.ChooseTrack(1, null);
        Assert.True(vm.ShowsClean && vm.ChosenClean == SoundClean.Off, "a track of the clip: off until asked");
        vm.ChosenClean = SoundClean.Strong;
        Assert.True(vm.Project.Sound.Clean[1] == SoundClean.Strong && vm.Project.Sound.Clean[0] == SoundClean.Off, "set on that track alone");
        Assert.Equal(1, vm.ChosenTrack, "the track stays chosen");

        raised.Clear();
        vm.Select(vm.Project.Items.Single());
        Assert.True(raised.Contains(nameof(EditorViewModel.ChosenClean)) && raised.Contains(nameof(EditorViewModel.ShowsFades)), "another thing chosen: its own values show");
        Assert.True(vm.ShowsClean && vm.ChosenClean == SoundClean.Off, "an added sound: its own, off");
        vm.ChosenClean = SoundClean.Light;
        Assert.Equal(SoundClean.Light, ((SoundItem)vm.Project.Items.Single()).Clean, "set on the sound");
        Assert.Equal(SoundClean.Strong, vm.Project.Sound.Clean[1], "the track keeps its own");

        vm.EvenLoudness = true;
        Assert.True(vm.Project.EvenLoudness, "even loudness is the whole edit's");
        vm.UndoCommand.Execute(null);
        vm.UndoCommand.Execute(null);
        Assert.True(!vm.EvenLoudness && vm.ChosenClean == SoundClean.Off && vm.Project.Sound.Clean[1] == SoundClean.Strong, "each choice is one step to undo");

        vm.ChosenClean = SoundClean.Strong;
        vm.ResetTrackCommand.Execute(null);
        Assert.Equal(SoundClean.Off, ((SoundItem)vm.Project.Items.Single()).Clean, "Reset takes the sound's cleaning off too");

        vm.EditorLayout = EditorLook.Simple;
        Assert.True(!vm.ShowsClean, "Simple shows none of it");

        var one = new EditorViewModel(EditProject.For(@"C:\Clips\a.mp4", 30), isPicture: false, EditorMode.Library, aspect: 16 / 9.0, audioStreams: 1);
        one.AllClean = SoundClean.Light;
        Assert.Equal(SoundClean.Light, one.Project.Sound.Clean[0], "a one-track clip: its one sound's, kept in the first place");
    });
}
