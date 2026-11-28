using System.Windows;
using Kairos.Engine.Captions;
using Kairos.Engine.Edit;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

/// <summary>Two people talking at once: both lines show, one above the other, and a third waits for a row.</summary>
public static class CaptionStackTests
{
    const double Margin = Captions.BottomMargin, Height = 0.08;

    static readonly Guid Group = Guid.NewGuid();

    /// <summary>A caption line on the bottom row, as ToItems places it.</summary>
    static TextItem Line(double start, double end, string text = "push left", string source = "Microphone") =>
        new(Guid.NewGuid(), start, end, text, new Rect(0.4, 1 - Margin - Height, 0.2, Height), "#FFFFFF", 0.05, TextEffect.Box, "segoe", Group) { Source = source };

    static double Bottom(TextItem line) => line.Box.Bottom;

    [Test]
    public static void Lines_alone_stay_on_the_bottom_row()
    {
        TextItem a = Line(1, 2), b = Line(2, 3), c = Line(5, 6);
        var stacked = Captions.Stack([a, b, c], Margin);
        Assert.True(stacked.SequenceEqual([a, b, c]), "one after another: nothing changes");
    }

    /// <summary>A chip pressed in the panel never costs a line: what the making would leave out stays as it was.</summary>
    [Test]
    public static void Placing_lines_again_leaves_none_out()
    {
        TextItem a = Line(1, 3), b = Line(1.1, 3.2), c = Line(1.2, 3.3); // c would wait until 3: 0.3 s of it left
        Assert.Equal(2, Captions.Stack([a, b, c], Margin).Count, "at the making the third is left out");
        var kept = Captions.Stack([a, b, c], Margin, keep: true);
        Assert.Equal(3, kept.Count, "placed again, it stays");
        Assert.True(kept.Single(l => l.Id == c.Id) == c, "as it was");
    }

    [Test]
    public static void A_line_over_another_goes_one_row_up()
    {
        TextItem a = Line(1, 4), b = Line(2, 5, source: "Game");
        var stacked = Captions.Stack([a, b], Margin);
        Assert.Equal(a, stacked[0], "the first stays as it is");
        Assert.Near(a.Box.Top - Captions.RowGap, Bottom(stacked[1]), 1e-9, "the second sits above it, a gap between");
        Assert.True(stacked[1].Start == 2 && stacked[1].End == 5 && stacked[1].Box.X == b.Box.X && stacked[1].Box.Height == Height, "at its own time, in its own shape");
        var next = Captions.Stack([a, b, Line(4.5, 6)], Margin)[2];
        Assert.Near(1 - Margin, Bottom(next), 1e-9, "the bottom row is free again: the next line takes it");
    }

    [Test]
    public static void A_third_line_waits_for_a_row()
    {
        TextItem a = Line(1, 4), b = Line(2, 6, source: "Game");
        var c = Line(3, 7, "one two", "Discord") with { WordStarts = [0, 2] };
        var stacked = Captions.Stack([a, b, c], Margin);
        Assert.True(stacked[2].Start == 4 && stacked[2].End == 7, "it starts when the first of them ends");
        Assert.Near(1 - Margin, Bottom(stacked[2]), 1e-9, "on the row that got free");
        Assert.Equal("0 1", string.Join(" ", stacked[2].WordStarts!), "its words keep the moment they are said");
        var late = Captions.Stack([a, b, Line(3, 4.3, source: "Discord")], Margin);
        Assert.Equal(2, late.Count, $"with under {Captions.MinShown} s left to show it is left out");
    }

    [Test]
    public static void A_line_the_user_moved_is_left_alone()
    {
        var moved = Line(1, 4) with { Box = new Rect(0.1, 0.2, 0.2, Height) };
        TextItem b = Line(2, 5, source: "Game");
        var stacked = Captions.Stack([moved, b], Margin);
        Assert.Equal(moved, stacked[0], "where the user put it");
        Assert.Equal(b, stacked[1], "and it takes no row: the next line is on the bottom one");
    }

    [Test]
    public static void Lines_come_out_in_time_order_whatever_order_they_came_in()
    {
        TextItem a = Line(1, 4), b = Line(2, 5, source: "Game");
        var stacked = Captions.Stack([b, a], Margin);
        Assert.True(stacked[0].Id == a.Id && Bottom(stacked[1]) < Bottom(stacked[0]), "the earlier line keeps the bottom row");
    }

