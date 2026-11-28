using Kairos.App;
using Kairos.Engine;

namespace Kairos.Tests;

public static class ClipTests
{
    /// <summary>A user's Genshin Impact clips all went to "Desktop": its anti-cheat lets Kairos read neither its file nor its product.</summary>
    [Test]
    public static void A_game_kairos_cannot_open_is_named_after_its_window()
    {
        Assert.Equal("Genshin Impact", ForegroundApp.Unopened("GenshinImpact", "Genshin Impact"), "its window's title");
        Assert.Equal("Honkai Star Rail", ForegroundApp.Unopened("StarRail", "Honkai: Star Rail"), "':' is no file name's");
        Assert.Equal("Client", ForegroundApp.Unopened("Client-Win64-Shipping", " "), "no title: its exe without the engine's build words");
        Assert.Equal("Desktop", ForegroundApp.Unopened(null, null), "gone: as before");
        Assert.Equal("Desktop", ForegroundApp.Unopened("explorer", "Program Manager"), "the shell stays the desktop");
    }

    /// <summary>
    /// A user saved from a macro (Kairos.exe --send save) with the desktop in front: their ARC Raiders clips all went to
    /// "Desktop". A save from the desktop or Kairos's own window goes to the game in front within the clip's length.
    /// </summary>
    [Test]
    public static void A_save_from_the_desktop_or_kairos_goes_to_the_game_played_just_before()
    {
        static string Arc() => "ARC Raiders";
        Assert.Equal("ARC Raiders", ClipOrganizer.SaveFolderName("Desktop", () => false, Arc, TimeSpan.FromSeconds(4), 180), "a macro's save: the game a moment ago");
        Assert.Equal("ARC Raiders", ClipOrganizer.SaveFolderName("Kairos", () => true, Arc, TimeSpan.FromSeconds(30), 180), "Kairos's own Save button");
        Assert.Equal("Desktop", ClipOrganizer.SaveFolderName("Desktop", () => false, Arc, TimeSpan.FromMinutes(10), 180), "the game left before the clip's minutes");
        Assert.Equal("Brave Browser", ClipOrganizer.SaveFolderName("Brave Browser", () => false, Arc, TimeSpan.FromSeconds(4), 180), "another app in front: its own");
        Assert.Equal("Desktop", ClipOrganizer.SaveFolderName("Desktop", () => false, null, TimeSpan.Zero, 180), "no game seen");
    }

    /// <summary>A game's pid kept after it closed can be another process's by then: the game's own name, not that one's.</summary>
    [Test]
    public static void A_game_seen_earlier_is_named_after_its_exe_when_its_pid_is_another_process_now()
    {
        uint self = (uint)Environment.ProcessId;
        Assert.Equal("ARC Raiders", ForegroundApp.ForProcess(self, "ARC Raiders"), "the pid is this test's now: the game's name");
        Assert.True(ForegroundApp.ForProcess(self, Path.GetFileNameWithoutExtension(Environment.ProcessPath!)) != "ARC Raiders", "its own exe: read from it");
    }

    [Test]
    public static void Product_name_is_preferred_over_process_name()
    {
        Assert.Equal("ELDEN RING™", ClipOrganizer.AppFolderName("eldenring", "ELDEN RING™", "ELDEN RING™"), "name");
    }

    /// <summary>
    /// Unreal Engine games without a product name in their file name the exe "Project-Win64-Shipping" (VALORANT's clips
    /// went to "VALORANT-Win64-Shipping", Wuthering Waves's exe is "Client-Win64-Shipping"): the window's title names the
    /// game; with no title (a game seen earlier), the exe without the engine's build words.
    /// </summary>
    [Test]
    public static void Unreal_shipping_builds_are_named_after_the_game()
    {
        Assert.Equal("VALORANT", ClipOrganizer.AppFolderName("VALORANT-Win64-Shipping", null, "VALORANT  "), "VALORANT: its window");
        Assert.Equal("Wuthering Waves", ClipOrganizer.AppFolderName("Client-Win64-Shipping", "", "Wuthering Waves"), "Wuthering Waves: its window");
        Assert.Equal("VALORANT", ClipOrganizer.AppFolderName("VALORANT-Win64-Shipping", null, null), "no window: the exe without -Win64-Shipping");
        Assert.Equal("Palia", ClipOrganizer.AppFolderName("Palia-WinGDK-Shipping", null, null), "the Microsoft Store's build words too");
        Assert.Equal("ARC Raiders", ClipOrganizer.AppFolderName("PioneerGame", "ARC Raiders", "ARC Raiders"), "a product name still comes first");
        Assert.Equal("notepad", ClipOrganizer.AppFolderName("notepad", null, "Untitled - Notepad"), "other apps: their exe, as before");
    }

