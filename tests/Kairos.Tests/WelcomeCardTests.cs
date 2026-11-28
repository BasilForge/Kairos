using Kairos.App;
using Kairos.Settings;
using Kairos.Ui;

namespace Kairos.Tests;

/// <summary>A new install's welcome card on the Status page: how to save until the first clip, that clip once (Smart Save's card is gone, the owner 2026-11-11).</summary>
public static class WelcomeCardTests
{
    /// <summary>A window on a settings file of its own in a temp folder (missing until written), talking to no engine.</summary>
    static void WithWindow(Action<SettingsViewModel, string, string> test) => TestKit.OnSta(() =>
    {
        Text.Language = "en";
        string dir = Path.Combine(Path.GetTempPath(), "kairos-welcome-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "settings.json");
        var vm = new SettingsViewModel { SettingsPath = path, Send = (_, _) => null };
        try
        {
            vm.Load();
            test(vm, path, dir);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    });

    static StatusDto Online(string? lastClip = null) => new(new Kairos.Engine.EngineStatus(true, false, 60, 0, 0, 1000, 300, 300,
        "obs_nvenc_av1_tex", 2560, 1440, 729, 600, @"D:\Clips", false, null), lastClip, null, false, false, AppInfo.Version);

    static string Clip(string dir, DateTime writtenUtc)
    {
        string clip = Path.Combine(dir, "Elden Ring 2026-11-10 21-00-00.mp4");
        File.WriteAllBytes(clip, new byte[1024]);
        File.SetLastWriteTimeUtc(clip, writtenUtc);
        return clip;
    }

    [Test]
    public static void A_new_install_shows_no_welcome_card() => WithWindow((vm, path, _) =>
    {
        Assert.True(SettingsStore.Load(path).General.WelcomeSince is { } since && DateTime.UtcNow - since < TimeSpan.FromMinutes(1), "a new install starts it");
        Assert.Equal("", vm.WelcomeView, "no engine: nothing");
        vm.Seed(Online(), null);
        Assert.Equal("", vm.WelcomeView, "online, no clip yet: no card (it crowded the page)");
        vm.Seed(new StatusDto(null, null, "made up", false, false, AppInfo.Version), null);
        Assert.Equal("", vm.WelcomeView, "instant replay failed: the error card speaks, not the welcome");
    });

    [Test]
    public static void An_older_settings_file_never_shows_the_welcome() => WithWindow((vm, _, _) =>
    {
        Assert.Equal(null, SettingsStore.Deserialize("{}").General.WelcomeSince, "an upgrade has none");
        vm.SeedSettings(SettingsStore.Deserialize("{}"));
        vm.Seed(Online(), null);
        Assert.Equal("", vm.WelcomeView, "no card");
    });

    [Test]
    public static void The_first_clip_saved_after_it_turns_it_ready_once() => WithWindow((vm, path, dir) =>
    {
        vm.Seed(Online(Clip(dir, DateTime.UtcNow.AddMinutes(1))), null);
        Assert.Equal("ready", vm.WelcomeView, "the first clip");
        Assert.Equal(null, SettingsStore.Load(path).General.WelcomeSince, "ended in the file at once");
        var next = new SettingsViewModel { SettingsPath = path, Send = (_, _) => null };
        next.Load();
        next.Seed(Online(Clip(dir, DateTime.UtcNow.AddMinutes(2))), null);
        Assert.Equal("", next.WelcomeView, "the next window: gone");
    });

    [Test]
    public static void An_older_clip_does_not_count() => WithWindow((vm, _, dir) =>
    {
        vm.Seed(Online(Clip(dir, DateTime.UtcNow.AddDays(-3))), null);
        Assert.Equal("", vm.WelcomeView, "a clip from before the install (a reinstall) is not its first clip");
    });

    [Test]
    public static void Closing_the_welcome_ends_it_for_good() => WithWindow((vm, path, _) =>
    {
        vm.Seed(Online(), null);
        vm.EndWelcomeCommand.Execute(null);
        Assert.Equal("", vm.WelcomeView, "closed");
        Assert.Equal(null, SettingsStore.Load(path).General.WelcomeSince, "for good");
    });

    [Test]
    public static void The_status_page_has_no_voice_card()
    {
        // The owner, 2026-11-11: the Status page is not to be crowded; Smart Save has its own page.
        string page = File.ReadAllText(EditorLayoutTests.SourceFile(["Ui", "Pages", "StatusPage.xaml"]));
        Assert.True(!page.Contains("voice.hint", StringComparison.Ordinal) && !page.Contains("VoiceSetUp", StringComparison.Ordinal), "no voice card on the Status page");
        // The owner, 2026-11-13: a disk-writes total that only grows (145 GB in 20 h of replay on the disk) frightened people.
        Assert.True(!page.Contains("load.disk", StringComparison.Ordinal), "no disk-writes figure on the Status page");
        // The owner, 2026-11-13: the figures' hover notes crowded the page.
        int meters = page.IndexOf("x:Name=\"Meters\"", StringComparison.Ordinal);
        string figures = page[meters..page.IndexOf("</Border>", meters, StringComparison.Ordinal)];
        Assert.True(meters > 0 && !figures.Contains("ToolTip", StringComparison.Ordinal), "no hover notes on the figures");
    }
}
