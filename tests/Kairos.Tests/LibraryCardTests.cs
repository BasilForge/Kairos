using System.Globalization;
using Kairos.App;
using Kairos.Engine;
using Kairos.Ui;

namespace Kairos.Tests;

/// <summary>A card's length, read from the clip's own header (no FFmpeg, and nothing for old recordings in fragments).</summary>
public static class Mp4DurationTests
{
    static string Share(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Share", name);

    [Test]
    public static void A_clip_says_its_length_in_its_header()
    {
        var (isMp4, seconds, fragmented) = Mp4Duration.Read(Share("clip-h264.mp4"));
        Assert.True(isMp4 && !fragmented, "a saved clip is an ordinary MP4");
        Assert.Near(6.0, seconds, 0.05, "its movie header's length");
        Assert.Near(6.0, ClipsViewModel.LibraryDuration(Share("clip-h264.mp4")), 0.05, "the card shows it");

        string other = Path.Combine(Path.GetTempPath(), "kairos-tests", Guid.NewGuid().ToString("N"), "not a clip.mp4");
        Directory.CreateDirectory(Path.GetDirectoryName(other)!);
        File.WriteAllBytes(other, Enumerable.Range(0, 1024).Select(i => (byte)(i * 7)).ToArray());
        Assert.True(!Mp4Duration.Read(other).IsMp4, "1 KB that is no MP4: not one, and nothing thrown");
        Assert.Equal(0.0, ClipsViewModel.LibraryDuration(other), "no badge");
        Assert.Equal(0.0, ClipsViewModel.LibraryDuration(other + ".gone"), "a file that went: no badge, nothing thrown");
        Directory.Delete(Path.GetDirectoryName(other)!, recursive: true);
    }

    [Test]
    public static void An_old_recording_in_fragments_shows_no_length()
    {
        var (isMp4, seconds, fragmented) = Mp4Duration.Read(Share("recording-fragmented.mp4"));
        Assert.True(isMp4 && fragmented, "the recording muxer's file: fragments");
        Assert.Equal(0.0, seconds, "its header says nothing");
        Assert.Equal(0.0, ClipsViewModel.LibraryDuration(Share("recording-fragmented.mp4")), "no badge: FFmpeg is never run for a card");
    }
}

/// <summary>The card's short line: as short as its day heading allows, always on the Gregorian calendar.</summary>
public static class CardTextTests
{
    [Test]
    public static void Cards_say_the_time_under_today_and_the_day_under_this_week()
    {
        string language = Text.Language;
        try
        {
            Text.Language = "en";
            var now = new DateTime(2026, 11, 10, 18, 0, 0);
            var culture = ClipsViewModel.CardCulture();
            Assert.Equal("09:05", ClipsViewModel.WhenText(new DateTime(2026, 11, 10, 9, 5, 0), "clips.groupToday", now, culture), "today: the time");
            Assert.Equal("23:40", ClipsViewModel.WhenText(new DateTime(2026, 11, 9, 23, 40, 0), "clips.groupYesterday", now, culture), "yesterday: the time");
            Assert.Equal("Saturday 21:12", ClipsViewModel.WhenText(new DateTime(2026, 11, 7, 21, 12, 0), "clips.groupWeek", now, culture), "this week: the day and time");
            Assert.Equal("13 October", ClipsViewModel.WhenText(new DateTime(2026, 10, 13, 8, 0, 0), "clips.groupMonth", now, culture), "earlier: the day and month");
            Assert.Equal("2 March 2025", ClipsViewModel.WhenText(new DateTime(2025, 3, 2, 8, 0, 0), "clips.groupOlder", now, culture), "another year: with it");

            Text.Language = "ar";
            string arabic = ClipsViewModel.WhenText(new DateTime(2026, 10, 13, 8, 0, 0), "clips.groupMonth", now, ClipsViewModel.CardCulture());
            Assert.True(arabic.Contains("أكتوبر") && !arabic.Contains("1448"), $"Arabic: the Gregorian month, never a Hijri date ({arabic})");

            Text.Language = "zh-Hans";
            Assert.Equal("10月13日", ClipsViewModel.WhenText(new DateTime(2026, 10, 13, 8, 0, 0), "clips.groupMonth", now, ClipsViewModel.CardCulture()), "Chinese: its own order");
            Text.Language = "de";
            Assert.Equal("2. März 2025", ClipsViewModel.WhenText(new DateTime(2025, 3, 2, 8, 0, 0), "clips.groupOlder", now, ClipsViewModel.CardCulture()), "German: the day's dot");
        }
        finally
        {
            Text.Language = language;
        }
    }

