using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Kairos.Engine.Replay;
using Kairos.Settings;

namespace Kairos.Tests;

/// <summary>
/// The replay on the disk (a 1.0.1 user: 2.1 GB of RAM at 1440p60 H.264 Ultra, 5 min): where its ring file goes, how big
/// it is, and that switching it rebuilds the pipeline (the buffer starts empty in its new place, no restart).
/// </summary>
public static class DiskReplayTests
{
    const string Local = @"C:\Users\x\AppData\Local";
    const string User = "ab12cd34";

    [Test]
    public static void The_ring_never_sits_in_the_clips_folder()
    {
        Assert.Equal(@"D:\.kairos-replay\ab12cd34", DiskReplayPlace.Folder(null, @"D:\OneDrive\Kairos", "Replay", "C:", Local, User),
            "the clips folder's drive: the account's own folder at its root");
        Assert.Equal(@"C:\Users\x\AppData\Local\Kairos\Replay", DiskReplayPlace.Folder(null, @"C:\Users\x\Videos\Kairos", "Replay", "C:", Local, User),
            "the Windows drive: under the user's own folder");
        Assert.Equal(@"E:\.kairos-replay\ab12cd34", DiskReplayPlace.Folder("E:", @"C:\Users\x\Videos\Kairos", "Replay", "C:", Local, User), "a chosen drive");
        Assert.Equal(@"C:\Users\x\AppData\Local\Kairos\Replay", DiskReplayPlace.Folder("c:", @"D:\Clips", "Replay", "C:", Local, User), "a chosen Windows drive");
        Assert.Equal(@"D:\.kairos-edittemp\ab12cd34", DiskReplayPlace.Folder(null, @"D:\Sam\Clips", "EditTemp", "C:", Local, User),
            "another kind of working file: a shared folder of its own, the account's inside");
        Assert.Equal(@"C:\Users\x\AppData\Local\Kairos\EditTemp", DiskReplayPlace.Folder(null, @"C:\Sam\Clips", "EditTemp", "C:", Local, User),
            "and on the Windows drive the user's own local folder");
        Assert.True(System.Text.RegularExpressions.Regex.IsMatch(DiskReplayPlace.UserFolder, "^[0-9a-f]{8}$") &&
            !DiskReplayPlace.UserFolder.Contains(Environment.UserName, StringComparison.OrdinalIgnoreCase),
            $"the account's folder names no one: {DiskReplayPlace.UserFolder}");
    }

    [Test]
    public static void Ring_size_follows_the_bitrate_and_length()
    {
        long mib = 1024L * 1024;
        Assert.Equal((3219L * 5 / 4 + 64) * mib, DiskReplayPlace.RingBytes(90000, 300), "5 min at 90 Mb/s, with room");
        Assert.Equal(DiskReplayPlace.RingBytes(90000, 300) + 1024 * mib, DiskReplayPlace.NeededBytes(DiskReplayPlace.RingBytes(90000, 300)),
            "free space: the ring and 1 GB more");
        Assert.True(DiskReplayPlace.RingBytes(15000, 30) < DiskReplayPlace.RingBytes(15000, 300), "shorter replay, smaller file");
        var replay = new Kairos.Settings.ReplaySettings { Seconds = 15, QuickSeconds = 60, QuickEnabled = true };
        Assert.Equal(60, DiskReplayPlace.RingSeconds(replay), "a longer quick clip comes from the same ring: it holds its 60 s");
        replay.QuickEnabled = false;
        Assert.Equal(15, DiskReplayPlace.RingSeconds(replay), "the quick clip off: the replay's own");
    }

    [Test]
    public static void Turning_the_disk_replay_on_rebuilds_and_is_kept()
    {
        var before = new AppSettings();
        before.Replay.OnDisk = false;
        var on = SettingsStore.Deserialize(SettingsStore.Serialize(before));
        on.Replay.OnDisk = true;
        Assert.True(SettingsDiff.NeedsRebuild(before, on), "on: the buffer starts again on the disk");
        var drive = SettingsStore.Deserialize(SettingsStore.Serialize(on));
        drive.Replay.DiskDrive = "E:";
        Assert.True(SettingsDiff.NeedsRebuild(on, drive), "another drive: a new ring");
        var back = SettingsStore.Deserialize(SettingsStore.Serialize(drive));
        Assert.True(back.Replay.OnDisk && back.Replay.DiskDrive == "E:", "saved and read back");
        Assert.True(new AppSettings().Replay.OnDisk, "on by default (chosen 2026-10-21)");
        // 1.0.1's settings have no such key: an update puts the replay on the disk too.
        var old = SettingsStore.Deserialize("{\"replay\":{\"enabled\":true,\"seconds\":300}}");
        Assert.True(old.Replay.OnDisk && old.Replay.Seconds == 300, "a 1.0.1 file: on the disk, its length kept");
        var chosen = SettingsStore.Deserialize("{\"replay\":{\"onDisk\":false}}");
        Assert.True(!chosen.Replay.OnDisk, "someone who turned it off keeps it off");
    }

