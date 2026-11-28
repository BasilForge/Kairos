using Kairos.Engine;
using Kairos.Engine.Audio;
using Kairos.Engine.Edit;
using Kairos.Engine.Share;
using Kairos.Settings;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

public static class AddMediaTests
{
    static string Share(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Share", name);

    static double Peak(string clip, int track, double from, double to)
    {
        using var playback = new ClipPlayback(clip, 64, 36, track);
        playback.Seek(from);
        int peak = 0;
        while (playback.NextSound() && playback.SoundTime < to)
        {
            var bytes = playback.Sound;
            for (int i = 0; i + 1 < bytes.Length; i += 2)
                peak = Math.Max(peak, Math.Abs((int)(short)(bytes[i] | bytes[i + 1] << 8)));
        }
        return peak / 32768.0;
    }

    static string SaveEdit(EditProject p, string dir, string name = "o.mp4", int? streams = null)
    {
        var info = ClipTranscoder.Probe(p.Source);
        var graph = EditGraph.Build(p, info.Width, info.Height, info.Fps, streams ?? info.AudioStreams, new Dictionary<Guid, Overlay>(), streams == 0 ? null : TrackLayout.Of(info));
        var plan = EncoderPresets.Plan(VideoCodec.H264, QualityPreset.High, info.Width, info.Height, 60, 22, 40, nvencAvailable: true);
        return EditExporter.Export(p.Source, Path.Combine(dir, name), graph, plan, null, CancellationToken.None).Path;
    }

    [Test]
    public static void Sounds_save_with_any_name_and_over_any_part()
    {
        TestFfmpeg.Load();
        string dir = Folder(), five = Share("clip-h264-5tracks.mp4"), one = Share("clip-h264.mp4");
        try
        {
            string sound = Path.Combine(dir, "Don't [stop], now; (x) = لقطة.wav");
            File.WriteAllBytes(sound, Kairos.App.Chime.Wav());
            var info = ClipTranscoder.Probe(one);
            var p = EditProject.For(one, info.Duration).SplitAt(1).SplitAt(2);
            p = p with { Kept = [p.Kept[0] with { Reversed = true }, p.Kept[1] with { Speed = 2 }, p.Kept[2]] };
            p = p.FreezeAt(p.OutputDuration - 0.5, 1, 0.05).With(new SoundItem(Guid.NewGuid(), 0.2, info.Duration, sound));
            string saved = SaveEdit(p, dir);
            Assert.True(Math.Abs(ClipTranscoder.Probe(saved).Duration - p.OutputDuration) < 0.3, "backwards, faster and frozen parts: as long as the edit");

            var many = ClipTranscoder.Probe(five);
            var q = EditProject.For(five, many.Duration).With(new SoundItem(Guid.NewGuid(), 1, 2, sound));
            var kept = ClipTranscoder.Probe(SaveEdit(q, dir, "t.mp4"));
            int room = many.AudioStreams < 6 ? 1 : 0;
            Assert.Equal(many.AudioStreams + room, kept.AudioStreams, "the added sound keeps a track of its own, so the tracks still add up");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void A_clip_with_no_sound_joins_either_way()
    {
        TestFfmpeg.Load();
        string dir = Folder(), one = Share("clip-h264.mp4");
        try
        {
            var info = ClipTranscoder.Probe(one);
            string silent = SaveEdit(EditProject.For(one, info.Duration), dir, "silent.mp4", 0);
            Assert.Equal(0, ClipTranscoder.Probe(silent).AudioStreams, "no sound in it");
            string work = Path.Combine(dir, "work");
            var after = ClipTranscoder.Probe(ClipJoiner.Join(one, silent, work, null, CancellationToken.None).Path);
            Assert.True(after.AudioStreams > 0 && after.Duration > info.Duration * 1.8, "added after a clip with sound");
            var before = ClipTranscoder.Probe(ClipJoiner.Join(silent, one, work, null, CancellationToken.None).Path);
            Assert.True(before.Duration > info.Duration * 1.8, "and before one");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void Trimming_a_sounds_start_keeps_the_rest_where_it_was()
    {
        var sound = new SoundItem(Guid.NewGuid(), 2, 8, "s.wav", 1);
        var later = sound.StartingAt(3);
        Assert.True(later.Start == 3 && later.From == 2 && later.End == 8, "a second skipped");
        var earlier = sound.StartingAt(0);
        Assert.True(earlier.Start == 1 && earlier.From == 0, "no earlier than the file's own start");
    }

    [Test]
    public static void A_sound_is_heard_at_its_place_in_a_real_export_and_nowhere_else()
    {
        TestFfmpeg.Load();
        string dir = Folder(), five = Share("clip-h264-5tracks.mp4");
        try
        {
            var info = ClipTranscoder.Probe(five);
            // The clip's mix is quiet before 1 s except Discord: a loud added sound from 0.2 to 0.6 stands out on the mix only.
            byte[] wav = Kairos.App.Chime.Wav();
            string sound = Path.Combine(dir, "bed sound.wav");
            File.WriteAllBytes(sound, wav);
            var item = new SoundItem(Guid.NewGuid(), 2, 2.25, sound, 0, 2);
            var p = EditProject.For(five, info.Duration).With(item);
            var graph = EditGraph.Build(p, info.Width, info.Height, info.Fps, info.AudioStreams, new Dictionary<Guid, Overlay>(), TrackLayout.Of(info));
            Assert.True(graph.Audio.Contains("amovie"), "the sound is read in the graph");
            Assert.True(!graph.Video.Contains("bed sound"), "and it is not drawn");
            var plan = EncoderPresets.Plan(VideoCodec.H264, QualityPreset.High, info.Width, info.Height, 60, 22, 40, nvencAvailable: true);
            string saved = EditExporter.Export(five, Path.Combine(dir, "o.mp4"), graph, plan, null, CancellationToken.None).Path;
            var without = EditGraph.Build(EditProject.For(five, info.Duration), info.Width, info.Height, info.Fps, info.AudioStreams, new Dictionary<Guid, Overlay>(), TrackLayout.Of(info));
            string plain = EditExporter.Export(five, Path.Combine(dir, "p.mp4"), without, plan, null, CancellationToken.None).Path;
            Assert.True(Peak(saved, 0, 2.02, 2.2) > Peak(plain, 0, 2.02, 2.2) + 0.02, "louder where the sound plays");
            Assert.True(Math.Abs(ClipTranscoder.Probe(saved).Duration - info.Duration) < 0.3, "the edit keeps its length");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void Adding_a_clip_makes_a_part_and_undo_goes_back()
    {
        TestFfmpeg.Load();
        string clip = Share("clip-h264.mp4");
        var info = ClipTranscoder.Probe(clip);
        var vm = new EditorViewModel(EditProject.For(clip, info.Duration), false, EditorMode.Library, 16.0 / 9, info.AudioStreams, null, null, info.Width, info.Fps);
        try
        {
            vm.AddVideosAsync([clip]).GetAwaiter().GetResult();
            Assert.True(!vm.IsSaving, "done");
            Assert.Equal(2, vm.Project.Kept.Count, "a part for the added clip");
            Assert.True(Math.Abs(vm.Project.OutputDuration - info.Duration * 2) < 0.4, $"twice as long ({vm.Project.OutputDuration})");
            Assert.True(vm.IsJoined, "on a working file");
            Assert.Equal(Path.GetFileNameWithoutExtension(clip), vm.Title, "still named after the clip");
            vm.PrepareExport();
            Assert.Equal(Path.GetDirectoryName(clip), vm.ExportFolder, "saved beside the clip");
            Assert.True(!vm.ExportCanReplace, "with no one original to replace");
            vm.UndoCommand.Execute(null);
            Assert.Equal(clip, vm.Project.Source, "undo: the clip again");
            Assert.Equal(1, vm.Project.Kept.Count, "one part");
        }
        finally
        {
            vm.DeleteWorkFiles();
        }
    }

    [Test]
    public static void Adding_a_clip_asks_for_the_room_it_needs()
    {
        TestFfmpeg.Load();
        Kairos.App.Text.Language = "en";
        string clip = Share("clip-h264.mp4");
        var info = ClipTranscoder.Probe(clip);
        var vm = new EditorViewModel(EditProject.For(clip, info.Duration), false, EditorMode.Library, 16.0 / 9, info.AudioStreams, null, null, info.Width, info.Fps);
        var free = EditorViewModel.FreeBytes;
        EditorViewModel.FreeBytes = _ => 1024L * 1024 * 1024; // 1 GB free: the margin alone
        try
        {
            vm.AddVideosAsync([clip]).GetAwaiter().GetResult();
            string drive = Path.GetPathRoot(Path.GetFullPath(vm.WorkFolder))!.TrimEnd('\\');
            long more = ClipJoiner.RoomFor(clip, clip) - 1024L * 1024 * 1024;
            Assert.Equal(EditorViewModel.NoSpace(drive, more), vm.SaveError, "says which drive and how much to free, nothing before it");
            Assert.True(vm.SaveError.StartsWith("Drive " + drive, StringComparison.Ordinal), vm.SaveError);
            Assert.True(vm.Project.Source == clip && vm.Project.Kept.Count == 1, "the edit is unchanged");
            Assert.True(more == new FileInfo(clip).Length * 2, "the same kind of clip: the joined file's room");
        }
        finally
        {
            EditorViewModel.FreeBytes = free;
            vm.DeleteWorkFiles();
        }
    }

    [Test]
    public static void A_working_file_no_undo_reaches_is_deleted()
    {
        TestFfmpeg.Load();
        string clip = Share("clip-h264.mp4");
        var info = ClipTranscoder.Probe(clip);
        var vm = new EditorViewModel(EditProject.For(clip, info.Duration), false, EditorMode.Library, 16.0 / 9, info.AudioStreams, null, null, info.Width, info.Fps);
        try
        {
            vm.AddVideosAsync([clip]).GetAwaiter().GetResult();
            string work = vm.Project.Source;
            Assert.True(ClipJoiner.IsWorkFile(work) && !ClipJoiner.IsWorkFile(clip), "a working file, told apart from a clip");
            vm.UndoCommand.Execute(null);
            Assert.True(File.Exists(work), "redo still reaches it");
            vm.Apply(vm.Project.SplitAt(1));
            Assert.True(!File.Exists(work), "a change after the undo: no step reaches it, it goes");
        }
        finally
        {
            vm.DeleteWorkFiles();
        }
        Assert.True(ClipJoiner.IsWorkFile(@"D:\.kairos-edittemp\ab12cd34\x.mp4") && ClipJoiner.IsWorkFile(@"C:\Users\x\AppData\Local\Kairos\EditTemp\x.mp4"),
            "on any drive");
        Assert.True(!ClipJoiner.IsWorkFile(@"D:\Clips\EditTemp game\x.mp4"), "a clips folder of another name is not one");
    }

    static SoundItem Sound(double start, double end, double from = 0, double fileSeconds = 0) =>
        new(Guid.NewGuid(), start, end, "s.wav", from) { FileSeconds = fileSeconds };

    /// <summary>A steady made-up tone (330 Hz, peak 0.3) as a WAV file.</summary>
    internal static void Tone(string path, double seconds)
    {
        var mix = new double[(int)(48000 * seconds)];
        for (int i = 0; i < mix.Length; i++)
            mix[i] = Math.Sin(2 * Math.PI * 330 * i / 48000.0);
        File.WriteAllBytes(path, Kairos.App.Chime.ToWav(mix, 48000, 0.3));
    }

    /// <summary>
    /// A made-up 440 Hz tone as high as <paramref name="level"/> says at each second, over white noise of RMS
    /// <paramref name="hiss"/> (0.01: -40 dBFS), as a WAV file; the same every time.
    /// </summary>
    internal static void Tone(string path, double seconds, Func<double, double> level, double hiss)
    {
        var random = new Random(12);
        var mix = new double[(int)(48000 * seconds)];
        for (int i = 0; i < mix.Length; i++)
            mix[i] = level(i / 48000.0) * Math.Sin(2 * Math.PI * 440 * i / 48000.0)
                + hiss * Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
        File.WriteAllBytes(path, Kairos.App.Chime.ToWav(mix, 48000, mix.Max(Math.Abs)));
    }

    [Test]
    public static void A_sound_stays_at_its_edit_time_when_a_part_before_it_is_cut()
    {
        var sound = Sound(10, 12);
        var p = EditProject.For("c.mp4", 30).SplitAt(2).SplitAt(4).With(sound);
        var cut = p.WithoutParts([1]); // two seconds before it go
        Assert.True(TimelineMath.ItemBars(cut).Single() is { Start: 10, End: 12 }, "its bar stays at 10..12 of the edit");
        Assert.Equal(sound, cut.Items.Single(), "and so do its times");
        Assert.True(TimelineMath.ItemBars(p.WithParts([0], k => k with { Speed = 2 })).Single() is { Start: 10, End: 12 }, "a faster part before it leaves it too");
        var late = EditProject.For("c.mp4", 30).SplitAt(10).SplitAt(20).With(Sound(15, 25));
        Assert.True(TimelineMath.ItemBars(late.WithoutParts([1])).Single() is { Start: 15, End: 20 }, "the edit now ends at 20: its bar stops there");
        Assert.Equal(0, TimelineMath.ItemBars(late.With(Sound(22, 24)).WithoutParts([1])).Count(b => b.Start >= 20), "a sound past the edit's end has no bar");
    }

    [Test]
    public static void A_sounds_end_stops_at_its_files_end()
    {
        var sound = Sound(4, 6, from: 1, fileSeconds: 5); // 4 s of its file left after the second it starts from: it can end at 8
        var p = EditProject.For("c.mp4", 30).With(sound);
        Assert.Near(8, TimelineMath.WithBarEdge(p, sound, start: false, output: 20).End, 1e-9, "no further than its file");
        Assert.Near(7, TimelineMath.WithBarEdge(p, sound, start: false, output: 7).End, 1e-9, "short of it: where it is dragged");
        var unknown = sound with { FileSeconds = 0 };
        Assert.Near(20, TimelineMath.WithBarEdge(p, unknown, start: false, output: 20).End, 1e-9, "a file of unknown length: where it is dragged");
        Assert.Near(30, TimelineMath.WithBarEdge(p, unknown, start: false, output: 99).End, 1e-9, "never past the edit's end");
        var earlier = (SoundItem)TimelineMath.WithBarEdge(p, sound, start: true, output: 2);
        Assert.True(earlier.Start == 3 && earlier.From == 0, $"its start no earlier than its file's ({earlier.Start}, from {earlier.From})");
    }

    [Test]
    public static void A_sound_moves_and_trims_on_the_edits_time()
    {
        Kairos.App.Text.Language = "en";
        var sound = Sound(4, 6, fileSeconds: 10);
        // 0..2 at twice the speed (1 s), 2..3 cut out, then 3..30: a 28 s edit.
        var cut = EditProject.For("c.mp4", 30).SplitAt(2).SplitAt(3);
        var p = cut.WithoutParts([1]).WithParts([0], k => k with { Speed = 2 }).With(sound);
        Assert.True(TimelineMath.MoveBar(p, sound, 3) is { Start: 7, End: 9 }, "three seconds later on the timeline");
        Assert.Near(28, TimelineMath.MoveBar(p, sound, 100).End, 1e-9, "no further than the edit's end");
        Assert.Near(0, TimelineMath.MoveBar(p, sound, -100).Start, 1e-9, "nor before its start");
        var both = TimelineMath.WithBarEdges(p, [sound], sound, start: false, output: 7);
        Assert.Near(7, both.Single().End, 1e-9, "its end dragged to 7 of the edit");
        var vm = new EditorViewModel(p, isPicture: false, EditorMode.Library, 16 / 9.0, audioStreams: 1);
        vm.Select(sound);
        vm.PlayheadOutput = 5;
        vm.KeyCommand("Q");
        Assert.True(vm.Project.Items.Single() is SoundItem { Start: 5, From: 1 }, "Q: it starts at the playhead, its first second skipped");
        vm.PlayheadOutput = 5.5;
        vm.KeyCommand("W");
        Assert.True(vm.Project.Items.Single() is SoundItem { End: 5.5 }, "W: it ends at the playhead");
        Assert.Equal(TimelineRow.Sound, EditorViewModel.RowOf(sound), "a row of its own: a Shift-click range never mixes it with drawings");
    }

    [Test]
    public static void Copies_of_a_sound_go_on_the_edits_time()
    {
        Kairos.App.Text.Language = "en";
        var sound = Sound(4, 6);
        var p = EditProject.For("c.mp4", 30).SplitAt(2).WithParts([0], k => k with { Speed = 2 }).With(sound); // 0..2 plays in 1 s
        var vm = new EditorViewModel(p, isPicture: false, EditorMode.Library, 16 / 9.0, audioStreams: 1);
        vm.Select(sound);
        vm.KeyCommand("Ctrl+D");
        Assert.True(vm.SelectedItems.Single() is SoundItem { Start: 6, End: 8 }, "Ctrl+D: right after it");
        vm.KeyCommand("Ctrl+C");
        vm.PlayheadOutput = 20;
        vm.KeyCommand("Ctrl+V");
        Assert.True(vm.SelectedItems.Single() is SoundItem { Start: 20, End: 22 }, "Ctrl+V: at the playhead's place in the edit");
    }

    [Test]
    public static void Added_sounds_play_with_the_picture_and_stop_with_it() => TestKit.OnSta(() =>
    {
        TestFfmpeg.Load();
        bool muted = PlayerSession.Muted;
        PlayerSession.Muted = true; // silence on the sound card: never heard
        string dir = Folder();
        try
        {
            string sound = Path.Combine(dir, "pop.wav");
            File.WriteAllBytes(sound, Kairos.App.Chime.Wav());
            var vm = new EditorViewModel(EditProject.For(@"C:\Clips\a.mp4", 30), isPicture: false, EditorMode.Library, 16 / 9.0, 3);
            var session = new EditorUiTests.FakeSession();
            using var playback = new EditorPlayback(vm, _ => { }, _ => { }, session);
            vm.KeyCommand("Space");
            Assert.True(playback.Added == null, "no sound added: nothing more plays");
            vm.KeyCommand("Space");
            vm.Apply(vm.Project.With(new SoundItem(Guid.NewGuid(), 1, 3, sound)));
            vm.KeyCommand("Space");
            var added = playback.Added;
            Assert.True(added is { Going: false, From: 0 }, "ready as it starts, not heard before the picture moves");
            session.Positions[^1](0.02);
            Assert.True(added!.Going && ReferenceEquals(added, playback.Added), "heard with the picture");
            for (int i = 0; i < 100 && !added.Started; i++)
                Thread.Sleep(30); // a quarter second mixed ahead, then its (silent) output runs
            Assert.True(added.Started, "its sound output runs");
            session.Positions[^1](5);
            Assert.True(playback.Added is { Going: true, From: 5 } && !ReferenceEquals(added, playback.Added), "far from the picture (a stall): again from the playhead");
            vm.KeyCommand("Space");
            Assert.True(playback.Added == null, "paused: gone");
        }
        finally
        {
            PlayerSession.Muted = muted;
            for (int i = 0; i < 20 && Directory.Exists(dir); i++)
                try
                {
                    Directory.Delete(dir, true);
                }
                catch (IOException)
                {
                    Thread.Sleep(100); // its thread lets go of the file within a piece
                }
        }
    });

    [Test]
    public static void A_clip_without_sound_takes_an_added_sound()
    {
        TestFfmpeg.Load();
        string dir = Folder(), one = Share("clip-h264.mp4");
        try
        {
            var info = ClipTranscoder.Probe(one);
            string silent = SaveEdit(EditProject.For(one, info.Duration), dir, "silent.mp4", 0);
            var quiet = ClipTranscoder.Probe(silent);
            string sound = Path.Combine(dir, "pop.wav");
            File.WriteAllBytes(sound, Kairos.App.Chime.Wav());
            var p = EditProject.For(silent, quiet.Duration).With(new SoundItem(Guid.NewGuid(), 1, 1.3, sound));
            string saved = SaveEdit(p, dir, "sound.mp4");
            var o = ClipTranscoder.Probe(saved);
            Assert.Equal(1, o.AudioStreams, "one sound track: the mix");
            Assert.True(Math.Abs(o.Duration - quiet.Duration) < 0.3, $"as long as the edit ({o.Duration} / {quiet.Duration})");
            Assert.True(Peak(saved, 0, 1.02, 1.25) > 0.05, $"the sound where it was put ({Peak(saved, 0, 1.02, 1.25):0.000})");
            Assert.True(Peak(saved, 0, 0.1, 0.9) < 0.01 && Peak(saved, 0, 1.5, quiet.Duration - 0.1) < 0.01, "silence elsewhere");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    /// <summary>
    /// Add media's Add sound with a video (owner 2026-11-20): only its sound is taken, as long as the video, from the playhead,
    /// and it is heard where it was put, in the preview and in the saved clip.
    /// </summary>
    [Test]
    public static void A_video_added_as_a_sound_gives_only_its_sound()
    {
        TestFfmpeg.Load();
        string dir = Folder(), one = Share("clip-h264.mp4");
        try
        {
            var info = ClipTranscoder.Probe(one);
            string silent = SaveEdit(EditProject.For(one, info.Duration), dir, "silent.mp4", 0);
            var quiet = ClipTranscoder.Probe(silent);
            // A video whose sound is one pop at 1 s: the silent clip with the chime put on it.
            string pop = Path.Combine(dir, "pop.wav");
            File.WriteAllBytes(pop, Kairos.App.Chime.Wav());
            string video = SaveEdit(EditProject.For(silent, quiet.Duration).With(new SoundItem(Guid.NewGuid(), 1, 1.3, pop)), dir, "video.mp4");

            var vm = new EditorViewModel(EditProject.For(silent, quiet.Duration), isPicture: false, EditorMode.Library, 16 / 9.0, audioStreams: 0);
            vm.PlayheadOutput = 0.5;
            vm.AddSounds([video]);
            var added = vm.Project.Items.OfType<SoundItem>().Single();
            Assert.True(added.File == video && Math.Abs(added.Start - 0.5) < 1e-6, "the video, as a sound from the playhead");
            Assert.True(Math.Abs(added.FileSeconds - ClipTranscoder.Probe(video).Duration) < 0.1, $"as long as the video ({added.FileSeconds:0.00} s)");

            // The preview: its pop half a second later than in the video, and nothing else.
            using (var mixer = new PlacedSoundMixer())
            {
                var placed = new PlacedSound(added.File, added.Start, added.End, added.From, 1);
                double Loudest(double from, double seconds)
                {
                    var sum = new float[(int)(seconds * ClipPlayback.SampleRate) * 2];
                    mixer.Add([placed], from, sum);
                    return sum.Max(v => Math.Abs(v)) / 32768.0;
                }
                Assert.True(Loudest(1.5, 0.3) > 0.05, $"the preview: its pop at 1.5 s ({Loudest(1.5, 0.3):0.000})");
                Assert.True(Loudest(0.6, 0.8) < 0.01, "the preview: silence before it");
            }

            // The saved clip: the same, on the edit's own picture.
            string saved = SaveEdit(vm.Project, dir, "saved.mp4");
            var o = ClipTranscoder.Probe(saved);
            Assert.True(o.AudioStreams == 1 && Math.Abs(o.Duration - quiet.Duration) < 0.3, $"one sound track, as long as the edit ({o.Duration} / {quiet.Duration})");
            Assert.True(Peak(saved, 0, 1.52, 1.75) > 0.05, $"saved: its pop at 1.5 s ({Peak(saved, 0, 1.52, 1.75):0.000})");
            Assert.True(Peak(saved, 0, 0.1, 1.4) < 0.01 && Peak(saved, 0, 2, quiet.Duration - 0.1) < 0.01, "saved: silence elsewhere");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void Music_plays_through_a_frozen_moment()
    {
        TestFfmpeg.Load();
        string dir = Folder(), one = Share("clip-h264.mp4");
        try
        {
            var info = ClipTranscoder.Probe(one);
            string tone = Path.Combine(dir, "tone.wav");
            Tone(tone, 8);
            var p = EditProject.For(one, info.Duration).FreezeAt(1, 2, 2 / info.Fps);
            p = p.With(new SoundItem(Guid.NewGuid(), 0, p.OutputDuration, tone) { FileSeconds = 8 });
            string saved = SaveEdit(p, dir);
            Assert.True(Peak(saved, 0, 1.5, 2.5) > 0.1, $"the music goes on while the picture stands still ({Peak(saved, 0, 1.5, 2.5):0.000})");
            Assert.True(Math.Abs(ClipTranscoder.Probe(saved).Duration - p.OutputDuration) < 0.3, "and the edit keeps its length");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
