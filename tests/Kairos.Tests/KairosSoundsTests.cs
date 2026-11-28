using System.Diagnostics;
using System.Text.Json;
using System.Windows.Automation;
using System.Windows.Controls;
using Kairos.App;
using Kairos.Engine.Edit;
using Kairos.Engine.Share;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

/// <summary>Kairos's own sound effects: the files the script makes, their names, the library's Sound pane, and a sound kept in an edit by its name.</summary>
public static class KairosSoundsTests
{
    static readonly string One = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Share", "clip-h264.mp4");

    static LibraryPane Pane(EditorViewModel vm)
    {
        var pane = LibraryPanes.For(vm, LibraryTab.Sound);
        EditorUiTests.Shot(pane, 400, 700);
        return pane;
    }

    static string Names(LibraryPane pane) => string.Join(",", pane.Tiles.Select(AutomationProperties.GetName));

    static void Press(LibraryPane pane, string key)
    {
        var tile = pane.Tiles.Single(t => AutomationProperties.GetName(t) == Text.Get(key));
        tile.Command.Execute(tile.CommandParameter);
    }

    /// <summary>The shipped files are what tools\make-sounds.py writes, byte for byte, run after run.</summary>
    [Test]
    public static void The_script_writes_the_same_twenty_sounds_every_time()
    {
        string dir = Folder();
        try
        {
            var start = new ProcessStartInfo("python") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardError = true };
            start.ArgumentList.Add(EditorLayoutTests.SourceFile("..", "..", "tools", "make-sounds.py"));
            start.ArgumentList.Add(dir);
            string said;
            try
            {
                using var python = Process.Start(start)!;
                said = python.StandardError.ReadToEnd();
                Assert.True(python.WaitForExit(120_000), "the script ends");
                if (python.ExitCode != 0 && said.Contains("Python was not found", StringComparison.OrdinalIgnoreCase))
                {
                    Assert.Skip("python is only Windows's shortcut to the Store here");
                }
                Assert.Equal(0, python.ExitCode, said);
            }
            catch (System.ComponentModel.Win32Exception)
            {
                Assert.Skip("python is not on PATH");
            }
            Assert.Equal(string.Join(",", KairosSounds.All.Select(s => s.Name + ".wav").Order()),
                string.Join(",", Directory.GetFiles(dir).Select(Path.GetFileName).Order()), "twenty files, one per name");
            foreach (var (name, _) in KairosSounds.All)
                Assert.True(File.ReadAllBytes(KairosSounds.Path(name)).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(dir, name + ".wav"))),
                    $"{name}: the shipped file is the script's");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void Every_sound_is_short_never_clips_and_is_named_in_eight_languages()
    {
        TestFfmpeg.Load();
        Assert.Equal("whoosh,whoosh-low,pop,click,ding,hit,boom,riser,drop,scratch,camera,swipe,tick,error,success,laser,coin,glitch,rewind,heartbeat",
            string.Join(",", KairosSounds.All.Select(s => s.Name)), "the twenty, in the pane's order");
        foreach (var (name, _) in KairosSounds.All)
        {
            string path = KairosSounds.Path(name);
            Assert.True(File.Exists(path), $"{name}: beside the program, in sounds\\");
            byte[] wav = File.ReadAllBytes(path);
            // The plain 44-byte header Python's wave module writes.
            Assert.True(BitConverter.ToInt16(wav, 22) == 1 && BitConverter.ToInt32(wav, 24) == 48000 && BitConverter.ToInt16(wav, 34) == 16, $"{name}: one channel, 48 kHz, 16-bit");
            var samples = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(wav.AsSpan(44)).ToArray();
            double seconds = samples.Length / 48000.0;
            Assert.True(seconds is > 0.02 and < 3, $"{name}: {seconds:0.00} s, under three");
            int peak = samples.Max(s => Math.Abs((int)s));
            Assert.True(peak is > 26000 and < 29500, $"{name}: its loudest is {peak}, about 1 dB under full scale");
            Assert.True(samples[0] == 0 && samples[^1] == 0 && Math.Abs((int)samples[24]) < peak * 0.6 && Math.Abs((int)samples[^25]) < peak * 0.6,
                $"{name}: eased in and out, no click at its ends");
            Assert.Near(seconds, ClipTranscoder.SoundSeconds(path), 0.01, $"{name}: FFmpeg reads it");
            Assert.Equal(path, KairosSounds.Resolve(KairosSounds.File(name)), $"{name}: its name in an edit leads to its file");
        }
        Assert.Equal(@"kairos:sound/..\..\secret", KairosSounds.Resolve(@"kairos:sound/..\..\secret"), "a name that is not one of the twenty leads nowhere");
        Assert.Equal(@"C:\Music\tune.wav", KairosSounds.Resolve(@"C:\Music\tune.wav"), "a file of the user's is itself");

        Assert.Equal(8, Text.Languages.Count, "eight languages");
        foreach (var language in Text.Languages)
            LanguageTests.WithLanguage(language.Code, () =>
            {
                var words = KairosSounds.All.Select(s => Text.Get(s.Key)).ToList();
                Assert.True(words.All(w => w.Length is > 0 and <= 18 && w.Split(' ').Length <= 2 && !w.StartsWith("editor.", StringComparison.Ordinal))
                    && words.Distinct().Count() == 20, language.Code + ": twenty short names, each its own: " + string.Join(" | ", words));
                foreach (string key in new[] { "editor.lib.recorded", "editor.lib.none" })
                    Assert.True(Text.Get(key) is { Length: > 0 } word && word != key, $"{language.Code}: {key}");
            });
    }

    [Test]
    public static void A_sound_tile_puts_it_at_the_playhead_on_a_sound_track() => TestKit.OnSta(() => LanguageTests.WithLanguage("en", () =>
    {
        SectionStackTests.Theme();
        TestFfmpeg.Load();
        var vm = Video();
        var pane = Pane(vm);
        vm.PlayheadOutput = 4;
        Press(pane, "editor.sfx.pop");
        var pop = vm.Project.Items.OfType<SoundItem>().Single();
        Assert.True(pop is { Kind: SoundKind.Kairos, File: "kairos:sound/pop", Start: 4, From: 0, Level: 1 }, $"Kairos's pop from the playhead: {pop}");
        Assert.Near(0.12, pop.End - pop.Start, 0.005, "as long as its file");
        Assert.Near(0.12, pop.FileSeconds, 0.005, "its end cannot be dragged past the file's");
        var row = vm.Rows.Single(r => r.Items.Contains(pop.Id));
        Assert.Equal(TrackFamily.Sound, row.Family, "on a sound track");
        Assert.Equal("Pop", Layers.NameOf(pop), "the bar by the sound's name, not the file's");
        vm.Select(pop);
        Assert.Equal("Pop", vm.ChosenTrackName, "and so its page");

        Press(pane, "editor.sfx.ding");
        var ding = vm.Project.Items.OfType<SoundItem>().Single(s => s.Id != pop.Id);
        Assert.True(ding is { File: "kairos:sound/ding", Start: 4 } && !row.Items.Contains(ding.Id) && !vm.Rows.Single(r => r.Items.Contains(ding.Id)).Items.Contains(pop.Id),
            "another at the same time: a sound track of its own");
        vm.UndoCommand.Execute(null);
        Assert.Equal(pop.Id, vm.Project.Items.Single().Id, "one press, one step to undo");

        vm.PlayheadOutput = 29.5;
        Press(pane, "editor.sfx.boom");
        Assert.Near(30, vm.Project.Items.OfType<SoundItem>().Last().End, 1e-6, "near the edit's end: it stops with the edit");
    }));

    [Test]
    public static void A_kairos_sound_plays_and_exports_from_its_name()
    {
        TestFfmpeg.Load();
        string dir = Folder();
        try
        {
            var info = ClipTranscoder.Probe(One);
            double length = ClipTranscoder.SoundSeconds(KairosSounds.Path("ding"));
            Assert.True(info.Duration > 1.8, $"the fixture is long enough ({info.Duration:0.00} s)");
            var ding = new SoundItem(Guid.NewGuid(), 1, 1 + length, KairosSounds.File("ding")) { Kind = SoundKind.Kairos, FileSeconds = length };
            var p = (EditProject.For(One, info.Duration) with { Sound = new SoundLevels(0) }).With(ding);

            // The preview's mix of the added sounds.
            var sum = new float[48000 * 2 * 2];
            using (var mixer = new PlacedSoundMixer())
                mixer.Add(EditorPlayback.AddedSounds(p, 1), 0, sum);
            double Heard(double from, double to) => sum.AsSpan((int)(from * 48000) * 2, (int)((to - from) * 48000) * 2).ToArray().Max(Math.Abs) / 32768.0;
            Assert.True(Heard(0, 0.95) < 0.001 && Heard(1, 1.5) > 0.3, $"the preview plays it from its place: {Heard(0, 0.95):0.000} before, {Heard(1, 1.5):0.000} in it");

            // The saved clip: its mix is the ding alone (the clip's own sound is off).
            string saved = EditExportTests.Export(One, p, Path.Combine(dir, "ding.mp4")).Path;
            double Saved(double from, double to) => EditExportTests.Samples(saved, 0, from, to).Select(Math.Abs).DefaultIfEmpty().Max();
            Assert.True(Saved(0.1, 0.7) < 0.01 && Saved(0.9, 1.6) > 0.2, $"the saved clip has it there too: {Saved(0.1, 0.7):0.000} before, {Saved(0.9, 1.6):0.000} in it");

            // A draft keeps the name: the program's folder may be another one next time.
            string draft = JsonSerializer.Serialize(p, EditDraft.Options);
            Assert.True(draft.Contains("kairos:sound/ding", StringComparison.Ordinal) && !draft.Contains(".wav", StringComparison.OrdinalIgnoreCase)
                && !draft.Contains("sounds\\", StringComparison.OrdinalIgnoreCase), "the draft holds kairos:sound/ding, not a path");
            var back = (SoundItem)JsonSerializer.Deserialize<EditProject>(draft, EditDraft.Options)!.Items.Single();
            Assert.True(back is { Kind: SoundKind.Kairos, File: "kairos:sound/ding" }, $"and comes back so: {back}");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void The_sound_tabs_chips_show_kairos_this_pc_and_recorded() => TestKit.OnSta(() =>
    {
        SectionStackTests.Theme();
        foreach (string code in new[] { "en", "ar" })
            LanguageTests.WithLanguage(code, () =>
            {
                var vm = Video();
                var pane = Pane(vm);
                var chips = SectionStackTests.Under<RadioButton>(pane).ToList();
                Assert.Equal(string.Join(",", new[] { "app", "picker.thisPc", "editor.lib.recorded" }.Select(Text.Get)), string.Join(",", chips.Select(c => c.Content)),
                    $"{code}: Kairos, This PC, Recorded, and no All");
                Assert.True(chips[0].IsChecked == true, $"{code}: Kairos's own sounds show first");
                Assert.Equal(string.Join(",", KairosSounds.All.Select(s => Text.Get(s.Key))), Names(pane), $"{code}: a tile for each of the twenty");
                var none = SectionStackTests.Under<TextBlock>(pane).Single(t => t.Text == Text.Get("editor.lib.none"));
                Assert.True(none.Visibility == System.Windows.Visibility.Collapsed, $"{code}: nothing said while there are tiles");

                var box = SectionStackTests.Under<TextBox>(pane).Single();
                string heart = Text.Get("editor.sfx.heartbeat");
                box.Text = heart[..3];
                Assert.Equal(heart, Names(pane), $"{code}: found by the start of its name");
                box.Text = "";

                chips[1].IsChecked = true;
                var pick = pane.Tiles.Single();
                Assert.True(AutomationProperties.GetName(pick) == Text.Get("picker.addSound") && pick.Command == vm.PickCommand && Equals(pick.CommandParameter, PickKind.Sound),
                    $"{code}: This PC opens the picker for a sound");
                chips[2].IsChecked = true;
                Assert.True(pane.Tiles.Count == 0 && none.Visibility == System.Windows.Visibility.Visible, $"{code}: nothing recorded yet, and it says so");
                chips[0].IsChecked = true;
                Assert.Equal(20, pane.Tiles.Count, $"{code}: back to Kairos's");
            });
    });
}
