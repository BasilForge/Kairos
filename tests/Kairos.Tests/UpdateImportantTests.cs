using Kairos.App;
using Kairos.Engine.Updates;
using Kairos.Settings;
using Kairos.Ui;

namespace Kairos.Tests;

/// <summary>
/// An update marked important in its release notes: downloaded in the background and put in at the next start, its card
/// over the window saying so.
/// </summary>
public static class UpdateImportantTests
{
    static readonly DateTime T0 = new(2026, 10, 20, 12, 0, 0, DateTimeKind.Utc);

    const string Notes = """
        <!-- important -->
        <!-- summary.ar: إصلاح الشاشة السوداء في بعض الألعاب | التسجيل أخف على الجهاز -->
        Kairos 1.2: fixes from your reports.

        - Black screen fix: some games recorded black in Games mode.
        - Lighter recording: less GPU work while the replay runs.
        - Smoother scrubbing.
        - Fourth line.
        """;

    [Test]
    public static void The_notes_say_whether_an_update_is_important_and_what_it_brings()
    {
        Assert.True(UpdateNotes.IsImportant(Notes), "marked");
        Assert.True(!UpdateNotes.IsImportant("- Smoother scrubbing."), "not marked");
        Assert.True(!UpdateNotes.IsImportant(null), "no notes");
        Assert.Equal("إصلاح الشاشة السوداء في بعض الألعاب|التسجيل أخف على الجهاز", string.Join("|", UpdateNotes.Summary(Notes, "ar")),
            "the release's own lines in the user's language");
        Assert.Equal("Black screen fix|Lighter recording|Smoother scrubbing", string.Join("|", UpdateNotes.Summary(Notes, "de")),
            "no lines in that language: the first three points, up to their colon");
        Assert.Equal(0, UpdateNotes.Summary(null, "en").Count, "no notes, no lines");
    }

    [Test]
    public static void Kairos_says_it_was_updated_once_after_an_update()
    {
        Assert.True(UpdateRules.JustUpdated(lastRun: "1.1.0", current: "1.2.0"), "a newer version runs");
        Assert.True(!UpdateRules.JustUpdated(lastRun: "1.2.0", current: "1.2.0"), "the same one");
        Assert.True(!UpdateRules.JustUpdated(lastRun: null, current: "1.2.0"), "a first install is not an update");
        Assert.True(UpdateRules.JustUpdated(lastRun: null, current: "1.1.0", hadSettings: true), "1.0.x kept no version: its settings say it ran");
    }

    [Test]
    public static void An_update_never_goes_in_over_a_game_or_a_clip_being_written()
    {
        Assert.Equal(UpdateState.WaitingForGame, UpdateRules.WhenDownloaded(recording: false, windowBusy: false, gaming: true), "a game in front");
        Assert.Equal(UpdateState.WaitingForRecording, UpdateRules.WhenDownloaded(recording: true, windowBusy: false, gaming: true), "a recording first");
        Assert.Equal(UpdateState.Ready, UpdateRules.WhenDownloaded(recording: false, windowBusy: false, gaming: false), "nothing under way");
    }

    [Test]
    public static void An_important_update_that_failed_at_a_start_is_not_put_in_at_every_start()
    {
        string dir = Folder();
        File.WriteAllText(Path.Combine(dir, "update-important.txt.tried"), "1.2.0");
        var service = new UpdateService(new FakeUpdater("1.2.0", Notes), Path.Combine(dir, "update-seen.txt"), localSource: false);
        service.Check(T0, "en").GetAwaiter().GetResult();
        Assert.Equal(null, UpdateService.PendingImportant(dir, pendingVersion: "1.2.0"), "tried once at a start: it waits for Update now");
        Assert.True(service.Status is { Important: true, State: UpdateState.Available }, "still offered");
        UpdateService.ForgetImportant(dir);
        Directory.Delete(dir, recursive: true);
    }

