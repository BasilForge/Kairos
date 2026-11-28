using System.Windows;
using Kairos.Engine;
using Kairos.Engine.Edit;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

/// <summary>The editor's zoom that follows the pointer: the trail kept while the replay runs, its file in the cache, the glide.</summary>
public static class SmartZoomTests
{
    [Test]
    public static void The_trail_keeps_the_last_seconds_and_skips_a_hidden_pointer()
    {
        long now = 0;
        (double, double, string)? pointer = (0.25, 0.75, @"\\.\DISPLAY1");
        var trail = new CursorTrail(() => pointer, () => now);
        for (int i = 0; i < 50; i++, now += 100)
            trail.Sample();
        pointer = null; // a game locks and hides it
        for (int i = 0; i < 10; i++, now += 100)
            trail.Sample();
        var last = trail.Last(3);
        Assert.True(last.All(p => p.BeforeEnd <= 3 + 1e-9), "only the last three seconds");
        Assert.Equal(20, last.Count, "two seconds of points, the hidden second has none");
        Assert.Near(0.25, last[0].X, 1e-4, "as a share of the screen");
        Assert.Near(1.1, last[^1].BeforeEnd, 1e-9, "the newest, 1.1 s before the save");
    }

    [Test]
    public static void The_trail_keeps_only_the_pointer_on_the_recorded_screen()
    {
        long now = 0;
        (double, double, string)? pointer = (0.5, 0.5, @"\\.\DISPLAY2");
        var trail = new CursorTrail(() => pointer, () => now);
        trail.Sample();
        trail.Screen = @"\\.\display1";
        now += 100;
        trail.Sample(); // on the second screen while the first one records
        pointer = (0.3, 0.3, @"\\.\DISPLAY1");
        now += 100;
        trail.Sample();
        var last = trail.Last(10);
        Assert.Equal(2, last.Count, "the point on the other screen is left out; an unknown screen keeps every point");
        Assert.Near(0.3, last[^1].X, 1e-4, "back on the recorded screen (its name in any case)");
    }

    /// <summary>An MP4's top-level box.</summary>
    static byte[] Box(string type, byte[] body, uint? size = null)
    {
        var box = new byte[8 + body.Length];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(box, size ?? (uint)box.Length);
        System.Text.Encoding.ASCII.GetBytes(type).CopyTo(box, 4);
        body.CopyTo(box, 8);
        return box;
    }

    /// <summary>A clip as a save leaves it: its type, its media, then its index.</summary>
    static byte[] Clip(bool lastToTheEnd = false) =>
        [.. Box("ftyp", "isom\0\0\0\0isom"u8.ToArray()), .. Box("mdat", new byte[64]), .. Box("moov", new byte[32], lastToTheEnd ? 0u : null)];

    /// <summary>No file of its own (the owner, 2026-11-24): the trail is kept inside the clip, so it goes wherever the clip goes.</summary>
    [Test]
    public static void The_trail_is_kept_inside_the_clip_and_follows_a_cut()
    {
        string dir = Folder(), clip = Path.Combine(dir, "Valorant 2026-11-10 10-00-00.mp4");
        byte[] before = Clip();
        File.WriteAllBytes(clip, before);
        CursorTrail.Write(clip, [(4, 0.1, 0.2), (2, 0.5, 0.5), (0.5, 0.9, 0.8)], cut: 1);
        Assert.Equal(1, Directory.GetFiles(dir).Length, "no file beside the clip");
        Assert.True(!Directory.Exists(Path.Combine(Kairos.Settings.SettingsStore.LocalDataDir, "Cursor")), "nor in a cache");
        byte[] after = File.ReadAllBytes(clip);
        Assert.True(after.AsSpan(0, before.Length).SequenceEqual(before), "the clip's own boxes untouched: the trail comes after them");
        var read = CursorTrail.Read(clip, duration: 10)!;
        Assert.Equal(2, read.Count, "the cut end's point goes");
        Assert.Near(7, read[0].T, 1e-4, "4 s before the end, less the 1 s cut, of a 10 s clip");
        Assert.Near(9, read[1].T, 1e-4, "in order");
        CursorTrail.Write(clip, [(4, 0.1, 0.2), (2, 0.5, 0.5), (0.5, 0.9, 0.8)], cut: 1);
        Assert.Equal(after.Length, new FileInfo(clip).Length, "written again: it takes the place of the one there");
        Assert.Equal(1, ClipLibrary.FilesOf(clip).Count(), "nothing else to delete or free with the clip");
        string renamed = Kairos.App.ClipRenamer.Rename(clip, "Ace");
        Assert.Equal(2, CursorTrail.Read(renamed, 10)?.Count ?? 0, "renamed: it went with the clip");
        File.WriteAllBytes(Path.Combine(dir, "none.mp4"), Clip());
        Assert.True(CursorTrail.Read(Path.Combine(dir, "none.mp4"), 10) == null, "a clip without one");
    }

