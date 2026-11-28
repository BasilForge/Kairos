using System.Text.Json;
using System.Text.Json.Nodes;
using Kairos.Engine.Audio;
using Kairos.Engine.Captions;
using Kairos.Engine.Edit;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

/// <summary>
/// The editor's side of captions heard track by track: every line remembers its track, a track's lines are turned off
/// and on in one place, and a track not heard yet is listened to alone and added.
/// </summary>
public static class CaptionSourceEditTests
{
    const int GameStream = 1, MicStream = 3, SharedStream = 5;

    static TrackLayout Layout => TrackLayout.Of(["Mix", "Game", "Discord", "Microphone", "Other sounds", "Shared"], 6);

    /// <summary>Stands in for the listening: what each track says, and which tracks it was asked for each time.</summary>
    sealed class Maker : ICaptionMaker
    {
        public readonly List<string> Listens = [];
        /// <summary>The engine and the models are on this PC (false: a download is asked for).</summary>
        public bool Here = true;
        public int Downloads;
        /// <summary>The game's track also holds a line taken for one of its characters.</summary>
        public bool Characters;
        /// <summary>More lines than the usual four.</summary>
        public (int Stream, Caption Line)[] Also = [];
        readonly (int Stream, Caption Line)[] _said =
        [
            (MicStream, new Caption(1, 2, "push left") { Source = "Microphone" }),
            (GameStream, new Caption(3, 4, "enemy spotted") { Source = "Game" }),
            (MicStream, new Caption(5, 6, "he is one shot") { Source = "Microphone" }),
            (SharedStream, new Caption(7, 8, "what a film") { Source = "Shared" }),
        ];

        public bool Ready(string language) => Here;
        public long DownloadBytes(string language) => Here ? 0 : 5 * 1024 * 1024;

        public Task Download(string language, IProgress<double> progress, CancellationToken ct)
        {
            Downloads++;
            Here = true;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<Caption>> Listen(string clip, IReadOnlyList<int> streams, string language, IProgress<double> progress, CancellationToken ct)
        {
            Listens.Add(string.Join(",", streams));
            var said = Characters ? [.. _said, (GameStream, new Caption(9, 10, "squad eliminated") { Source = CaptionSource.Characters })] : _said;
            return Task.FromResult<IReadOnlyList<Caption>>([.. said.Concat(Also).Where(s => streams.Contains(s.Stream)).Select(s => s.Line).OrderBy(line => line.Start)]);
        }
    }

    static EditorViewModel Editor(Maker maker)
    {
        Kairos.App.Text.Language = "en";
        return new(EditProject.For(@"C:\Clips\a.mp4", 30), false, EditorMode.Library, aspect: 16 / 9.0, 6, maker, Layout);
    }

    static void Make(EditorViewModel vm)
    {
        vm.CaptionsCommand.Execute(null);
        if (vm.AsksToStart)
            vm.IntroStartCommand.Execute(null);
        else
        {
            vm.MakeAgainCommand.Execute(null);
            vm.RecaptionCommand.Execute(null);
        }
    }

    static List<TextItem> Shown(EditorViewModel vm) => [.. vm.Project.Items.OfType<TextItem>().OrderBy(i => i.Start)];

    static CaptionSourceChip Chip(EditorViewModel vm, string key) => vm.CaptionSources.Single(c => c.Key == key);

    static string Chips(EditorViewModel vm) => string.Join(" ", vm.CaptionSources.Where(c => c.Shown).Select(c => $"{c.Key}:{(c.IsOn ? "on" : "off")}:{c.Count}"));

    [Test]
    public static void Lines_remember_their_source()
    {
        var vm = Editor(new Maker());
        Make(vm);
        Assert.Equal("push left=Microphone|enemy spotted=Game|he is one shot=Microphone", string.Join("|", Shown(vm).Select(i => $"{i.Text}={i.Source}")),
            "each line with its track");
        Assert.Equal("Game,Game.Characters,Discord,Microphone", string.Join(",", vm.Project.HeardSources), "the tracks listened to, also the one that said nothing");
        Assert.Equal("Game:on:1 Discord:on:0 Microphone:on:2 Other:off:0 Shared:off:0", Chips(vm), "each track with its count of lines");
        Assert.True(Chip(vm, "Discord").Heard && !Chip(vm, "Shared").Heard, "Shared was not heard");
        Assert.True(Chip(vm, "Microphone").Text.Contains('2') && Chip(vm, "Microphone").Name == "Microphone" && Chip(vm, "Microphone").Glyph == "microphone",
            "named and drawn as the sound tracks are");
    }

