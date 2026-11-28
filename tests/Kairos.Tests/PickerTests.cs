using System.Windows.Input;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

/// <summary>
/// The Windows-style picker's rules (MediaPicker.Rules.cs): what a folder lists and a search finds, where the address bar, Up,
/// Back and a typed place go, what Ctrl keeps, the side list in Windows 11's order, and where it opens next time.
/// </summary>
public static class PickerTests
{
    static string Names(IEnumerable<string> paths) => string.Join(",", paths.Select(Path.GetFileNameWithoutExtension));

    static string Names(IEnumerable<PickerEntry> entries) => string.Join(",", entries.Select(e => e.Name));

    static void Touch(string path, double hoursAgo)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "");
        File.SetLastWriteTime(path, DateTime.Now.AddHours(-hoursAgo));
    }

    [Test]
    public static void A_folder_lists_its_folders_first_then_what_the_picker_can_add()
    {
        string dir = Folder();
        try
        {
            foreach (string sub in new[] { "sub", "Clip 10", "Clip 2" })
                Directory.CreateDirectory(Path.Combine(dir, sub));
            Directory.CreateDirectory(Path.Combine(dir, "hidden")).Attributes |= FileAttributes.Hidden;
            foreach (var (name, hoursAgo) in new[] { ("old.mp4", 5.0), ("new.mp4", 1), ("b.mp3", 2), ("c.txt", 3), ("x.camera.mp4", 0) })
                Touch(Path.Combine(dir, name), hoursAgo);
            var video = PickerRules.Folder(dir, PickKind.Video);
            Assert.Equal("Clip 2,Clip 10,sub,new.mp4,old.mp4", Names(PickerRules.Sorted(video, PickerSort.Name, false)),
                "folders first in Explorer's order (2 before 10, no hidden one), then the videos: no sound file, no camera file");
            Assert.Equal("old.mp4,new.mp4", Names(PickerRules.Sorted(video, PickerSort.Date, false).Where(e => e.IsFile)), "oldest first");
            Assert.Equal("new.mp4,old.mp4", Names(PickerRules.Sorted(video, PickerSort.Date, true).Where(e => e.IsFile)), "newest first");
            Assert.Equal("sub,Clip 10,Clip 2", Names(PickerRules.Sorted(video, PickerSort.Name, true).Where(e => e.IsFolder)), "Z to A, folders still first");
            Assert.Equal(3, PickerRules.Folder(dir, PickKind.Sound).Count(e => e.IsFile), "a sound can come from a video or a sound file");
            Assert.Equal(0, PickerRules.Folder(Path.Combine(dir, "gone"), PickKind.Video).Count, "a folder that is gone is empty");
            LanguageTests.WithLanguage("en", () =>
            {
                var clip = PickerRules.Folder(dir, PickKind.Video).Single(e => e.Name == "new.mp4");
                Assert.Equal("MP4 File", clip.TypeText, "its type, as Explorer writes it");
                Assert.True(clip.Modified != null && clip.Size == 0 && clip.ModifiedText.Length > 0, "its date and size for Details");
                Assert.Equal("File folder", PickerRules.Folder(dir, PickKind.Video).First(e => e.IsFolder).TypeText, "a folder's type");
            });
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void Search_looks_through_the_folders_in_it()
    {
        string dir = Folder();
        try
        {
            Touch(Path.Combine(dir, "a", "b", "Valorant clip.mp4"), 1);
            Touch(Path.Combine(dir, "a", "valorant notes.txt"), 1);
            Touch(Path.Combine(dir, "other.mp4"), 1);
            Directory.CreateDirectory(Path.Combine(dir, "Valorant"));
            string deep = Path.Combine([dir, .. Enumerable.Range(1, 12).Select(i => "d" + i)]);
            Touch(Path.Combine(deep, "Valorant deep.mp4"), 1);
            var found = PickerRules.Search(dir, PickKind.Video, "VALORANT");
            Assert.Equal("Valorant,Valorant clip.mp4", Names(PickerRules.Sorted(found, PickerSort.Name, false)),
                "the folder and the clip by a word in any case; no text file; not 12 folders down");
            Assert.Equal(1, PickerRules.Search(dir, PickKind.Video, "valorant", most: 1).Count, "at most as many as asked");
            Assert.Equal(0, PickerRules.Search(dir, PickKind.Video, "valorant", new CancellationToken(true)).Count, "a search given up finds nothing");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void The_address_bar_starts_at_a_known_folder_or_at_This_PC()
    {
        LanguageTests.WithLanguage("en", () =>
        {
            string videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
            var crumbs = PickerRules.Crumbs(Path.Combine(videos, "Kairos", "Valorant"));
            Assert.Equal("Videos,Kairos,Valorant", string.Join(",", crumbs.Select(c => c.Label)), "a clip's folder starts at Videos");
            Assert.True(PickerSpot.Same(crumbs[1].Spot, Path.Combine(videos, "Kairos")) && PickerSpot.Same(crumbs[0].Spot, videos), "each step goes to its folder");
            string temp = Path.Combine(Path.GetTempPath(), "kairos-crumbs");
            string drive = Path.GetPathRoot(temp)!.TrimEnd('\\');
            var deep = PickerRules.Crumbs(temp);
            Assert.True(deep[0].Spot == PickerSpot.ThisPc && deep[0].Label == "This PC", "a drive's folders start at This PC");
            Assert.True(deep[1].Label.EndsWith($"({drive})", StringComparison.Ordinal) && PickerSpot.Same(deep[1].Spot, drive + "\\"), $"then the drive: {deep[1].Label}");
            Assert.Equal("kairos-crumbs", deep[^1].Label, "and the folder last");
            Assert.True(PickerRules.Crumbs(PickerSpot.Home) is [{ Label: "Home", Lists: false }], "Home alone, with no arrow");
            Assert.True(PickerRules.Crumbs(PickerSpot.ThisPc) is [{ Label: "This PC", Lists: true }], "This PC's arrow lists its drives");
            Assert.Equal(@"\\server\share,clips", string.Join(",", PickerRules.Crumbs(@"\\server\share\clips").Select(c => c.Label)), "a network share");
            Assert.Equal("film-strip", PickerRules.SpotGlyph(videos), "the bar shows the known folder's icon");
            Assert.True(PickerRules.SpotGlyph(drive + "\\") == "hard-drive" && PickerRules.SpotGlyph(temp) == "folder", "a drive's, a folder's");
        });
    }

    [Test]
    public static void Up_goes_to_the_folder_holding_it_and_from_a_drive_to_This_PC()
    {
        Assert.Equal(@"C:\Users", PickerRules.Parent(@"C:\Users\Sam"), "the folder holding it");
        Assert.Equal(@"C:\Users", PickerRules.Parent(@"C:\Users\Sam\"), "a trailing backslash");
        Assert.Equal(PickerSpot.ThisPc, PickerRules.Parent(@"C:\"), "a drive: This PC");
        Assert.Equal(@"\\server\share", PickerRules.Parent(@"\\server\share\clips"), "in a share");
        Assert.True(PickerRules.Parent(PickerSpot.ThisPc) == null && PickerRules.Parent(PickerSpot.Home) == null && PickerRules.Parent(@"\\server\share") == null,
            "nothing over This PC, Home or a share");
    }

    [Test]
    public static void A_drive_is_named_and_sized_as_Explorer_does()
    {
        LanguageTests.WithLanguage("en", () =>
        {
            Assert.Equal("Local Disk (C:)", PickerRules.DriveLabel(@"C:\", ""), "no label: Local Disk");
            Assert.Equal("Games (D:)", PickerRules.DriveLabel(@"D:\", " Games "), "its label");
            Assert.Equal("931 GB", PickerRules.DriveSize(931L << 30), "three figures");
            Assert.Equal(45.2.ToString("0.#") + " GB", PickerRules.DriveSize((long)(45.2 * (1L << 30))), "a decimal under 100");
            Assert.Equal(1.81.ToString("0.##") + " TB", PickerRules.DriveSize((long)(1.81 * (1L << 40))), "terabytes");
        });
        LanguageTests.WithLanguage("ar", () => Assert.True(PickerRules.DriveLabel(@"C:\", null) == "قرص محلي \u200E(C:)\u200E",
            "in Arabic the letter reads (C:), not :C)"));
    }

    [Test]
    public static void A_typed_place_is_found_as_Explorer_finds_it()
    {
        string dir = Folder();
        try
        {
            Touch(Path.Combine(dir, "Clips", "a.mp4"), 1);
            string clip = Path.Combine(dir, "Clips", "a.mp4");
            Assert.True(PickerSpot.Same(PickerRules.Resolve("Clips", dir)!, Path.Combine(dir, "Clips")), "a folder in the one shown");
            Assert.True(PickerSpot.Same(PickerRules.Resolve(@"Clips\a.mp4", dir)!, clip), "a file in it");
            Assert.True(PickerSpot.Same(PickerRules.Resolve($" \"{clip}\" ", PickerSpot.Home)!, clip), "a full path, quoted, from a view");
            Assert.True(PickerRules.Resolve("nothing here", dir) == null && PickerRules.Resolve("  ", dir) == null, "no such place");
            Assert.Equal(PickerSpot.ThisPc, PickerRules.Resolve("This PC", dir), "Windows' own names");
            Assert.True(PickerSpot.Same(PickerRules.Resolve("%TEMP%", dir)!, Path.GetFullPath(Environment.ExpandEnvironmentVariables("%TEMP%"))), "%VARIABLES%");
            string drive = Path.GetPathRoot(dir)!;
            Assert.True(PickerSpot.Same(PickerRules.Resolve(drive.TrimEnd('\\'), dir)!, drive), "a drive's letter is its root");
            LanguageTests.WithLanguage("en", () => Assert.True(
                PickerSpot.Same(PickerRules.Resolve("Videos", dir)!, Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)), "a known folder by its name"));
            LanguageTests.WithLanguage("ar", () => Assert.True(
                PickerSpot.Same(PickerRules.Resolve("سطح المكتب", dir)!, Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)), "or by Kairos's word"));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void Back_and_Forward_go_as_in_Explorer()
    {
        var history = new PickerHistory();
        Assert.True(history.Go("A") && history.Go("B") && history.Go("C"), "three places");
        Assert.True(!history.Go(@"c\"), "the same place again is no new step");
        Assert.Equal("B", history.Back(), "back");
        Assert.Equal("A", history.Back(), "back again");
        Assert.True(history.Back() == null && !history.CanBack && history.CanForward, "nothing before the first");
        Assert.Equal("B", history.Forward(), "forward");
        Assert.True(history.Go("D") && !history.CanForward, "somewhere new drops what was ahead (C)");
        Assert.Equal("B", history.Back(), "back from D");
        Assert.Equal("D", history.Forward(), "forward to D");
    }

    [Test]
    public static void Ctrl_keeps_choices_from_other_folders_and_the_order_they_were_chosen_in()
    {
        string[] here = [@"D:\v\a.mp4", @"D:\v\b.mp4", @"D:\v\c.mp4"], there = [@"D:\w\x.mp4", @"D:\w\y.mp4"];
        var chosen = PickerRules.Repick([], [here[2]], here, keepOthers: true);
        chosen = PickerRules.Repick(chosen, [here[2], here[0]], here, true);
        Assert.Equal("c,a", Names(chosen), "the order pressed, not the list's");
        chosen = PickerRules.Repick(chosen, [there[0]], there, true);
        Assert.Equal("c,a,x", Names(chosen), "Ctrl in another folder keeps the first folder's");
        chosen = PickerRules.Repick(chosen, [there[1], there[0]], there, true);
        Assert.Equal("c,a,x,y", Names(chosen), "a range joins after them");
        chosen = PickerRules.Repick(chosen, [there[1]], there, true);
        Assert.Equal("c,a,y", Names(chosen), "pressed again, it leaves");
        chosen = PickerRules.Repick(chosen, [], there, true);
        Assert.Equal("c,a", Names(chosen), "a folder pressed: this folder's leave, the others stay");
        chosen = PickerRules.Repick(chosen, [here[1]], here, false);
        Assert.Equal("b", Names(chosen), "a plain press makes it the only choice");
        chosen = PickerRules.Repick(chosen, here, here, true);
        Assert.Equal("b,a,c", Names(chosen), "Ctrl+A: the others after it, in the list's order");
        Assert.Equal("\"b.mp4\" \"a.mp4\" \"c.mp4\"", PickerRules.FileNames(chosen), "the File name box quotes each name");
        Assert.Equal("b.mp4", PickerRules.FileNames([chosen[0]]), "one name alone");
        Assert.Equal("b.mp4,a.mp4", string.Join(",", PickerRules.Names(" \"b.mp4\"  \"a.mp4\" ")), "quoted names read back");
        Assert.Equal(@"D:\x y", PickerRules.Names(@"  D:\x y ").Single(), "unquoted, all of it");
    }

    [Test]
    public static void The_side_list_follows_Windows_11_and_every_icon_is_drawn()
    {
        LanguageTests.WithLanguage("en", () =>
        {
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            var pane = PickerRules.Pane([new("Desktop", desktop, true), new("Frequent", Path.GetTempPath(), false)]);
            Assert.True(pane[0] is { Label: "Home", Spot: PickerSpot.Home }, "Home first");
            int line = pane.FindIndex(i => i.IsGap);
            Assert.True(pane.Take(line).Skip(1).All(i => i.Glyph == "cloud"), "then OneDrive when there is one, then a line");
            var pinned = pane.Skip(line + 1).TakeWhile(i => !i.IsGap).ToList();
            Assert.True(pinned is [{ Label: "Desktop", Glyph: "monitor", Pinned: true }], "Windows' pinned folders, not its frequent ones, by Kairos's word and icon");
            Assert.True(pane[^1] is { Spot: PickerSpot.ThisPc, IsExpanded: true, Children.Count: > 0 }, "This PC last, open on its drives");
            Assert.True(PickerRules.Pane([]).Count(i => i.Pinned) >= 1, "no Quick access from Windows: its known folders");
            var glyphs = pane.SelectMany(i => i.Children.Prepend(i)).Where(i => !i.IsGap && !i.IsWaiting).Select(i => i.Glyph)
                .Concat(PickerRules.KnownFolders().Select(k => k.Glyph))
                .Concat(["house", "desktop", "hard-drive", "cloud", "push-pin", "squares-four", "rows", "caret-right", "caret-down",
                    "arrow-left", "arrow-right", "arrow-up", "arrow-clockwise", "magnifying-glass", "x", "folder", "film-strip", "music-notes", "image"]);
            foreach (string glyph in glyphs.Distinct())
            {
                Assert.True(Kairos.Ui.Phosphor.Names.Contains(glyph), $"\"{glyph}\" is one of the app's icons");
                var bounds = Kairos.Ui.Phosphor.Regular(glyph).Bounds;
                Assert.True(!bounds.IsEmpty && bounds.Left >= 0 && bounds.Top >= 0 && bounds.Right <= 256 && bounds.Bottom <= 256, $"\"{glyph}\" fits Phosphor's square: {bounds}");
            }
            foreach (var kind in Enum.GetValues<PickKind>())
                foreach (var (name, folder) in new[] { ("sub", true), ("a.mp4", false), ("b.mp3", false), ("c.png", false) })
                    Assert.True(Kairos.Ui.Phosphor.Names.Contains(PickerRules.Glyph(name, folder, kind)), $"{kind}, {name}");
        });
    }

    [Test]
    public static void Keys_do_what_Explorer_s_do_and_leave_Windows_its_own()
    {
        static PickerKey Act(Key key, ModifierKeys mods = ModifierKeys.None,
            bool typing = false, bool address = false, bool inTypes = false, bool typesOpen = false) => PickerRules.KeyAction(key, mods, typing, address, inTypes, typesOpen);
        const ModifierKeys alt = ModifierKeys.Alt, ctrl = ModifierKeys.Control;
        Assert.Equal(PickerKey.Address, Act(Key.F4), "F4: the address, as in Explorer");
        Assert.Equal(PickerKey.None, Act(Key.F4, alt), "Alt+F4 stays Windows': it closes Kairos");
        Assert.True(Act(Key.L, ctrl) == PickerKey.Address && Act(Key.D, alt) == PickerKey.Address, "Ctrl+L, Alt+D");
        Assert.Equal(PickerKey.None, Act(Key.F4, inTypes: true), "in the types box F4 opens its list");
        Assert.Equal(PickerKey.None, Act(Key.Down, alt, inTypes: true), "and so does Alt+Down");
        Assert.Equal(PickerKey.None, Act(Key.Escape, inTypes: true, typesOpen: true), "Esc closes the types list, not the picker");
        Assert.Equal(PickerKey.Close, Act(Key.Escape, inTypes: true), "its list shut, Esc closes the picker");
        Assert.Equal(PickerKey.LeaveAddress, Act(Key.Escape, typing: true, address: true), "Esc leaves the typed address first");
        Assert.True(Act(Key.Left, alt) == PickerKey.Back && Act(Key.BrowserBack) == PickerKey.Back
            && Act(Key.Back) == PickerKey.Back, "Alt+Left, the mouse's back button, Backspace");
        Assert.Equal(PickerKey.None, Act(Key.Back, typing: true), "Backspace in a text box deletes");
        Assert.True(Act(Key.Right, alt) == PickerKey.Forward && Act(Key.Up, alt) == PickerKey.Up
            && Act(Key.F5) == PickerKey.Refresh, "Alt+Right, Alt+Up, F5");
        Assert.True(Act(Key.F, ctrl) == PickerKey.Search && Act(Key.F3) == PickerKey.Search, "Ctrl+F, F3");
        Assert.Equal(PickerKey.ChooseAll, Act(Key.A, ctrl), "Ctrl+A: every file");
        Assert.Equal(PickerKey.None, Act(Key.A, ctrl, typing: true), "in a text box Ctrl+A chooses its text");
        Assert.Equal(PickerKey.None, Act(Key.Up), "an arrow moves in the list");
    }

    [Test]
    public static void A_file_only_in_the_cloud_and_a_place_on_the_network_are_told_apart()
    {
        Assert.True(PickerRules.InCloud(FileAttributes.Offline) && PickerRules.InCloud((FileAttributes)0x400000) && PickerRules.InCloud((FileAttributes)0x40000),
            "Offline, and OneDrive's two recall marks");
        Assert.True(!PickerRules.InCloud(FileAttributes.Archive | FileAttributes.ReadOnly), "a file on this PC");
        Assert.True(PickerRules.OnNetwork(@"\\server\share\clips"), "a share");
        Assert.True(!PickerRules.OnNetwork(Path.GetTempPath()) && !PickerRules.OnNetwork(PickerSpot.Home) && !PickerRules.OnNetwork(""), "this PC's own, and Windows' views");
    }

    [Test]
    public static void Windows_Quick_access_is_read_or_left_out_but_never_thrown()
    {
        var lists = QuickAccess.ReadAsync(name => PickerRules.Offers(name, PickKind.Video), TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
        Assert.True(lists.Folders.All(f => Path.IsPathFullyQualified(f.Path)), "folders with a path");
        Assert.True(lists.Recent.Count <= 20 && lists.Recent.All(f => File.Exists(f) && PickerRules.Offers(f, PickKind.Video)), "the newest it could add");
    }

    [Test]
    public static void The_picker_opens_where_files_were_last_added_from()
    {
        string dir = Folder();
        try
        {
            string file = Path.Combine(dir, "editor.json");
            Assert.True(EditorLookMemory.PickerFolder(PickKind.Video, file) == null && !EditorLookMemory.PickerDetails(file), "the first time: nowhere, Large icons");
            EditorLookMemory.SavePickerFolder(PickKind.Video, @"D:\Clips", file);
            EditorLookMemory.SavePickerFolder(PickKind.Image, @"D:\Shots", file);
            EditorLookMemory.Save(EditorLook.Advanced, file);
            EditorLookMemory.SavePickerDetails(true, file);
            Assert.Equal(@"D:\Clips", EditorLookMemory.PickerFolder(PickKind.Video, file), "videos");
            Assert.Equal(@"D:\Shots", EditorLookMemory.PickerFolder(PickKind.Image, file), "pictures apart");
            Assert.True(EditorLookMemory.PickerFolder(PickKind.Sound, file) == null, "sounds not yet");
            Assert.True(EditorLookMemory.PickerDetails(file) && EditorLookMemory.Load(file) == EditorLook.Advanced, "the view and the look kept beside each other");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