    [Test]
    public static void Status_says_when_the_replay_could_not_use_the_disk()
    {
        Kairos.App.Text.Language = "en";
        var engine = new Kairos.Engine.EngineStatus(true, false, 60, 0, 0, 0, 300, 300, "x", 1920, 1080, 0, 0, @"D:\Clips", false, null, DiskFellBack: true);
        Assert.Equal(Kairos.App.Text.Get("status.diskReplayFailed"), Kairos.Ui.StatusLogic.CaptureWarning(engine), "the note");
        Assert.Equal("", Kairos.Ui.StatusLogic.CaptureWarning(engine with { DiskFellBack = false }), "none when the disk is used");
    }

    /// <summary>
    /// A new user whose clips (Videos) sit on a hard disk: the ring would make the game's own loading wait on that disk,
    /// so it goes to an SSD with room, Windows's first. Anyone with a ring already or a chosen drive keeps theirs.
    /// </summary>
    [Test]
    public static void A_new_ring_goes_to_an_ssd_when_the_clips_drive_is_a_hard_disk()
    {
        const long needed = 40L << 30;
        Kairos.App.DriveKinds.Drive C(long free, bool? hdd = false) => new("C:", free, hdd);
        int scans = 0;
        string? Pick(IReadOnlyList<Kairos.App.DriveKinds.Drive> drives, bool onDisk = true, string? chosen = null, bool ringThere = false,
            string clipsDrive = "D:", string systemDrive = "C:") =>
            DiskReplayPlace.AutoDrive(onDisk, chosen, () => ringThere, clipsDrive,
                d => drives.FirstOrDefault(x => x.Name == d)?.Hdd, () => { scans++; return drives; }, needed, systemDrive);
        var hdd = new Kairos.App.DriveKinds.Drive("D:", 2000L << 30, true);
        var ssd = new Kairos.App.DriveKinds.Drive("E:", 300L << 30, false);
        var small = new Kairos.App.DriveKinds.Drive("F:", 100L << 30, false);

        Assert.Equal("C:", Pick([C(50L << 30), hdd, ssd]), "Windows's SSD has room: first, though another has more");
        Assert.Equal("E:", Pick([C(50L << 30, hdd: true), hdd, small, ssd]), "Windows on a hard disk: the SSD with the most room");
        Assert.Equal("E:", Pick([C(10L << 30), hdd, ssd]), "Windows's SSD too full: another SSD");
        Assert.Equal(null, Pick([C(10L << 30), hdd, new("E:", 30L << 30, false)]), "no SSD with room: the clips drive");
        Assert.Equal(null, Pick([C(50L << 30), new("D:", 2000L << 30, null)]), "a drive that does not say its kind: left as it is");
        Assert.Equal(null, Pick([C(50L << 30), ssd], clipsDrive: "E:"), "clips on an SSD: nothing to do");
        scans = 0;
        Assert.Equal(null, Pick([C(50L << 30), hdd], chosen: "D:"), "a chosen drive stays, even a hard disk");
        Assert.Equal(null, Pick([C(50L << 30), hdd], ringThere: true), "a ring already there (an existing user) stays");
        Assert.Equal(null, Pick([C(50L << 30), hdd], onDisk: false), "the replay in RAM: no drive");
        Assert.Equal(0, scans, "and none of those scans the drives");
        Assert.Equal("C:", Pick([C(50L << 30), hdd], clipsDrive: "D:", systemDrive: "c:"), "any case");
    }

    [Test]
    public static void The_ring_file_asks_for_low_disk_priority()
    {
        string path = Path.Combine(Path.GetTempPath(), "kairos-tests", Guid.NewGuid().ToString("N") + ".ring");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var file = File.OpenHandle(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read))
            Assert.True(ReplayRing.QuietIo(file), "the file's reads and writes at low I/O priority");
        File.Delete(path);