    [Test]
    public static void A_source_is_turned_off_and_on_in_one_step()
    {
        var vm = Editor(new Maker());
        Make(vm);
        vm.Apply(vm.Project.With(Shown(vm).Single(i => i.Source == "Game") with { Text = "enemy here" }));
        vm.ToggleSourceCommand.Execute(Chip(vm, "Game"));
        Assert.True(Shown(vm).Count == 2 && Shown(vm).All(i => i.Source == "Microphone"), "the game's lines are off the video");
        Assert.Equal("enemy here", string.Join("|", vm.Project.OffCaptions.Select(i => i.Text)), "kept aside, as they were");
        Assert.Equal("Game:off:1", Chips(vm).Split(' ')[0], "its chip is off and still counts them");
        vm.UndoCommand.Execute(null);
        Assert.True(Shown(vm).Count == 3 && vm.Project.OffCaptions.Count == 0 && Chip(vm, "Game").IsOn, "one undo brings them back");
        vm.ToggleSourceCommand.Execute(Chip(vm, "Game"));
        vm.ToggleSourceCommand.Execute(Chip(vm, "Game"));
        Assert.Equal("push left|enemy here|he is one shot", string.Join("|", Shown(vm).Select(i => i.Text)), "on again, with the change made to it");
        Assert.True(vm.Project.OffCaptions.Count == 0 && Chip(vm, "Game").IsOn, "nothing left aside");
    }

    [Test]
    public static void Chips_before_the_first_run_follow_the_defaults()
    {
        var maker = new Maker();
        var vm = Editor(maker);
        Assert.Equal("Game:on:0 Discord:on:0 Microphone:on:0 Other:off:0 Shared:off:0", Chips(vm), "the browser's tracks start off");
        Assert.True(vm.CaptionSources.All(c => !c.Heard), "nothing heard yet");
        vm.ToggleSourceCommand.Execute(Chip(vm, "Shared"));
        vm.ToggleSourceCommand.Execute(Chip(vm, "Discord"));
        Assert.True(Chip(vm, "Shared").IsOn && !Chip(vm, "Discord").IsOn && maker.Listens.Count == 0 && vm.Project.IsUnchanged, "a choice, nothing heard or changed");
        Make(vm);
        Assert.Equal("1,3,5", string.Join("|", maker.Listens), "the run hears the tracks that are on");
        Assert.Equal("Game,Game.Characters,Microphone,Shared", string.Join(",", vm.Project.HeardSources), "and remembers them");
    }

    [Test]
    public static void A_source_never_heard_is_listened_to_alone_and_added()
    {
        var maker = new Maker();
        var vm = Editor(maker);
        Make(vm);
        var red = vm.Project;
        foreach (var line in Shown(vm))
            red = red.With(line with { ColorHex = "#FF0000", Text = line.Text == "push left" ? "push right" : line.Text });
        vm.Apply(red);
        var group = Shown(vm)[0].Group;
        vm.ToggleSourceCommand.Execute(Chip(vm, "Shared"));
        Assert.True(vm.SourceTask.IsCompletedSuccessfully, "listened");
        Assert.Equal("1,2,3|5", string.Join("|", maker.Listens), "that track alone");
        var added = Shown(vm).Single(i => i.Source == "Shared");
        Assert.True(added.Text == "what a film" && added.Group == group && added.ColorHex == "#FF0000", "its line joins the captions, looking as they do");
        Assert.Equal("push right", Shown(vm)[0].Text, "the others keep their changes");
        Assert.Equal("Shared:on:1", Chips(vm).Split(' ')[^1], "heard and on");
        Assert.True(vm.Project.HeardSources.Contains("Shared"), "remembered as heard");
        vm.UndoCommand.Execute(null);
        Assert.True(Shown(vm).Count == 3 && !vm.Project.HeardSources.Contains("Shared") && !Chip(vm, "Shared").Heard, "one undo takes its lines away");
    }

