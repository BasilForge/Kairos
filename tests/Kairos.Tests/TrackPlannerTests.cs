using Kairos.Engine.Audio;
using Kairos.Settings;

namespace Kairos.Tests;

/// <summary>Which libobs mixes (tracks) each sound source feeds: track 1 is everything, then the tracks that add up to it.</summary>
public static class TrackPlannerTests
{
    /// <summary>The rows as a saved file has them: the built-in ones, and the added ones in their place (above Other sounds).</summary>
    static AudioSettings Separate(params AudioSource[] added)
    {
        var s = new AppSettings();
        s.Audio.Layout = AudioLayout.Separate;
        s.Audio.Sources = [.. AudioSettings.BuiltInSources(), .. added];
        s.Normalize();
        return s.Audio;
    }

    [Test]
    public static void The_built_in_rows_get_a_track_each_after_the_mix()
    {
        var plan = TrackPlanner.Plan(Separate());
        Assert.Equal("Mix,Microphone,Game,Discord,Other sounds", string.Join(",", plan.Names), "tracks in row order");
        Assert.Equal(1u | 4u, plan.MixersFor("game"), "the game: the mix and its own track");
        Assert.Equal(1u | 16u, plan.MixersFor("other"), "other sounds: the mix and track 5");
    }

    static AudioSource AddedApp(string exe) => new() { Id = "app:" + exe.ToLowerInvariant(), Kind = AudioSourceKind.App, Target = exe, Label = exe };

    /// <summary>A row had a "Track for editing" switch: a track of its own is what the layout is for, so each has one by itself.</summary>
    [Test]
    public static void Five_rows_each_have_a_track()
    {
        var a = Separate(AddedApp("Spotify"));
        var plan = TrackPlanner.Plan(a);
        Assert.Equal("Mix,Microphone,Game,Discord,Spotify,Other sounds", string.Join(",", plan.Names), "the mix and a track a row: all six");
        Assert.Equal(5, a.Sources.Select(r => plan.MixersFor(r.Id)).Distinct().Count(), "each its own");
        Assert.True(a.Sources.All(r => (plan.MixersFor(r.Id) & 1) == 1), "every source is in the mix");
    }

    /// <summary>
    /// libobs has six mixes, the first all of them: five sources at most. Past five, a file from before kept the rows
    /// and shared the last track (the owner found it confusing): the last added go, their sound in Other sounds.
    /// </summary>
    [Test]
    public static void Never_more_than_six_tracks_and_no_shared_one()
    {
        var a = Separate(AddedApp("Spotify"), AddedApp("brave"), AddedApp("vlc"));
        var plan = TrackPlanner.Plan(a);
        Assert.Equal("Mix,Microphone,Game,Discord,Spotify,Other sounds", string.Join(",", plan.Names), "the first five sources, each on its own");
        Assert.True(plan.MixersFor("app:brave") == 0 && plan.MixersFor("app:vlc") == 0, "the rows added past the five are gone");
        Assert.Equal(1u | 32u, plan.MixersFor("other"), "Other sounds: the mix and track 6");
    }

    [Test]
    public static void An_app_track_is_named_after_the_app()
    {
        var plan = TrackPlanner.Plan(new AudioSettings
        {
            Layout = AudioLayout.Separate,
            Sources = [.. AudioSettings.BuiltInSources().Where(r => r.Kind != AudioSourceKind.OtherSounds),
                new AudioSource { Id = "app:spotify", Kind = AudioSourceKind.App, Target = "Spotify", Label = "Spotify" }],
        });
        Assert.Equal("Spotify", plan.Names[^1], "its label");
    }

    [Test]
    public static void Together_is_kairos_1_0()
    {
        var a = new AudioSettings(); // System, Mic, separate tracks
        var plan = TrackPlanner.Plan(a);
        Assert.Equal("Mix,System,Microphone", string.Join(",", plan.Names), "three tracks, named now");
        Assert.Equal(1u | 2u, plan.MixersFor("system"), "as SystemMixers()");
        Assert.Equal(1u | 4u, plan.MixersFor("mic"), "the mic: track 3");
        Assert.Equal("Mix", string.Join(",", TrackPlanner.Plan(new AudioSettings { SeparateTracks = false }).Names), "one track");
        Assert.Equal(0u, TrackPlanner.Plan(new AudioSettings { Mic = false }).MixersFor("mic"), "Smart Save only: the mic in no track");
        Assert.Equal("Mix,System", string.Join(",", TrackPlanner.Plan(new AudioSettings { Mic = false }).Names), "no mic track");
    }
}
