using Kairos.Engine.Captions;

namespace Kairos.Tests;

/// <summary>Every model loops on sound that is not speech: what it wrote is cut back before it becomes a line.</summary>
public static class CaptionGuardTests
{
    [Test]
    public static void A_letter_held_forever_is_cut()
    {
        Assert.Equal("نووو", CaptionGuard.Text("نووووووووو"), "a long no");
        Assert.Equal("ههه", CaptionGuard.Text("ههههههه"), "a laugh stays a laugh");
        Assert.Equal("Haaa", CaptionGuard.Text("Haaaaaaaa"), "in any script");
        Assert.Equal("yeees", CaptionGuard.Text("yeees"), "a short run is how people write");
        Assert.Equal("100000 points", CaptionGuard.Text("100000 points"), "a number keeps its zeros");
    }

    [Test]
    public static void A_phrase_said_again_and_again_is_kept_twice()
    {
        Assert.Equal("اتصلت بنا. اتصلت بنا.", CaptionGuard.Text(string.Concat(Enumerable.Repeat("اتصلت بنا. ", 40))), "the same sentence forty times");
        Assert.Equal("no no no", CaptionGuard.Text("no no no"), "a word said three times is speech");
        Assert.Equal("push left push left", CaptionGuard.Text("push left push left"), "said twice is said twice");
        Assert.Equal("go go go push left, push left, now", CaptionGuard.Text("go go go push left, push left, Push left push left now"), "only the loop goes");
    }

    [Test]
    public static void Bracket_runs_are_not_speech()
    {
        Assert.Equal("", CaptionGuard.Text("((((((("), "nothing was said");
        Assert.Equal("", CaptionGuard.Text(" ... "), "nor here");
        Assert.Equal("ok.", CaptionGuard.Text("ok."), "a real line is left alone");
    }

    [Test]
    public static void Words_are_cut_the_same_way_and_keep_their_times()
    {
        CaptionWord[] words =
        [
            new(0, 1, "Haaaaaaaa"), new(1, 2, "((((("), new(2, 3, "push"), new(3, 4, "left"), new(4, 5, "push"), new(5, 6, "left"),
            new(6, 7, "push"), new(7, 8, "left"), new(8, 9, "now"),
        ];
        var kept = CaptionGuard.Words(words);
        Assert.Equal("Haaa push left push left now", string.Join(" ", kept.Select(w => w.Text)), "held letters cut, brackets and the loop dropped");
        Assert.Equal("0-1,2-3,3-4,4-5,5-6,8-9", string.Join(",", kept.Select(w => $"{w.Start}-{w.End}")), "each word that stays keeps its time");
    }
}
