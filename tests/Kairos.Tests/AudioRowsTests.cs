using Kairos.App;
using Kairos.Settings;
using Kairos.Ui;

namespace Kairos.Tests;

/// <summary>The Audio page's rows: one per sound source, each with its own track while one is left.</summary>
public static class AudioRowsTests
{
    static SettingsViewModel Vm(AudioLayout layout)
    {
        Text.Language = "en";
        var s = new AppSettings();
        s.Audio.Layout = layout;
        s.Normalize();
        var vm = new SettingsViewModel();
        vm.SeedSettings(s);
        return vm;
    }

    [Test]
    public static void The_rows_follow_the_separate_layout()
    {
        var vm = Vm(AudioLayout.Separate);
        Assert.Equal("Microphone,Game,Discord,Other sounds", string.Join(",", vm.AudioRows.Select(r => r.Name)), "the built-in rows");
        Assert.Equal("Discord", string.Join(",", vm.AudioRows.Where(r => r.Removable).Select(r => r.Name)), "built in: only Discord can go");
        Assert.Equal(0, Vm(AudioLayout.Together).AudioRows.Count, "the together layout has no rows");
    }

    /// <summary>
    /// The owner: Discord is there from the start, under the game, and goes with its X like an added app (it takes one of
    /// the five sources); "+ Add source" offers it back, to the same place, as Discord's own row.
    /// </summary>
    [Test]
    public static void Discord_can_go_and_come_back_under_the_game()
    {
        var was = SettingsViewModel.OpenApps;
        SettingsViewModel.OpenApps = () => [new("Spotify", "Spotify")];
        try
        {
            var vm = Vm(AudioLayout.Separate);
            string Ids() => string.Join(",", vm.AudioRows.Select(r => r.Id));
            var discord = vm.AudioRows.Single(r => r.Id == "discord");
            Assert.True(discord.Removable, "its X");
            Assert.Equal("Spotify", string.Join(",", vm.AddAudioApps.Select(o => o.Label)), "not offered while it has its row");
            vm.RemoveAudioRow(discord);
            Assert.Equal("mic,game,other", Ids(), "gone");
            Assert.Equal("Discord,Spotify", string.Join(",", vm.AddAudioApps.Select(o => o.Label)), "offered again, first (running or not)");
            vm.AddAudioApp((NameValue)vm.AddAudioApps[0].Value);
            Assert.Equal("mic,game,discord,other", Ids(), "back under the game");
            Assert.Equal(AudioSourceKind.Discord, vm.AudioRows.Single(r => r.Id == "discord").Row.Kind, "Discord's own row (all its versions, its logo)");
        }
        finally
        {
            SettingsViewModel.OpenApps = was;
        }
    }

    /// <summary>The owner's order: the microphone, the game, Discord, the added apps and devices, Other sounds always last.</summary>
    [Test]
    public static void An_added_source_goes_above_other_sounds()
    {
        var vm = Vm(AudioLayout.Separate);
        vm.AddAudioApp(new NameValue("Spotify", "Spotify"));
        Assert.Equal("mic,game,discord,app:spotify,other", string.Join(",", vm.AudioRows.Select(r => r.Id)), "an app above Other sounds");
        vm.RemoveAudioRow(vm.AudioRows.Single(r => r.Id == "app:spotify"));
        vm.AddAudioDevice(new NameValue("Line In", "line"));
        Assert.True(vm.AudioRows[^2].Id.StartsWith("input:", StringComparison.Ordinal) && vm.AudioRows[^1].Id == "other", "a device too");
    }

    /// <summary>
    /// A file from before: the game first, Other sounds before the added apps, more than five sources (the last ones
    /// shared a track, which confused the owner), and the game row maybe pinned to an app (its list is gone).
    /// </summary>
    [Test]
    public static void An_older_file_takes_the_new_order_and_keeps_five_sources()
    {
        var s = new AppSettings();
        s.Audio.Layout = AudioLayout.Separate;
        s.Audio.Sources =
        [
            new() { Id = "game", Kind = AudioSourceKind.Game, Target = "Spotify" },
            new() { Id = "discord", Kind = AudioSourceKind.Discord },
            new() { Id = "mic", Kind = AudioSourceKind.Microphone },
            new() { Id = "other", Kind = AudioSourceKind.OtherSounds },
            new() { Id = "app:spotify", Kind = AudioSourceKind.App, Target = "Spotify" },
            new() { Id = "app:brave", Kind = AudioSourceKind.App, Target = "brave" },
        ];
        s.Normalize();
        Assert.Equal("mic,game,discord,app:spotify,other", string.Join(",", s.Audio.Sources.Select(r => r.Id)),
            "the microphone first, Other sounds last; Brave, added last past the five, is gone (its sound is Other sounds')");
        Assert.Equal("", s.Audio.Sources.Single(r => r.Id == "game").Target, "no pin: the game row follows the game");
    }

