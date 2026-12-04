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
        Assert.Equal("Microphone,Game,Discord,Other sounds", string.Join(",", vm.AudioRows.Where(r => r.Removable).Select(r => r.Name)), "every row can go");
        Assert.Equal(0, Vm(AudioLayout.Together).AudioRows.Count, "the together layout has no rows");
    }

    [Test]
    public static void Every_row_can_go_but_the_last()
    {
        var vm = Vm(AudioLayout.Separate);
        Assert.True(vm.AudioRows.All(r => r.Removable), "all four built-ins");
        foreach (string id in new[] { "mic", "game", "discord" })
            vm.RemoveAudioRow(vm.AudioRows.Single(r => r.Id == id));
        Assert.True(vm.AudioRows.Count == 1 && !vm.AudioRows[0].Removable, "the last one stays");
    }

    [Test]
    public static void A_removed_built_in_comes_back_to_its_place()
    {
        var vm = Vm(AudioLayout.Separate);
        vm.RemoveAudioRow(vm.AudioRows.Single(r => r.Id == "mic"));
        Assert.Equal("Microphone", string.Join(",", vm.AddBuiltIns.Select(o => o.Label)), "offered again");
        Assert.Equal("microphone", vm.AddBuiltIns[0].Glyph, "with its glyph");
        vm.AddBuiltInCommand.Execute(vm.AddBuiltIns[0].Value);
        Assert.Equal("mic,game,discord,other", string.Join(",", vm.AudioRows.Select(r => r.Id)), "first again");
        Assert.Equal(0, vm.AddBuiltIns.Count, "nothing left to bring back");
    }

    [Test]
    public static void The_add_menu_draws_each_built_ins_glyph() => TestKit.OnSta(() =>
    {
        var was = SettingsViewModel.OpenApps;
        SettingsViewModel.OpenApps = () => [];
        try
        {
            var vm = Vm(AudioLayout.Separate);
            foreach (var row in vm.AudioRows.ToList())
                if (vm.AudioRows.Count > 1)
                    vm.RemoveAudioRow(row);
            var menu = Kairos.Ui.Pages.AudioPage.AddSourceMenu(vm, new System.Windows.Controls.Button());
            var items = menu.Items.OfType<System.Windows.Controls.MenuItem>().Where(m => m.IsEnabled).ToList();
            Assert.Equal(3, items.Count, "the three removed built-ins");
            Assert.True(items.All(m => m.Icon is Kairos.Ui.PhIcon { Kind: not null }), "each with its glyph");
            Assert.Equal("game-controller", string.Join(",", vm.AddBuiltIns.Where(o => o.Label == "Game").Select(o => o.Glyph)), "Game's");
        }
        finally
        {
            SettingsViewModel.OpenApps = was;
        }
    });

    [Test]
    public static void Add_source_offers_a_whole_mix_and_its_row_warns()
    {
        var vm = Vm(AudioLayout.Separate);
        vm.Seed(null, new CapsDto([], [], [new("Default", "default"), new("Stream Mix (Elgato Virtual Audio)", "mix")], [], [], "32.2.2"));
        Assert.Equal("Stream Mix (Elgato Virtual Audio)", string.Join(",", vm.AddAudioDevices.Select(o => o.Label)), "offered");
        vm.AddAudioDevice(new NameValue("Stream Mix (Elgato Virtual Audio)", "mix"));
        var row = vm.AudioRows.Single(r => r.Row.Target == "mix");
        Assert.Equal(Text.Format("audio.rowWholeMix", "Stream Mix (Elgato Virtual Audio)"), row.Warning, "its row warns");
        Assert.True(vm.AudioRows.Where(r => r != row).All(r => r.Warning == ""), "no other row warns");
    }

    /// <summary>
    /// RØDECaster's Main Stereo is a playback device too ("Speakers (…)"): it holds what apps play there, not the voice, so
    /// its row never says to mute the rows it repeats (following that lost the voice and chat). The recording device does.
    /// </summary>
    [Test]
    public static void Only_a_recording_device_says_it_is_a_whole_mix()
    {
        var vm = Vm(AudioLayout.Separate);
        vm.Seed(null, new CapsDto([], [], [new("Default", "default"), new("Microphone (RODECaster Duo Main Stereo)", "main-in")],
            [new("Default", "default"), new("Monitor 1 (NVIDIA High Definition Audio)", "monitor1"), new("Speakers (RODECaster Duo Main Stereo)", "main-out")],
            [], "32.2.2", DefaultSpeaker: "monitor1"));
        vm.AddAudioOutput(new NameValue("Speakers (RODECaster Duo Main Stereo)", "main-out"));
        Assert.Equal("", vm.AudioRows.Single(r => r.Row.Target == "main-out").Warning, "the playback device, not Windows' default: nothing");
        vm.AddAudioDevice(new NameValue("Microphone (RODECaster Duo Main Stereo)", "main-in"));
        var input = vm.AudioRows.Single(r => r.Row.Target == "main-in");
        Assert.Equal(Text.Format("audio.rowWholeMix", input.Name), input.Warning, "the recording device: the whole mix");
    }

    /// <summary>
    /// A row's "recorded twice" note followed the player muting the row as it told them, and showed with no other row at
    /// all: a muted row records nothing, and a row alone repeats none.
    /// </summary>
    [Test]
    public static void A_whole_mix_row_says_nothing_once_muted_or_alone()
    {
        var vm = Vm(AudioLayout.Separate);
        vm.Seed(null, new CapsDto([], [], [new("Default", "default"), new("Stream Mix (Elgato Virtual Audio)", "mix")], [], [], "32.2.2"));
        vm.AddAudioDevice(new NameValue("Stream Mix (Elgato Virtual Audio)", "mix"));
        var mix = vm.AudioRows.Single(r => r.Row.Target == "mix");
        Assert.True(mix.Warning.Length > 0, "beside the other rows: said");
        mix.Muted = true;
        Assert.Equal("", mix.Warning, "muted as the note says: gone at once");
        mix.Muted = false;
        foreach (var row in vm.AudioRows.Where(r => r != mix))
            row.Muted = true;
        Assert.Equal("", mix.Warning, "every other row muted: it repeats none");
        foreach (var row in vm.AudioRows.Where(r => r != mix).ToList())
            vm.RemoveAudioRow(row);
        Assert.Equal("", vm.AudioRows.Single().Warning, "the only row: nothing twice");
    }

    [Test]
    public static void A_mixer_app_row_says_nothing_once_muted_and_goxlrs_never()
    {
        var vm = Vm(AudioLayout.Separate);
        vm.AddAudioApp(new NameValue("Elgato Wave Link", "WaveLink"));
        var wave = vm.AudioRows.Single(r => r.Id == "app:wavelink");
        Assert.True(wave.Warning.Length > 0, "Wave Link plays every app again: said");
        wave.Muted = true;
        Assert.Equal("", wave.Warning, "muted: nothing twice");
        vm.AddAudioApp(new NameValue("GoXLR App", "GoXLR App"));
        Assert.Equal("", vm.AudioRows.Single(r => r.Row.Target == "GoXLR App").Warning, "GoXLR's app only drives the hardware: nothing");
    }

    [Test]
    public static void A_muted_row_on_the_same_microphone_ends_both_notes()
    {
        var vm = Vm(AudioLayout.Separate);
        vm.Seed(null, new CapsDto([], [], [new("Default", "default"), new("Shure MV7", "mv7")], [], [], "32.2.2", DefaultMic: "mv7"));
        vm.AddAudioDevice(new NameValue("Shure MV7", "mv7"));
        var mic = vm.AudioRows.Single(r => r.Id == "mic");
        var input = vm.AudioRows.Single(r => r.Row.Kind == AudioSourceKind.Input);
        Assert.True(mic.Warning.Length > 0 && input.Warning.Length > 0, "both said");
        input.Muted = true;
        Assert.True(mic.Warning == "" && input.Warning == "", "one muted: recorded once");
    }

    [Test]
    public static void Add_source_offers_the_default_playback_device_and_its_row_warns()
    {
        var vm = Vm(AudioLayout.Separate);
        vm.Seed(null, new CapsDto([], [], [new("Default", "default")], [new("Default", "default"), new("Speakers (Realtek)", "main")], [], "32.2.2") { DefaultSpeaker = "main" });
        Assert.Equal("Speakers (Realtek)", string.Join(",", vm.AddAudioOutputs.Select(o => o.Label)), "offered");
        vm.AddAudioOutput(new NameValue("Speakers (Realtek)", "main"));
        var row = vm.AudioRows.Single(r => r.Row.Target == "main");
        Assert.Equal(Text.Get("audio.outputIsDefault"), row.Warning, "warns before Save too");
        Assert.True(row.State == Text.Get("audio.startsAfterSave") && vm.AudioRows.Where(r => r != row).All(r => r.Warning == ""), "its state is the usual one; no other row warns");
        Assert.True(!Text.Get("audio.outputIsDefault").Contains("Remove", StringComparison.Ordinal), "no longer tells to remove it");
    }

    [Test]
    public static void Add_source_offers_a_sound_mixer_app_and_its_row_warns()
    {
        var was = SettingsViewModel.OpenApps;
        SettingsViewModel.OpenApps = () => [new("Elgato Wave Link", "WaveLink")];
        try
        {
            var vm = Vm(AudioLayout.Separate);
            Assert.Equal("Elgato Wave Link", string.Join(",", vm.AddAudioApps.Select(o => o.Label)), "offered");
            vm.AddAudioApp((NameValue)vm.AddAudioApps[0].Value);
            Assert.Equal(Text.Format("audio.rowMixerApp", "Elgato Wave Link"), vm.AudioRows.Single(r => r.Id == "app:wavelink").Warning, "its row warns");
        }
        finally
        {
            SettingsViewModel.OpenApps = was;
        }
    }

    [Test]
    public static void Any_number_of_sources_can_be_added()
    {
        var vm = Vm(AudioLayout.Separate);
        for (int i = 0; i < 4; i++)
            vm.AddAudioApp(new NameValue("App" + i, "app" + i));
        Assert.Equal(8, vm.AudioRows.Count, "no refusal past five");
        Assert.Equal("other", vm.AudioRows[^1].Id, "Other sounds still last");
    }

    [Test]
    public static void A_device_or_app_another_row_has_is_not_offered_twice() => OnSta(() =>
    {
        var was = SettingsViewModel.OpenApps;
        SettingsViewModel.OpenApps = () => [new("Spotify", "Spotify")];
        try
        {
            var vm = Vm(AudioLayout.Separate);
            vm.Seed(null, new CapsDto([], [], [new("Default", "default"), new("Line In", "line")], [new("Default", "default"), new("Music", "music")], [], "32.2.2"));
            vm.AddAudioApp(new NameValue("Spotify", "Spotify"));
            vm.AddAudioDevice(new NameValue("Line In", "line"));
            vm.AddAudioOutput(new NameValue("Music", "music"));
            Assert.True(vm.AddAudioApps.Count == 0 && vm.AddAudioDevices.Count == 0 && vm.AddAudioOutputs.Count == 0, "all three already have rows");
            var menu = Kairos.Ui.Pages.AudioPage.AddSourceMenu(vm, new System.Windows.Controls.Button());
            Assert.True(menu.Items.Count == 1 && menu.Items[0] is System.Windows.Controls.MenuItem { IsEnabled: false }, "the menu has nothing left to offer");
        }
        finally
        {
            SettingsViewModel.OpenApps = was;
        }
    });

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
            Assert.Equal("Discord", string.Join(",", vm.AddBuiltIns.Select(o => o.Label)), "offered again as a built-in (running or not)");
            Assert.Equal("Spotify", string.Join(",", vm.AddAudioApps.Select(o => o.Label)), "once, not in the apps too");
            vm.AddBuiltInCommand.Execute(vm.AddBuiltIns[0].Value);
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
    public static void An_older_file_takes_the_new_order_and_keeps_all_its_rows()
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
        Assert.Equal("mic,game,discord,app:spotify,app:brave,other", string.Join(",", s.Audio.Sources.Select(r => r.Id)),
            "the microphone first, Other sounds last, every added row kept in the order it was added");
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
        vm.RemoveAudioRow(vm.AudioRows.Single(r => r.Name == "Spotify"));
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
    /// recorded"). "+ Add source" offers the device every app plays on again, a row of it says it takes every app's sound, and
    /// a row whose app is heard on a device row says which one.
    /// </summary>
    [Test]
    public static void The_device_every_app_plays_on_is_offered_and_rows_say_where_their_sound_went()
    {
        Text.Language = "en";
        var caps = new CapsDto([], [], [new("Default", "default")],
            [new("Default", "default"), new("Speakers (RODECaster Duo Main Stereo)", "main"), new("Speakers (RODECaster Duo Chat)", "chat"),
             new("Monitor 1 (NVIDIA High Definition Audio)", "monitor1")], [], "32.2.2") { DefaultSpeaker = "main" };
        var status = new StatusDto(new Kairos.Engine.EngineStatus(true, false, 60, 0, 0, 0, 300, 300, "x", 1920, 1080, 0, 0, @"D:\Clips", false, null,
            QuietAudioRows: ["game", "discord", "other"], AudioRowsHeardOn: new Dictionary<string, string> { ["game"] = "main", ["discord"] = "chat" }), null, null, false, false, "1.1.1");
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
        Assert.True(With("chat", "Speakers (RODECaster Duo Chat)").AddAudioOutputs.Any(o => o.Label == "Speakers (RODECaster Duo Main Stereo)"), "Main Stereo (every app plays there) offered");
        Assert.Equal(Text.Format("audio.heardOnRow", "Speakers (RODECaster Duo Main Stereo)"), State(main, "game"), "the game: heard on Main Stereo's row");
        Assert.Equal(Text.Get("audio.nothingPlaying"), State(main, "other"), "Other sounds as before");
        Assert.Equal(Text.Get("audio.outputIsDefault"), main.AudioRows.Single(r => r.Id == "output:main").Warning, "Main Stereo's own row: says every app on it is recorded there");
        var chat = With("chat", "Speakers (RODECaster Duo Chat)");
        Assert.Equal("Speakers (RODECaster Duo Main Stereo),Monitor 1 (NVIDIA High Definition Audio)", string.Join(",", chat.AddAudioOutputs.Select(o => o.Label)),
            "the row's own device left out");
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

    [Test]
    public static void The_microphone_device_is_offered_once_its_row_is_gone()
    {
        var vm = Vm(AudioLayout.Separate);
        vm.MicDevice = "mv7";
        vm.Seed(null, new CapsDto([], [], [new("Default", "default"), new("Shure MV7", "mv7"), new("Line In", "line")], [], [], "32.2.2"));
        vm.RemoveAudioRow(vm.AudioRows.Single(r => r.Id == "mic"));
        Assert.Equal("Shure MV7,Line In", string.Join(",", vm.AddAudioDevices.Select(o => o.Label)), "no row records it now");
        vm.AddAudioDevice(new NameValue("Line In", "line"));
        Assert.True(vm.AudioRows.Single(r => r.Row.Kind == AudioSourceKind.Input).Devices.Any(o => (string)o.Value == "mv7"), "an input row can switch to it");
    }

    [Test]
    public static void Two_rows_on_one_microphone_both_warn()
    {
        var vm = Vm(AudioLayout.Separate);
        vm.MicDevice = "mv7";
        vm.Seed(null, new CapsDto([], [], [new("Default", "default"), new("Shure MV7", "mv7"), new("Line In", "line")], [], [], "32.2.2"));
        vm.RemoveAudioRow(vm.AudioRows.Single(r => r.Id == "mic"));
        vm.AddAudioDevice(new NameValue("Shure MV7", "mv7"));
        vm.AddBuiltInCommand.Execute(vm.AddBuiltIns.Single(o => o.Label == "Microphone").Value);
        var mic = vm.AudioRows.Single(r => r.Id == "mic");
        var input = vm.AudioRows.Single(r => r.Row.Kind == AudioSourceKind.Input);
        Assert.Equal(Text.Format("audio.rowSameDevice", input.Name), mic.Warning, "the Microphone row names the other");
        Assert.Equal(Text.Format("audio.rowSameDevice", mic.Name), input.Warning, "and the other names it");
        input.Device = "line";
        Assert.True(mic.Warning == "" && input.Warning == "", "one device each: no warning");
    }

    [Test]
    public static void A_microphone_on_default_and_a_row_on_that_device_warn()
    {
        var vm = Vm(AudioLayout.Separate);
        vm.Seed(null, new CapsDto([], [], [new("Default", "default"), new("Shure MV7", "mv7"), new("Line In", "line")], [], [], "32.2.2", DefaultMic: "mv7"));
        vm.AddAudioDevice(new NameValue("Shure MV7", "mv7"));
        var input = vm.AudioRows.Single(r => r.Row.Kind == AudioSourceKind.Input);
        Assert.Equal(Text.Format("audio.rowSameDevice", vm.AudioRows.Single(r => r.Id == "mic").Name), input.Warning, "Default is Windows's MV7");
        input.Device = "line";
        Assert.Equal("", input.Warning, "another device");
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
            "open apps, quiet or playing, one line each, A to Z; never Kairos, Discord (a built-in row) or Windows's shell");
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

    /// <summary>A sound mixer app is offered like any app (its row warns that its sound is every other app's again).</summary>
    [Test]
    public static void Pick_keeps_the_sound_mixer_apps()
    {
        var processes = new Kairos.Engine.Audio.ProcInfo[]
        {
            new(10, 1, "Spotify"), new(11, 1, "SteelSeriesSonar"), new(13, 1, "voicemeeter8x64"),
        };
        var picked = Kairos.App.RunningApps.Pick(processes, withWindow: new HashSet<uint> { 10, 13 }, withSound: new HashSet<uint> { 11 },
            (pid, name) => name);
        Assert.Equal("Spotify,SteelSeriesSonar,voicemeeter8x64", string.Join(",", picked.Select(a => a.Name)), "Sonar and Voicemeeter are offered");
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

    static SettingsViewModel WithOtherApps(out AppSettings s, IReadOnlyList<Kairos.Engine.Audio.OtherApp> apps)
    {
        Text.Language = "en";
        s = new AppSettings();
        s.Audio.Layout = AudioLayout.Separate;
        s.Normalize();
        var vm = new SettingsViewModel();
        vm.SeedSettings(s);
        vm.Seed(new StatusDto(new Kairos.Engine.EngineStatus(true, false, 60, 0, 0, 0, 300, 300, "x", 1920, 1080, 0, 0, @"D:\Clips", false, null,
            OtherApps: apps), null, null, false, false, "1.2.4"), null);
        return vm;
    }

    [Test]
    public static void Other_sounds_lists_the_apps_it_hears_with_their_switch()
    {
        var vm = WithOtherApps(out _, [new("brave", true), new("WaveLink", false)]);
        var other = vm.AudioRows.Single(r => r.Id == "other");
        Assert.Equal("brave,WaveLink", string.Join(",", other.Apps.Select(a => a.Name)), "both listed");
        Assert.True(other.Apps[0] is { Recorded: true } && !Kairos.Engine.Audio.VirtualAudio.IsMixerApp(other.Apps[0].Name)
                    && other.Apps[1] is { Recorded: false } && Kairos.Engine.Audio.VirtualAudio.IsMixerApp(other.Apps[1].Name), "a mixer starts left out, with its note");
        Assert.True(vm.AudioRows.Where(r => r != other).All(r => r.Apps.Count == 0), "only Other sounds lists apps");
    }

    [Test]
    public static void Goxlrs_app_left_out_is_not_said_to_play_every_app_again()
    {
        var vm = WithOtherApps(out _, [new("WaveLink", false), new("GoXLR App", false)]);
        var apps = vm.AudioRows.Single(r => r.Id == "other").Apps;
        Assert.True(apps.All(a => Kairos.Engine.Audio.VirtualAudio.IsMixerApp(a.Name)) && apps[0].ShowsMixerNote && !apps[1].ShowsMixerNote,
            "both left out; only Wave Link's note says it plays every app's sound again");
    }

    [Test]
    public static void Leaving_an_app_out_is_live_and_kept()
    {
        var vm = WithOtherApps(out var s, [new("brave", true)]);
        vm.AudioRows.Single(r => r.Id == "other").Apps[0].Recorded = false;
        Assert.True(s.Audio.OtherLeftOut.Contains("brave") && !vm.IsDirty, "kept in the settings, no rebuild asked");
    }

    [Test]
    public static void Putting_a_mixer_back_keeps_it_in()
    {
        var vm = WithOtherApps(out var s, [new("WaveLink", false)]);
        var app = vm.AudioRows.Single(r => r.Id == "other").Apps[0];
        app.Recorded = true;
        Assert.True(s.Audio.OtherKeptIn.Contains("WaveLink") && !s.Audio.LeavesOut("WaveLink") && !vm.IsDirty, "kept in, live");
        app.Recorded = false;
        Assert.True(s.Audio.OtherLeftOut.Contains("WaveLink") && !s.Audio.OtherKeptIn.Contains("WaveLink"), "and out again");
    }

    [Test]
    public static void An_app_with_no_icon_shows_the_glyph()
    {
        var vm = WithOtherApps(out _, [new("no-such-app-anywhere", true)]);
        var app = vm.AudioRows.Single(r => r.Id == "other").Apps[0];
        Assert.True(app.Mark == null && app.Glyph.Length > 0, "no program to read an icon from: the glyph");
    }

    [Test]
    public static void Own_row_adds_the_app_as_a_row()
    {
        var vm = WithOtherApps(out _, [new("brave", true)]);
        vm.AudioRows.Single(r => r.Id == "other").Apps[0].OwnRow.Execute(null);
        Assert.True(vm.AudioRows.Any(r => r.Id == "app:brave" && r.Row.Target == "brave"), "its own row");
    }

    [Test]
    public static void The_apps_keep_their_switches_as_the_list_refreshes()
    {
        var vm = WithOtherApps(out _, [new("brave", true), new("zoom", true)]);
        var other = vm.AudioRows.Single(r => r.Id == "other");
        var brave = other.Apps[0];
        vm.Seed(new StatusDto(new Kairos.Engine.EngineStatus(true, false, 60, 0, 0, 0, 300, 300, "x", 1920, 1080, 0, 0, @"D:\Clips", false, null,
            OtherApps: [new("brave", true)]), null, null, false, false, "1.2.4"), null);
        Assert.True(other.Apps.Count == 1 && ReferenceEquals(other.Apps[0], brave), "the same view, the list as the engine says");
    }

    /// <summary>The engine reads a toggle on its next look: a status sent before it still has the old value, and the switch must not jump back.</summary>
    [Test]
    public static void A_stale_status_does_not_flip_a_switch_back()
    {
        var vm = WithOtherApps(out _, [new("brave", true)]);
        var brave = vm.AudioRows.Single(r => r.Id == "other").Apps[0];
        brave.Recorded = false;
        vm.Seed(new StatusDto(new Kairos.Engine.EngineStatus(true, false, 60, 0, 0, 0, 300, 300, "x", 1920, 1080, 0, 0, @"D:\Clips", false, null,
            OtherApps: [new("brave", true)]), null, null, false, false, "1.2.4"), null);
        Assert.True(!brave.Recorded, "still left out: the settings say so, the status only lists");
    }

    [Test]
    public static void The_other_apps_list_goes_through_the_status_json()
    {
        var status = new Kairos.Engine.EngineStatus(true, false, 60, 0, 0, 0, 300, 300, "x", 1920, 1080, 0, 0, @"D:\Clips", false, null,
            OtherApps: [new("brave", true), new("WaveLink", false)]);
        var back = System.Text.Json.JsonSerializer.Deserialize<Kairos.Engine.EngineStatus>(System.Text.Json.JsonSerializer.Serialize(status, Kairos.App.Ipc.Json), Kairos.App.Ipc.Json)!;
        Assert.Equal("brave:True,WaveLink:False", string.Join(",", back.OtherApps!.Select(a => $"{a.Name}:{a.Recorded}")), "round-trips");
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

    [Test]
    public static void Renaming_a_row_names_it_and_its_track()
    {
        var vm = Vm(AudioLayout.Separate);
        var game = vm.AudioRows.Single(r => r.Id == "game");
        string track = game.TrackNow;
        game.CustomName = "  Voice ";
        Assert.Equal("Voice", game.Row.Name, "trimmed");
        Assert.Equal("Voice", game.Name, "shown by it");
        Assert.Equal(track, game.TrackNow, "its track stays");
        Assert.True(vm.IsDirty, "a saved change");
    }

    [Test]
    public static void An_input_row_switches_its_device_in_place()
    {
        var vm = Vm(AudioLayout.Separate);
        vm.Seed(null, new CapsDto([], [], [new("Default", "default"), new("Mic A", "a"), new("Mic B", "b")], [], [], "32.2.2"));
        vm.AddAudioDevice(new NameValue("Mic A", "a"));
        var row = vm.AudioRows.Single(r => r.Row.Kind == AudioSourceKind.Input);
        string id = row.Id;
        Assert.True(row.CanSwitchDevice, "an input row picks its device");
        Assert.True(row.Devices.Any(o => (string)o.Value == "a"), "its own device stays in the list");
        row.Device = "b";
        Assert.True(row.Row is { Target: "b", Label: "Mic B" } && row.Id == id, "the same row on another device");
        Assert.True(!vm.AudioRows.Single(r => r.Row.Kind == AudioSourceKind.Microphone).Devices.Any(o => (string)o.Value == "b"), "not offered to a row twice");
    }

    [Test]
    public static void The_microphone_row_switches_the_microphone()
    {
        var vm = Vm(AudioLayout.Separate);
        vm.Seed(null, new CapsDto([], [], [new("Default", "default"), new("Mic A", "a")], [], [], "32.2.2"));
        var mic = vm.AudioRows.Single(r => r.Id == "mic");
        mic.Device = "a";
        Assert.Equal("a", vm.MicDevice, "the one microphone setting");
    }

    [Test]
    public static void Choosing_a_track_shows_it_and_sharing_is_allowed()
    {
        var vm = Vm(AudioLayout.Separate);
        var game = vm.AudioRows.Single(r => r.Id == "game");
        var discord = vm.AudioRows.Single(r => r.Id == "discord");
        game.Track = 4;
        discord.Track = 4;
        Assert.Equal("Track 4", game.TrackNow, "chosen");
        Assert.Equal("Track 4", discord.TrackNow, "shared");
        game.Track = 1;
        Assert.Equal(Text.Get("audio.trackMix"), game.TrackNow, "only in the full mix");
        Assert.Equal(7, game.Tracks.Count, "Automatic, the mix and Track 2 to 6");
    }

    [Test]
    public static void Delay_is_live_and_filters_wait_for_save()
    {
        var vm = Vm(AudioLayout.Separate);
        var mic = vm.AudioRows.Single(r => r.Id == "mic");
        mic.OffsetMs = 120;
        Assert.True(!vm.IsDirty, "a delay is heard at once");
        Assert.Equal(120, mic.Row.OffsetMs, "set");
        mic.NoiseGate = true;
        Assert.True(vm.IsDirty, "a filter waits for Save");
    }

    [Test]
    public static void Only_microphone_and_input_rows_have_filters()
    {
        var vm = Vm(AudioLayout.Separate);
        Assert.Equal("mic", string.Join(",", vm.AudioRows.Where(r => r.HasFilters).Select(r => r.Id)), "only the microphone");
        vm.AddAudioDevice(new NameValue("Mic A", "a"));
        vm.AddAudioOutput(new NameValue("Music", "music"));
        Assert.True(vm.AudioRows.Single(r => r.Row.Kind == AudioSourceKind.Input).HasFilters, "an input device");
        Assert.True(!vm.AudioRows.Single(r => r.Row.Kind == AudioSourceKind.Output).HasFilters, "not a playback device");
    }

    [Test]
    public static void A_device_switch_recomputes_the_rows_warning()
    {
        var vm = Vm(AudioLayout.Separate);
        vm.Seed(null, new CapsDto([], [], [new("Default", "default"), new("Mic A", "a"), new("Stream Mix (Elgato Virtual Audio)", "mix")], [], [], "32.2.2"));
        vm.AddAudioDevice(new NameValue("Mic A", "a"));
        var row = vm.AudioRows.Single(r => r.Row.Kind == AudioSourceKind.Input);
        Assert.Equal("", row.Warning, "a plain microphone");
        row.Device = "mix";
        Assert.True(row.Warning.Length > 0, "a whole mix warns");
    }

    [Test]
    public static void The_page_with_its_more_expanders_loads() => TestKit.OnSta(() =>
    {
        if (System.Windows.Application.Current == null)
        {
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add((System.Windows.ResourceDictionary)System.Windows.Application.LoadComponent(new Uri("/Kairos;component/Ui/Theme.xaml", UriKind.Relative)));
        }
        var vm = Vm(AudioLayout.Separate);
        var page = new Kairos.Ui.Pages.AudioPage { DataContext = vm };
        page.Measure(new System.Windows.Size(900, 2000));
        page.Arrange(new System.Windows.Rect(0, 0, 900, 2000));
        page.UpdateLayout();
        Assert.True(page.ActualHeight > 0, "laid out");
    });
}
