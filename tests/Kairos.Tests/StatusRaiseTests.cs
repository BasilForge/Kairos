using System.Text.RegularExpressions;
using Kairos.App;
using Kairos.Engine;
using Kairos.Ui;

namespace Kairos.Tests;

/// <summary>
/// The engine's status, twice a second: only what changed reaches the bindings, and the Status page's own words wait
/// while another page shows (they come back fresh with the page).
/// </summary>
public static class StatusRaiseTests
{
    static StatusDto Status(int bufferSeconds = 30, long memoryMb = 700, bool recording = false, bool paused = false) =>
        new(new EngineStatus(true, recording, 60, 0, 0, 1000, bufferSeconds, 300, "obs_nvenc_av1_tex", 2560, 1440, memoryMb, 600, @"D:\Clips", false, null),
            null, null, paused, false, "1.2.0");

    /// <summary>The names told from now on, with the value each had when it was told.</summary>
    static List<(string? Name, object? Value)> Told(SettingsViewModel vm)
    {
        var told = new List<(string?, object?)>();
        vm.PropertyChanged += (_, e) => told.Add((e.PropertyName, e.PropertyName == null ? null : typeof(SettingsViewModel).GetProperty(e.PropertyName)?.GetValue(vm)));
        return told;
    }

    static SettingsViewModel Model(bool onStatusPage)
    {
        Text.Language = "en";
        var vm = new SettingsViewModel();
        vm.SeedReplay(true); // instant replay on, whatever this PC's settings file says
        vm.OnStatusPage = onStatusPage;
        return vm;
    }

    /// <summary>The window opening with its page's rise: the first answer is taken at once, later ones wait out a motion.</summary>
    [Test]
    public static void The_first_status_is_never_held_back_by_a_motion()
    {
        Assert.True(!SettingsViewModel.HoldStatus(moving: true, hasStatus: false), "opening: the true state at once, not \"isn't recording\"");
        Assert.True(SettingsViewModel.HoldStatus(moving: true, hasStatus: true), "later, mid-motion: the next poll brings it");
        Assert.True(!SettingsViewModel.HoldStatus(moving: false, hasStatus: true), "still: taken");
    }

    [Test]
    public static void A_status_that_did_not_change_raises_nothing() => TestKit.OnSta(() =>
    {
        var vm = Model(onStatusPage: true);
        vm.SeedStatus(Status());
        var told = Told(vm);
        vm.SeedStatus(Status());
        Assert.Equal(0, told.Count, "nothing told for the same status");
    });

    [Test]
    public static void Only_what_changed_is_raised() => TestKit.OnSta(() =>
    {
        var vm = Model(onStatusPage: true);
        vm.SeedStatus(Status(bufferSeconds: 30));
        var told = Told(vm).Select(t => t.Name);
        vm.SeedStatus(Status(bufferSeconds: 31));
        Assert.True(told.Contains(nameof(SettingsViewModel.BufferProgress)) && told.Contains(nameof(SettingsViewModel.BufferText)), "the replay's length moved: " + string.Join(", ", told));
        Assert.True(!told.Contains(nameof(SettingsViewModel.QualityPicture)) && !told.Contains(nameof(SettingsViewModel.State)), "what stayed is not told: " + string.Join(", ", told));
    });

    [Test]
    public static void Status_page_words_wait_while_the_page_is_hidden() => TestKit.OnSta(() =>
    {
        var vm = Model(onStatusPage: true);
        vm.SeedStatus(Status(bufferSeconds: 30));
        vm.OnStatusPage = false;
        var told = Told(vm);
        vm.SeedStatus(Status(bufferSeconds: 31, paused: true));
        Assert.True(!told.Any(t => t.Name == nameof(SettingsViewModel.BufferText)), "the Status page's words wait while another page shows");
        Assert.True(told.Any(t => t.Name == nameof(SettingsViewModel.State)), "the replay's state is told on any page (the Audio page and the save button show it)");
        told.Clear();
        vm.OnStatusPage = true;
        var buffer = told.Where(t => t.Name == nameof(SettingsViewModel.BufferText)).ToList();
        Assert.Equal(1, buffer.Count, "told once as the page comes back");
        Assert.Equal<object?>(vm.BufferText, buffer[0].Value, "with what it is now");
        Assert.True(!told.Any(t => t.Name == nameof(SettingsViewModel.QualityPicture)), "what did not change meanwhile is not told again");
    });