    /// <summary>A browser's row (Brave) was saved with no app: its id still names it, so it is heard in its own row again.</summary>
    [Test]
    public static void An_added_app_saved_without_its_name_gets_it_back()
    {
        var s = new AppSettings();
        s.Audio.Layout = AudioLayout.Separate;
        s.Audio.Sources = [.. AudioSettings.BuiltInSources(), new AudioSource { Id = "app:brave", Kind = AudioSourceKind.App, Target = "", Label = "Brave Browser" }];
        s.Normalize();
        Assert.Equal("brave", s.Audio.Sources.Single(r => r.Id == "app:brave").Target, "its app again");
        var processes = new List<Kairos.Engine.Audio.ProcInfo> { new(4, 0, "explorer"), new(40, 4, "brave"), new(41, 40, "brave") };
        var a = Kairos.Engine.Audio.AudioPartition.Assign(processes, new HashSet<uint> { 41 },
            new Kairos.Engine.Audio.PartitionInput(0, s.Audio.Sources, "Kairos"));
        Assert.Equal("40", string.Join(",", a["app:brave"]), "Brave's sound in Brave's row");
        Assert.True(!a.ContainsKey("other"), "none of it in Other sounds");
    }

    [Test]
    public static void An_added_app_has_its_row_and_can_go_again()
    {
        var vm = Vm(AudioLayout.Separate);
        vm.AddAudioApp(new NameValue("Spotify", "Spotify"));
        var spotify = vm.AudioRows[^2];
        Assert.True(spotify.Name == "Spotify" && spotify.Removable, "its row, above Other sounds");
        Assert.True(vm.IsDirty, "unsaved until Save");
        vm.RemoveAudioRow(spotify);
        Assert.Equal(4, vm.AudioRows.Count, "gone again");
    }

    /// <summary>
    /// The owner: a "Shared track" past the six confused (two rows on one track); a clip has six tracks, the first all
    /// of them, so five sources at most, each on its own. A sixth is refused, and "+ Add source" says to remove one.
    /// </summary>
    [Test]
    public static void Five_sources_at_most_and_add_source_says_so() => OnSta(() =>
    {
        var vm = Vm(AudioLayout.Separate);
        Assert.True(!vm.AudioSourcesFull, "four rows: room for one");
        vm.AddAudioApp(new NameValue("Spotify", "Spotify"));
        Assert.True(vm.AudioSourcesFull, "five: full");
        vm.AddAudioApp(new NameValue("Brave", "brave"));
        Assert.Equal(5, vm.AudioRows.Count, "a sixth is refused");
        var menu = Kairos.Ui.Pages.AudioPage.AddSourceMenu(vm, new System.Windows.Controls.Button());
        Assert.True(menu.Items.Count == 1 && menu.Items[0] is System.Windows.Controls.MenuItem { IsEnabled: false } line
            && (string)line.Header == Text.Get("audio.sourcesFull"), "the menu says why, and offers nothing");
        vm.RemoveAudioRow(vm.AudioRows.Single(r => r.Name == "Spotify"));
        Assert.True(!vm.AudioSourcesFull, "one gone: room again");
    });