    sealed class FakeUpdater(string version, string? notes) : IUpdater
    {
        public int Downloads { get; private set; }
        public bool Failing { get; set; }
        public Task<UpdateFound?> Check() => Task.FromResult<UpdateFound?>(new UpdateFound(version, notes));
        public Task Download(Action<int> progress, CancellationToken ct)
        {
            Downloads++;
            if (Failing)
                throw new System.Net.Http.HttpRequestException("offline");
            progress(100);
            return Task.CompletedTask;
        }
        public void ApplyAndExit(string[] restartArgs) { }
    }

    [Test]
    public static void An_important_update_downloads_quietly_and_waits_for_the_next_start()
    {
        string dir = Folder();
        var updater = new FakeUpdater("1.2.0", Notes);
        var service = new UpdateService(updater, Path.Combine(dir, "update-seen.txt"), localSource: false);
        service.Check(T0, "ar").GetAwaiter().GetResult();
        Assert.True(service.Status is { Important: true, State: UpdateState.Available }, "found, important");
        Assert.Equal(2, service.Status!.Summary!.Count, "its lines for the card");
        Assert.True(service.RemindDue(), "shown");
        service.Reminded();
        Assert.True(!service.RemindDue(), "once while Kairos runs, like a usual one");
        Assert.Equal(1, updater.Downloads, "downloaded by itself with the check");
        service.Check(T0.AddHours(1), "ar").GetAwaiter().GetResult();
        Assert.Equal(1, updater.Downloads, "once");
        Assert.Equal(UpdateState.Available, service.Status!.State, "still offered (Update now restarts into it)");
        Assert.True(!service.Settle(recording: false, windowBusy: false), "never put in mid-session by itself");
        Assert.Equal("1.2.0", UpdateService.PendingImportant(dir, pendingVersion: "1.2.0"), "put in at the next start");
        Assert.Equal(null, UpdateService.PendingImportant(dir, pendingVersion: null), "nothing waiting: nothing to put in");

        service.Download().GetAwaiter().GetResult();
        Assert.Equal(1, updater.Downloads, "Update now uses what was downloaded");
        Assert.True(service.Settle(recording: false, windowBusy: false), "and goes in when nothing is under way");
        Directory.Delete(dir, recursive: true);
    }

    /// <summary>Check now ends its look once it found the important update: the quiet download goes on by itself.</summary>
    [Test]
    public static void Check_now_is_over_while_an_important_update_still_downloads()
    {
        string dir = Folder();
        var gate = new TaskCompletionSource();
        var service = new UpdateService(new SlowUpdater("1.2.0", Notes, gate.Task), Path.Combine(dir, "update-seen.txt"), localSource: false);
        Assert.True(service.Fetching.IsCompleted, "nothing downloading before a look");
        var look = service.Check(T0, "en");
        Assert.True(look.Wait(2000), "the look ends while the download runs");
        Assert.True(service.Look is { Done: 1, Last: LookResult.Found, Running: false }, "Check now says found");
        Assert.True(!service.Fetching.IsCompleted, "the download is what a start after early ends still waits for");
        gate.SetResult();
        Assert.True(service.Fetching.Wait(2000), "done once the download is");
        service.Download().GetAwaiter().GetResult();
        Assert.Equal("1.2.0", UpdateService.PendingImportant(dir, pendingVersion: "1.2.0"), "the download finished by itself");
        UpdateService.ForgetImportant(dir);
        Directory.Delete(dir, recursive: true);
    }

    /// <summary>A build that is not installed (the developer's, the tests'): the note is never acted on, nor moved aside.</summary>
    [Test]
    public static void An_important_note_is_never_acted_on_outside_an_install()
    {
        string dir = Folder(), note = Path.Combine(dir, "update-important.txt");
        File.WriteAllText(note, "1.3.0");
        Assert.True(!UpdateService.ApplyPendingImportant(dir, []), "not installed: nothing put in, Velopack untouched");
        Assert.True(File.Exists(note), "and the note stays for the installed one");
        UpdateService.ForgetImportant(dir);
        Directory.Delete(dir, recursive: true);
    }

