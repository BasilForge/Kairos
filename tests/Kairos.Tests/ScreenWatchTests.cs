using Kairos.Engine;

namespace Kairos.Tests;

/// <summary>The screen watch: a screen copy gone black is copied afresh, for as long as the pipeline records.</summary>
public static class ScreenWatchTests
{
    /// <summary>A screen whose looks say what <see cref="Black"/> says now; it ends after <see cref="Stop"/> waits.</summary>
    sealed class Fake
    {
        public bool Wgc, Lookable = true;
        public bool? Kept;
        public int Copies, Waited, Stop = 12;
        public Func<Fake, bool> Black = _ => false;
        public readonly List<string> Log = [];
        public readonly List<bool> Quiet = [];
        public readonly List<TimeSpan> Waits = [];

        public void Run() => ScreenWatch.Run(new ScreenWatchHooks(
            Gone: () => Waited > Stop,
            Lookable: () => Lookable,
            IsBlack: (way, quiet) =>
            {
                bool black = Black(this);
                Quiet.Add(quiet);
                Log.Add($"look {way}: {(black ? "black" : "picture")}");
                return Task.FromResult(black);
            },
            Wgc: () => Wgc,
            UseWgc: on =>
            {
                Wgc = on;
                Copies++;
                Log.Add(on ? "copy wgc" : "copy auto");
            },
            Keep: on => Kept = on,
            Delay: wait =>
            {
                Waits.Add(wait);
                Waited++;
                return Task.CompletedTask;
            },
            Info: line => Log.Add("info " + line),
            Warn: line => Log.Add("warn " + line))).GetAwaiter().GetResult();
    }

    [Test]
    public static void A_copy_stuck_black_is_copied_afresh_and_kept()
    {
        // The case seen in testing: black until the screen is copied again, the same way.
        var f = new Fake { Black = f => f.Copies == 0 };
        f.Run();
        Assert.Equal(false, f.Wgc, "back on Automatic");
        Assert.Equal(false, f.Kept, "Automatic kept");
        Assert.True(f.Log.Contains("info screen capture: Automatic shows the screen again: kept"), string.Join(" | ", f.Log));
        Assert.Equal(2, f.Copies, "copied the other way, then afresh: nothing more once it shows");
    }

    [Test]
    public static void A_way_that_stays_black_gives_way_to_the_other()
    {
        var f = new Fake { Black = f => !f.Wgc }; // DXGI copies black on this PC, Windows Graphics Capture shows it
        f.Run();
        Assert.Equal(true, f.Wgc, "Windows Graphics Capture");
        Assert.Equal(true, f.Kept, "kept for this run");
        Assert.Equal(3, f.Copies, "the other way, Automatic again, then the other way for good");
        Assert.True(f.Log.Count(l => l.StartsWith("warn", StringComparison.Ordinal)) == 1, "black once: later looks see the picture");
    }

    /// <summary>A black stretch met later (a fade) switches this build alone: later builds start with Automatic again.</summary>
    [Test]
    public static void A_way_gone_black_later_switches_this_build_alone()
    {
        var f = new Fake();
        f.Black = f => f.Waited >= 3 && !f.Wgc; // a picture at first, then Automatic black and Windows Graphics Capture showing
        f.Run();
        Assert.Equal(true, f.Wgc, "Windows Graphics Capture for this build");
        Assert.Equal(null, f.Kept, "not kept for the next builds");
        Assert.True(f.Log.Any(l => l.Contains("kept until the next build", StringComparison.Ordinal)), string.Join(" | ", f.Log));
    }

    [Test]
    public static void A_screen_black_both_ways_is_left_and_looked_at_less_often()
    {
        var f = new Fake { Black = _ => true, Stop = 40 }; // a screen asleep
        f.Run();
        Assert.Equal(null, f.Kept, "nothing kept");
        int rounds = f.Log.Count(l => l.Contains("black either way", StringComparison.Ordinal));
        Assert.True(rounds >= 3 && f.Log.Count(l => l == "copy auto") >= rounds, "each round back to Automatic: " + string.Join(" | ", f.Log));
        var gaps = f.Waits.Where(w => w != ScreenWatch.Settle).ToList();
        Assert.Equal(ScreenWatch.First, gaps[0], "the first look a few seconds after the build");
        Assert.True(gaps.Zip(gaps.Skip(1)).All(p => p.Second >= p.First) && gaps[^1] > ScreenWatch.Every * 4 && gaps.Max() <= ScreenWatch.MaxWait,
            "each round black both ways waits longer, up to the most: " + string.Join(", ", gaps));
    }

    [Test]
    public static void While_a_game_gives_the_picture_the_screen_is_not_looked_at()
    {
        var f = new Fake { Lookable = false, Black = _ => true };
        f.Run();
        Assert.Equal(0, f.Quiet.Count, "no look");
        Assert.Equal(0, f.Copies, "nothing copied again");
    }

    [Test]
    public static void Only_the_first_picture_is_written_down()
    {
        var f = new Fake();
        f.Run();
        Assert.True(f.Quiet.Count > 3 && !f.Quiet[0] && f.Quiet.Skip(1).All(q => q), "the first look logged, the watch's later ones quiet");
        Assert.Equal(0, f.Copies, "a picture: nothing copied again");
        Assert.True(f.Waits.Skip(1).All(w => w == ScreenWatch.Every), "a look every few seconds");
    }
}