    /// <summary>
    /// Every row had a drawn icon, an added app the same one as the next: a row shows its app's real mark where it has
    /// one (Discord's and Spotify's logos, an added app's own icon from its program), and the rest keep their icons.
    /// </summary>
    [Test]
    public static void The_rows_show_the_apps_real_marks()
    {
        var vm = Vm(AudioLayout.Separate);
        vm.AddAudioApp(new NameValue("Spotify", "Spotify"));
        var discord = vm.AudioRows.Single(r => r.Name == "Discord");
        Assert.True(discord.HasMark && discord.Mark == Kairos.Ui.Edit.TrackLogos.For("Discord")!.Mark, "Discord's logo");
        Assert.True(vm.AudioRows.Single(r => r.Name == "Spotify").Mark == Kairos.Ui.Edit.TrackLogos.For("Spotify")!.Mark, "Spotify's");
        vm.RemoveAudioRow(vm.AudioRows.Single(r => r.Name == "Spotify")); // five sources at most: room for the next
        vm.AddAudioApp(new NameValue("This Test", System.Diagnostics.Process.GetCurrentProcess().ProcessName));
        Assert.True(vm.AudioRows.Single(r => r.Name == "This Test").Mark is System.Windows.Media.Imaging.BitmapSource, "an added app that runs: its program's own icon");
        foreach (string plain in new[] { "Game", "Microphone", "Other sounds" })
            Assert.True(vm.AudioRows.Single(r => r.Name == plain) is { Mark: null, HasMark: false }, $"{plain}: its icon");
    }

    [Test]
    public static void A_row_says_when_it_hears_nothing()
    {
        var vm = Vm(AudioLayout.Separate);
        vm.Seed(new StatusDto(new Kairos.Engine.EngineStatus(true, false, 60, 0, 0, 0, 300, 300, "x", 1920, 1080, 0, 0, @"D:\Clips", false, null,
            QuietAudioRows: ["game", "discord"]), null, null, false, false, "1.1.0"), null);
        Assert.Equal(Text.Get("audio.waitingGame"), vm.AudioRows.Single(r => r.Name == "Game").State, "no game yet");
        Assert.Equal(Text.Get("audio.notRunning"), vm.AudioRows.Single(r => r.Name == "Discord").State, "Discord closed");
        Assert.Equal("", vm.AudioRows.Single(r => r.Name == "Other sounds").State, "something plays");
    }

    [Test]
    public static void Rows_not_saved_yet_say_nothing_about_their_app()
    {
        // Together saved, Separate chosen on the page, in a Discord call: "Discord not running".
        // The engine still records everything together, so it tracks no row: none may say its app is closed.
        var vm = Vm(AudioLayout.Separate);
        vm.Seed(new StatusDto(new Kairos.Engine.EngineStatus(true, false, 60, 0, 0, 0, 300, 300, "x", 1920, 1080, 0, 0, @"D:\Clips", false, null,
            QuietAudioRows: []), null, null, false, false, "1.1.0"), null);
        Assert.True(vm.AudioRows.All(r => r.State == ""), string.Join(", ", vm.AudioRows.Select(r => $"{r.Name}: {r.State}")));
    }

    /// <summary>
    /// A mixer's channels are playback devices (GoXLR's Music, RØDECaster's Chat): "Add source" offers them too, and each
    /// becomes a row of its own that can go again (users of both asked, 1.1.0).
    /// </summary>
    [Test]
    public static void Add_source_offers_playback_devices()
    {
        var vm = Vm(AudioLayout.Separate);
        vm.Seed(null, new CapsDto([], [], [new("Default", "default")],
            [new("Default", "default"), new("Music (TC-Helicon GoXLR)", "music"), new("Speakers (RODECaster Duo Chat)", "chat")], [], "32.2.2"));
        Assert.Equal("Music (TC-Helicon GoXLR),Speakers (RODECaster Duo Chat)", string.Join(",", vm.AddAudioOutputs.Select(o => o.Label)),
            "the playback devices, Default aside");
        vm.AddAudioOutputCommand.Execute(new NameValue("Music (TC-Helicon GoXLR)", "music"));
        var row = vm.AudioRows.Single(r => r.Row.Kind == AudioSourceKind.Output);
        Assert.True(row.Row is { Target: "music", Label: "Music (TC-Helicon GoXLR)" } && row.Removable, "its row, removable");
        Assert.Equal("Speakers (RODECaster Duo Chat)", string.Join(",", vm.AddAudioOutputs.Select(o => o.Label)), "not offered twice");
    }

