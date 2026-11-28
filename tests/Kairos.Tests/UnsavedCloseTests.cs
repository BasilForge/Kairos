using Kairos.Settings;
using Kairos.Ui;

namespace Kairos.Tests;

/// <summary>
/// Settings apply by themselves: a change that needs no rebuild at once, one that builds the recorder again after a short
/// pause, and a change still in its pause as the window closes. Only settings that could not be written are asked about
/// (they were once dropped without a word: a user's clips folder "went back to the default", 2026-10-24).
/// </summary>
public static class UnsavedCloseTests
{
    /// <summary>A window over default settings (in this language) that saves to <paramref name="path"/> and tells no engine.</summary>
    static SettingsViewModel Seeded(string path, List<string>? sent = null, Action<AppSettings>? change = null)
    {
        var s = new AppSettings();
        s.General.Language = Kairos.App.Text.Language;
        change?.Invoke(s);
        s.Normalize();
        var vm = new SettingsViewModel
        {
            SettingsPath = path,
            Send = (command, _) =>
            {
                if (sent != null)
                    lock (sent) // a live save tells the engine from another thread
                        sent.Add(command);
                return null;
            },
        };
        vm.SeedSettings(s);
        return vm;
    }

    /// <summary>A change that rebuilds the recorder: it waits for Save.</summary>
    static SettingsViewModel Changed(string path, List<string>? sent = null)
    {
        var vm = Seeded(path, sent);
        vm.Fps = 30;
        return vm;
    }

    static string TempSettings() => Path.Combine(Path.GetTempPath(), "kairos-close-" + Guid.NewGuid().ToString("N") + ".json");