    sealed class SlowUpdater(string version, string? notes, Task download) : IUpdater
    {
        public Task<UpdateFound?> Check() => Task.FromResult<UpdateFound?>(new UpdateFound(version, notes));
        public Task Download(Action<int> progress, CancellationToken ct) => download;
        public void ApplyAndExit(string[] restartArgs) { }
    }

    [Test]
    public static void A_failed_background_download_waits_for_the_next_check()
    {
        string dir = Folder();
        var updater = new FakeUpdater("1.2.0", Notes) { Failing = true };
        var service = new UpdateService(updater, Path.Combine(dir, "update-seen.txt"), localSource: false);
        service.Check(T0, "en").GetAwaiter().GetResult();
        Assert.Equal(1, updater.Downloads, "tried with the check, not on every tick");
        Assert.Equal(null, UpdateService.PendingImportant(dir, pendingVersion: "1.2.0"), "nothing noted for the next start");
        updater.Failing = false;
        service.Check(T0.AddDays(1), "en").GetAwaiter().GetResult();
        Assert.Equal(2, updater.Downloads, "the next day's check tries again");
        Assert.Equal("1.2.0", UpdateService.PendingImportant(dir, pendingVersion: "1.2.0"), "and notes it");
        Directory.Delete(dir, recursive: true);
    }

    [Test]
    public static void A_usual_update_waits_for_the_user_as_before()
    {
        string dir = Folder();
        var service = new UpdateService(new FakeUpdater("1.1.1", "- Smoother scrubbing."), Path.Combine(dir, "update-seen.txt"), localSource: false);
        service.Check(T0, "en").GetAwaiter().GetResult();
        Assert.True(service.Status is { Important: false }, "not important");
        Assert.True(service.RemindDue(), "shown once");
        service.Reminded();
        Assert.True(!service.RemindDue(), "not again");
        Assert.Equal(null, UpdateService.PendingImportant(dir, pendingVersion: "1.1.1"), "never put in by itself");
        Directory.Delete(dir, recursive: true);
    }

    /// <summary>A new update: its card over the window until Update or X (owner, 2026-11-26); the Status page stays as it is.</summary>
    [Test]
    public static void A_new_update_shows_its_card_over_the_window_until_it_is_answered()
    {
        Text.Language = "en";
        var vm = new SettingsViewModel();
        vm.SeedSettings(new AppSettings());
        var found = new UpdateStatus("1.2.0", UpdateState.Available, 0, "https://example.org", Important: true, Summary: ["Black screen fix", "Lighter recording"]);
        void Engine(UpdateStatus update) => vm.SeedStatus(new StatusDto(null, null, null, false, false, "1.1.0", Update: update));
        Engine(found);
        Assert.True(vm.UpdatePopupVisible && !vm.UpdateBarVisible, "its card, not the slim bar too");
        Assert.True(vm.UpdateImportant, "says it is important");
        Assert.Equal("Black screen fix|Lighter recording", string.Join("|", vm.UpdateSummary), "its lines");

        vm.DismissUpdateCommand.Execute(null);
        Assert.True(!vm.UpdatePopupVisible && !vm.UpdateBarVisible, "X: gone at once, nothing in its place");
        Engine(found);
        Assert.True(!vm.UpdatePopupVisible, "a status asked before the engine heard the X does not bring it back");
        Engine(found with { Dismissed = true });
        Assert.True(!vm.UpdatePopupVisible && !vm.UpdateBarVisible, "kept closed by the engine");

        vm.CheckUpdatesNowCommand.Execute(null);
        Engine(found);
        Assert.True(vm.UpdatePopupVisible, "Check now: its card again");
        Engine(found with { State = UpdateState.Downloading, Percent = 40 });
        Assert.True(!vm.UpdatePopupVisible && vm.UpdateBarVisible, "Update pressed: the slim bar says how it goes");
    }

    [Test]
    public static void The_tray_offers_the_update_first_and_its_icon_says_so()
    {
        Assert.True(TrayController.MenuKey(TrayState.Active, false, 30, false, false, "en", update: "1.2.0")
                    != TrayController.MenuKey(TrayState.Active, false, 30, false, false, "en"), "the menu is made again when an update comes");
    }
}