    /// <summary>
    /// A user's RØDECaster Duo: Main Stereo (Windows's default, where every app plays) and Chat added as rows, so each
    /// app's sound went to those tracks and the Game, Discord and Other sounds rows stayed silent ("Call of Duty is not
    /// recorded"). "+ Add source" no longer offers the device every app plays on, a row of it says to remove it, and a
    /// row whose app is heard on a device row says which one.
    /// </summary>
    [Test]
    public static void The_device_every_app_plays_on_is_not_offered_and_rows_say_where_their_sound_went()
    {
        Text.Language = "en";
        var caps = new CapsDto([], [], [new("Default", "default")],
            [new("Default", "default"), new("Speakers (RODECaster Duo Main Stereo)", "main"), new("Speakers (RODECaster Duo Chat)", "chat"),
             new("Monitor 1 (NVIDIA High Definition Audio)", "monitor1")], [], "32.2.2") { DefaultSpeaker = "main" };
        var status = new StatusDto(new Kairos.Engine.EngineStatus(true, false, 60, 0, 0, 0, 300, 300, "x", 1920, 1080, 0, 0, @"D:\Clips", false, null,
            QuietAudioRows: ["game", "discord", "other"], AudioRowsHeardOn: new Dictionary<string, string> { ["game"] = "main", ["discord"] = "chat" }), null, null, false, false, "1.1.1");
        // One device row at a time: the four built-in rows and it are the five sources there can be.
        SettingsViewModel With(string device, string label)
        {
            var s = new AppSettings();
            s.Audio.Layout = AudioLayout.Separate;
            s.Audio.Sources = [.. AudioSettings.BuiltInSources(), new AudioSource { Id = "output:" + device, Kind = AudioSourceKind.Output, Target = device, Label = label }];
            s.Normalize();
            var vm = new SettingsViewModel();
            vm.SeedSettings(s);
            vm.Seed(status, caps);
            return vm;
        }
        var main = With("main", "Speakers (RODECaster Duo Main Stereo)");
        string State(SettingsViewModel vm, string id) => vm.AudioRows.Single(r => r.Id == id).State;
        Assert.True(main.AddAudioOutputs.All(o => o.Label != "Speakers (RODECaster Duo Main Stereo)"), "Main Stereo (every app plays there) not offered");
        Assert.Equal(Text.Format("audio.heardOnRow", "Speakers (RODECaster Duo Main Stereo)"), State(main, "game"), "the game: heard on Main Stereo's row");
        Assert.Equal(Text.Get("audio.nothingPlaying"), State(main, "other"), "Other sounds as before");
        Assert.Equal(Text.Get("audio.outputIsDefault"), State(main, "output:main"), "Main Stereo's own row: remove it");
        var chat = With("chat", "Speakers (RODECaster Duo Chat)");
        Assert.Equal("Monitor 1 (NVIDIA High Definition Audio)", string.Join(",", chat.AddAudioOutputs.Select(o => o.Label)),
            "Main Stereo and the row's own device left out");
        Assert.Equal(Text.Format("audio.heardOnRow", "Speakers (RODECaster Duo Chat)"), State(chat, "discord"), "Discord: on Chat's row");
        Assert.Equal("", State(chat, "output:chat"), "Chat: a channel of its own, fine");
    }

    /// <summary>
    /// Device names in "+ Add source" read left to right in Arabic: "Music (2- TC-HELICON GoXLR Mini)" came out as
    /// "(Music (2- TC-HELICON GoXLR Mini" (a user's screenshot), as the device lists elsewhere already do.
    /// </summary>
    [Test]
    public static void Add_source_device_names_keep_their_brackets_in_arabic()
    {
        Text.Language = "ar";
        try
        {
            var s = new AppSettings();
            s.Audio.Layout = AudioLayout.Separate;
            s.Normalize();
            var vm = new SettingsViewModel();
            vm.SeedSettings(s);
            vm.Seed(null, new CapsDto([], [], [new("Default", "default"), new("Microphone (DroidCam Audio)", "droid")],
                [new("Default", "default"), new("Music (2- TC-HELICON GoXLR Mini)", "music")], [], "32.2.2"));
            static bool Wrapped(string label) => label.StartsWith('‎') && label.EndsWith('‎');
            Assert.True(vm.AddAudioDevices.All(o => Wrapped(o.Label)), "input devices");
            Assert.True(vm.AddAudioOutputs.All(o => Wrapped(o.Label)), "playback devices");
        }
        finally
        {
            Text.Language = "en";
        }
    }

    [Test]
    public static void The_recorded_microphone_is_not_offered_again()
    {
        var vm = Vm(AudioLayout.Separate);
        vm.MicDevice = "mv7";
        vm.Seed(null, new CapsDto([], [], [new("Default", "default"), new("Shure MV7", "mv7"), new("Line In", "line")], [], [], "32.2.2"));
        Assert.Equal("Line In", string.Join(",", vm.AddAudioDevices.Select(o => o.Label)), "the mic row's own device is already recorded");
    }