    /// <summary>The owner, 2026-11-14: no Save to press and no "save them?" for a change that is simply still in its pause.</summary>
    [Test]
    public static void Closing_with_a_change_in_its_pause_applies_it_without_asking()
    {
        string path = TempSettings();
        var sent = new List<string>();
        try
        {
            var vm = Changed(path, sent);
            Assert.True(vm.IsDirty && vm.ApplyDue, "the frame rate waits its moment");
            Assert.True(!vm.AskBeforeClose() && !vm.AskingClose, "closing asks nothing");
            Assert.Equal(30, SettingsStore.Load(path).Video.Fps, "it is written");
            Assert.True(!vm.IsDirty && !vm.ApplyDue && sent.Count == 0,
                "the engine not told while the window still shows (it answers after building again: the window hung up to 20 s)");
            vm.Stop();
            Assert.True(sent.SequenceEqual(["apply"]), "told once the window has gone, before its process ends");

            var clean = Seeded(path);
            Assert.True(!clean.AskBeforeClose() && !clean.AskingClose, "nothing waiting: closes at once");
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>Only settings that could not be written are asked about as the window closes (never dropped without a word).</summary>
    [Test]
    public static void Closing_asks_only_when_the_settings_cannot_be_written()
    {
        string path = TempSettings();
        try
        {
            var vm = Seeded(path);
            SettingsStore.Save(path, SettingsStore.Load(path));
            vm.Fps = 30;
            bool? answered = null;
            vm.CloseAnswered += save => answered = save;
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Assert.True(vm.AskBeforeClose() && vm.AskingClose && vm.SaveFailed, "the file held: the window stays and asks");
            vm.CloseWithoutSavingCommand.Execute(null);
            Assert.True(answered == false && !vm.AskingClose, "closes without saving");
            vm.Stop(); // the file free again as the window goes: still nothing written
            Assert.Equal(60, SettingsStore.Load(path).Video.Fps, "the old settings kept");
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// A change applied by itself that cannot be written says so with Save to try again (review 2026-11-14: it was left
    /// unapplied with nothing on screen), and a change that waited while the file was held applies once it can.
    /// </summary>
    [Test]
    public static void A_change_that_cannot_be_written_shows_save_and_applies_once_it_can() => LanguageTests.WithLanguage("en", () =>
    {
        string path = TempSettings();
        var sent = new List<string>();
        try
        {
            var vm = Seeded(path, sent);
            SettingsStore.Save(path, SettingsStore.Load(path));
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                vm.Fps = 30;
                vm.ApplyWaiting();
            }
            Assert.True(vm.SaveFailed && vm.ShowBar && vm.ApplyCommand.CanExecute(null), "the bar with Save to try again");
            Assert.Equal("The settings could not be saved. Try again", vm.Message, "and says so");
            vm.ApplyCommand.Execute(null);
            Assert.True(!vm.IsDirty && !vm.SaveFailed && SettingsStore.Load(path).Video.Fps == 30, "Save writes it");

            var held = Seeded(path, sent);
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                held.Fps = 24;
                held.HkSave = "Ctrl+F9";
                held.FlushLive(wait: true); // the key cannot be written: the frame rate's pause is not started meanwhile
            }
            Assert.True(held.SaveFailed && !held.ApplyDue, "both wait for Save");
            held.HkScreenshot = "Alt+F5";
            held.FlushLive(wait: true);
            Assert.True(!held.SaveFailed && held.ApplyDue, "the next live save works: the frame rate's pause starts again");
        }
        finally
        {
            File.Delete(path);
        }
    });

    [Test]
    public static void A_live_change_is_written_at_once_and_the_engine_told()
    {
        string path = TempSettings();
        var sent = new List<string>();
        try
        {
            var vm = Seeded(path, sent);
            vm.HkSave = "Ctrl+F8";
            Assert.True(!vm.IsDirty && vm.LiveDue && !vm.ShowBar, "no Save to press: it waits a moment for the next change");
            Assert.Equal("status busy", vm.StatusQuestion, "an update waits for it meanwhile");
            vm.FlushLive(wait: true);
            Assert.Equal("Ctrl+F8", SettingsStore.Load(path).Hotkeys.Save, "written");
            Assert.True(sent.SequenceEqual(["apply"]), "the engine told");
            Assert.True(!vm.IsDirty && !vm.LiveDue && !vm.AskBeforeClose() && !vm.ShowBar, "nothing to ask, no bar");
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// A change that builds the recorder again (it empties the replay) applies by itself once the changes pause: no bar
    /// and no Save meanwhile, then a short line that says what happened.
    /// </summary>
    [Test]
    public static void A_rebuild_change_applies_by_itself_after_a_pause() => LanguageTests.WithLanguage("en", () =>
    {
        string path = TempSettings();
        var sent = new List<string>();
        try
        {
            var vm = Changed(path, sent);
            vm.FlushLive(wait: true);
            Assert.True(vm.IsDirty && vm.ApplyDue && !vm.ShowBar && !vm.SaveFailed, "it waits its moment: no bar, no Save");
            Assert.True(!File.Exists(path) && sent.Count == 0, "nothing written yet");

            vm.HkSave = "Ctrl+F8";
            vm.FlushLive(wait: true);
            var disk = SettingsStore.Load(path);
            Assert.True(disk.Hotkeys.Save == "Ctrl+F8" && disk.Video.Fps == 60, "the key beside it written at once, the frame rate after its pause");
            Assert.True(vm.ApplyDue, "a new change starts the pause again (a slider dragged: built again once)");

            vm.ApplyWaiting();
            Assert.Equal(30, SettingsStore.Load(path).Video.Fps, "then written");
            Assert.True(!vm.IsDirty && !vm.ApplyDue, "nothing waiting any more");
            for (int wait = 0; wait < 40; wait++)
            {
                lock (sent)
                    if (sent.Count(c => c == "apply") >= 2)
                        break;
                Thread.Sleep(50); // the frame rate's "apply" is sent off the window's thread
            }
            lock (sent)
                Assert.True(sent.Count(c => c == "apply") == 2, "and the engine told (the key, then the frame rate)");

            vm.SayApplied(answered: true, recording: false, replay: true);
            Assert.True(vm.ShowBar && vm.Message == "Applied. Instant replay started fresh", vm.Message);
            vm.SayApplied(answered: true, recording: true, replay: true);
            Assert.Equal("Applies when the recording ends", vm.Message, "a recording runs: the engine waits for its end");
            vm.SayApplied(answered: true, recording: false, replay: false);
            Assert.Equal("Saved", vm.Message, "instant replay off: nothing restarted");
            vm.SayApplied(answered: false, recording: false, replay: true);
            Assert.Equal("Saved. It applies when Kairos starts", vm.Message, "no engine answered");
        }
        finally
        {
            File.Delete(path);
        }
    });

    /// <summary>
    /// What the engine writes while a rebuild change waits its pause (a mixer set up) stays once that change is written
    /// (audit 2026-11-28: the live save beside it took the engine's write as this window's own, and the Save after wrote over it).
    /// </summary>
    [Test]
    public static void The_engines_write_during_a_rebuilds_pause_is_kept()
    {
        string path = TempSettings();
        try
        {
            var vm = Changed(path);
            SettingsStore.Update(path, s => s.Audio.MixersSetUp.Add("X"));
            vm.HkSave = "Ctrl+F8";
            vm.FlushLive(wait: true);
            vm.ApplyWaiting();
            var disk = SettingsStore.Load(path);
            Assert.True(disk.Audio.MixersSetUp.Contains("X"), "the engine's mixer kept");
            Assert.True(disk.Video.Fps == 30 && disk.Hotkeys.Save == "Ctrl+F8", "and this window's changes written");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public static void A_failed_live_save_shows_the_bar_to_try_again() => LanguageTests.WithLanguage("en", () =>
    {
        string path = TempSettings();
        var sent = new List<string>();
        try
        {
            var vm = Seeded(path, sent);
            SettingsStore.Save(path, SettingsStore.Load(path));
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                vm.HkSave = "Ctrl+F8";
                vm.FlushLive(wait: true);
            }
            Assert.True(vm.IsDirty && vm.ShowBar && vm.SaveFailed, "the bar shows, with Save to try again");
            Assert.Equal("The settings could not be saved. Try again", vm.Message, "and says so");
            Assert.True(sent.Count == 0, "the engine is not told of a change it cannot read");
            vm.ApplyCommand.Execute(null);
            Assert.True(!vm.IsDirty && SettingsStore.Load(path).Hotkeys.Save == "Ctrl+F8", "Save writes it");
        }
        finally
        {
            File.Delete(path);
        }
    });

    [Test]
    public static void Closing_flushes_a_live_change_still_waiting()
    {
        string path = TempSettings();
        var sent = new List<string>();
        try
        {
            var vm = Seeded(path, sent);
            vm.HkScreenshot = "Alt+F5";
            vm.Stop();
            Assert.Equal("Alt+F5", SettingsStore.Load(path).Hotkeys.Screenshot, "written as the window went");
            Assert.True(sent.SequenceEqual(["apply"]), "and the engine told before the window's process ends");
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>Recording a phrase means Smart Save is wanted (it was the trap of new installs: on, then Save, first).</summary>
    [Test]
    public static void Recording_a_phrase_turns_smart_save_on()
    {
        string path = TempSettings();
        try
        {
            var vm = Seeded(path, change: s => s.Audio.Layout = AudioLayout.Separate);
            Assert.True(!vm.VoiceEnabled, "off at first");
            vm.VoiceRecordCommand.Execute(null);
            Assert.True(vm.VoiceEnabled && !vm.IsDirty, "on, at once");
            Assert.True(SettingsStore.Load(path).Voice.Enabled, "and written");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public static void Choosing_a_language_writes_it_and_opens_the_window_in_it() => LanguageTests.WithLanguage("en", () =>
    {
        string path = TempSettings();
        try
        {
            var vm = Seeded(path);
            int reopened = 0;
            vm.LanguageChanged += () => reopened++;
            vm.Language = "en";
            Assert.True(reopened == 0 && !File.Exists(path), "the same language: nothing");
            vm.Language = "de";
            Assert.True(reopened == 1 && Kairos.App.Text.Language == "de", "the window opens again in it");
            Assert.Equal("de", SettingsStore.Load(path).General.Language, "written at once");
        }
        finally
        {
            File.Delete(path);
        }
    });
}