        bool quiet = false;
        int priority = 0;
        var writer = new Thread(() =>
        {
            quiet = ReplayRing.QuietPages();
            GetThreadInformation(GetCurrentThread(), 0 /* ThreadMemoryPriority */, ref priority, sizeof(int));
        });
        writer.Start();
        writer.Join();
        Assert.True(quiet && priority == 2, $"the writer's cache pages at low memory priority (MEMORY_PRIORITY_LOW = 2, read {priority})");
    }

    [DllImport("kernel32.dll")]
    static extern bool GetThreadInformation(IntPtr thread, int infoClass, ref int info, int size);

    [DllImport("kernel32.dll")]
    static extern IntPtr GetCurrentThread();

    /// <summary>
    /// A ring on another drive used to sit at its root with the drive's rights (on most PCs every account may read
    /// there): each account now has a folder of its own in it, open to that account and Windows only.
    /// </summary>
    [Test]
    public static void A_ring_folder_on_another_drive_is_the_users_own()
    {
        string root = Path.Combine(Path.GetTempPath(), "kairos-tests", Guid.NewGuid().ToString("N"), ".kairos-replay");
        string folder = Path.Combine(root, User);
        DiskReplayPlace.EnsurePrivate(folder);
        DiskReplayPlace.EnsurePrivate(folder); // every build: the same
        var acl = new DirectoryInfo(folder).GetAccessControl();
        var rules = acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToList();
        using var me = WindowsIdentity.GetCurrent();
        Assert.True(acl.AreAccessRulesProtected, "nothing inherited from the drive");
        Assert.Equal(2, rules.Count, "two rules");
        Assert.True(rules.All(r => r.AccessControlType == AccessControlType.Allow && r.FileSystemRights.HasFlag(FileSystemRights.FullControl)),
            "both allow everything");
        Assert.True(rules.Any(r => r.IdentityReference.Equals(me.User)) &&
            rules.Any(r => ((SecurityIdentifier)r.IdentityReference).IsWellKnown(WellKnownSidType.LocalSystemSid)), "this account and Windows");
        Assert.True(new DirectoryInfo(root).Attributes.HasFlag(FileAttributes.Hidden), "the shared folder at the drive's root hidden");

        string ring = Path.Combine(folder, DiskReplayPlace.FileName);
        using (new ReplayRing(ring, capacity: 1 << 20, keepSeconds: 60, blockBytes: 16 * 1024)) { }
        Assert.Equal(2, new FileInfo(ring).GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier)).Count,
            "the ring made there has the same two");

        string profile = Path.Combine(Path.GetTempPath(), "kairos-tests", Guid.NewGuid().ToString("N"), "Replay");
        DiskReplayPlace.EnsurePrivate(profile);
        Assert.True(Directory.Exists(profile) && !new DirectoryInfo(profile).GetAccessControl().AreAccessRulesProtected,
            "a folder in the user's own profile (Windows's drive) keeps its rights");

        DiskReplayPlace.Remove(folder);
        Assert.True(!Directory.Exists(root), "the replay turned off: the account's folder goes, and the shared one left empty");
    }

    /// <summary>
    /// 1.1 kept every account's ring in the shared folder itself: an update removes those, keeps any other account's own
    /// folder, and counts the old ring as the user's (so they keep their drive, no SSD pick).
    /// </summary>
    [Test]
    public static void Rings_from_before_the_own_folders_go_and_each_account_keeps_its_own()
    {
        string root = Path.Combine(Path.GetTempPath(), "kairos-tests", Guid.NewGuid().ToString("N"), ".kairos-replay");
        string mine = Path.Combine(root, User), theirs = Path.Combine(root, "99ff00ee");
        Directory.CreateDirectory(theirs);
        File.WriteAllBytes(Path.Combine(theirs, DiskReplayPlace.FileName), new byte[16]);
        File.WriteAllBytes(Path.Combine(root, DiskReplayPlace.FileName), new byte[1024]);
        File.WriteAllBytes(Path.Combine(root, DiskReplayPlace.CameraFile), new byte[1024]);
        Assert.True(DiskReplayPlace.HasRing(mine), "1.1's ring counts as the user's: they keep their drive");

        DiskReplayPlace.RemoveShared(mine);
        Assert.True(!File.Exists(Path.Combine(root, DiskReplayPlace.FileName)) && !File.Exists(Path.Combine(root, DiskReplayPlace.CameraFile)),
            "the shared rings go");
        Assert.True(File.Exists(Path.Combine(theirs, DiskReplayPlace.FileName)), "another account's own folder stays");
        Assert.True(!DiskReplayPlace.HasRing(mine), "and nothing is left of this account's");

        File.WriteAllBytes(Path.Combine(root, DiskReplayPlace.FileName), new byte[1024]);
        DiskReplayPlace.RemoveShared(mine);
        Assert.True(File.Exists(Path.Combine(root, DiskReplayPlace.FileName)), "once a run: one another account's 1.1 holds is not tried at every build");
        DiskReplayPlace.Remove(mine); // never made: nothing to do
        Directory.Delete(Path.GetDirectoryName(root)!, recursive: true);
    }
}