    /// <summary>
    /// "Add source" offers the apps open when it is pressed, playing or not (Spotify opened after
    /// the page, or open but quiet, was missing: only apps with sound at the page's last look were offered).
    /// </summary>
    [Test]
    public static void Add_source_offers_the_apps_open_when_pressed()
    {
        var processes = new Kairos.Engine.Audio.ProcInfo[]
        {
            new(10, 1, "Spotify"), new(11, 1, "brave"), new(12, 11, "brave"), new(13, 1, "Kairos"), new(14, 1, "Discord"),
            new(15, 1, "explorer"), new(16, 1, "svchost"), new(17, 1, "TextInputHost"), new(18, 1, "vlc"),
        };
        var picked = Kairos.App.RunningApps.Pick(processes, withWindow: new HashSet<uint> { 10, 11, 13, 14, 15, 17, 18 }, withSound: new HashSet<uint> { 12, 18 },
            (pid, name) => name == "brave" ? "Brave" : name == "vlc" ? "VLC media player" : name);
        Assert.Equal("Brave,Spotify,VLC media player", string.Join(",", picked.Select(a => a.Name)),
            "open apps, quiet or playing, one line each, A to Z; never Kairos, Discord (its own row) or Windows's shell");
        Assert.Equal("brave,Spotify,vlc", string.Join(",", picked.Select(a => a.Value)), "each followed by its exe name");

        var vm = Vm(AudioLayout.Separate);
        var open = new List<Kairos.App.NameValue> { new("Spotify", "Spotify") };
        SettingsViewModel.OpenApps = () => open;
        try
        {
            Assert.Equal("Spotify", string.Join(",", vm.AddAudioApps.Select(o => o.Label)), "read when the menu opens, not at the page's last look");
            open.Add(new("Telegram", "Telegram"));
            Assert.Equal("Spotify,Telegram", string.Join(",", vm.AddAudioApps.Select(o => o.Label)), "an app opened since is there");
        }
        finally
        {
            SettingsViewModel.OpenApps = Kairos.App.RunningApps.Now;
        }
    }

    /// <summary>A sound mixer app is never offered: its sound is every other app's again.</summary>
    [Test]
    public static void Add_source_never_offers_a_sound_mixer()
    {
        var processes = new Kairos.Engine.Audio.ProcInfo[]
        {
            new(10, 1, "Spotify"), new(11, 1, "SteelSeriesSonar"), new(12, 1, "NVIDIA Broadcast"), new(13, 1, "voicemeeter8x64"),
        };
        var picked = Kairos.App.RunningApps.Pick(processes, withWindow: new HashSet<uint> { 10, 12, 13 }, withSound: new HashSet<uint> { 11, 12 },
            (pid, name) => name);
        Assert.Equal("Spotify", string.Join(",", picked.Select(a => a.Name)), "Sonar, Broadcast and Voicemeeter are left out");
    }

    /// <summary>A row added and not saved says so: the engine has no such source until Save (its meter stays still).</summary>
    [Test]
    public static void A_new_source_says_it_starts_when_saved()
    {
        var vm = Vm(AudioLayout.Separate);
        vm.AddAudioAppCommand.Execute(new Kairos.App.NameValue("Spotify", "Spotify"));
        var spotify = vm.AudioRows.Single(r => r.Name == "Spotify");
        Assert.Equal("Starts when you save", spotify.State, "not saved yet");
        Assert.True(vm.AudioRows.Where(r => r != spotify).All(r => r.State != "Starts when you save"), "the saved rows say nothing of the kind");
        var saved = new AppSettings();
        saved.Audio.Layout = AudioLayout.Separate;
        saved.Normalize();
        saved.Audio.Sources.Add(new AudioSource { Id = "app:spotify", Kind = AudioSourceKind.App, Target = "Spotify" });
        vm.SeedSettings(saved);
        Assert.True(vm.AudioRows.Single(r => r.Name == "Spotify").State != "Starts when you save", "saved: it runs");
    }

