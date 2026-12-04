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

    /// <summary>libobs has six mixes, the first all of them: five rows get a track of their own, the rest are only in the mix.</summary>
    [Test]
    public static void Never_more_than_six_tracks()
    {
        var plan = TrackPlanner.Plan(Separate(AddedApp("Spotify"), AddedApp("brave"), AddedApp("vlc")));
        Assert.Equal(6, plan.Tracks.Count, "the mix and five file tracks");
        Assert.Equal("Mix,Microphone,Game,Discord,Spotify,brave", string.Join(",", plan.Names), "the first five rows, each on its own");
    }

    [Test]
    public static void Seven_automatic_rows_fill_five_tracks_and_the_rest_are_in_the_mix()
    {
        var a = Separate(AddedApp("Spotify"), AddedApp("brave"), AddedApp("vlc"));
        var plan = TrackPlanner.Plan(a);
        Assert.Equal(7, a.Sources.Count, "seven rows");
        Assert.Equal(6, plan.Tracks.Count, "the mix and five file tracks");
        Assert.Equal(1u, plan.MixersFor(a.Sources[5].Id), "row 6: only in the mix");
        Assert.Equal(1u, plan.MixersFor(a.Sources[6].Id), "row 7: only in the mix");
        Assert.Equal(1, TrackPlanner.TrackOf(a, a.Sources[6].Id), "track 1");
        Assert.Equal(2, TrackPlanner.TrackOf(a, a.Sources[0].Id), "the first row: track 2");
    }

    [Test]
    public static void Two_rows_on_one_track_share_it_and_its_name()
    {
        var a = Separate(AddedApp("A"), new AudioSource { Id = "app:b", Kind = AudioSourceKind.App, Target = "b.exe", Label = "Music" });
        a.Sources.First(r => r.Id == "app:a").Track = 3;
        a.Sources.First(r => r.Id == "app:b").Track = 3;
        var plan = TrackPlanner.Plan(a);
        Assert.True(plan.Names.Contains("A + Music"), "one track named after both");
        Assert.Equal(plan.MixersFor("app:a"), plan.MixersFor("app:b"), "the same mixer");
        Assert.Equal(1u | 4u, plan.MixersFor("app:a"), "track 3 is mixer 2");
    }

    [Test]
    public static void A_chosen_track_is_kept_before_automatic_rows()
    {
        var a = Separate(AddedApp("Spotify"));
        a.Sources[3].Track = 2; // row 4: Spotify
        var plan = TrackPlanner.Plan(a);
        Assert.Equal(2, TrackPlanner.TrackOf(a, a.Sources[3].Id), "row 4 keeps track 2");
        Assert.Equal(3, TrackPlanner.TrackOf(a, a.Sources[0].Id), "the first automatic row: track 3");
        Assert.Equal(1u | 1u, plan.MixersFor(a.Sources[3].Id) & 1u, "still in the mix");
    }

    /// <summary>A chosen Track N is file track N: an unused mixer below it is a silent track, so the row lands where its row says.</summary>
    [Test]
    public static void A_chosen_track_past_a_gap_is_that_file_track()
    {
        var a = Separate();
        a.Sources.First(r => r.Kind == AudioSourceKind.Microphone).Track = 6;
        var plan = TrackPlanner.Plan(a);
        Assert.Equal("Mix,Game,Discord,Other sounds,Track 5,Microphone", string.Join(",", plan.Names), "2-4 the automatic rows, 5 silent, 6 the mic");
        Assert.True(plan.Tracks.Select((t, i) => t.Mixer == i).All(same => same), "file track k+1 is mixer k");
        Assert.Equal(1u | 32u, plan.MixersFor("mic"), "the mic: mixer 5, file track 6");
        Assert.True(a.Sources.All(r => (plan.MixersFor(r.Id) & 16u) == 0), "no row feeds track 5");
        Assert.Equal("Mix,Game,Discord,Other,App,Microphone", string.Join(",", TrackLayout.Of(plan.Names, plan.Names.Count).Roles),
            "read back from the file: the silent track is a plain named track");
    }

    [Test]
    public static void Automatic_rows_leave_no_gap()
    {
        var a = Separate(AddedApp("Spotify"));
        a.Sources.First(r => r.Kind == AudioSourceKind.Game).Track = 1; // only in the full mix
        var plan = TrackPlanner.Plan(a);
        Assert.Equal("Mix,Microphone,Discord,Spotify,Other sounds", string.Join(",", plan.Names), "the rows close up, no silent track");
        Assert.True(plan.Tracks.Select((t, i) => t.Mixer == i).All(same => same), "file track k+1 is mixer k");
    }

    [Test]
    public static void A_renamed_row_names_its_track()
    {
        var a = Separate();
        a.Sources.First(r => r.Kind == AudioSourceKind.Microphone).Name = "My voice";
        var plan = TrackPlanner.Plan(a);
        Assert.Equal("My voice", plan.Tracks[1].Name, "the row's own name");
        Assert.Equal(TrackRole.Microphone, plan.Tracks[1].Role, "role unchanged");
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