    /// <summary>
    /// A settings edit tells every binding (the page shows Start recording as its main action once instant replay is
    /// off): a status that brings back what was told before the edit is told again, never left showing the edit's value.
    /// </summary>
    [Test]
    public static void A_settings_edit_never_hides_a_later_status() => TestKit.OnSta(() =>
    {
        var vm = Model(onStatusPage: true);
        vm.SeedStatus(Status(recording: false));
        Assert.True(!vm.StartPrimaryVisible, "replay on: recording is not the main action");
        vm.ReplayEnabled = false;
        Assert.True(vm.StartPrimaryVisible, "replay off: it is");
        var told = Told(vm);
        vm.SeedStatus(Status(recording: true));
        Assert.True(told.Any(t => t.Name == nameof(SettingsViewModel.StartPrimaryVisible) && Equals(t.Value, false)), "recording: the start button goes");
    });

    /// <summary>
    /// A refused Smart Save button's note goes with its cause (it stayed, long after the microphone had started), and shows
    /// under the card whose button was pressed.
    /// </summary>
    static StatusDto Voiced(bool mic, bool models = true) =>
        Status() with { Voice = new Kairos.Engine.Voice.VoiceStatus(mic, true, "idle", 0, null, null, false, 0.06, models) };

    [Test]
    public static void A_smart_save_note_goes_with_its_cause_under_its_own_card() => TestKit.OnSta(() =>
    {
        var vm = Model(onStatusPage: false);
        vm.VoiceEnabled = true;
        vm.VoiceTestCommand.Execute(null); // every press here is refused: nothing reaches a real engine
        Assert.Equal(Text.Get("voice.err.engine"), vm.VoiceNote, "no engine: said");
        var told = Told(vm);
        vm.SeedStatus(Voiced(mic: false));
        Assert.True(vm.VoiceNote == "" && told.Any(t => t.Name == nameof(SettingsViewModel.VoiceNote)), "the engine answers: gone, and told");
        vm.VoiceTestShotCommand.Execute(null);
        Assert.Equal((Text.Get("voice.err.noMic"), ""), (vm.ShotNote, vm.VoiceNote), "the microphone still starting: under the screenshot card only");
        vm.SeedStatus(Voiced(mic: true));
        Assert.Equal("", vm.ShotNote, "the microphone started: gone");
        vm.SeedStatus(Voiced(mic: false));
        Assert.Equal("", vm.ShotNote, "the microphone gone again (a rebuild drops it a moment): no note without a press");
        vm.SeedStatus(Voiced(mic: true, models: false));
        vm.VoiceTestCommand.Execute(null);
        Assert.Equal(Text.Get("voice.err.files"), vm.VoiceNote, "Smart Save's files missing: said");
        vm.SeedStatus(Voiced(mic: true));
        Assert.Equal("", vm.VoiceNote, "found again: gone");
    });

    /// <summary>
    /// Test pressed with Smart Save off and the microphone not recorded said "the microphone is starting", but nothing
    /// starts it then. It says to turn Smart Save on and changes no setting; with the microphone recorded, the test runs.
    /// </summary>
    [Test]
    public static void Test_with_smart_save_off_says_to_turn_it_on() => TestKit.OnSta(() =>
    {
        var vm = Model(onStatusPage: false);
        vm.VoiceEnabled = false;
        vm.SeedStatus(Voiced(mic: false));
        vm.VoiceTestShotCommand.Execute(null);
        Assert.Equal((Text.Get("voice.err.smartSaveOff"), ""), (vm.ShotNote, vm.VoiceNote), "off, the microphone not open: turn it on, under its card");
        Assert.True(!vm.VoiceEnabled, "no setting changed behind the player");
        vm.VoiceEnabled = true;
        Assert.Equal("", vm.ShotNote, "turned on: gone");
        vm.VoiceTestShotCommand.Execute(null);
        Assert.Equal(Text.Get("voice.err.noMic"), vm.ShotNote, "on, the microphone still starting: said so");
        vm.VoiceEnabled = false;
        vm.SeedStatus(Voiced(mic: true)); // the microphone recorded: Smart Save hears it while off too
        var sent = new System.Collections.Concurrent.ConcurrentQueue<string>();
        SettingsViewModel.PipeSend = command =>
        {
            sent.Enqueue(command);
            return null;
        };
        try
        {
            vm.VoiceTestCommand.Execute(null);
            for (int i = 0; i < 50 && sent.IsEmpty; i++)
                Thread.Sleep(20);
            Assert.True(vm.VoiceNote == "" && sent.SequenceEqual(["voice-test"]), "off, but the microphone open: the test runs");
        }
        finally
        {
            SettingsViewModel.PipeSend = command => PipeClient.Send(command);
        }
    });