    /// <summary>A file Kairos cannot read as an MP4 to its very end is left exactly as it is.</summary>
    [Test]
    public static void A_file_that_is_not_a_whole_mp4_is_left_alone()
    {
        string dir = Folder();
        foreach (var (name, bytes) in new[] { ("text.mp4", "not a clip"u8.ToArray()), ("open.mp4", Clip(lastToTheEnd: true)) })
        {
            string clip = Path.Combine(dir, name);
            File.WriteAllBytes(clip, bytes);
            CursorTrail.Write(clip, [(2, 0.5, 0.5)]);
            Assert.True(File.ReadAllBytes(clip).SequenceEqual(bytes), name + ": untouched");
            Assert.True(CursorTrail.Read(clip, 10) == null, name + ": no trail");
        }
        Assert.Equal(2, Directory.GetFiles(dir).Length, "and nothing beside them");
    }

    /// <summary>A real clip with a trail inside still plays as before: its length, its tracks' names and its sound read the same.</summary>
    [Test]
    public static void A_real_clip_with_a_trail_still_reads_the_same()
    {
        TestFfmpeg.Load();
        string dir = Folder(), clip = Path.Combine(dir, "clip.mp4");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Share", "clip-h264-5tracks.mp4"), clip);
        var length = Mp4Duration.Read(clip);
        var names = Kairos.Engine.Audio.Mp4TrackNames.Read(clip);
        int samples = Kairos.Engine.Captions.TrackAudio.Read(clip, 1, null, CancellationToken.None).Samples.Length;
        CursorTrail.Write(clip, [(2, 0.5, 0.5), (1, 0.6, 0.4)]);
        Assert.Equal(2, CursorTrail.Read(clip, length.Seconds)?.Count ?? 0, "the trail is in it");
        Assert.True(Mp4Duration.Read(clip) == length, "same length");
        Assert.True(Kairos.Engine.Audio.Mp4TrackNames.Read(clip).SequenceEqual(names), "same tracks' names");
        Assert.Equal(samples, Kairos.Engine.Captions.TrackAudio.Read(clip, 1, null, CancellationToken.None).Samples.Length, "FFmpeg reads the same sound");
        Assert.True(Kairos.Engine.Audio.Mp4TrackNames.Write(clip, ["Game"]) && CursorTrail.Read(clip, length.Seconds)?.Count == 2,
            "naming the tracks after it leaves it there");
    }

    /// <summary>
    /// When the window opens, trails the 1.2 betas kept apart (beside the clip, then in the local cache) go into their clips;
    /// one whose clip is gone is removed. Nothing is left outside the clips.
    /// </summary>
    [Test]
    public static void Trails_the_betas_kept_apart_go_into_their_clips()
    {
        string dir = Folder(), game = Directory.CreateDirectory(Path.Combine(dir, "Apex Legends")).FullName;
        string beside = Path.Combine(game, "Apex Legends 2026-11-21 22-19-52.mp4"), cached = Path.Combine(game, "Apex Legends 2026-11-21 22-04-53.mp4");
        foreach (string clip in new[] { beside, cached })
            File.WriteAllBytes(clip, Clip());
        byte[] trail = Payload([(2, 0.5, 0.5)]);
        File.WriteAllBytes(Path.ChangeExtension(beside, ".cursor"), trail);
        File.WriteAllBytes(Path.Combine(game, "Gone 2026-11-20 10-00-00.cursor"), trail);
        Directory.CreateDirectory(Path.GetDirectoryName(CursorTrail.CachedOf(cached))!);
        File.WriteAllBytes(CursorTrail.CachedOf(cached), Payload([(3, 0.2, 0.2), (1, 0.4, 0.4)]));
        CursorTrail.Tidy(dir);
        Assert.Equal(1, CursorTrail.Read(beside, 10)?.Count ?? 0, "the one beside its clip is in it");
        Assert.Equal(2, CursorTrail.Read(cached, 10)?.Count ?? 0, "so is the one in the cache");
        Assert.Equal(2, Directory.GetFiles(game).Length, "only the two clips are left: no trail file, the lost clip's too");
        Assert.True(!Directory.Exists(Path.GetDirectoryName(CursorTrail.CachedOf(cached))), "the cache is gone");
    }

