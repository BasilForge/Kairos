using Kairos.Engine.Captions;

namespace Kairos.Tests;

/// <summary>What each model is given: pieces of speech short enough to hear at once, each with its language.</summary>
public static class CaptionPieceTests
{
    static string Pieces(params (double, double)[] regions) =>
        string.Join(" ", SpeechPieces.From(regions).Select(p => FormattableString.Invariant($"{p.Start:0.#}-{p.End:0.#}")));

    static Dictionary<string, float> Chances(params (string Code, float Chance)[] chances) => chances.ToDictionary(c => c.Code, c => c.Chance);

    [Test]
    public static void Close_parts_join_into_one_piece()
    {
        Assert.Equal("0-4", Pieces((0, 2), (2.5, 4)), "a short pause: one sentence");
        Assert.Equal("0-2 3.5-4", Pieces((0, 2), (3.5, 4)), "a longer pause: two");
        Assert.Equal("", Pieces(), "nothing said");
    }

    [Test]
    public static void A_piece_is_never_longer_than_25_seconds()
    {
        Assert.Equal("0-25 25-50 50-60", Pieces((0, 60)), "a long part is cut");
        Assert.Equal("0-20 20.5-30", Pieces((0, 20), (20.5, 30)), "joined they would be 30 s");
    }

    [Test]
    public static void The_language_is_chosen_among_a_few()
    {
        string Candidates(string chosen, string ui, string? dominant = null) => string.Join(",", CaptionLanguage.Candidates(chosen, ui, dominant));
        Assert.Equal("ar,en", Candidates("ar", "en"), "the chosen language, and English");
        Assert.Equal("ar,en", Candidates("auto", "ar"), "detected: Kairos's own language");
        Assert.Equal("en", Candidates("en", "ar"), "English alone: nothing to guess");
        Assert.Equal("en,fr", Candidates("auto", "en", "fr"), "detected: what the clip mostly speaks joins");
        Assert.Equal("ru,en", Candidates("ru", "ar", "fr"), "a chosen language is not overruled");
        Assert.Equal("pt,en", Candidates("auto", "pt-BR"), "the interface's code is cut at its dash");
        Assert.Equal("en", Candidates("auto", "xx"), "an unknown interface language: English");
    }

    [Test]
    public static void The_clips_main_language_is_weighed_by_talking_time()
    {
        Assert.Equal("fr", CaptionLanguage.Dominant([(10, Chances(("fr", 0.9f))), (2, Chances(("en", 0.9f)))]), "ten seconds against two");
        Assert.Equal("ja", CaptionLanguage.Dominant([(10, Chances(("fr", 0.9f))), (30, Chances(("ja", 0.99f)))]), "any language Whisper knows: detected never meant eight");
        Assert.Equal("en", CaptionLanguage.Dominant([(1, Chances(("is", 0.6f), ("en", 0.2f))), (20, Chances(("en", 0.9f)))]), "one short shout heard wrong does not decide");
        Assert.Equal(null, CaptionLanguage.Dominant([]), "nothing said: none");
    }

    [Test]
    public static void A_piece_takes_the_likeliest_candidate()
    {
        Assert.Equal("en", CaptionLanguage.Pick(["ar", "en"], Chances(("ar", 0.001f), ("en", 0.19f), ("is", 0.6f))), "the likelier of the two, whatever else it sounds like");
        Assert.Equal("ar", CaptionLanguage.Pick(["ar"], Chances(("en", 0.9f))), "one candidate: that one");
        Assert.Equal("ar", CaptionLanguage.Pick(["ar", "en"], Chances()), "nothing known: the first");
    }

    [Test]
    public static void Arabic_is_needed_when_it_may_be_spoken()
    {
        Assert.True(CaptionLanguage.NeedsArabic("ar", "en"), "chosen");
        Assert.True(CaptionLanguage.NeedsArabic("auto", "ar"), "detected, in an Arabic Kairos");
        Assert.True(!CaptionLanguage.NeedsArabic("en", "ar"), "English chosen");
        Assert.True(!CaptionLanguage.NeedsArabic("auto", "en"), "detected, in an English Kairos");
    }
}