    [Test]
    public static void An_older_draft_opens_as_it_was()
    {
        var vm = Editor(new Maker());
        Make(vm);
        vm.ToggleSourceCommand.Execute(Chip(vm, "Game"));
        string saved = JsonSerializer.Serialize(vm.Project, EditDraft.Options);
        var back = JsonSerializer.Deserialize<EditProject>(saved, EditDraft.Options)!;
        Assert.Equal("enemy spotted=Game", string.Join("|", back.OffCaptions.Select(i => $"{i.Text}={i.Source}")), "the lines turned off come back");
        Assert.Equal("Game,Game.Characters,Discord,Microphone", string.Join(",", back.HeardSources), "and the tracks heard");
        Assert.True(back.Items.OfType<TextItem>().All(i => i.Source == "Microphone"), "each line with its track");

        var older = JsonNode.Parse(saved)!.AsObject();
        older.Remove("offCaptions");
        older.Remove("heardSources");
        foreach (var item in older["items"]!.AsArray())
            item!.AsObject().Remove("source");
        var old = JsonSerializer.Deserialize<EditProject>(older.ToJsonString(), EditDraft.Options)!;
        Assert.True(old.Items.OfType<TextItem>().Count() == 2 && old.Items.OfType<TextItem>().All(i => i.Source == null), "a draft from before: its captions as they were");
        Assert.True(old.OffCaptions.Count == 0 && old.HeardSources.Count == 0, "and nothing aside");
    }

    [Test]
    public static void Making_them_again_clears_the_turned_off_lines_too()
    {
        var maker = new Maker();
        var vm = Editor(maker);
        Make(vm);
        vm.ToggleSourceCommand.Execute(Chip(vm, "Game"));
        Make(vm);
        Assert.Equal("1,2,3|2,3", string.Join("|", maker.Listens), "the tracks that are on are heard again");
        Assert.True(vm.Project.OffCaptions.Count == 0 && Shown(vm).Count == 2, "the old lines are gone, the ones aside too");
        Assert.Equal("Game:off:0", Chips(vm).Split(' ')[0], "the game was not heard this time");
        Assert.True(!Chip(vm, "Game").Heard, "so its chip says");
    }

    /// <summary>Whisper's repeat of a line is joined to it; the same words from another track are another person's line.</summary>
    [Test]
    public static void A_repeat_is_joined_only_within_its_track()
    {
        var items = Captions.ToItems(
            [
                new Caption(1, 2, "go go") { Source = "Microphone" },
                new Caption(2.2, 3, "go go") { Source = "Game" },
                new Caption(2.5, 3.5, "Go, go!") { Source = "Microphone" },
            ],
            text => new System.Windows.Size(text.Length * 0.015, 0.08), "#FFFFFF", 0.05, TextEffect.Box, "segoe");
        Assert.Equal("Microphone 1-3.5|Game 2.2-3", string.Join("|", items.Select(i => FormattableString.Invariant($"{i.Source} {i.Start:0.#}-{i.End:0.#}"))),
            "the microphone's repeat stays up as one line; the game's is its own");
    }

    [Test]
    public static void The_button_opens_the_sources_when_captions_exist()
    {
        var vm = Editor(new Maker());
        vm.CaptionsCommand.Execute(null);
        Assert.True(vm.ShowingIntro && vm.AsksToStart && !vm.CaptionsMade, "nothing made yet: the panel asks to start");
        vm.IntroStartCommand.Execute(null);
        vm.CaptionsCommand.Execute(null);
        Assert.True(vm.ShowingIntro && !vm.AskingRecaption && !vm.AsksToStart && vm.CaptionsMade, "captions there: the panel with their tracks, and no question");
        vm.MakeAgainCommand.Execute(null);
        Assert.True(!vm.ShowingIntro && vm.AskingRecaption, "Make again asks first");
        vm.KeepCaptionsCommand.Execute(null);
        Assert.True(!vm.AskingRecaption && !vm.ShowingIntro && Shown(vm).Count == 3, "kept");
        vm.ToggleSourceCommand.Execute(Chip(vm, "Game"));
        vm.ToggleSourceCommand.Execute(Chip(vm, "Microphone"));
        vm.CaptionsCommand.Execute(null);
        Assert.True(vm.CaptionsMade && !vm.AsksToStart, "every line turned off: they are still made");
    }