    /// <summary>A trail as the betas wrote it in a file of its own.</summary>
    static byte[] Payload(IReadOnlyList<(double BeforeEnd, double X, double Y)> points)
    {
        string dir = Folder(), clip = Path.Combine(dir, "c.mp4");
        File.WriteAllBytes(clip, Clip());
        CursorTrail.Write(clip, points);
        byte[] all = File.ReadAllBytes(clip);
        return all[(Clip().Length + 8 + 16)..]; // after the clip, the box's size and type, and Kairos's id
    }

    static PointerTrail Moving() =>
        new([.. Enumerable.Range(0, 101).Select(i => (i * 0.1, 0.2 + 0.6 * i / 100.0, 0.5))], 16 / 9.0);

    [Test]
    public static void The_pointer_is_smoothed_and_gaps_hold_still()
    {
        var trail = Moving();
        Assert.Near(0.2 + 0.6 * 0.5, trail.At(5)!.Value.X, 1e-6, "a steady move averages to where it is");
        Assert.True(trail.At(20) == null, "long after it: not known");
        var shaky = new PointerTrail([.. Enumerable.Range(0, 21).Select(i => (i * 0.1, i % 2 == 0 ? 0.4 : 0.6, 0.5))], 1);
        Assert.Near(0.5, shaky.At(1)!.Value.X, 0.03, "a shake is smoothed away");
    }

    [Test]
    public static void A_following_zoom_glides_after_the_pointer()
    {
        var p = (EditProject.For("c.mp4", 10) with { Pointer = Moving() })
            .WithParts([0], k => k with { Zoom = new Rect(0, 0, 0.4, 0.4), FollowsPointer = true });
        var at2 = p.ZoomAt(2);
        var at8 = p.ZoomAt(8);
        Assert.Near(0.4, at8.Width, 1e-9, "its size");
        Assert.True(at8.X > at2.X + 0.2, $"it moved right with the pointer ({at2.X:0.00} -> {at8.X:0.00})");
        Assert.Near(0.5 - 0.2, at8.Y, 1e-9, "centred on it");
        var still = p.WithParts([0], k => k with { FollowsPointer = false });
        Assert.Equal(new Rect(0, 0, 0.4, 0.4), still.ZoomAt(5), "not following: where it was drawn");
        var tall = p with { Frame = new FrameLayout(FrameKind.Fill, 0.5) };
        Assert.True(tall.ZoomAt(5).X >= 0 && tall.ZoomAt(5).Right <= 1 + 1e-9, "on a 9:16 frame too, inside it");
    }

    [Test]
    public static void The_follow_switch_shows_only_when_the_clip_knows_the_pointer()
    {
        Kairos.App.Text.Language = "en";
        var start = EditProject.For(@"C:\Clips\c.mp4", 10) with { Pointer = Moving() };
        var vm = new EditorViewModel(start, false, EditorMode.Library, 16 / 9.0, 1);
        vm.SelectPart(0);
        Assert.True(!vm.ShowsFollow, "no zoom yet");
        vm.ZoomCommand.Execute(null);
        vm.ZoomTo(new Rect(0.3, 0.3, 0.4, 0.4));
        Assert.True(vm.ShowsFollow && !vm.PartFollows, "a zoomed part: the switch, off");
        vm.PartFollows = true;
        Assert.True(vm.Project.Kept[0].FollowsPointer, "it follows");
        vm.UndoCommand.Execute(null);
        Assert.True(!vm.Project.Kept[0].FollowsPointer, "one undo");
        vm.ConfirmResetCommand.Execute(null);
        Assert.True(vm.Project.Pointer != null, "a reset keeps what the clip knows");
        var without = new EditorViewModel(EditProject.For(@"C:\Clips\c.mp4", 10), false, EditorMode.Library, 16 / 9.0, 1);
        without.SelectPart(0);
        without.ZoomCommand.Execute(null);
        without.ZoomTo(new Rect(0.3, 0.3, 0.4, 0.4));
        Assert.True(!without.ShowsFollow, "a clip without a trail: no switch");
    }
}