    [Test]
    public static void The_details_line_never_uses_another_calendar()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("ar-SA");
            var clip = new ClipItem { Path = @"C:\Clips\a.mp4", Name = "a", App = "Game", Time = new DateTime(2026, 10, 13, 8, 0, 0), Size = 1 };
            Assert.True(clip.Meta.StartsWith("2026-10-13 08:00", StringComparison.Ordinal), $"the full time in the tooltip and viewers ({clip.Meta})");
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }
}

/// <summary>Renaming a clip from its card: a new title before the same time, its camera file and its star going with it.</summary>
public static class ClipRenameTests
{
    static string TempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "kairos-tests", Guid.NewGuid().ToString("N"), "Valorant");
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Test]
    public static void Renaming_keeps_the_time_and_moves_the_camera_file()
    {
        string dir = TempDir();
        try
        {
            string clip = Path.Combine(dir, "Valorant 2026-10-20 10-00-00.mp4");
            File.WriteAllBytes(clip, [1]);
            File.WriteAllBytes(ClipLibrary.CameraOf(clip), [2]);

            string ace = ClipRenamer.Rename(clip, "Ace");
            Assert.Equal(Path.Combine(dir, "Ace 2026-10-20 10-00-00.mp4"), ace, "the new title before the same time");
            Assert.True(!File.Exists(clip) && File.Exists(ace), "the clip moved");
            Assert.True(File.Exists(ClipLibrary.CameraOf(ace)) && !File.Exists(ClipLibrary.CameraOf(clip)), "its camera file went with it");

            string other = Path.Combine(dir, "Valorant 2026-10-20 10-00-00.mp4");
            File.WriteAllBytes(other, [3]);
            Assert.Equal(Path.Combine(dir, "Ace 2026-10-20 10-00-00 (2).mp4"), ClipRenamer.Rename(other, "Ace"), "a taken name: never over the other file");

            Assert.Equal(Path.Combine(dir, "Clutch 1v3 2026-10-20 10-00-00.mp4"), ClipRenamer.Rename(ace, "Clutch: 1v3?"), "characters Windows refuses go");
            string clutch = Path.Combine(dir, "Clutch 1v3 2026-10-20 10-00-00.mp4");
            Assert.Equal(clutch, ClipRenamer.Rename(clutch, "  "), "an empty title changes nothing");
            Assert.Equal(clutch, ClipRenamer.Rename(clutch, "Clutch 1v3"), "the same title changes nothing");
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(dir)!, recursive: true);
        }
    }

    [Test]
    public static void A_card_title_is_the_game_unless_the_clip_was_named()
    {
        Assert.Equal("Valorant", ClipLibrary.TitleOf("Valorant 2026-10-20 10-00-00"), "Kairos's own name: the game");
        Assert.Equal("Ace", ClipLibrary.TitleOf("Ace 2026-10-20 10-00-00 (2)"), "renamed in Kairos: its new name");
        Assert.Equal("2026-10-20 10-00-00", ClipLibrary.StampOf("Ace 2026-10-20 10-00-00 (2)"), "the time it keeps");
        Assert.Equal<string?>(null, ClipLibrary.TitleOf("Valorant 2026.10.20 - 10.00.00.01"), "another recorder's name: the folder shows");
        Assert.Equal<string?>(null, ClipLibrary.TitleOf("Game 2026-10-20 10-00-00 (edited)"), "an edited copy: the folder shows");
        var card = new ClipItem { Path = @"C:\Clips\Apex\clip.mp4", Name = "clip", App = "Apex", Time = DateTime.Now, Size = 1 };
        Assert.Equal("Apex", card.Title, "a name of its own: the folder");
    }

    [Test]
    public static void A_rename_told_through_the_pipe_is_checked()
    {
        string dir = TempDir();
        try
        {
            string old = Path.Combine(dir, "Valorant 2026-10-20 10-00-00.mp4");
            string renamed = Path.Combine(dir, "Ace 2026-10-20 10-00-00.mp4");
            var index = new ClipIndex(Path.Combine(dir, "..", "clips.txt"));
            index.Add(old);
            string clips = Path.GetDirectoryName(dir)!;
            Assert.True(!index.RenameListed(old, @"C:\Elsewhere\Ace.mp4", clips), "a new place outside the clips folder: refused");
            Assert.True(!index.RenameListed("Valorant.mp4", renamed, clips), "a path that is not full: refused");
            Assert.True(!index.RenameListed(Path.Combine(dir, "unlisted.mp4"), renamed, clips), "a clip Kairos did not save: refused");
            Assert.True(index.RenameListed(old, renamed, clips), "its own clip, renamed inside the folder");
            var listed = index.Load();
            Assert.True(listed.Contains(renamed) && !listed.Contains(old), "the size limit's list follows the new name");
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(dir)!, recursive: true);
        }
    }

    [Test]
    public static void A_renamed_card_keeps_what_it_showed() => TestKit.OnSta(() =>
    {
        string dir = TempDir();
        string root = Path.GetDirectoryName(dir)!;
        try
        {
            string clip = Path.Combine(dir, "Valorant 2026-10-20 10-00-00.mp4");
            File.WriteAllBytes(clip, [1]);
            var kept = new ClipIndex(Path.Combine(root, "kept.txt"));
            kept.Set(clip, true);
            var vm = new ClipsViewModel(() => root, () => "Alt+F10", kept: kept);
            vm.Refresh();
            var card = vm.Items.Single();
            card.IsSelected = true;
            Assert.True(card.IsKept && card.Title == "Valorant", "before: the game's name, kept");

            card.IsRenaming = true;
            var rename = vm.Rename(card, "Ace");
            Assert.True(!card.IsRenaming, "the box closes at once");
            Assert.True(LibraryRowsTests.PumpUntil(() => rename.IsCompleted, 5) && rename.Result != null, "renamed");
            var now = vm.Items.Single();
            Assert.Equal(Path.Combine(dir, "Ace 2026-10-20 10-00-00.mp4"), now.Path, "the card shows the new file");
            Assert.True(ReferenceEquals(rename.Result, now) && now.Title == "Ace" && now.IsKept && now.IsSelected, "its new card keeps its star and choice");
            Assert.True(LibraryRowsTests.PumpUntil(() => kept.Load().Contains(now.Path), 5) && !kept.Load().Contains(clip), "the star's list follows the new name");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    });

    /// <summary>
    /// A card's clip playing under the resting mouse holds its file open: renaming it from its menu (the box opens over
    /// that same card) or with F2 lets the clip go first, and the clip does not start again while the box is open
    /// (audit, 2026-11-27).
    /// </summary>
    [Test]
    public static void A_card_playing_under_the_mouse_can_be_renamed() => TestKit.OnSta(() =>
    {
        TestFfmpeg.Load();
        if (System.Windows.Application.Current == null)
        {
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add((System.Windows.ResourceDictionary)System.Windows.Application.LoadComponent(
                new Uri("/Kairos;component/Ui/Theme.xaml", UriKind.Relative)));
        }
        string dir = TempDir();
        string root = Path.GetDirectoryName(dir)!;
        try
        {
            string clip = Path.Combine(dir, "Valorant 2026-10-20 10-00-00.mp4");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Share", "clip-h264.mp4"), clip);
            var vm = new ClipsViewModel(() => root, () => "Alt+F10");
            vm.Refresh();
            var card = vm.Items.Single();
            var page = new Kairos.Ui.Pages.ClipsPage { DataContext = vm };
            var picture = new System.Windows.Controls.Grid { DataContext = card };
            picture.Children.Add(new System.Windows.Controls.Border { Name = "HoverPicture" });
            page.PlayCard(picture);
            Assert.True(LibraryRowsTests.PumpUntil(() => page.CardPlaying, 10), "the resting mouse plays its clip");

            card.IsRenaming = true;
            page.Commit(card, "Ace");
            Assert.True(LibraryRowsTests.PumpUntil(() => vm.Items.Any(c => c.Title == "Ace"), 10),
                $"renamed while it played (error: '{card.RenameError}')");
            Assert.True(!page.CardPlaying, "its clip stopped");

            var renamed = vm.Items.Single();
            renamed.IsRenaming = true;
            picture.DataContext = renamed;
            page.PlayCard(picture);
            Assert.True(!page.CardPlaying && !LibraryRowsTests.PumpUntil(() => page.CardPlaying, 1), "nothing plays while its box is open");
        }
        finally
        {
            for (int i = 0; i < 20 && Directory.Exists(root); i++)
                try
                {
                    Directory.Delete(root, recursive: true);
                }
                catch (IOException)
                {
                    Thread.Sleep(100); // the player lets the file go a moment later
                }
        }
    });

    /// <summary>A library of thousands scrolled through keeps only the pictures last shown; the first ones ask again when shown.</summary>
    [Test]
    public static void Only_the_pictures_last_shown_are_kept()
    {
        var cards = Enumerable.Range(0, ClipItem.KeptPictures + 1)
            .Select(i => new ClipItem { Path = $@"C:\no such folder\{i}.mp4", Name = $"{i}", App = "Clips", Time = DateTime.Now, Size = 1 }).ToList();
        foreach (var card in cards)
            _ = card.Thumbnail; // shown
        Assert.True(!cards[0].ThumbnailAsked, "the first shown let its picture go");
        Assert.True(cards.Skip(1).All(c => c.ThumbnailAsked), "the last ones keep theirs");
        _ = cards[0].Thumbnail; // scrolled back to it
        Assert.True(cards[0].ThumbnailAsked && !cards[1].ThumbnailAsked, "shown again it asks again, and the oldest one goes");
    }

    /// <summary>Renamed while its picture is on its way: that picture lands on the old card, so the new card asks again.</summary>
    [Test]
    public static void A_card_renamed_before_its_picture_came_asks_for_it_again()
    {
        var card = new ClipItem { Path = @"C:\Clips\a.mp4", Name = "a", App = "Clips", Time = DateTime.Now, Size = 1 };
        typeof(ClipItem).GetField("_asked", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(card, true);
        Assert.True(card.ThumbnailAsked, "asked, not here yet");
        Assert.True(!card.MovedTo(@"C:\Clips\b.mp4").ThumbnailAsked, "the new card asks again");
        var picture = System.Windows.Media.Imaging.BitmapSource.Create(2, 2, 96, 96, System.Windows.Media.PixelFormats.Gray8, null, new byte[4], 2);
        card.Thumbnail = picture;
        var moved = card.MovedTo(@"C:\Clips\c.mp4");
        Assert.True(moved.ThumbnailAsked && ReferenceEquals(picture, moved.Thumbnail), "a picture already here comes along");
    }

    [Test]
    public static void A_name_of_its_own_left_as_the_card_shows_it_stays() => TestKit.OnSta(() =>
    {
        string dir = TempDir();
        string root = Path.GetDirectoryName(dir)!;
        try
        {
            string clip = Path.Combine(dir, "Valorant 2026-10-16 18-00-00 (edited).mp4");
            File.WriteAllBytes(clip, [1]);
            var vm = new ClipsViewModel(() => root, () => "Alt+F10");
            vm.Refresh();
            var card = vm.Items.Single();
            Assert.Equal("Valorant", card.Title, "the box starts with the folder's name");

            card.IsRenaming = true;
            var rename = vm.Rename(card, " Valorant ");
            Assert.True(rename.IsCompleted && rename.Result == null && !card.IsRenaming, "the untouched box changes nothing");
            Assert.True(File.Exists(clip) && Directory.GetFiles(dir).Length == 1, "the file keeps its own name");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    });
}

/// <summary>A video's card plays its clip, muted, while the mouse rests on it: small and in the clip's own shape.</summary>
public static class CardHoverTests
{
    [Test]
    public static void A_card_plays_at_its_pictures_width_in_the_clips_shape()
    {
        var wide = System.Windows.Media.Imaging.BitmapSource.Create(64, 27, 96, 96, System.Windows.Media.PixelFormats.Gray8, null, new byte[64 * 27], 64);
        Assert.Equal((386, 216), Kairos.Ui.Pages.ClipsPage.HoverSize(386.4, null), "no picture yet: 16:9, even sizes");
        Assert.Equal((384, 162), Kairos.Ui.Pages.ClipsPage.HoverSize(384, wide), "a 21:9 clip keeps its shape (the card fills by cutting, as its picture does)");
        Assert.Equal((1280, 720), Kairos.Ui.Pages.ClipsPage.HoverSize(4000, null), "never decoded larger than 1280 wide");
        Assert.True(Kairos.Ui.Pages.ClipsPage.HoverDelay >= TimeSpan.FromMilliseconds(300), "a mouse passing over does not start it");
    }
}