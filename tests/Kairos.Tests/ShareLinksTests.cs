using Kairos.Engine.Share;

namespace Kairos.Tests;

/// <summary>The links kept so a clip's live link is offered again: by a key, never the clip's path.</summary>
public static class ShareLinksTests
{
    static readonly DateTime Now = new(2026, 11, 9, 12, 0, 0, DateTimeKind.Utc);
    const string Clip = @"D:\Sam\Clips\ELDEN RING 2026-10-12 21-04-55.mp4";

    static SharedLink Link(string clip, double start, string url = "https://streamable.com/abc123", double hoursLeft = 24) =>
        new(ShareLinks.KeyOf(clip), start, start + 30, url, Now.AddHours(hoursLeft));

    [Test]
    public static void Links_are_read_back_as_written_without_the_clips_path()
    {
        var link = Link(Clip, 270);
        string json = ShareLinks.Format([link]);
        foreach (string part in new[] { "Sam", "Clips", "ELDEN" })
            Assert.True(!json.Contains(part, StringComparison.OrdinalIgnoreCase), $"no {part}: {json}");
        Assert.Equal(link, ShareLinks.Parse(json, Now).Single(), "read back as it was");
        Assert.Equal(64, link.ClipKey.Length, "SHA-256 in hex");
        Assert.Equal(link.ClipKey, ShareLinks.KeyOf(@"d:\sam\clips\elden ring 2026-10-12 21-04-55.mp4"), "any case: the same clip");
    }

    [Test]
    public static void Only_live_streamable_links_from_a_good_file_are_read()
    {
        string json = ShareLinks.Format([Link(Clip, 0, hoursLeft: -1), Link(Clip, 30, "http://streamable.com/abc123"),
            Link(Clip, 60, "https://evil.com/streamable.com/x"), Link(Clip, 90)]);
        Assert.Equal(90.0, ShareLinks.Parse(json, Now).Single().Start, "an expired link, plain http and another site are dropped");
        Assert.Equal(0, ShareLinks.Parse("{ not json", Now).Count, "a broken file: none");
        Assert.Equal(0, ShareLinks.Parse("null", Now).Count, "an empty one: none");
    }

    [Test]
    public static void The_newest_live_link_of_the_clip_is_offered_and_the_list_stays_short()
    {
        var older = Link(Clip, 0, "https://streamable.com/old111", hoursLeft: 10);
        var newer = Link(Clip, 60, "https://streamable.com/new222", hoursLeft: 40);
        var other = Link(@"D:\Sam\Clips\Other.mp4", 0, "https://streamable.com/oth333", hoursLeft: 47);
        IReadOnlyList<SharedLink> links = [older, newer, other];
        Assert.Equal(newer, ShareLinks.Latest(links, ShareLinks.KeyOf(Clip), Now), "the clip's newest, never another clip's");
        Assert.Equal(null, ShareLinks.Latest(links, ShareLinks.KeyOf(Clip), Now.AddHours(41)), "none once they stopped working");

        var added = ShareLinks.Add(links, Link(Clip, 0, "https://streamable.com/again4", hoursLeft: 48));
        Assert.Equal("again4 new222 oth333", string.Join(" ", added.Select(l => l.Url[^6..])), "newest first; the same cut replaced");
        IReadOnlyList<SharedLink> many = [];
        for (int i = 0; i < 250; i++)
            many = ShareLinks.Add(many, Link(Clip, i * 30));
        Assert.Equal(ShareLinks.Kept, many.Count, "at most 200");
        Assert.Equal(249 * 30.0, many[0].Start, "the newest kept");
    }
}