    /// <summary>Stands in for the listening: the microphone and the game talk over each other.</summary>
    sealed class Maker(int times = 1) : ICaptionMaker
    {
        public bool Ready(string language) => true;
        public long DownloadBytes(string language) => 0;
        public Task Download(string language, IProgress<double> progress, CancellationToken ct) => Task.CompletedTask;
        public Task<IReadOnlyList<Caption>> Listen(string clip, IReadOnlyList<int> streams, string language, IProgress<double> progress, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<Caption>>(
            [
                .. Enumerable.Range(0, times).SelectMany(i => new[]
                    {
                        new Caption(1 + i * 6, 4 + i * 6, $"enemy spotted {i}") { Source = "Game" },
                        new Caption(2 + i * 6, 5 + i * 6, $"push left {i}") { Source = "Microphone" },
                    })
                    .Where(line => streams.Contains(line.Source == "Game" ? 1 : 3)),
            ]);
    }

    [Test]
    public static void Turning_a_source_off_lets_lines_come_down()
    {
        Kairos.App.Text.Language = "en";
        var vm = new EditorViewModel(EditProject.For(@"C:\Clips\a.mp4", 30), false, EditorMode.Library, aspect: 16 / 9.0, 4, new Maker(),
            Kairos.Engine.Audio.TrackLayout.Of(["Mix", "Game", "Discord", "Microphone"], 4));
        vm.CaptionsCommand.Execute(null);
        vm.IntroStartCommand.Execute(null);
        TextItem Mic() => vm.Project.Items.OfType<TextItem>().Single(line => line.Source == "Microphone");
        TextItem Game() => vm.Project.Items.OfType<TextItem>().Single(line => line.Source == "Game");
        Assert.Near(1 - Margin, Bottom(Game()), 1e-9, "the game talks first: the bottom row");
        Assert.Near(Game().Box.Top - Captions.RowGap, Bottom(Mic()), 1e-9, "the microphone over it: one row up");
        vm.ToggleSourceCommand.Execute(vm.CaptionSources.Single(chip => chip.Key == "Game"));
        Assert.Near(1 - Margin, Bottom(Mic()), 1e-9, "the game's line gone: back on the bottom row");
        vm.ToggleSourceCommand.Execute(vm.CaptionSources.Single(chip => chip.Key == "Game"));
        Assert.Near(Game().Box.Top - Captions.RowGap, Bottom(Mic()), 1e-9, "the game's line back: up again");
        vm.UndoCommand.Execute(null);
        Assert.Near(1 - Margin, Bottom(Mic()), 1e-9, "each of them one step to undo");
    }

    /// <summary>However often two people talk over each other, their lines share two tracks of the timeline: one a row.</summary>
    [Test]
    public static void Lines_said_over_each_other_share_two_tracks()
    {
        Kairos.App.Text.Language = "en";
        var vm = new EditorViewModel(EditProject.For(@"C:\Clips\a.mp4", 30), false, EditorMode.Library, aspect: 16 / 9.0, 4, new Maker(times: 4),
            Kairos.Engine.Audio.TrackLayout.Of(["Mix", "Game", "Discord", "Microphone"], 4));
        vm.CaptionsCommand.Execute(null);
        vm.IntroStartCommand.Execute(null);
        List<TextItem> Lines() => [.. vm.Project.Items.OfType<TextItem>()];
        Assert.Equal(8, Lines().Count, "four times each");
        Assert.Equal(2, Lines().Select(line => line.Track).Distinct().Count(), "the bottom row's lines on one track, the upper row's on another");
        Assert.True(Lines().GroupBy(line => line.Track).All(track => track.Select(Bottom).Distinct().Count() == 1), "a track is a row");
        vm.ToggleSourceCommand.Execute(vm.CaptionSources.Single(chip => chip.Key == "Game"));
        vm.ToggleSourceCommand.Execute(vm.CaptionSources.Single(chip => chip.Key == "Game"));
        Assert.Equal(2, Lines().Select(line => line.Track).Distinct().Count(), "turned off and on again: two tracks still");
        Assert.Equal(2, vm.Project.Tracks.Count, "and none left empty");
    }
}
