using Kairos.Engine.Audio;
using Kairos.Engine.Captions;

namespace Kairos.Tests;

/// <summary>Captions hear each voice track on its own: which tracks, and which of them without being asked.</summary>
public static class CaptionSourceTests
{
    static IReadOnlyList<CaptionSource> Sources(params string[] names) => Captions.Sources(TrackLayout.Of(names, names.Length));

    static string Streams(IEnumerable<CaptionSource> sources) => string.Join(",", sources.Select(s => s.Stream));

    static string On(IEnumerable<CaptionSource> sources) => string.Join(",", sources.Select(s => s.On ? "on" : "off"));

    [Test]
    public static void Separate_sources_are_heard_apart()
    {
        var sources = Sources("Mix", "Game", "Discord", "Microphone", "Other sounds", "Shared");
        Assert.Equal("1,2,3,4,5", Streams(sources), "every track after the mix");
        Assert.Equal("on,on,on,off,off", On(sources), "the game, Discord and the mic; not the browser's tracks");
        Assert.Equal("Game,Discord,Microphone,Other,Shared", string.Join(",", sources.Select(s => s.Key)), "each named by its role");
    }

    [Test]
    public static void A_microphone_without_its_own_track_turns_Shared_on()
    {
        var sources = Sources("Mix", "Game", "Discord", "Shared");
        Assert.True(sources.Single(s => s.Role == TrackRole.Shared).On, "the mic talks in the shared track");
    }

    [Test]
    public static void A_browser_or_a_music_player_starts_off()
    {
        var sources = Sources("Mix", "Brave", "Spotify", "chrome.exe", "TeamSpeak", "Microphone");
        Assert.Equal("off,off,off,on,on", On(sources), "a show or a song is not captioned unasked; a voice app is");
        Assert.Equal("App:Brave", sources[0].Key, "an app's key carries its name");
        Assert.True(sources[0].Key != sources[3].Key, "two apps are two sources");
    }

    /// <summary>A track's name in the file is cut to 12 characters: a browser's is still a browser's.</summary>
    [Test]
    public static void A_browser_named_as_the_file_cuts_it_starts_off()
    {
        var sources = Sources("Mix", "Google Chrom", "Microsoft Ed", "YouTube Musi", "TeamSpeak 3", "Microphone");
        Assert.Equal("off,off,off,on,on", On(sources), "Chrome, Edge and YouTube Music play a show or a song");
    }

    [Test]
    public static void Together_clips_hear_the_system_sound_too()
    {
        var sources = Sources("Mix", "System", "Microphone");
        Assert.Equal("1,2", Streams(sources), "both tracks");
        Assert.Equal("on,on", On(sources), "other players are only in the system sound");
        Assert.Equal("on,on", On(Captions.Sources(TrackLayout.Of([], 3))), "a clip of Kairos 1.0 too");
    }

    [Test]
    public static void An_unknown_clip_is_heard_as_its_mix()
    {
        foreach (int tracks in new[] { 1, 4 })
        {
            var sources = Captions.Sources(TrackLayout.Of([], tracks));
            Assert.Equal(1, sources.Count, $"{tracks} tracks without names: one source");
            Assert.Equal(0, sources[0].Stream, "the first track");
            Assert.Equal(TrackRole.Mix, sources[0].Role, "the mix");
            Assert.True(sources[0].On, "heard");
        }
    }
}
