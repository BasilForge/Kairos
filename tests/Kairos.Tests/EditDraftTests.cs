using System.Text.Json;
using System.Windows;
using Kairos.Engine.Edit;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

public static class EditDraftTests
{
    /// <summary>A made-up clip file (only its path, length and time matter) in a folder of its own, with a drafts folder.</summary>
    static (string Dir, string Clip, string Drafts) Place()
    {
        string dir = Path.Combine(Path.GetTempPath(), "kairos-draft-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string clip = Path.Combine(dir, "Sam game 2026-11-10.mp4");
        File.WriteAllBytes(clip, new byte[1000]);
        return (dir, clip, Path.Combine(dir, "Drafts"));
    }

    /// <summary>Every kind of thing an edit holds.</summary>
    static EditProject Full(string clip)
    {
        var p = EditProject.For(clip, 30).SplitAt(5).SplitAt(10).SplitAt(20);
        var levels = new TrackLevels().With(0, 0.4).With(2, 1.7).WithMuted(1, true);
        p = p with
        {
            Kept =
            [
                p.Kept[0] with { Speed = 2, Levels = levels, Zoom = new Rect(0.1, 0.2, 0.5, 0.5), Transition = TransitionKind.Wipe, TransitionSeconds = 0.8 },
                p.Kept[1] with { Reversed = true, Look = ColourLook.Mono, LookStrength = 0.5 },
                new ClipSpan(10, 10.05) { Hold = 2 },
                p.Kept[3] with { Speed = 0.5, Ramp = true, Zoom = new Rect(0.2, 0.2, 0.5, 0.5), FollowsPointer = true },
            ],
            Frame = new FrameLayout(FrameKind.Blur, 0.3),
            Look = ColourLook.Warm, LookStrength = 0.7, Sound = new SoundLevels(1.2) { Tracks = levels }, Adjust = new ColourAdjust(0.1, -0.2, 0.3),
        };
        p = p.SplitTrack(1, 3).SplitTrack(1, 6).WithTrackPieceLevel(1, 3, 6, 0);
        var group = Guid.NewGuid();
        p = p.With(new TextItem(Guid.NewGuid(), 1, 4, "GG \"Alex\"", new Rect(0.1, 0.1, 0.4, 0.1), "#F48BA4", 0.06, TextEffect.Outline, "impact", group)
            { In = TextMotion.Rise, Out = TextMotion.Fade, WordStarts = [1, 2.5] });
        p = p.With(new StrokeItem(Guid.NewGuid(), 2, 5, [[new Point(0.1, 0.2), new Point(0.3, 0.4)], [new Point(0.5, 0.5)]], "#3DDC84", 0.007));
        p = p.With(new ShapeItem(Guid.NewGuid(), 3, 6, ShapeKind.Arrow, new Point(0.2, 0.2), new Point(0.6, 0.7), "#FFD54A", 0.01));
        p = p.With(new BlurItem(Guid.NewGuid(), 0, 9, new Rect(0.7, 0.7, 0.2, 0.2)));
        p = p.With(new SoundItem(Guid.NewGuid(), 2, 8, @"D:\Music\tune.wav", 1.5, 0.8) { FileSeconds = 12.25 });
        p = p.With(new ImageItem(Guid.NewGuid(), 1, 7, @"D:\Pictures\logo.png", new Rect(0.35, 0.35, 0.3, 0.3)));
        return p;
    }

    static string Text(EditProject p) => JsonSerializer.Serialize(p, EditDraft.Options);

    /// <summary>A draft another program holds a moment (it shares deleting, not reading) is kept, and so are its takes.</summary>
    [Test]
    public static void A_draft_held_by_another_program_is_kept_with_its_takes()
    {
        var (dir, clip, drafts) = Place();
        try
        {
            EditDraft.Save(drafts, clip, Full(clip));
            string takes = EditDraft.TakesFolder(drafts, clip), take = Path.Combine(takes, "take-1.wav");
            Directory.CreateDirectory(takes);
            File.WriteAllBytes(take, new byte[10]);
            string draft = Directory.GetFiles(drafts, "*.json").Single();
            using (new FileStream(draft, FileMode.Open, FileAccess.Read, FileShare.Delete))
                Assert.True(EditDraft.Load(drafts, clip, 30) == null, "held: not read now");
            Assert.True(File.Exists(draft) && File.Exists(take), "the draft and its take are still there");
            Assert.True(EditDraft.Load(drafts, clip, 30) != null, "and it is read once let go");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public static void An_edit_comes_back_from_its_draft_as_it_was()
    {
        var (dir, clip, drafts) = Place();
        try
        {
            var p = Full(clip);
            EditDraft.Save(drafts, clip, p);
            var back = EditDraft.Load(drafts, clip, 30);
            Assert.True(back != null, "read back");
            Assert.Equal(Text(p), Text(back!), "every part, item, level, mute, zoom, transition, still, look and track piece");
            Assert.Equal(clip, back!.Source, "on the clip it was opened on");
            Assert.True(back.Kept[0].Levels == p.Kept[0].Levels && back.TrackSplits.SequenceEqual(p.TrackSplits), "levels and track cuts as values");
            Assert.True(back.Items.OfType<SoundItem>().Single() is { FileSeconds: 12.25, From: 1.5, Level: 0.8 }, "the added sound");
            Assert.True(back.Items.OfType<ImageItem>().Single().File == @"D:\Pictures\logo.png", "the added picture");
            Assert.True(back.Items.OfType<TextItem>().Single().WordStarts!.SequenceEqual([1, 2.5]), "the caption's word times");
            Assert.True(back.Frame == p.Frame && back.Kept[3].FollowsPointer, "the 9:16 shape and the zoom following the pointer");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void Tracks_and_item_tracks_round_trip()
    {
        var (dir, clip, drafts) = Place();
        try
        {
            var p = Tracks.Packed(Full(clip));
            var over = p.Tracks.First(t => t.Family == TrackFamily.Over);
            p = Tracks.WithTrack(p, over with { Name = "Logos", Hidden = true, Locked = true });
            EditDraft.Save(drafts, clip, p);
            var back = EditDraft.Load(drafts, clip, 30);
            Assert.True(back is { Tracked: true }, "read back as an edit with tracks");
            Assert.Equal(Text(p), Text(back!), "every track and every item's track");
            Assert.True(back!.Tracks.SequenceEqual(p.Tracks), "the tracks as values: family, name, eye and lock");
            Assert.True(back.Items.Select(i => i.Track).SequenceEqual(p.Items.Select(i => i.Track)), "each item on its track");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    /// <summary>A draft from a newer Kairos may hold a kind of item this one does not know: that item is left out, the draft stays.</summary>
    [Test]
    public static void An_unknown_item_kind_is_skipped_and_the_draft_kept()
    {
        var (dir, clip, drafts) = Place();
        try
        {
            var p = EditProject.For(clip, 30)
                .With(new TextItem(Guid.NewGuid(), 1, 4, "one", new Rect(0.1, 0.1, 0.4, 0.1), "#FFFFFF", 0.06, TextEffect.Plain))
                .With(new TextItem(Guid.NewGuid(), 5, 8, "two", new Rect(0.1, 0.1, 0.4, 0.1), "#FFFFFF", 0.06, TextEffect.Plain));
            EditDraft.Save(drafts, clip, p);
            string file = Directory.GetFiles(drafts, "*.json").Single(), text = File.ReadAllText(file);
            const string start = "\"items\":[";
            Assert.True(text.Contains(start), "the draft's items: " + text[..Math.Min(200, text.Length)]);
            File.WriteAllText(file, text.Replace(start, start + "{\"$kind\":\"hologram\",\"id\":\"" + Guid.NewGuid() + "\",\"start\":1,\"end\":2,\"depth\":3},{\"id\":\"" + Guid.NewGuid() + "\",\"start\":1,\"end\":2},"));
            var back = EditDraft.Load(drafts, clip, 30);
            Assert.True(back != null, "the draft is read");
            Assert.Equal("one,two", string.Join(",", back!.Items.OfType<TextItem>().Select(t => t.Text)), "the items this Kairos knows");
            Assert.Equal(2, back.Items.Count, "the unknown kind and the one with no kind are left out");
            Assert.True(File.Exists(file), "and the draft is still there");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    /// <summary>A title that only changes its letters' case renames the clip, and its draft stays (the same file to Windows).</summary>
    [Test]
    public static void A_clip_retitled_in_another_case_is_renamed_and_keeps_its_draft()
    {
        var (dir, _, drafts) = Place();
        try
        {
            string clip = Path.Combine(dir, "cs2 2026-10-20 10-00-00.mp4");
            File.WriteAllBytes(clip, new byte[1000]);
            EditDraft.Save(drafts, clip, Full(clip));
            string renamed = Kairos.App.ClipRenamer.Rename(clip, "CS2", drafts);
            Assert.Equal(Path.Combine(dir, "CS2 2026-10-20 10-00-00.mp4"), renamed, "the new title");
            Assert.Equal("CS2 2026-10-20 10-00-00.mp4", Path.GetFileName(Directory.GetFiles(dir, "*.mp4").Single(f => f.Contains("2026-10-20"))), "on the disk too");
            Assert.True(EditDraft.Load(drafts, renamed, 30) != null, "its draft is still there");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    /// <summary>A clip renamed from its card keeps its draft and its voice-over takes, the take found again in the draft.</summary>
    [Test]
    public static void A_renamed_clip_keeps_its_draft_and_takes()
    {
        var (dir, clip, drafts) = Place();
        try
        {
            string take = Path.Combine(EditDraft.TakesFolder(drafts, clip), "1.wav");
            Directory.CreateDirectory(Path.GetDirectoryName(take)!);
            File.WriteAllBytes(take, new byte[10]);
            EditDraft.Save(drafts, clip, Full(clip).With(new SoundItem(Guid.NewGuid(), 1, 3, take) { FileSeconds = 2, Kind = SoundKind.Voice }));
            string renamed = Kairos.App.ClipRenamer.Rename(clip, "Ace", drafts);
            Assert.True(renamed != clip && File.Exists(renamed), "renamed");
            var p = EditDraft.Load(drafts, renamed, 30);
            Assert.True(p != null, "the draft follows the clip");
            string moved = Path.Combine(EditDraft.TakesFolder(drafts, renamed), "1.wav");
            Assert.True(File.Exists(moved), "its take too");
            Assert.Equal(moved, p!.Items.OfType<SoundItem>().Single(s => s.Kind == SoundKind.Voice).File, "the draft points at the take's new place");
            Assert.True(p.Items.OfType<SoundItem>().Any(s => s.File == @"D:\Music\tune.wav"), "another sound as it was");
            Assert.Equal(1, Directory.GetFiles(drafts, "*.json").Length, "none left under the old name");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void A_draft_belongs_to_that_file_only()
    {
        var (dir, clip, drafts) = Place();
        try
        {
            EditDraft.Save(drafts, clip, Full(clip));
            Assert.True(EditDraft.Load(drafts, clip, 30) != null, "the same file");
            File.SetLastWriteTimeUtc(clip, File.GetLastWriteTimeUtc(clip).AddMinutes(1));
            Assert.True(EditDraft.Load(drafts, clip, 30) == null, "the file changed since (replaced by a save)");
            EditDraft.Save(drafts, clip, Full(clip));
            File.AppendAllText(clip, "x");
            Assert.True(EditDraft.Load(drafts, clip, 30) == null, "another length");
            Assert.True(EditDraft.Load(drafts, Path.Combine(dir, "gone.mp4"), 30) == null, "no clip");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void A_damaged_old_or_impossible_draft_is_ignored_and_removed()
    {
        var (dir, clip, drafts) = Place();
        try
        {
            EditDraft.Save(drafts, clip, Full(clip));
            string path = Directory.GetFiles(drafts).Single();
            string good = File.ReadAllText(path);
            foreach (var (text, why) in new[]
                     {
                         ("{ not json", "damaged"),
                         (good.Replace("\"v\":1", "\"v\":0"), "another version"),
                         ("{\"v\":1,\"project\":{}}", "empty"),
                         (good.Replace("\"start\":10,", "\"start\":4,"), "parts overlapping"),
                         (good.Replace("\"duration\":30", "\"duration\":31"), "made for a clip of another length"),
                     })
            {
                File.WriteAllText(path, text);
                Assert.True(EditDraft.Load(drafts, clip, 30) == null, why + ": ignored");
                Assert.True(!File.Exists(path), why + ": removed");
            }
            EditDraft.Save(drafts, clip, Full(clip));
            Assert.True(EditDraft.Load(drafts, clip, 31) == null, "a clip whose length is now read otherwise");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void Only_the_newest_twenty_stay()
    {
        var (dir, _, drafts) = Place();
        try
        {
            var clips = Enumerable.Range(0, EditDraft.Kept + 3).Select(i =>
            {
                string clip = Path.Combine(dir, $"c{i}.mp4");
                File.WriteAllBytes(clip, new byte[10 + i]);
                return clip;
            }).ToList();
            var time = DateTime.UtcNow.AddHours(-1);
            foreach (string clip in clips)
            {
                EditDraft.Save(drafts, clip, EditProject.For(clip, 10).SplitAt(3));
                File.SetLastWriteTimeUtc(EditDraft.PathFor(drafts, clip), time = time.AddSeconds(10)); // each a little later
            }
            EditDraft.Save(drafts, clips[^1], EditProject.For(clips[^1], 10).SplitAt(4)); // prunes again
            Assert.Equal(EditDraft.Kept, Directory.GetFiles(drafts, "*.json").Length, "twenty");
            Assert.True(EditDraft.Load(drafts, clips[0], 10) == null && EditDraft.Load(drafts, clips[2], 10) == null, "the oldest went");
            Assert.True(EditDraft.Load(drafts, clips[3], 10) != null, "the newer stay");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void A_draft_holds_no_clip_path()
    {
        var (dir, clip, drafts) = Place();
        try
        {
            EditDraft.Save(drafts, clip, Full(clip) with { Export = new ExportChoice("Sam", dir) });
            string path = Directory.GetFiles(drafts).Single(), text = File.ReadAllText(path);
            Assert.True(!text.Contains("Sam game", StringComparison.OrdinalIgnoreCase) && !text.Contains(JsonEncodedText.Encode(dir).ToString(), StringComparison.OrdinalIgnoreCase),
                "neither the clip's name nor its folder");
            Assert.True(!text.Contains("export", StringComparison.OrdinalIgnoreCase), "no export choice");
            Assert.True(Path.GetFileNameWithoutExtension(path).All(Uri.IsHexDigit), "named by a hash");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void Every_kind_of_item_has_a_name_in_a_draft()
    {
        var kinds = typeof(EditItem).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(EditItem)) && !t.IsAbstract).ToList();
        var info = EditDraft.Options.GetTypeInfo(typeof(EditItem));
        var named = info.PolymorphismOptions!.DerivedTypes.Select(d => d.DerivedType).ToHashSet();
        foreach (var kind in kinds)
            Assert.True(named.Contains(kind), kind.Name + " is in EditDraft's list (a new kind of item must be added there)");
    }

    static EditorViewModel Vm(string clip, string drafts, EditProject? start = null, string? camera = null) =>
        new(start ?? EditProject.For(clip, 30), isPicture: false, EditorMode.Library, 16 / 9.0, audioStreams: 1, cameraFile: camera) { DraftFolder = drafts };

    /// <summary>The pointer and the camera file come from the clip's own files: not in the draft, back with this opening's.</summary>
    [Test]
    public static void A_draft_takes_the_pointer_and_camera_of_the_clip_as_it_opens()
    {
        var (dir, clip, drafts) = Place();
        try
        {
            string camera = Path.Combine(dir, "Sam game 2026-11-10 camera.mp4");
            var pointer = new PointerTrail([(0, 0.5, 0.5), (1, 0.6, 0.4)], 16 / 9.0);
            var edit = Full(clip) with { Pointer = pointer, Frame = new FrameLayout(FrameKind.Camera, 0.4, camera, 0.25) };
            EditDraft.Save(drafts, clip, edit);
            string text = File.ReadAllText(Directory.GetFiles(drafts).Single());
            Assert.True(!text.Contains("Sam game", StringComparison.OrdinalIgnoreCase) && !text.Contains("\"pointer\":{", StringComparison.OrdinalIgnoreCase),
                "no camera file path and no pointer trail in the file");

            var vm = Vm(clip, drafts, EditProject.For(clip, 30) with { Pointer = pointer }, camera);
            vm.LookForDraft();
            vm.ContinueDraftCommand.Execute(null);
            Assert.True(vm.Project.Pointer == pointer, "the pointer of this opening");
            Assert.True(vm.Project.Frame == new FrameLayout(FrameKind.Camera, 0.4, camera, 0.25), "the camera shape with its file again");

            var noCamera = Vm(clip, drafts);
            noCamera.LookForDraft();
            noCamera.ContinueDraftCommand.Execute(null);
            Assert.True(noCamera.Project.Frame == new FrameLayout(FrameKind.Fill, 0.4) && noCamera.Project.Pointer == null,
                "the camera file gone: the camera layout becomes the crop at its place (what was drawn moved with it, as a join does)");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void An_unchanged_edit_leaves_no_draft()
    {
        var (dir, clip, drafts) = Place();
        try
        {
            var vm = Vm(clip, drafts);
            vm.Apply(vm.Project.SplitAt(5));
            vm.SaveDraft();
            Assert.True(EditDraft.Load(drafts, clip, 30) != null, "an edit: its draft");
            vm.UndoCommand.Execute(null);
            vm.SaveDraft();
            Assert.Equal(0, Directory.GetFiles(drafts).Length, "back to the clip as it is: no draft");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    /// <summary>Every caption track turned off: no item shows, but its lines are an edit, kept in the draft.</summary>
    [Test]
    public static void Captions_all_turned_off_are_still_drafted()
    {
        var (dir, clip, drafts) = Place();
        try
        {
            var vm = Vm(clip, drafts);
            var line = new TextItem(Guid.NewGuid(), 1, 2, "enemy spotted", new Rect(0.1, 0.8, 0.8, 0.1), "#FFFFFF", 0.06, TextEffect.Box, Group: Guid.NewGuid()) { Source = "Game" };
            vm.Apply(vm.Project with { OffCaptions = [line], HeardSources = ["Game"] });
            vm.SaveDraft();
            Assert.True(EditDraft.Load(drafts, clip, 30) is { OffCaptions.Count: 1 }, "every caption track off: kept in the draft");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void A_saved_edit_leaves_no_draft()
    {
        var (dir, clip, drafts) = Place();
        try
        {
            var vm = Vm(clip, drafts);
            vm.Apply(vm.Project.SplitAt(5));
            vm.SaveDraft();
            vm.Apply(vm.Project.SplitAt(8)); // a change still waiting for its second as Save is pressed
            vm.BeginSaving(replace: false, () => { });
            vm.FinishSaving();
            vm.FlushDraft(); // the editor closing
            Assert.Equal(0, Directory.GetFiles(drafts).Length, "saved: nothing to come back to");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void Continuing_a_draft_is_one_undo_step()
    {
        var (dir, clip, drafts) = Place();
        try
        {
            EditDraft.Save(drafts, clip, Full(clip));
            var vm = Vm(clip, drafts);
            vm.LookForDraft();
            Assert.True(vm.HasDraft && vm.Project.IsUnchanged, "asked, nothing applied yet");
            vm.ContinueDraftCommand.Execute(null);
            Assert.True(!vm.HasDraft && vm.Project.Kept.Count == 4 && vm.Project.Items.Count == 6, "the draft is the edit");
            vm.UndoCommand.Execute(null);
            Assert.True(vm.Project.IsUnchanged, "one undo: the fresh clip");

            var other = Vm(clip, drafts);
            other.LookForDraft();
            Assert.True(other.HasDraft, "still kept: going back to the fresh clip is no answer");
            other.Apply(other.Project.SplitAt(2));
            other.SaveDraft();
            other.FlushDraft();
            Assert.True(other.HasDraft && EditDraft.Load(drafts, clip, 30)?.Kept.Count == 4, "a stray edit while it is asked: the offer and the draft stay as they were");
            other.ContinueDraftCommand.Execute(null);
            Assert.True(!other.HasDraft && other.Project.Kept.Count == 4, "gone on with after it: the draft is the edit");
            other.UndoCommand.Execute(null);
            Assert.Equal(2, other.Project.Kept.Count, "one undo: the edit made while it was asked");

            var third = Vm(clip, drafts);
            third.LookForDraft();
            third.Apply(third.Project.SplitAt(2));
            third.DropDraftCommand.Execute(null);
            third.FlushDraft();
            Assert.True(!third.HasDraft && EditDraft.Load(drafts, clip, 30)?.Kept.Count == 2, "Start over: the draft gone, what was done since drafted");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
