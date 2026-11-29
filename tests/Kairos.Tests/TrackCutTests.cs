using Kairos.Engine;
using Kairos.Engine.Audio;
using Kairos.Engine.Edit;
using Kairos.Engine.Share;
using Kairos.Settings;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

/// <summary>One sound track cut and muted on its own: the others are untouched. Fixture: Mix, Game (440 Hz from 1 s),
/// Discord (660 Hz before 1 s), Microphone (880 Hz from 1 s), Other sounds (1100 Hz from 2 s), 3 seconds.</summary>
public static class TrackCutTests
{
    static string Five => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Share", "clip-h264-5tracks.mp4");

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

    [Test]
    public static void Peaks_show_where_a_track_has_sound()
    {
        TestFfmpeg.Load();
        var info = ClipTranscoder.Probe(Five);
        var layout = TrackLayout.Of(info);
        int discord = layout.Roles.ToList().IndexOf(TrackRole.Discord);
        var peaks = WavePeaks.Read(Five, ClipTranscoder.AudioStreamIndex(Five, discord), info.Duration, CancellationToken.None);
        double early = peaks.Take(WavePeaks.PerSecond * 3 / 4).Max(), late = peaks.Skip(WavePeaks.PerSecond * 3 / 2).DefaultIfEmpty(0).Max();
        Assert.True(early > 0.01, $"sound before 1 s ({early})");
        Assert.True(late < early / 4, $"quiet after ({late})");
    }

    /// <summary>A clipped clip (samples at -32768, full scale down) closed the editor in 1.2.0: Math.Abs of a short overflows.</summary>
    [Test]
    public static void A_clipped_track_peaks_at_full_without_a_crash()
    {
        TestFfmpeg.Load();
        string wav = Path.Combine(Path.GetTempPath(), "kairos-tests", Guid.NewGuid().ToString("N"), "clipped.wav");
        Directory.CreateDirectory(Path.GetDirectoryName(wav)!);
        // A second of 16-bit stereo at 48 kHz, as SoundReader hands it on (a mono file would come out 3 dB lower).
        const int samples = 48000 * 2;
        using (var w = new BinaryWriter(File.Create(wav)))
        {
            w.Write("RIFF"u8); w.Write(36 + samples * 2); w.Write("WAVE"u8);
            w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)2); w.Write(48000); w.Write(48000 * 4); w.Write((short)4); w.Write((short)16);
            w.Write("data"u8); w.Write(samples * 2);
            for (int i = 0; i < samples; i++)
                w.Write(short.MinValue);
        }
        var peaks = WavePeaks.Read(wav, ClipTranscoder.AudioStreamIndex(wav, 0), 1, CancellationToken.None);
        Assert.True(peaks.Max() > 0.99f, $"full scale ({peaks.Max()})");
    }

    [Test]
    public static void Pieces_split_keep_their_level_and_undo_with_the_project()
    {
        var p = EditProject.For("a.mp4", 10);
        var cut = p.SplitTrack(1, 4).SplitTrack(1, 6);
        Assert.Equal((4.0, 6.0), cut.TrackPiece(1, 5), "the middle piece");
        Assert.Equal((0.0, 10.0), cut.TrackPiece(2, 5), "another track is whole");
        var muted = cut.WithTrackPieceLevel(1, 4, 6, 0);
        Assert.Near(0, muted.TrackLevelAt(1, 5), 1e-9, "muted there");
        Assert.Near(1, muted.TrackLevelAt(1, 7), 1e-9, "not after");
        Assert.Near(1, muted.TrackLevelAt(2, 5), 1e-9, "nor on another track");
        var split = muted.SplitTrack(1, 5);
        Assert.Near(0, split.TrackLevelAt(1, 4.5), 1e-9, "both halves stay muted");
        Assert.Near(0, split.TrackLevelAt(1, 5.5), 1e-9, "both halves stay muted");
        Assert.Equal(1, muted.WithTrackPieceLevel(1, 4, 6, 1).TrackCuts.Count == 0 ? 1 : 0, "back to 1: gone");
        Assert.True(muted.PlainTrim == null && !muted.IsUnchanged, "it counts as an edit");
        Assert.Equal(p, p.SplitTrack(1, 0), "at the very start: nothing");
    }

    [Test]
    public static void A_muted_piece_is_silent_in_a_real_export_and_the_others_keep_theirs()
    {
        TestFfmpeg.Load();
        string dir = Path.Combine(Path.GetTempPath(), "kairos-edit-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var info = ClipTranscoder.Probe(Five);
            var layout = TrackLayout.Of(info);
            int mic = layout.Roles.ToList().IndexOf(TrackRole.Microphone), game = layout.Roles.ToList().IndexOf(TrackRole.Game);
            int micOwn = layout.PartitionTracks.ToList().IndexOf(mic);
            var p = EditProject.For(Five, info.Duration).SplitTrack(micOwn, 1).SplitTrack(micOwn, 2).WithTrackPieceLevel(micOwn, 1, 2, 0);
            var graph = EditGraph.Build(p, info.Width, info.Height, info.Fps, info.AudioStreams, new Dictionary<Guid, Overlay>(), layout);
            var plan = EncoderPresets.Plan(VideoCodec.H264, QualityPreset.High, info.Width, info.Height, (int)Math.Round(info.Fps), 22, 40, nvencAvailable: true);
            string saved = EditExporter.Export(Five, Path.Combine(dir, "o.mp4"), graph, plan, null, CancellationToken.None).Path;
            Assert.True(Peak(saved, mic, 1.2, 1.8) < 0.01, "the mic is silent there");
            Assert.True(Peak(saved, mic, 2.2, 2.8) > 0.01, "and heard after it");
            Assert.True(Peak(saved, game, 1.2, 1.8) > 0.01, "the game is heard there");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void Choosing_a_track_shows_its_page_and_choosing_anything_else_leaves_it()
    {
        var vm = new EditorViewModel(EditProject.For("a.mp4", 10), false, EditorMode.Library, 16.0 / 9, 6, null,
            new TrackLayout([TrackRole.Mix, TrackRole.Game, TrackRole.Discord], ["Mix", "Game", "Discord"]));
        vm.ChooseTrack(1, null);
        Assert.Equal(InspectorPage.Track, vm.Page, "its page");
        vm.ChosenTrackMuted = true;
        Assert.True(vm.TrackMuted(1), "muted");
        vm.ChosenTrackMuted = false;
        vm.ClearChoice();
        vm.SelectPart(0);
        Assert.Equal(-1, vm.ChosenTrack, "left");
    }

    /// <summary>A piece chosen, then its split undone: the whole track is chosen, so a level never goes on a piece not there.</summary>
    [Test]
    public static void Undoing_a_pieces_split_chooses_the_whole_track()
    {
        var vm = new EditorViewModel(EditProject.For("a.mp4", 10), false, EditorMode.Library, 16.0 / 9, 6, null,
            new TrackLayout([TrackRole.Mix, TrackRole.Game, TrackRole.Discord], ["Mix", "Game", "Discord"]));
        vm.Apply(vm.Project.SplitTrack(1, 4));
        vm.ChooseTrack(1, 6);
        Assert.True(vm.ChosenPiece == (4.0, 10.0), "the piece after the split");
        vm.UndoCommand.Execute(null);
        Assert.True(vm.ChosenTrack == 1 && vm.ChosenPiece == null, "the split undone: the whole track");
        vm.ChosenTrackMuted = true;
        Assert.True(vm.TrackMuted(1) && vm.Project.TrackSplits.Count == 0, "muting mutes the track, no piece made");
    }
}