public static class DiskReplayPageTests
{
    [Test]
    public static void The_switch_shows_its_drive_and_the_quality_line_counts_the_disk()
    {
        Kairos.App.Text.Language = "en";
        var s = new AppSettings();
        s.Normalize();
        s.Replay.OnDisk = false;
        var vm = new Kairos.Ui.SettingsViewModel();
        vm.SeedSettings(s);
        string ram = vm.EstimateText;
        Assert.True(!vm.ReplayOnDisk && !vm.DiskDriveIsHdd && vm.DiskDrives.Count == 0, "off: no drive list, no line");
        vm.ReplayOnDisk = true;
        Assert.True(vm.EstimateText.StartsWith("On the disk", StringComparison.Ordinal) && vm.EstimateText != ram, vm.EstimateText);
        Assert.True(vm.DiskDrives.Count > 0 && vm.DiskDrives.All(o => o.Label.Contains("free", StringComparison.Ordinal)), "each drive with its free space");
        Assert.True(vm.DiskDrives.Any(o => (string)o.Value == vm.DiskDrive), $"the clips folder's drive is listed ({vm.DiskDrive})");
        vm.DiskDrive = (string)vm.DiskDrives[^1].Value;
        Assert.True(vm.IsDirty, "a change to save");
    }

    [Test]
    public static void The_place_bar_names_the_drive_kind_and_its_two_sides_set_the_switch()
    {
        Kairos.App.Text.Language = "en";
        var s = new AppSettings();
        s.Normalize();
        s.Replay.OnDisk = false;
        Kairos.Ui.SettingsViewModel.FixedDrives = () => [new("C:", 50L << 30, Hdd: false), new("D:", 900L << 30, Hdd: true)];
        try
        {
            var vm = new Kairos.Ui.SettingsViewModel();
            vm.SeedSettings(s);
            Assert.Equal("SSD/HDD", vm.DiskKind, "RAM chosen: no drive asked, both kinds named");
            vm.ReplayOnDisk = true;
            vm.DiskDrive = "C:";
            Assert.Equal("SSD", vm.DiskKind, "an SSD");
            vm.DiskDrive = "D:";
            Assert.True(vm.DiskKind == "HDD" && vm.DiskDriveIsHdd, "a hard disk: named, and its line shows");
        }
        finally
        {
            Kairos.Ui.SettingsViewModel.FixedDrives = Kairos.App.DriveKinds.Fixed;
        }

        var eq = new Kairos.Ui.EqualsConverter();
        Assert.Equal(true, eq.ConvertBack(true, typeof(bool), "True", null!), "the disk side ticked: on the disk");
        Assert.Equal(false, eq.ConvertBack(true, typeof(bool), "False", null!), "the RAM side ticked: in RAM");
        Assert.Equal(true, eq.Convert(false, typeof(bool?), "False", null!), "in RAM: the RAM side shows ticked");
    }

    [Test]
    public static void This_pcs_drives_say_ssd_or_hdd()
    {
        var c = Kairos.App.DriveKinds.Fixed().FirstOrDefault(d => d.Name.Equals("C:", StringComparison.OrdinalIgnoreCase));
        Assert.True(c != null, "Windows's drive is listed");
        // Some virtual disks (a build machine's) do not answer the seek-penalty question: the page then names no kind.
        if (c!.Hdd == null)
            Assert.Skip("Windows does not say whether C: is an SSD or an HDD (a virtual disk)");
    }
}

