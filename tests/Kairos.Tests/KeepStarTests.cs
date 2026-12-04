using Kairos.App;
using Kairos.Ui;

namespace Kairos.Tests;

/// <summary>The star on a card: a kept clip is never removed by the folder size limit, and the list is never half written.</summary>
public static class KeepStarTests
{
    const long Mb = 1024 * 1024;

    [Test]
    public static void A_kept_clip_is_never_chosen_and_does_not_count_towards_the_limit()
    {
        var files = new (string Path, long Size, DateTime Time, FileAttributes Attributes)[]
        {
            (@"C:\Clips\old kept.mp4", 900 * Mb, new DateTime(2026, 1, 1), FileAttributes.Normal),
            (@"C:\Clips\a.mp4", 100 * Mb, new DateTime(2026, 2, 1), FileAttributes.Normal),
            (@"C:\Clips\b.mp4", 100 * Mb, new DateTime(2026, 3, 1), FileAttributes.Normal),
        };
        var kept = new HashSet<string>([@"c:\clips\OLD KEPT.mp4"], StringComparer.OrdinalIgnoreCase);
        Assert.Equal("", string.Join(",", StorageJanitor.Choose(files, 500 * Mb, cloud: false, kept)),
            "the kept clip stays and its size does not count: the other two are under the limit");
        Assert.Equal(@"C:\Clips\a.mp4", string.Join(",", StorageJanitor.Choose(files, 150 * Mb, cloud: false, kept)),
            "over the limit without it: the oldest of the others goes, never the kept one");
        Assert.Equal(@"C:\Clips\old kept.mp4", string.Join(",", StorageJanitor.Choose(files, 500 * Mb, cloud: false)),
            "without a kept list: as before");
    }