    static string Ui()
    {
        var repo = new DirectoryInfo(AppContext.BaseDirectory);
        while (repo != null && !Directory.Exists(Path.Combine(repo.FullName, "src", "Kairos")))
            repo = repo.Parent;
        Assert.True(repo != null, "the repository");
        return Path.Combine(repo!.FullName, "src", "Kairos", "Ui");
    }

    /// <summary>The paths a page's bindings read ("{Binding Name…}"); those of other sources (RelativeSource, ElementName) left out.</summary>
    static IEnumerable<string> Bound(string xaml) =>
        Regex.Matches(xaml, @"\{Binding\s+(?:Path=)?(\w+)([^}]*)").Where(m => !m.Groups[2].Value.Contains("RelativeSource") && !m.Groups[2].Value.Contains("ElementName"))
            .Select(m => m.Groups[1].Value).Where(name => name != "StringFormat");

    /// <summary>A name left alone while another page shows must be shown on the Status page and nowhere else.</summary>
    [Test]
    public static void Status_page_only_names_are_bound_on_the_status_page_only()
    {
        string ui = Ui(), page = Path.Combine(ui, "Pages", "StatusPage.xaml");
        var onPage = Bound(File.ReadAllText(page)).ToHashSet();
        foreach (string name in SettingsViewModel.StatusPageOnly)
        {
            Assert.True(SettingsViewModel.StatusProperties.Contains(name), $"{name} is a status name");
            Assert.True(onPage.Contains(name), $"{name} is bound on the Status page");
        }
        foreach (string file in Directory.EnumerateFiles(ui, "*.xaml", SearchOption.AllDirectories).Where(f => !f.Equals(page, StringComparison.OrdinalIgnoreCase)))
            foreach (string name in Bound(File.ReadAllText(file)).Where(SettingsViewModel.StatusPageOnly.Contains))
                Assert.True(false, $"{Path.GetFileName(file)} binds {name}, which waits while the Status page is hidden: take it out of StatusPageOnly");
        foreach (string file in Directory.EnumerateFiles(ui, "*.cs", SearchOption.AllDirectories).Where(f => !Path.GetFileName(f).StartsWith("SettingsViewModel", StringComparison.Ordinal)))
            foreach (Match m in Regex.Matches(File.ReadAllText(file), @"nameof\(SettingsViewModel\.(\w+)\)"))
                Assert.True(!SettingsViewModel.StatusPageOnly.Contains(m.Groups[1].Value),
                    $"{Path.GetFileName(file)} listens for {m.Groups[1].Value}, which waits while the Status page is hidden: take it out of StatusPageOnly");
    }

    /// <summary>
    /// Everything the Status page shows is told when the status changes it, or by what changes it: a new status word on the
    /// page that is not in StatusProperties would never move.
    /// </summary>
    [Test]
    public static void Every_status_page_binding_is_told_when_it_changes()
    {
        string[] toldAnotherWay =
        [
            // Settings: every edit tells every binding.
            nameof(SettingsViewModel.HkRecord), nameof(SettingsViewModel.HkPauseRecord), nameof(SettingsViewModel.HkScreenshot), nameof(SettingsViewModel.HkToggle),
            // The latest pictures, told as they are fetched.
            nameof(SettingsViewModel.LastClipThumbnail), nameof(SettingsViewModel.LastShotThumbnail),
            // The load figures and the live preview: told by their own reading while the page is looked at.
            nameof(SettingsViewModel.LoadCpuText), nameof(SettingsViewModel.LoadEncoderText), nameof(SettingsViewModel.LoadMemoryText),
            nameof(SettingsViewModel.Preview),
            // The picture on the card: told as the page is looked at, and set by the page itself.
            nameof(SettingsViewModel.PreviewLive), nameof(SettingsViewModel.PreviewOnCard),
        ];
        foreach (string name in Bound(File.ReadAllText(Path.Combine(Ui(), "Pages", "StatusPage.xaml"))).Distinct())
            Assert.True(name.EndsWith("Command", StringComparison.Ordinal) || SettingsViewModel.StatusProperties.Contains(name) || toldAnotherWay.Contains(name),
                $"StatusPage.xaml binds {name}, which no status tells: add it to SettingsViewModel.StatusProperties (and StatusPageOnly when only the Status page binds it)");
    }
}