    [Test]
    public static void A_track_not_heard_is_listened_to_from_the_panel()
    {
        var maker = new Maker();
        var vm = Editor(maker);
        Make(vm);
        vm.CaptionsCommand.Execute(null);
        vm.ToggleSourceCommand.Execute(Chip(vm, "Shared"));
        Assert.True(!vm.ShowingIntro, "the panel closes: the run shows how far it is, as every run does");
        Assert.Equal("1,2,3|5", string.Join("|", maker.Listens), "that track alone");
    }

    /// <summary>A download is only ever started by the button that names its size.</summary>
    [Test]
    public static void No_track_is_heard_before_a_download_is_agreed()
    {
        var maker = new Maker();
        var vm = Editor(maker);
        Make(vm);
        maker.Here = false; // the model was removed since, or a language with a model of its own was chosen
        vm.CaptionsCommand.Execute(null);
        Assert.True(!vm.ToggleSourceCommand.CanExecute(Chip(vm, "Shared")), "a track not heard yet would download unasked");
        Assert.True(vm.ToggleSourceCommand.CanExecute(Chip(vm, "Game")), "a heard track's lines still turn off and on");
        vm.MakeAgainCommand.Execute(null);
        vm.RecaptionCommand.Execute(null);
        Assert.True(vm.ShowingIntro && vm.AsksToStart && vm.NeedsDownload && maker.Downloads == 0, "making them again asks for the download first");
        vm.IntroStartCommand.Execute(null);
        Assert.True(maker.Downloads == 1 && maker.Listens.Count == 2, "agreed: downloaded, then heard");
    }

    [Test]
    public static void A_game_line_is_marked_in_the_editor_only()
    {
        var vm = Editor(new Maker());
        Make(vm);
        TextItem game = Shown(vm).Single(i => i.Source == "Game"), mic = Shown(vm).First(i => i.Source == "Microphone");
        Assert.Equal("game-controller", EditTimeline.BarGlyph(game), "the game's icon on its bar");
        Assert.Equal("closed-captioning", EditTimeline.BarGlyph(mic), "the captions' icon on the others");
        vm.Select(game);
        Assert.Equal("From the game", vm.WordsSource, "said under its words");
        vm.Select(mic);
        Assert.Equal("Microphone", vm.WordsSource, "the others by their track's name");
        var typed = new TextItem(Guid.NewGuid(), 9, 10, "GG", new System.Windows.Rect(0.4, 0.4, 0.2, 0.1), "#FFFFFF", 0.06, TextEffect.Box);
        vm.Apply(vm.Project.With(typed));
        vm.Select(typed);
        Assert.Equal("", vm.WordsSource, "a typed text has none");
    }

    /// <summary>
    /// A game line taken for one of the game's characters is kept, under a chip of its own that starts off: a player's
    /// line taken by mistake is one press away, and nothing is thrown away.
    /// </summary>
    [Test]
    public static void The_games_characters_start_turned_off_under_their_own_chip()
    {
        var maker = new Maker { Characters = true };
        var vm = Editor(maker);
        Assert.True(!Chips(vm).Contains("Characters"), "before anything is heard there is no such chip");
        Make(vm);
        Assert.Equal("push left|enemy spotted|he is one shot", string.Join("|", Shown(vm).Select(i => i.Text)), "the character's line is not on the video");
        Assert.Equal("squad eliminated", string.Join("|", vm.Project.OffCaptions.Select(i => i.Text)), "kept aside");
        Assert.Equal("Game:on:1 Discord:on:0 Microphone:on:2 Other:off:0 Shared:off:0 Game.Characters:off:1", Chips(vm), "under its own chip, off");
        var chip = Chip(vm, CaptionSource.Characters);
        Assert.True(chip.Heard && chip.Name == "Game characters" && chip.Glyph == "game-controller", "heard with the game, named and drawn as its own");
        Assert.True(vm.Project.OffCaptions[0].Group == Shown(vm)[0].Group, "one set of captions: restyled with the rest");
        vm.ToggleSourceCommand.Execute(chip);
        Assert.True(Shown(vm).Count == 4 && vm.Project.OffCaptions.Count == 0 && chip.IsOn, "one press shows it");
        Assert.Equal("1,2,3", string.Join("|", maker.Listens), "without listening again");
        vm.Select(Shown(vm).Single(i => i.Source == CaptionSource.Characters));
        Assert.Equal("From the game", vm.WordsSource, "marked as the game's");
        Make(vm);
        Assert.Equal("1,2,3|1,2,3", string.Join("|", maker.Listens), "made again: the game's track is heard once, not once more for its characters");
        Assert.True(Shown(vm).Count == 4 && Chip(vm, CaptionSource.Characters).IsOn, "the chip was on: its lines stay on");
    }