    [Test]
    public static void Generic_windows_product_falls_back_to_process_name()
    {
        Assert.Equal("notepad", ClipOrganizer.AppFolderName("notepad", "Microsoft® Windows® Operating System", "Untitled - Notepad"), "name");
    }

    [Test]
    public static void Shell_and_empty_map_to_desktop()
    {
        Assert.Equal("Desktop", ClipOrganizer.AppFolderName("explorer", "Microsoft® Windows® Operating System", "Program Manager"), "explorer");
        Assert.Equal("Desktop", ClipOrganizer.AppFolderName(null, null, null), "nothing");
        Assert.Equal("Desktop", ClipOrganizer.AppFolderName("", "", ""), "empty");
    }

    [Test]
    public static void Illegal_characters_are_replaced_and_trimmed()
    {
        Assert.Equal("My Game 2 Ultimate", ClipOrganizer.AppFolderName("game", "My:Game/2 *Ultimate*", null), "name");
        Assert.Equal("x", ClipOrganizer.AppFolderName("x", "\\/:*?\"<>|", null), "product with only illegal chars falls back");
    }

    [Test]
    public static void Long_names_are_cut_to_60_characters()
    {
        string name = ClipOrganizer.AppFolderName("game", new string('A', 100), null);
        Assert.Equal(60, name.Length, "length");
    }

    [Test]
    public static void Reserved_device_names_are_escaped()
    {
        Assert.Equal("con_", ClipOrganizer.AppFolderName("con", null, null), "name");
        Assert.Equal("NUL_", ClipOrganizer.AppFolderName("x", "NUL", null), "product name");
    }

    [Test]
    public static void Target_path_uses_app_folder_and_timestamp()
    {
        var t = new DateTime(2026, 10, 12, 18, 30, 5);
        Assert.Equal(@"D:\Clips\ELDEN RING\ELDEN RING 2026-10-12 18-30-05.mp4",
            ClipOrganizer.TargetPath(@"D:\Clips", "ELDEN RING", t, perAppFolders: true), "per app");
        Assert.Equal(@"D:\Clips\ELDEN RING 2026-10-12 18-30-05.mp4",
            ClipOrganizer.TargetPath(@"D:\Clips", "ELDEN RING", t, perAppFolders: false), "flat");
    }