    /// <summary>A level is heard at once and saved with the other live changes: closing the window keeps it, the engine told last.</summary>
    [Test]
    public static void Closing_the_window_keeps_the_levels_it_heard()
    {
        string path = Path.Combine(Path.GetTempPath(), "kairos-levels-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var vm = Vm(AudioLayout.Separate);
            vm.SettingsPath = path;
            var sent = new List<string>();
            vm.Send = (message, _) =>
            {
                lock (sent)
                    sent.Add(message);
                return "ok";
            };
            vm.AudioRows[0].Volume = 40;
            vm.Stop();
            Assert.Near(0.4, SettingsStore.Load(path).Audio.Sources[0].Volume, 0.001, "saved as the window closed");
            lock (sent)
                Assert.True(sent.Count == 2 && sent[0].StartsWith("live ", StringComparison.Ordinal) && sent[^1] == "apply",
                    $"heard at once, then the engine told to read the saved levels (no older line after it): {string.Join(" | ", sent)}");
        }
        finally
        {
            File.Delete(path);
        }
    }

    static StatusDto Failed(params string[] rows) => new(new Kairos.Engine.EngineStatus(true, false, 60, 0, 0, 0, 300, 300, "x", 1920, 1080, 0, 0,
        @"D:\Clips", false, null, QuietAudioRows: ["discord"], FailedAudioRows: rows), null, null, false, false, "1.2.0");

    /// <summary>A game row whose capture kept failing looked like any other: the clip had no game sound and nothing said so.</summary>
    [Test]
    public static void A_row_whose_capture_failed_says_so_and_offers_all_pc_sound()
    {
        var vm = Vm(AudioLayout.Separate);
        vm.Seed(Failed("game"), null);
        var game = vm.AudioRows.Single(r => r.Id == "game");
        Assert.Equal(Text.Get("audio.captureFailed"), game.State, "the game row says its sound cannot be captured");
        Assert.True(game.CaptureFailed, "and offers all PC sound together");
        Assert.True(vm.AudioRows.Where(r => r != game).All(r => !r.CaptureFailed), "no other row offers it");
        Assert.Equal(Text.Get("audio.notRunning"), vm.AudioRows.Single(r => r.Name == "Discord").State, "a quiet row still says why");
        vm.Seed(Failed(), null);
        Assert.True(game.State == "" && !game.CaptureFailed, "captured again: nothing to say");
    }

    [Test]
    public static void The_offer_switches_to_all_pc_sound_together()
    {
        var vm = Vm(AudioLayout.Separate);
        vm.Seed(Failed("game"), null);
        vm.UseTogetherCommand.Execute(null);
        Assert.Equal(AudioLayout.Together, vm.AudioLayout, "all PC sound together");
        Assert.True(vm.IsDirty && vm.AudioRows.Count == 0, "unsaved like the layout card's own change, the rows gone with it");
    }

    [Test]
    public static void A_failed_row_not_saved_yet_says_it_starts_after_saving()
    {
        var vm = Vm(AudioLayout.Separate);
        vm.AddAudioApp(new NameValue("Spotify", "Spotify"));
        vm.Seed(Failed("app:spotify"), null);
        var spotify = vm.AudioRows.Single(r => r.Id == "app:spotify");
        Assert.Equal(Text.Get("audio.startsAfterSave"), spotify.State, "the engine has no such row until Save");
        Assert.True(!spotify.CaptureFailed, "nothing offered for a row the engine does not have");
    }

    /// <summary>Two failed captures of a process in a row, the one now not running: a device switch (one failure) never shows.</summary>
    [Test]
    public static void A_capture_counts_as_failing_after_two_failures_in_a_row()
    {
        Assert.True(!Kairos.Engine.Audio.ProcessAudioSource.FailingAfter(0, started: true, failed: false), "running");
        Assert.True(!Kairos.Engine.Audio.ProcessAudioSource.FailingAfter(0, started: true, failed: true), "stopped once (the device went away)");
        Assert.True(!Kairos.Engine.Audio.ProcessAudioSource.FailingAfter(1, started: false, failed: false), "tried again after one failure, starting");
        Assert.True(!Kairos.Engine.Audio.ProcessAudioSource.FailingAfter(1, started: true, failed: false), "tried again and runs");
        Assert.True(Kairos.Engine.Audio.ProcessAudioSource.FailingAfter(1, started: false, failed: true), "failed again: two in a row");
        Assert.True(Kairos.Engine.Audio.ProcessAudioSource.FailingAfter(2, started: false, failed: false), "still failing while tried again");
        Assert.True(!Kairos.Engine.Audio.ProcessAudioSource.FailingAfter(5, started: true, failed: false), "runs at last");
    }
}