    [Test]
    public static void A_game_without_character_lines_shows_no_such_chip()
    {
        var maker = new Maker();
        var vm = Editor(maker);
        Make(vm);
        Assert.True(!Chips(vm).Contains("Characters"), "nothing was taken for a character");
        Assert.True(vm.Project.HeardSources.Contains(CaptionSource.Characters), "heard all the same, with the game");
        maker.Characters = true;
        Make(vm);
        Assert.Equal("squad eliminated", string.Join("|", vm.Project.OffCaptions.Select(i => i.Text)), "a chip never seen was never turned on: made again, a character's line stays aside");
    }

    /// <summary>Turning a voice on never deletes another voice's line, however little of it would show.</summary>
    [Test]
    public static void A_chip_pressed_never_deletes_a_line()
    {
        var maker = new Maker
        {
            Also =
            [
                (2, new Caption(1.1, 2.2, "on me") { Source = "Discord" }),
                (GameStream, new Caption(0.5, 2, "squad eliminated") { Source = CaptionSource.Characters }),
            ],
        };
        var vm = Editor(maker);
        Make(vm);
        Assert.True(Shown(vm).Any(i => i.Text == "on me"), "shown above the microphone's line");
        vm.ToggleSourceCommand.Execute(Chip(vm, CaptionSource.Characters));
        Assert.True(Shown(vm).Any(i => i.Text == "squad eliminated"), "the character's line is on");
        Assert.True(Shown(vm).Any(i => i.Text == "on me"), "and nobody's line was deleted for it");
    }

    /// <summary>Lines that were off while the captions were restyled come back looking like the rest.</summary>
    [Test]
    public static void Lines_turned_on_again_look_like_the_captions_shown()
    {
        var vm = Editor(new Maker { Characters = true });
        Make(vm); // the captions shown are all chosen: a change restyles them
        vm.TextColor = "#FFD400";
        vm.TextSize = Shown(vm)[0].SizeRel * 1.5;
        vm.ToggleSourceCommand.Execute(Chip(vm, CaptionSource.Characters));
        var back = Shown(vm).Single(i => i.Source == CaptionSource.Characters);
        var other = Shown(vm).First(i => i.Source != CaptionSource.Characters);
        Assert.Equal(other.ColorHex, back.ColorHex, "the colour chosen while it was off");
        Assert.Near(other.SizeRel, back.SizeRel, 1e-9, "and the size");
        Assert.Near(other.Box.Height, back.Box.Height, 1e-6, "its box fits the new size");
        Assert.Near(other.Box.Bottom, back.Box.Bottom, 1e-6, "standing on the captions' row");
    }

    /// <summary>The picture's shape changed while a track was off: its lines come back where the others now are.</summary>
    [Test]
    public static void Lines_turned_off_move_with_the_frame()
    {
        var vm = Editor(new Maker());
        Make(vm);
        vm.ToggleSourceCommand.Execute(Chip(vm, "Game"));
        var tall = EditorViewModel.Remap(vm.Project, new FrameLayout(FrameKind.Blur), 16 / 9.0, FrameLayout.Aspect);
        static double Middle(TextItem line) => line.Box.Y + line.Box.Height / 2;
        Assert.True(Math.Abs(Middle(tall.Items.OfType<TextItem>().First()) - Middle(vm.Project.Items.OfType<TextItem>().First())) > 0.01, "the lines shown moved");
        Assert.Near(Middle(tall.Items.OfType<TextItem>().First()), Middle(tall.OffCaptions[0]), 1e-6, "the line aside moved with them");
    }
}