public static class DiskReplayCleanupTests
{
    [Test]
    public static void Turning_it_off_gives_the_space_back_and_keeps_anything_else()
    {
        string folder = Path.Combine(Path.GetTempPath(), "kairos-tests", Guid.NewGuid().ToString("N"), ".kairos-replay");
        Directory.CreateDirectory(folder);
        foreach (string f in DiskReplayPlace.Files)
            File.WriteAllBytes(Path.Combine(folder, f), new byte[1024]);
        DiskReplayPlace.Remove(folder);
        Assert.True(!Directory.Exists(folder), "only rings in it: the folder goes too");

        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, DiskReplayPlace.FileName), new byte[1024]);
        File.WriteAllText(Path.Combine(folder, "notes.txt"), "the user's");
        DiskReplayPlace.Remove(folder);
        Assert.True(!File.Exists(Path.Combine(folder, DiskReplayPlace.FileName)) && File.Exists(Path.Combine(folder, "notes.txt")),
            "the ring goes, anything else stays");
        Assert.True(DiskReplayPlace.AllFolders(@"C:\Users\x\AppData\Local").First().EndsWith(@"Kairos\Replay", StringComparison.Ordinal), "the uninstall looks there");
        var all = DiskReplayPlace.AllFolders(@"C:\Users\x\AppData\Local").ToList();
        Assert.True(all.Contains(@"C:\.kairos-replay\" + DiskReplayPlace.UserFolder) && all.Contains(@"C:\.kairos-replay"),
            "and on each drive in the account's own folder and the shared one (1.1's rings)");
    }

    /// <summary>The editor's joined clips on other drives (X:\.kairos-edittemp\&lt;user&gt;) go at uninstall; another account's stay.</summary>
    [Test]
    public static void The_uninstall_takes_the_accounts_edit_folders_on_every_drive()
    {
        Assert.True(DiskReplayPlace.UserFolders("EditTemp").Contains(@"C:\.kairos-edittemp\" + DiskReplayPlace.UserFolder), "each fixed drive's");
        string shared = Path.Combine(Path.GetTempPath(), "kairos-tests", Guid.NewGuid().ToString("N"), ".kairos-edittemp");
        string mine = Path.Combine(shared, "ab12cd34"), theirs = Path.Combine(shared, "99ff00ee");
        Directory.CreateDirectory(Path.Combine(mine, "join"));
        File.WriteAllBytes(Path.Combine(mine, "join", "a.mp4"), new byte[16]);
        Directory.CreateDirectory(theirs);
        DiskReplayPlace.RemoveUserFolder(mine);
        Assert.True(!Directory.Exists(mine) && Directory.Exists(theirs), "this account's goes whole, another's stays");
        DiskReplayPlace.RemoveUserFolder(theirs);
        Assert.True(!Directory.Exists(shared), "the last one out: the shared folder goes too");
        DiskReplayPlace.RemoveUserFolder(theirs); // none there: nothing to do
    }
}

public static class ClipMoveTests
{
    [Test]
    public static void A_clip_held_open_for_a_moment_still_goes_into_its_app_folder()
    {
        // An Apex clip stayed in the clips folder as "Kairos ...mp4": something (an antivirus, a
        // thumbnail) had the new 1 GB file open as Kairos moved it, and one try was all it had.
        string root = Path.Combine(Path.GetTempPath(), "kairos-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string clip = Path.Combine(root, "Kairos 2026-10-21 00-41-44.mp4");
        File.WriteAllBytes(clip, new byte[4096]);
        var held = new FileStream(clip, FileMode.Open, FileAccess.Read, FileShare.ReadWrite); // no delete share: a move fails
        var release = Task.Run(async () =>
        {
            await Task.Delay(500);
            held.Dispose();
        });
        string moved = Kairos.Engine.ClipOrganizer.Move(clip, Path.Combine(root, "Apex Legends", "Apex Legends 2026-10-21 00-41-44.mp4"));
        release.Wait();
        Assert.True(File.Exists(moved) && moved.Contains("Apex Legends", StringComparison.Ordinal) && !File.Exists(clip), moved);
    }
}

public static class ClipPlaceTests
{
    [Test]
    public static void A_clip_written_where_it_belongs_is_not_moved_again()
    {
        string target = @"D:\Clips\Apex Legends\Apex Legends 2026-10-21 00-41-44.mp4";
        Assert.True(Kairos.Engine.ClipOrganizer.IsAt(target, target), "its own place");
        Assert.True(Kairos.Engine.ClipOrganizer.IsAt(@"D:\Clips\Apex Legends\Apex Legends 2026-10-21 00-41-44 (2).mp4", target), "that name taken: (2)");
        Assert.True(!Kairos.Engine.ClipOrganizer.IsAt(@"D:\Clips\Kairos 2026-10-21 00-41-44.mp4", target), "a RAM clip in the clips folder: moved");
        Assert.True(!Kairos.Engine.ClipOrganizer.IsAt(@"D:\Clips\Kairos 2026-10-21 00-41-44.mp4", @"D:\Clips\Apex Legends 2026-10-21 00-41-44.mp4"),
            "one folder for all: the name still says the app");
        Assert.True(!Kairos.Engine.ClipOrganizer.IsAt(target, null), "no place asked");
    }
}