    /// <summary>A clip's camera file (never on the clips list) counts toward the limit, and goes with its clip.</summary>
    [Test]
    public static void The_size_limit_counts_each_clips_camera_file()
    {
        string dir = Folder();
        try
        {
            var index = new ClipIndex(Path.Combine(dir, "clips.txt"));
            for (int i = 0; i < 3; i++)
            {
                string clip = Path.Combine(dir, $"clip {i}.mp4");
                File.WriteAllBytes(clip, new byte[100 * 1024]);
                File.WriteAllBytes(Kairos.Engine.ClipLibrary.CameraOf(clip), new byte[100 * 1024]);
                File.SetLastWriteTime(clip, new DateTime(2026, 10, 1).AddDays(i));
                index.Add(clip);
            }
            var recycled = new List<string>();
            Assert.Equal(1, StorageJanitor.Enforce(dir, 500 * 1024, index, recycled.Add), "600 KB with the camera files, over 500: the oldest goes");
            string oldest = Path.Combine(dir, "clip 0.mp4");
            Assert.True(recycled.Contains(oldest) && recycled.Contains(Kairos.Engine.ClipLibrary.CameraOf(oldest)), "with its camera file");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>The engine's own call (the setting in GB, the Recycle Bin): a clip under the limit stays.</summary>
    [Test]
    public static void The_size_limit_in_gigabytes_keeps_a_folder_under_it()
    {
        string dir = Folder();
        try
        {
            var index = new ClipIndex(Path.Combine(dir, "clips.txt"));
            string clip = Path.Combine(dir, "clip.mp4");
            File.WriteAllBytes(clip, new byte[2 * Mb]);
            index.Add(clip);
            Assert.Equal(0, StorageJanitor.Enforce(dir, maxFolderGb: 1, index), "2 MB under 1 GB: nothing goes");
            Assert.Equal(0, StorageJanitor.Enforce(dir, maxFolderGb: 0, index), "no limit set: nothing goes");
            Assert.True(File.Exists(clip), "the clip stays");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public static void The_size_limit_removes_nothing_when_the_kept_list_cannot_be_read()
    {
        string dir = Folder();
        try
        {
            var index = new ClipIndex(Path.Combine(dir, "clips.txt"));
            for (int i = 0; i < 3; i++)
            {
                string clip = Path.Combine(dir, $"clip {i}.mp4");
                File.WriteAllBytes(clip, new byte[300 * 1024]);
                File.SetLastWriteTime(clip, new DateTime(2026, 10, 1).AddDays(i));
                index.Add(clip);
            }
            var kept = new ClipIndex(Path.Combine(dir, "kept.txt"));
            kept.Set(Path.Combine(dir, "clip 0.mp4"), true);
            var recycled = new List<string>();
            using (new FileStream(Path.Combine(dir, "kept.txt"), FileMode.Open, FileAccess.Read, FileShare.None))
                Assert.Equal(0, StorageJanitor.Enforce(dir, 400 * 1024, index, recycled.Add, kept: kept), "the list is busy: nothing goes this time");
            Assert.Equal(0, recycled.Count, "nothing recycled");

            Assert.Equal(1, StorageJanitor.Enforce(dir, 400 * 1024, index, recycled.Add, kept: kept), "read again: one goes");
            Assert.Equal(Path.Combine(dir, "clip 1.mp4"), recycled.Single(), "the oldest not kept; the kept one and the newest stay");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public static void Keeping_writes_the_whole_list_and_a_rename_carries_the_star()
    {
        string dir = Folder();
        try
        {
            string path = Path.Combine(dir, "kept.txt");
            var kept = new ClipIndex(path);
            kept.Set(@"C:\Clips\a.mp4", true);
            kept.Set(@"C:\Clips\b.mp4", true);
            kept.Set(@"C:\Clips\a.mp4", true);
            Assert.Equal(@"C:\Clips\a.mp4|C:\Clips\b.mp4", string.Join("|", File.ReadAllLines(path)), "each clip once, whole lines");
            kept.Set(@"C:\Clips\A.MP4", false);
            Assert.Equal(@"C:\Clips\b.mp4", string.Join("|", File.ReadAllLines(path)), "let go (Windows' case rules)");
            kept.Rename(@"C:\Clips\b.mp4", @"C:\Clips\Ace.mp4");
            Assert.True(kept.Load().SetEquals([@"C:\Clips\Ace.mp4"]), "the star follows the new name");
            kept.Rename(@"C:\Clips\other.mp4", @"C:\Clips\x.mp4");
            Assert.True(kept.Load().SetEquals([@"C:\Clips\Ace.mp4"]), "a clip not kept is not added by its rename");
            Assert.True(Directory.GetFiles(dir, "*.tmp").Length == 0, "no half-written file left");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public static void A_kept_card_stays_kept_after_a_new_scan()
    {
        string dir = Folder();
        try
        {
            string root = Path.Combine(dir, "Videos");
            string clip = Path.Combine(root, "Apex", "Apex 2026-10-20 10-00-00.mp4");
            Directory.CreateDirectory(Path.GetDirectoryName(clip)!);
            File.WriteAllBytes(clip, [1]);
            var kept = new ClipIndex(Path.Combine(dir, "kept.txt"));

            var vm = new ClipsViewModel(() => root, () => "Alt+F10", kept: kept);
            vm.Refresh();
            var card = vm.Items.Single();
            Assert.True(!card.IsKept, "not kept at first");
            vm.KeepCommand.Execute(card);
            Assert.True(card.IsKept, "the star shows at once");
            Assert.True(vm.KeepWrites.Wait(5000) && kept.Load().Contains(clip), "written off the window's thread");

            var again = new ClipsViewModel(() => root, () => "Alt+F10", kept: kept);
            again.Refresh();
            Assert.True(again.Items.Single().IsKept && again.IsKept(clip), "a new look at the folder: still kept");
            again.ToggleKeep(again.Items.Single());
            Assert.True(again.KeepWrites.Wait(5000) && !kept.Load().Contains(clip), "let go");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>The list cannot be written (another program holds it): the star turns back, never showing a keep that is not.</summary>
    [Test]
    public static void A_star_that_could_not_be_written_turns_back()
    {
        string dir = Folder();
        try
        {
            string root = Path.Combine(dir, "Videos"), list = Path.Combine(dir, "kept.txt");
            string clip = Path.Combine(root, "Apex", "Apex 2026-10-20 10-00-00.mp4");
            Directory.CreateDirectory(Path.GetDirectoryName(clip)!);
            File.WriteAllBytes(clip, [1]);
            var vm = new ClipsViewModel(() => root, () => "Alt+F10", kept: new ClipIndex(list));
            vm.Refresh();
            var card = vm.Items.Single();
            using (new FileStream(list, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                vm.ToggleKeep(card);
                Assert.True(card.IsKept, "the star shows at once");
                Assert.True(vm.KeepWrites.Wait(30_000), "the write gave up");
            }
            var frame = new System.Windows.Threading.DispatcherFrame();
            System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () => frame.Continue = false);
            System.Windows.Threading.Dispatcher.PushFrame(frame); // the turn back, sent to the window's thread
            Assert.True(!card.IsKept && !vm.IsKept(clip), "turned back: not kept");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