    [Test]
    public static void A_recording_never_takes_the_name_of_a_file_already_there()
    {
        string dir = Path.Combine(Path.GetTempPath(), "kairos-freepath-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string target = Path.Combine(dir, "Desktop 2026-10-14 23-17-00.mp4");
            Assert.Equal(target, ClipOrganizer.FreePath(target), "free: as is");
            File.WriteAllBytes(target, [1]);
            Assert.Equal(Path.Combine(dir, "Desktop 2026-10-14 23-17-00 (2).mp4"), ClipOrganizer.FreePath(target), "taken by a clip saved that second");
            Assert.Equal(1, File.ReadAllBytes(target).Length, "the clip is untouched");
            string next = Path.Combine(dir, "Desktop 2026-10-14 23-17-01.mp4");
            Assert.Equal(Path.Combine(dir, "Desktop 2026-10-14 23-17-01 (2).mp4"), ClipOrganizer.FreePath(next, taken: next.ToUpperInvariant()),
                "taken by a clip of that second still being written (no file yet)");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public static void Move_adds_suffix_when_target_exists()
    {
        string dir = Folder();
        string target = Path.Combine(dir, "App", "App 2026-10-12 18-30-05.mp4");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, "old");
        string src = Path.Combine(dir, "raw.mp4");
        File.WriteAllText(src, "new");

        string final = ClipOrganizer.Move(src, target);
        Assert.Equal(Path.Combine(dir, "App", "App 2026-10-12 18-30-05 (2).mp4"), final, "final path");
        Assert.Equal("new", File.ReadAllText(final), "moved content");
        Assert.Equal("old", File.ReadAllText(target), "existing kept");
        Assert.True(!File.Exists(src), "source removed");
    }

    [Test]
    public static void Usable_preferred_folder_is_kept()
    {
        var choice = ClipOrganizer.ResolveFolder(@"E:\Clips", _ => (true, false));
        Assert.Equal(new ClipOrganizer.FolderChoice(@"E:\Clips", false, false, false), choice, "kept, nothing to say");
    }

    [Test]
    public static void Unusable_folder_falls_back_to_videos()
    {
        string videos = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Kairos");
        var choice = ClipOrganizer.ResolveFolder(@"Q:\Gone", p => (p == videos, false));
        Assert.Equal(new ClipOrganizer.FolderChoice(videos, true, false, false), choice, "videos folder");

        var none = ClipOrganizer.ResolveFolder(@"Q:\Gone", _ => (false, false));
        Assert.Equal(new ClipOrganizer.FolderChoice(@"Q:\Gone", false, true, false), none, "nothing usable: the chosen folder, never another one claimed");
    }

    /// <summary>
    /// Controlled folder access guards Videos too, so where it refuses the chosen folder it refuses Videos\Kairos as well:
    /// a third place, the user's own folder, is outside every folder it guards by default.
    /// </summary>
    [Test]
    public static void A_third_folder_in_the_users_own_folder_is_tried()
    {
        string own = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Kairos");
        var tried = new List<string>();
        var choice = ClipOrganizer.ResolveFolder(@"Q:\Gone", p =>
        {
            tried.Add(p);
            return (p == own, true);
        });
        Assert.True(choice.Folder == own && choice.FellBack && !choice.NoneUsable, $"the user's own folder ({choice})");
        Assert.Equal(3, tried.Count, "the chosen one, Videos, then the user's own folder");
        Assert.True(!ClipOrganizer.InProtectedPlace(own), "outside every folder Controlled folder access guards by default");
        Assert.True(ClipOrganizer.InProtectedPlace(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Kairos")), "Videos is guarded");
        Assert.True(!choice.Blocked, "a missing drive is no security app's doing, even refused");
    }

    /// <summary>
    /// A write refused inside a folder security apps guard (Controlled folder access, an antivirus's ransomware shield) is
    /// told apart from a folder that is gone or refused elsewhere. A deny-write rule on a temp folder stands in for the
    /// security app; the places it guards are given (no real folder of the user's is touched).
    /// </summary>
    [Test]
    public static void A_denied_write_in_a_protected_place_is_told_apart()
    {
        string root = Folder();
        string guarded = Path.Combine(root, "Videos");
        string folder = Directory.CreateDirectory(Path.Combine(guarded, "Kairos")).FullName;
        var info = new DirectoryInfo(folder);
        var deny = new System.Security.AccessControl.FileSystemAccessRule(System.Security.Principal.WindowsIdentity.GetCurrent().User!,
            System.Security.AccessControl.FileSystemRights.CreateFiles | System.Security.AccessControl.FileSystemRights.CreateDirectories,
            System.Security.AccessControl.AccessControlType.Deny);
        var rights = info.GetAccessControl();
        rights.AddAccessRule(deny);
        info.SetAccessControl(rights);
        try
        {
            Assert.True(!ClipOrganizer.CanWrite(folder, out bool denied) && denied, "refused: access denied");
            (bool, bool) Probe(string f) => f == folder ? (ClipOrganizer.CanWrite(f, out bool d), d) : (true, false);
            var inside = ClipOrganizer.ResolveFolder(folder, Probe, [guarded]);
            Assert.True(inside is { Blocked: true, FellBack: true, NoneUsable: false }, $"in a guarded place: a security app's, clips elsewhere ({inside})");
            var outside = ClipOrganizer.ResolveFolder(folder, Probe, [Path.Combine(root, "Pictures")]);
            Assert.True(outside is { Blocked: false, FellBack: true }, $"the same refusal elsewhere: not said to be a security app's ({outside})");
            char missing = "QRSTUVWXYZ".First(c => !Directory.Exists($"{c}:\\"));
            Assert.True(!ClipOrganizer.CanWrite($@"{missing}:\Gone\Kairos", out bool gone) && !gone, "a missing drive: not denied");
        }
        finally
        {
            rights.RemoveAccessRule(deny);
            info.SetAccessControl(rights);
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>The Status notice says why clips are not in the chosen folder: a security app, none that takes them, or it is gone.</summary>
    [Test]
    public static void The_status_notice_says_why_clips_are_elsewhere() => LanguageTests.WithLanguage("en", () =>
    {
        var s = new Kairos.Settings.AppSettings();
        s.Output.Folder = @"C:\Users\Sam\Videos\Kairos";
        s.Normalize();
        var vm = new Kairos.Ui.SettingsViewModel();
        vm.SeedSettings(s);
        string Warning(string clips, bool fellBack, bool blocked = false, bool none = false)
        {
            vm.SeedStatus(new StatusDto(new EngineStatus(true, false, 60, 0, 0, 0, 0, 300, "", 0, 0, 0, 0, clips, fellBack, null,
                FolderBlocked: blocked, FolderUnusable: none), null, null, false, false, "1.2.0"));
            Assert.True(!vm.FolderWarning.Contains(@"s\"), "a folder is never broken onto two lines at its \\"); // a word joiner each side
            return vm.FolderWarning.Replace("⁠", "");
        }
        Assert.Equal("", Warning(s.Output.Folder, false), "the chosen folder: nothing to say");
        Assert.Equal(@"Windows Security or your antivirus keeps Kairos out of C:\Users\Sam\Videos\Kairos, so clips go to C:\Users\Sam\Kairos",
            Warning(@"C:\Users\Sam\Kairos", true, blocked: true), "a security app");
        Assert.Equal("Kairos can't write in the clips folder: choose another one", Warning(s.Output.Folder, false, blocked: true, none: true),
            "none takes clips: no other place is claimed");
        Assert.Equal(@"The clips folder is unavailable, so clips go to C:\Users\Sam\Kairos", Warning(@"C:\Users\Sam\Kairos", true), "gone");
    });

    [Test]
    public static void Janitor_deletes_oldest_until_under_limit()
    {
        const long GB = 1L << 30;
        var files = new[]
        {
            ("a.mp4", GB, new DateTime(2026, 1, 1)),
            ("c.mp4", GB, new DateTime(2026, 1, 3)),
            ("b.mp4", GB, new DateTime(2026, 1, 2)),
        };
        var victims = StorageJanitor.SelectForDeletion(files, 2 * GB);
        Assert.Equal(1, victims.Count, "count");
        Assert.Equal("a.mp4", victims[0], "oldest");
    }

    [Test]
    public static void Janitor_with_zero_limit_deletes_nothing()
    {
        var files = new[] { ("a.mp4", 10L << 30, new DateTime(2026, 1, 1)) };
        Assert.Equal(0, StorageJanitor.SelectForDeletion(files, 0).Count, "count");
    }

    [Test]
    public static void Janitor_never_deletes_the_newest_clip()
    {
        const long GB = 1L << 30;
        var files = new[] { ("old.mp4", GB, new DateTime(2026, 1, 1)), ("new.mp4", 5 * GB, new DateTime(2026, 1, 2)) };
        var victims = StorageJanitor.SelectForDeletion(files, GB);
        Assert.Equal(1, victims.Count, "count");
        Assert.Equal("old.mp4", victims[0], "only the old one");
    }
}
