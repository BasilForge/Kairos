using Kairos.App;
using Kairos.Engine.Trophies;
using Kairos.Settings;
using Kairos.Ui;

namespace Kairos.Tests;

/// <summary>The Gaming page as a hub: which of its pages shows, each row's status line, and Steam asked only on its page.</summary>
public static class GamingHubTests
{
    [Test]
    public static void The_gaming_page_opens_on_its_hub_and_each_feature_as_its_own_page()
    {
        var vm = new SettingsViewModel();
        Assert.Equal(GamingView.Hub, vm.GamingView, "a new window: the hub");
        vm.OpenGamingCommand.Execute("Filters");
        Assert.Equal(GamingView.Filters, vm.GamingView, "a row opens its page");
        vm.OpenGamingCommand.Execute(GamingView.Hub);
        Assert.Equal(GamingView.Hub, vm.GamingView, "back");
        vm.OpenGamingCommand.Execute(GamingView.Trophies);
        vm.GamingPageShown(false);
        Assert.Equal(GamingView.Hub, vm.GamingView, "another page shown: the hub next time");
        vm.OpenGamingCommand.Execute(GamingView.Colours);
        vm.GamingPageShown(true);
        Assert.Equal(GamingView.Hub, vm.GamingView, "the side bar's Gaming: always the hub");
    }

    [Test]
    public static void Each_row_says_where_its_feature_stands()
    {
        Text.Language = "en";
        var vm = new SettingsViewModel();
        var s = new AppSettings();
        s.Normalize();
        vm.SeedSettings(s);
        Assert.Equal("No games yet", vm.ColoursStatus, "no colour game");
        Assert.Equal("No games yet", vm.FiltersStatus, "no filter game");
        Assert.Equal("Off", vm.TrophiesStatus, "trophies off");

        s = new AppSettings();
        s.Colours.Games = [new() { Exe = "r5apex", Label = "Apex Legends", Level = 85 }];
        s.Filters.Games = [new() { Exe = @"D:\Games\Sekiro\sekiro.exe", Label = "Sekiro", Confirmed = true, On = true }];
        s.Trophies.On = true;
        s.Normalize();
        vm.SeedSettings(s);
        Assert.Equal("Apex Legends · 85%", vm.ColoursStatus, "one colour game: its name and level");
        Assert.Equal("Sekiro · On", vm.FiltersStatus, "one filter game: its name and whether on");
        Assert.Equal("On", vm.TrophiesStatus, "trophies on");

        s = new AppSettings();
        s.Colours.Games = [new() { Exe = "a", Label = "A" }, new() { Exe = "b", Label = "B" }, new() { Exe = "c", Label = "C" }];
        s.Filters.Games =
        [
            new() { Exe = @"D:\Games\A\a.exe", Label = "A", Confirmed = true, On = true }, new() { Exe = @"D:\Games\B\b.exe", Label = "B" },
            new() { Exe = @"D:\Games\C\c.exe", Label = "C", Confirmed = true },
        ];
        s.Trophies.On = true;
        s.Trophies.SaveClip = true;
        s.Normalize();
        vm.SeedSettings(s);
        Assert.Equal("3 games", vm.ColoursStatus, "more colour games: how many");
        Assert.Equal("3 games, 1 on", vm.FiltersStatus, "more filter games: how many and how many on");
        Assert.Equal("On · a clip of each", vm.TrophiesStatus, "trophies on with a clip each");

        s = new AppSettings();
        s.Filters.Games = [new() { Exe = @"D:\Games\Sekiro\sekiro.exe", Label = "Sekiro", Confirmed = true }];
        s.Normalize();
        vm.SeedSettings(s);
        Assert.Equal("Sekiro · Off", vm.FiltersStatus, "one filter game off");
    }

    /// <summary>In Arabic the colours row reads as the filters row does: the name first (on the right), then its level.</summary>
    [Test]
    public static void In_arabic_a_colour_games_name_comes_before_its_level()
    {
        var vm = new SettingsViewModel();
        var s = new AppSettings();
        s.Colours.Games = [new() { Exe = "r5apex", Label = "Apex Legends", Level = 85 }];
        s.Normalize();
        vm.SeedSettings(s);
        LanguageTests.WithLanguage("ar", () =>
            Assert.Equal(Text.Ltr("Apex Legends") + " · 85%", vm.ColoursStatus, "only the name kept left to right: the dot and level follow the line"));
    }

    [Test]
    public static void Steam_is_asked_only_while_the_achievements_page_shows()
    {
        var card = new AchievementsCard(_ => { }, _ => { }, games: () => [], running: _ => false, steamUp: () => false);
        SettingsViewModel.AchievementsForRender = () => card;
        try
        {
            var vm = new SettingsViewModel();
            vm.GamingPageShown(true);
            Assert.True(!card.GamesLoading, "the hub: Steam not asked");
            vm.OpenGamingCommand.Execute(GamingView.Filters);
            Assert.True(!card.GamesLoading, "another feature's page: not asked");
            vm.OpenGamingCommand.Execute(GamingView.Achievements);
            Assert.True(card.GamesLoading, "its page: the games read");

            card.SeedForRender(new AchievementGameItem(new AchievementGame(480, "Test Game", 5, null)), [], running: false);
            vm.OpenGamingCommand.Execute(GamingView.Hub);
            Assert.True(!card.HasGame, "back to the hub: the game let go");

            vm.OpenGamingCommand.Execute(GamingView.Achievements);
            card.SeedForRender(new AchievementGameItem(new AchievementGame(480, "Test Game", 5, null)), [], running: false);
            vm.GamingPageShown(false);
            Assert.True(!card.HasGame, "another page shown: the game let go");
        }
        finally
        {
            SettingsViewModel.AchievementsForRender = null;
        }
    }

    static string Temp(string name) => Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "kairos-tests", name + "-" + Guid.NewGuid().ToString("N"))).FullName;

    [Test]
    public static void The_hub_shows_the_platinum_of_the_trophy_theme_cut_to_the_trophy()
    {
        string folder = Temp("platinum");
        Assert.True(TrophyTheme.PlatinumPath(folder) == null, "no theme taken: none (the star shows)");
        using (var cup = new System.Drawing.Bitmap(20, 30))
        {
            using (var g = System.Drawing.Graphics.FromImage(cup))
                g.FillRectangle(System.Drawing.Brushes.Silver, 5, 4, 8, 20);
            cup.Save(Path.Combine(folder, "platinum.png"), System.Drawing.Imaging.ImageFormat.Png);
        }
        File.WriteAllText(Path.Combine(folder, "theme.json"),
            """{"Background":"b.gif","Cups":["a.png","b.png","c.png"],"PlatinumIcon":"platinum.png","Unlocked":"u","Congrats":"c","AllUnlocked":"a"}""");
        Assert.Equal(Path.Combine(folder, "platinum.png"), TrophyTheme.PlatinumPath(folder) ?? "", "the theme's platinum picture");
        var shown = SettingsViewModel.LastFrame(Path.Combine(folder, "platinum.png"));
        Assert.Equal((8, 20), (shown?.PixelWidth, shown?.PixelHeight), "cut to the trophy, its clear room gone");
        File.WriteAllText(Path.Combine(folder, "broken.png"), "not a picture");
        Assert.True(SettingsViewModel.LastFrame(Path.Combine(folder, "broken.png")) == null, "not a picture: none");
    }
}
