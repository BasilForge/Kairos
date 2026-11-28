using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Controls;
using Kairos.App;
using Kairos.Engine.Audio;
using Kairos.Engine.Edit;
using Kairos.Engine.Share;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

/// <summary>
/// A voice-over: the count before it, the take as a bar on its own track, the takes kept with the draft, and the WAV the
/// recorder writes. No test opens a microphone or plays a sound: a stand-in records.
/// </summary>
public static class MicRecorderTests
{
    /// <summary>A made-up clip file (only its path, length and time matter) in a folder of its own, with a drafts folder (never Kairos's own).</summary>
    static (string Dir, string Clip, string Drafts) Place()
    {
        string dir = Path.Combine(Path.GetTempPath(), "kairos-voice-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string clip = Path.Combine(dir, "a.mp4");
        File.WriteAllBytes(clip, new byte[1000]);
        return (dir, clip, Path.Combine(dir, "Drafts"));
    }

    /// <summary>
    /// Stands in for the microphone: no device. Its take is a second of silence; the test says how long it has recorded. As
    /// the real one, its file is whole (both lengths set) only once it is stopped.
    /// </summary>
    sealed class FakeMic(bool present = true, bool blocked = false) : IMicRecorder
    {
        public readonly List<string> Files = [];
        string? _file;
        WavWriter? _wav;

        public double Seconds { get; set; }
        public float Level => 0.5f;
        /// <summary>The device went away while it recorded (the test says when).</summary>
        public bool Ended { get; set; }

        public void Start(string file)
        {
            if (!present)
                throw new MicException(blocked, "no microphone");
            Files.Add(_file = file);
            (Seconds, Ended) = (0, false);
            _wav = new WavWriter(file, 48000, 1);
            _wav.Write(new byte[96000]);
        }

        public string? Stop()
        {
            _wav?.Dispose();
            _wav = null;
            (string? file, _file) = (_file, null);
            return file;
        }
    }

    /// <summary>The microphone opens at once, on the test's own thread (the editor opens it on another and waits for its answer).</summary>
    static EditorViewModel Vm(string clip, string drafts, IMicRecorder? mic) =>
        new(EditProject.For(clip, 30), isPicture: false, EditorMode.Library, 16 / 9.0, audioStreams: 3, mic: mic)
        {
            DraftFolder = drafts,
            MicOpens = open =>
            {
                open();
                return Task.CompletedTask;
            },
        };

    /// <summary>Record pressed and its count run down: the microphone records from the playhead.</summary>
    static void Record(EditorViewModel vm, double at)
    {
        vm.PlayheadOutput = at;
        vm.RecordVoiceCommand.Execute(null);
        for (int i = 0; i < 3; i++)
            vm.RecordTick();
    }

    /// <summary>A take of <paramref name="seconds"/> from <paramref name="at"/>, stopped by the button.</summary>
    static SoundItem Take(EditorViewModel vm, FakeMic mic, double at, double seconds)
    {
        var before = vm.Project.Items.Select(i => i.Id).ToHashSet();
        Record(vm, at);
        mic.Seconds = seconds;
        vm.RecordVoiceCommand.Execute(null);
        return vm.Project.Items.OfType<SoundItem>().Single(s => !before.Contains(s.Id));
    }

    [Test]
    public static void Recording_counts_down_then_plays_and_ends_at_stop_or_the_edits_end() => TestKit.OnSta(() =>
    {
        var (dir, clip, drafts) = Place();
        try
        {
            var mic = new FakeMic();
            var vm = Vm(clip, drafts, mic);
            var session = new EditorUiTests.FakeSession();
            using var playback = new EditorPlayback(vm, _ => { }, _ => { }, session);
            vm.KeyCommand("Space");
            double full = session.Volume;
            vm.KeyCommand("Space");
            Assert.True(full > 0 && !session.Playing, "paused; the edit's own level is known");

            vm.PlayheadOutput = 12;
            Assert.True(vm.RecordVoiceCommand.CanExecute(null), "a clip with a microphone can be spoken over");
            vm.RecordVoiceCommand.Execute(null);
            Assert.True(vm.RecordCount == 3 && vm.IsCountingIn && !vm.IsRecordingVoice && mic.Files.Count == 0 && !session.Playing, "pressed: 3, nothing recorded or played yet");
            vm.RecordTick();
            Assert.Equal(2, vm.RecordCount, "a second later");
            vm.RecordTick();
            Assert.Equal(1, vm.RecordCount, "and another");
            Assert.True(!vm.PrimaryCommand.CanExecute(null), "nothing is saved meanwhile");
            vm.RecordTick();
            Assert.True(vm.RecordCount == 0 && !vm.IsCountingIn && vm.IsRecordingVoice && mic.Files.Count == 1, "at 0 the microphone records");
            Assert.Equal(Path.Combine(EditDraft.TakesFolder(drafts, clip), "1.wav"), mic.Files[0], "into the draft's takes folder");
            Assert.True(session.Playing && Math.Abs(session.Starts[^1] - 12) < 1e-9, "and the edit plays from the playhead");
            Assert.Near(full * 0.2, session.Volume, 1e-9, "with its own sound at a fifth");

            // Stop ends it. The picture began to move 0.3 s after the microphone opened: the take begins there in its file.
            mic.Seconds = 0.3;
            session.Positions[^1](12.02);
            session.Positions[^1](14.5);
            mic.Seconds = 2.8;
            vm.RecordVoiceCommand.Execute(null);
            Assert.True(!vm.IsRecordingVoice && !session.Playing, "Stop: no longer recording, the edit stands still");
            Assert.Near(full, session.Volume, 1e-9, "its sound as loud as before");
            var first = vm.Project.Items.OfType<SoundItem>().Single();
            Assert.True(first is { Start: 12, From: 0.3, FileSeconds: 2.8 } && Math.Abs(first.End - 14.5) < 1e-9,
                $"its take is in the edit, what was said over a picture heard over that picture: {first}");

            // Pressed again during the count: called off, nothing recorded.
            vm.RecordVoiceCommand.Execute(null);
            vm.RecordTick();
            vm.RecordVoiceCommand.Execute(null);
            vm.RecordTick();
            Assert.True(vm.RecordCount == 0 && !vm.IsCountingIn && !vm.IsRecordingVoice && mic.Files.Count == 1 && vm.Project.Items.Count == 1, "the count called off");

            // The edit's end ends it too.
            vm.UndoCommand.Execute(null); // the first take out again: the clip alone plays
            Record(vm, 27);
            Assert.True(vm.IsRecordingVoice && session.Playing && mic.Files[^1].EndsWith("2.wav", StringComparison.Ordinal), "a second take, in a file of its own");
            session.Positions[^1](27.5);
            mic.Seconds = 3.4; // a little longer than the edit had left
            session.Positions[^1](30);
            session.End();
            Assert.True(!vm.IsRecordingVoice && !session.Playing, "the edit ended: so did the recording");
            var last = vm.Project.Items.OfType<SoundItem>().Single();
            Assert.True(last.Start == 27 && Math.Abs(last.End - 30) < 1e-9 && last.File == mic.Files[^1], $"and its take ends with the edit: {last}");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    });

    [Test]
    public static void A_take_lands_where_recording_began_as_a_voice_over_bar() => TestKit.OnSta(() => LanguageTests.WithLanguage("en", () =>
    {
        SectionStackTests.Theme();
        TestFfmpeg.Load();
        var (dir, clip, drafts) = Place();
        try
        {
            var mic = new FakeMic();
            var vm = Vm(clip, drafts, mic);
            int told = 0;
            vm.PropertyChanged += (_, e) => told += e.PropertyName == nameof(EditorViewModel.Takes) ? 1 : 0;
            Record(vm, 4);
            Assert.Equal(4.0, vm.RecordFrom, "where the bar grows from");
            vm.PlayheadOutput = 9; // the edit played on
            mic.Seconds = 5;
            vm.RecordVoiceCommand.Execute(null);
            var take = vm.Project.Items.OfType<SoundItem>().Single();
            Assert.True(take is { Kind: SoundKind.Voice, Start: 4, End: 9, From: 0, Level: 1, FileSeconds: 5 } && take.File == Path.Combine(EditDraft.TakesFolder(drafts, clip), "1.wav"),
                $"the take from where recording began, as long as it was: {take}");
            var row = vm.Rows.Single(r => r.Items.Contains(take.Id));
            Assert.True(row.Family == TrackFamily.Sound && row.Name == "Voice-over", $"on a sound track named Voice-over: {row.Name}");
            Assert.Equal("Voice-over 1", Layers.NameOf(take), "the bar by its number, never the file's path");
            Assert.True(told == 1 && vm.Takes.Count == 1, "the library is told of the new take");
            vm.UndoCommand.Execute(null);
            Assert.True(vm.Project.Items.Count == 0 && vm.Project.Tracks.Count == 0, "one step to undo");
            vm.RedoCommand.Execute(null);

            var later = Take(vm, mic, 20, 3);
            Assert.True(vm.Rows.Single(r => r.Items.Contains(take.Id)).Items.Contains(later.Id), "a later take: the same track");
            var over = Take(vm, mic, 6, 2);
            var second = vm.Rows.Single(r => r.Items.Contains(over.Id));
            Assert.True(!second.Items.Contains(take.Id) && second.Name == "Voice-over" && second.Family == TrackFamily.Sound, "one over another: a Voice-over track of its own");
            Assert.Near(30, Take(vm, mic, 29, 4).End, 1e-9, "near the edit's end: it stops with the edit");

            // The Sound tab: Record, and under Recorded this draft's takes; a press puts one at the playhead again.
            var pane = LibraryPanes.For(vm, LibraryTab.Sound);
            EditorUiTests.Shot(pane, 400, 700);
            var record = SectionStackTests.Under<Button>(pane).Single(b => AutomationProperties.GetName(b) == "Record voice-over");
            Assert.True(record.Command == vm.RecordVoiceCommand, "the pane's Record button");
            SectionStackTests.Under<RadioButton>(pane).Last().IsChecked = true;
            Assert.Equal("Voice-over 1,Voice-over 2,Voice-over 3,Voice-over 4", string.Join(",", pane.Tiles.Select(AutomationProperties.GetName)), "the takes under Recorded");
            int items = vm.Project.Items.Count;
            vm.PlayheadOutput = 12;
            pane.Tiles[1].Command.Execute(pane.Tiles[1].CommandParameter);
            var again = vm.Project.Items.OfType<SoundItem>().Single(s => s.Start == 12);
            Assert.True(vm.Project.Items.Count == items + 1 && again is { Kind: SoundKind.Voice, End: 13 } && again.File == later.File, $"the second take again, as long as its file: {again}");

            // The timeline while it records: a bar from where it began to the playhead, as high as a row's bar, whole inside what
            // shows and in the theme's rose from its top to its bottom. (Last here, on an edit of its own with no sound yet: a
            // timeline drawn with a take on it reads that take's file for its wave.)
            var other = Vm(clip, drafts, mic);
            Record(other, 4);
            other.PlayheadOutput = 9;
            var timeline = new EditTimeline(other);
            void Growing(int height, string where, Func<TimelineLayout, System.Windows.Rect, bool> placed)
            {
                var shot = EditorUiTests.Shot(timeline, 1100, height);
                var layout = timeline.Layout();
                Assert.True(timeline.TakeBox(layout) is { } growing && Math.Abs(growing.Left - layout.XOf(other.RecordFrom)) < 0.5 && Math.Abs(growing.Right - layout.XOf(other.PlayheadOutput)) < 0.5
                    && Math.Abs(growing.Height - (TimelineLayout.LayerRowHeight - 2 * TimelineLayout.RowPad)) < 0.5 && growing.Top >= layout.RowsTop
                    && growing.Bottom <= height - TimelineLayout.BottomPad + 0.5 && placed(layout, growing), $"the growing bar {where}: {timeline.TakeBox(layout)} in {height}");
                var bar = timeline.TakeBox(layout)!.Value;
                byte[] pixels = EditorUiTests.Pixels(shot);
                foreach (double y in new[] { bar.Top + 2, bar.Top + bar.Height / 2, bar.Bottom - 2 })
                {
                    int at = ((int)y * 1100 + (int)(bar.Left + bar.Width / 2)) * 4;
                    Assert.True(pixels[at + 2] > 200 && pixels[at + 1] is > 100 and < 180 && pixels[at] is > 130 and < 200, $"{where}: drawn in the theme's rose at {y:0}: {pixels[at + 2]},{pixels[at + 1]},{pixels[at]}");
                }
            }
            static double RowsEnd(TimelineLayout l) => l.RowTop(l.Rows.Count - 1) + l.RowHeightOf(l.Rows.Count - 1);
            Growing(320, "with room under the rows, under the last one", (l, bar) => bar.Top >= RowsEnd(l));
            // The editor's timeline is full of rows (the video row takes the room the others leave): just above its bottom edge.
            Growing((int)(TimelineLayout.RulerHeight + TimelineLayout.VideoRowHeight + TimelineLayout.BottomPad), "in a timeline its rows fill", (l, bar) => bar.Top < RowsEnd(l));
            mic.Seconds = 5;
            other.RecordVoiceCommand.Execute(null);
            Assert.True(timeline.TakeBox(timeline.Layout()) == null && other.Project.Items.Count == 1, "stopped: the growing bar is gone, its take is in the edit");

            // The next take grows on the Voice-over track's own row.
            timeline.SoundPeaks[other.Project.Items.OfType<SoundItem>().Single().File] = []; // as if read: no file is opened for its wave
            Record(other, 12);
            other.PlayheadOutput = 15;
            Growing(320, "on the Voice-over track's row", (l, bar) => l.Rows[l.RowAt(bar.Top + bar.Height / 2)] is { Family: TrackFamily.Sound, Name: "Voice-over" });
            mic.Seconds = 3;
            other.RecordVoiceCommand.Execute(null);
        }
        finally
        {
            Directory.Delete(dir, true);
        }

        Assert.Equal(8, Text.Languages.Count, "eight languages");
        foreach (var language in Text.Languages)
            LanguageTests.WithLanguage(language.Code, () =>
            {
                foreach (string key in new[] { "editor.voice.track", "editor.voice.record", "editor.voice.noMic", "editor.voice.blocked" })
                    Assert.True(Text.Get(key) is { Length: > 0 and <= 40 } word && word != key, $"{language.Code}: {key}");
            });
    }));

    [Test]
    public static void No_microphone_says_so_and_adds_nothing() => TestKit.OnSta(() => LanguageTests.WithLanguage("en", () =>
    {
        var (dir, clip, drafts) = Place();
        try
        {
            foreach (bool blocked in new[] { false, true })
            {
                var vm = Vm(clip, drafts, new FakeMic(present: false, blocked));
                bool played = false;
                vm.PlayRequested += play => played |= play;
                Record(vm, 3);
                Assert.True(!vm.IsRecordingVoice && !vm.IsCountingIn && !played, "nothing records and nothing plays");
                Assert.True(vm.Project.IsUnchanged && vm.Project.Items.Count == 0 && vm.Takes.Count == 0, "nothing is added");
                Assert.True(vm.HasCaptionsNote, "a note says why");
                Assert.Equal(blocked ? "Windows is blocking the microphone" : "No microphone found", vm.CaptionsStatus, "in a few words");
                vm.DismissCaptionsNote();
                Assert.True(!vm.HasCaptionsNote && vm.RecordVoiceCommand.CanExecute(null), "and Record can be pressed again");
            }
            Assert.True(!Vm(clip, drafts, null).RecordVoiceCommand.CanExecute(null), "no recorder: no recording");
            var picture = new EditorViewModel(EditProject.For(clip, 0), isPicture: true, EditorMode.Library, 2, audioStreams: 0, mic: new FakeMic());
            Assert.True(!picture.RecordVoiceCommand.CanExecute(null), "a screenshot has no time to speak over");
            Assert.True(new MicRecorder(() => null).Stop() == null, "the real recorder, never started: nothing to stop, no device asked for");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }));

    /// <summary>
    /// A microphone slow to open (a Bluetooth headset changing its profile takes seconds) is opened off the window's thread:
    /// the count's last number shows meanwhile, a second press calls it off, and one that does not open says so.
    /// </summary>
    [Test]
    public static void A_slow_microphone_does_not_hold_the_window_and_a_failure_says_so() => TestKit.OnSta(() => LanguageTests.WithLanguage("en", () =>
    {
        var (dir, clip, drafts) = Place();
        var mic = new FakeMic();
        try
        {
            // The opening is handed over, and answers when the test says.
            int asks = 0;
            Action open = () => { };
            var answer = new TaskCompletionSource();
            var vm = new EditorViewModel(EditProject.For(clip, 30), isPicture: false, EditorMode.Library, 16 / 9.0, audioStreams: 3, mic: mic)
            {
                DraftFolder = drafts,
                MicOpens = start =>
                {
                    asks++;
                    (open, answer) = (start, new TaskCompletionSource());
                    return answer.Task;
                },
            };
            bool played = false;
            vm.PlayRequested += play => played |= play;

            Record(vm, 3); // comes back at once: the device is not opened on the caller's thread
            Assert.True(asks == 1 && mic.Files.Count == 0, "the opening is handed over: the caller is not held");
            Assert.True(vm.IsCountingIn && vm.RecordCount == 1 && !vm.IsRecordingVoice && !played, "meanwhile the count shows its last number; nothing records or plays");
            vm.RecordTick();
            Assert.Equal(1, asks, "asked once, however long it takes");
            open();
            answer.SetResult();
            Assert.True(vm.IsRecordingVoice && !vm.IsCountingIn && played && vm.RecordFrom == 3, "it answered: recording, and the edit plays");
            mic.Seconds = 2;
            vm.RecordVoiceCommand.Execute(null);
            Assert.Equal(1, vm.Project.Items.Count, "its take lands");

            // Pressed again while it opens: called off. The device answering afterwards records nothing.
            Record(vm, 8);
            vm.RecordVoiceCommand.Execute(null);
            Assert.True(!vm.IsCountingIn && !vm.RecordVoiceCommand.CanExecute(null), "called off; Record waits until the device has answered");
            open();
            answer.SetResult();
            Assert.True(!vm.IsRecordingVoice && vm.Project.Items.Count == 1 && !File.Exists(mic.Files[^1]) && vm.Takes.Count == 1, "it answered too late: nothing records, no file is left");
            Assert.True(vm.RecordVoiceCommand.CanExecute(null), "and Record can be pressed again");

            // It does not open after the wait: the note says so and nothing is added.
            Record(vm, 8);
            Assert.True(vm.IsCountingIn && !vm.HasCaptionsNote, "waiting for it");
            answer.SetException(new MicException(false, "the microphone did not open"));
            Assert.True(!vm.IsRecordingVoice && !vm.IsCountingIn && vm.Project.Items.Count == 1 && vm.Takes.Count == 1, "nothing records, nothing is added");
            Assert.Equal("No microphone found", vm.CaptionsStatus, "and the note says why");
            Assert.True(vm.RecordVoiceCommand.CanExecute(null), "Record can be pressed again");
        }
        finally
        {
            mic.Stop();
            Directory.Delete(dir, true);
        }
    }));

    /// <summary>The microphone went away mid-take (unplugged, its headset off): the recording ends there and says so.</summary>
    [Test]
    public static void A_microphone_gone_mid_take_ends_the_recording_and_says_so() => TestKit.OnSta(() => LanguageTests.WithLanguage("en", () =>
    {
        var (dir, clip, drafts) = Place();
        var mic = new FakeMic();
        try
        {
            var vm = Vm(clip, drafts, mic);
            bool playing = false;
            vm.PlayRequested += play => playing = play;
            Record(vm, 4);
            mic.Seconds = 1.5;
            vm.RecordTick();
            Assert.True(vm.IsRecordingVoice && playing && !vm.HasCaptionsNote, "recording");
            mic.Ended = true;
            vm.RecordTick();
            Assert.True(!vm.IsRecordingVoice && !playing, "the recorder ended by itself: the editor stops recording and playing");
            var take = vm.Project.Items.OfType<SoundItem>().Single();
            Assert.True(take is { Start: 4, End: 5.5, FileSeconds: 1.5, Kind: SoundKind.Voice }, $"what was recorded until then lands: {take}");
            Assert.True(vm.HasCaptionsNote && vm.CaptionsStatus == "No microphone found", $"and the note says the microphone is gone: {vm.CaptionsStatus}");
        }
        finally
        {
            mic.Stop();
            Directory.Delete(dir, true);
        }
    }));

    [Test]
    public static void A_draft_gone_takes_its_takes() => TestKit.OnSta(() =>
    {
        var (dir, clip, drafts) = Place();
        try
        {
            var mic = new FakeMic();
            var vm = Vm(clip, drafts, mic);
            Take(vm, mic, 2, 3);
            vm.SaveDraft();
            string takes = EditDraft.TakesFolder(drafts, clip), take = Path.Combine(takes, "1.wav");
            Assert.Equal(Path.Combine(drafts, "Voice", Path.GetFileNameWithoutExtension(Directory.GetFiles(drafts).Single())), takes, "beside the drafts, under its draft's name");
            Assert.True(File.Exists(take), "the take is kept there");

            // Undone to the clip as it was: no draft, but the take can still be redone while the editor is open.
            vm.UndoCommand.Execute(null);
            vm.SaveDraft();
            Assert.True(Directory.GetFiles(drafts).Length == 0 && File.Exists(take), "no draft, the take still there for a redo");
            vm.RedoCommand.Execute(null);
            vm.FlushDraft(); // the editor closing with the take in the edit
            Assert.True(Directory.GetFiles(drafts).Length == 1 && File.Exists(take), "closed: the draft and its take stay");

            // Start over: the draft goes, and its takes with it.
            var again = Vm(clip, drafts, mic);
            again.LookForDraft();
            Assert.True(again.HasDraft && again.Takes.Count == 1, "opened again: the draft is offered, its take listed");
            again.DropDraftCommand.Execute(null);
            Assert.True(Directory.GetFiles(drafts).Length == 0 && !Directory.Exists(takes), "the draft dropped: its takes gone");

            // Closed with the take undone: nothing to come back to, so the take goes.
            Take(again, mic, 5, 2);
            again.UndoCommand.Execute(null);
            again.FlushDraft();
            Assert.True(Directory.GetFiles(drafts).Length == 0 && !Directory.Exists(takes), "closed with no draft: its takes gone");

            // Saved: the draft and its takes go.
            Take(again, mic, 5, 2);
            again.SaveDraft();
            Assert.True(Directory.GetFiles(drafts).Length == 1 && Directory.Exists(takes), "a take again, drafted");
            again.BeginSaving(replace: false, () => { });
            again.FinishSaving();
            Assert.True(Directory.GetFiles(drafts).Length == 0 && !Directory.Exists(takes), "saved: nothing to come back to");

            // The oldest draft let go for newer ones takes its takes.
            Take(again, mic, 5, 2);
            again.EndSaving();
            again.SaveDraft();
            File.SetLastWriteTimeUtc(Directory.GetFiles(drafts).Single(), DateTime.UtcNow.AddDays(-1));
            for (int i = 0; i < EditDraft.Kept; i++)
            {
                string other = Path.Combine(dir, $"other{i}.mp4");
                File.WriteAllBytes(other, new byte[10 + i]);
                EditDraft.Save(drafts, other, EditProject.For(other, 30).SplitAt(5));
            }
            Assert.True(Directory.GetFiles(drafts).Length == EditDraft.Kept && EditDraft.Load(drafts, clip, 30) == null && !Directory.Exists(takes),
                "the oldest draft went, and its takes");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    });

    /// <summary>The window closed (its X, not Back) while a take records: the take is in the draft and its file is whole.</summary>
    [Test]
    public static void Closing_while_recording_lands_the_take_in_the_draft() => TestKit.OnSta(() =>
    {
        var (dir, clip, drafts) = Place();
        var mic = new FakeMic();
        try
        {
            var vm = Vm(clip, drafts, mic);
            Record(vm, 2);
            mic.Seconds = 60;
            vm.FlushDraft(); // what the window's Closing (both its ways out) and the editor's Close call
            Assert.True(!vm.IsRecordingVoice, "the microphone is let go");
            Assert.Equal(96000, BitConverter.ToInt32(File.ReadAllBytes(mic.Files[0]), 40), "the take's file is closed, its lengths set");
            var kept = EditDraft.Load(drafts, clip, 30)?.Items.OfType<SoundItem>().SingleOrDefault();
            Assert.True(kept is { Start: 2, End: 30, Kind: SoundKind.Voice } && kept.File == mic.Files[0], $"and the take is in the saved draft: {kept}");
            Assert.True(File.Exists(mic.Files[0]), "its file kept with the draft");

            // Closed during the count: nothing was recorded, nothing is kept.
            var counting = Vm(clip, Path.Combine(dir, "Other"), mic);
            counting.RecordVoiceCommand.Execute(null);
            counting.FlushDraft();
            Assert.True(!counting.IsCountingIn && mic.Files.Count == 1 && counting.Project.IsUnchanged, "the count is called off");
        }
        finally
        {
            mic.Stop();
            Directory.Delete(dir, true);
        }
    });

    [Test]
    public static void The_wav_writer_writes_what_it_was_given()
    {
        TestFfmpeg.Load();
        string dir = Path.Combine(Path.GetTempPath(), "kairos-voice-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            // A tenth of a second of a 440 Hz tone, handed over in two pieces as the microphone's packets are.
            var samples = new short[4800];
            for (int i = 0; i < samples.Length; i++)
                samples[i] = (short)Math.Round(Math.Sin(2 * Math.PI * 440 * i / 48000) * 12000);
            var given = MemoryMarshal.AsBytes(samples.AsSpan());
            string file = Path.Combine(dir, "take.wav");
            using (var wav = new WavWriter(file, 48000, 1))
            {
                wav.Write(given[..3000]);
                wav.Write(given[3000..]);
                Assert.Equal(4800L, wav.Frames, "every frame counted");
            }
            byte[] got = File.ReadAllBytes(file);
            string Word(int at) => System.Text.Encoding.ASCII.GetString(got, at, 4);
            Assert.Equal(44 + 9600, got.Length, "the 44-byte header, then the samples");
            Assert.True(Word(0) == "RIFF" && Word(8) == "WAVE" && Word(12) == "fmt " && Word(36) == "data", "RIFF, WAVE, fmt and data");
            Assert.True(BitConverter.ToInt32(got, 4) == 36 + 9600 && BitConverter.ToInt32(got, 40) == 9600, "both lengths set when it closed");
            Assert.True(BitConverter.ToInt32(got, 16) == 16 && BitConverter.ToInt16(got, 20) == 1 && BitConverter.ToInt16(got, 22) == 1 && BitConverter.ToInt32(got, 24) == 48000
                && BitConverter.ToInt32(got, 28) == 96000 && BitConverter.ToInt16(got, 32) == 2 && BitConverter.ToInt16(got, 34) == 16, "plain PCM: one channel, 48 kHz, 16-bit");
            Assert.True(got.AsSpan(44).SequenceEqual(given), "the samples as they were given");
            Assert.Near(0.1, ClipTranscoder.SoundSeconds(file), 0.001, "FFmpeg reads it as long as it is");

            string stereo = Path.Combine(dir, "stereo.wav");
            using (var wav = new WavWriter(stereo, 44100, 2))
                Assert.Equal(0L, wav.Frames, "nothing given yet");
            got = File.ReadAllBytes(stereo);
            Assert.True(got.Length == 44 && BitConverter.ToInt16(got, 22) == 2 && BitConverter.ToInt32(got, 24) == 44100 && BitConverter.ToInt32(got, 28) == 176400
                && BitConverter.ToInt16(got, 32) == 4 && BitConverter.ToInt32(got, 4) == 36 && BitConverter.ToInt32(got, 40) == 0, "an empty one is a whole header and no samples");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
