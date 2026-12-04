using Kairos.Engine.Audio;
using Kairos.Settings;

namespace Kairos.Tests;

/// <summary>A row's own sound as the engine builds it: its filters, its delay, and the microphone Smart Save keeps.</summary>
public static class RowAudioTests
{
    static AudioSource Row(AudioSourceKind kind, bool noise = false, bool gate = false) =>
        new() { Id = kind.ToString().ToLowerInvariant(), Kind = kind, NoiseSuppression = noise, NoiseGate = gate };

    static string Filters(AudioSource row) => string.Join(",", RowAudio.Filters(row));

    [Test]
    public static void Filters_follow_the_rows_switches()
    {
        Assert.Equal("", Filters(Row(AudioSourceKind.Microphone)), "both off: none");
        Assert.Equal("noise_suppress_filter", Filters(Row(AudioSourceKind.Microphone, noise: true)), "noise suppression");
        Assert.Equal("noise_gate_filter", Filters(Row(AudioSourceKind.Microphone, gate: true)), "the noise gate");
        Assert.Equal("noise_suppress_filter,noise_gate_filter", Filters(Row(AudioSourceKind.Microphone, noise: true, gate: true)),
            "both: the gate after the suppression, on what is left");
    }

    [Test]
    public static void Only_microphone_and_input_rows_get_filters()
    {
        Assert.Equal("noise_suppress_filter,noise_gate_filter", Filters(Row(AudioSourceKind.Input, noise: true, gate: true)), "an input device");
        foreach (var kind in new[] { AudioSourceKind.Game, AudioSourceKind.Discord, AudioSourceKind.App, AudioSourceKind.Output, AudioSourceKind.OtherSounds })
            Assert.Equal("", Filters(Row(kind, noise: true, gate: true)), $"{kind}: no voice to clean");
    }

    [Test]
    public static void Delay_turns_into_nanoseconds()
    {
        Assert.Equal(0L, RowAudio.OffsetNs(0), "none");
        Assert.Equal(250_000_000L, RowAudio.OffsetNs(250), "a quarter second later");
        Assert.Equal(-950_000_000L, RowAudio.OffsetNs(AudioSource.MinOffsetMs), "the earliest");
        Assert.Equal(2_000_000_000L, RowAudio.OffsetNs(AudioSource.MaxOffsetMs), "the latest, past what an int holds in ns");
        Assert.Equal(2_000_000_000L, RowAudio.OffsetNs(60_000), "past the latest: held there");
    }

    /// <summary>libobs hands Smart Save the microphone's time before its delay: the phrase is cut where the recording has it.</summary>
    [Test]
    public static void Smart_save_hears_the_phrase_where_the_recording_has_it()
    {
        Assert.Equal(4_050_000_000UL, RowAudio.Delayed(5_000_000_000UL, RowAudio.OffsetNs(-950)), "earlier: the phrase lands sooner");
        Assert.Equal(5_000_000_000UL, RowAudio.Delayed(5_000_000_000UL, 0), "no delay: as heard");
        Assert.Equal(7_000_000_000UL, RowAudio.Delayed(5_000_000_000UL, RowAudio.OffsetNs(2000)), "later: the phrase lands later");
        Assert.Equal(0UL, RowAudio.Delayed(500_000_000UL, RowAudio.OffsetNs(-950)), "before the clock began: unknown (nothing cut), never a wrap-around");
        Assert.Equal(0UL, RowAudio.Delayed(0, RowAudio.OffsetNs(2000)), "unknown stays unknown");
    }

    /// <summary>Review Focus 2: the Microphone row removed while Smart Save is on.</summary>
    [Test]
    public static void Smart_save_keeps_a_microphone_when_the_row_is_gone()
    {
        var s = new AppSettings();
        s.Audio.Layout = AudioLayout.Separate;
        s.Normalize();
        var a = s.Audio;
        Assert.True(!RowAudio.NeedsListenOnlyMic(a, voiceOn: true), "the Microphone row is there: Smart Save hears it");
        a.Sources.RemoveAll(r => r.Kind == AudioSourceKind.Microphone);
        Assert.True(RowAudio.NeedsListenOnlyMic(a, voiceOn: true), "the row gone: a microphone of Smart Save's own");
        Assert.True(!RowAudio.NeedsListenOnlyMic(a, voiceOn: false), "Smart Save off: no microphone opened");
        var plan = TrackPlanner.Plan(a);
        Assert.Equal(0u, plan.MixersFor("mic"), "recorded on no track");
        Assert.True(!plan.Names.Contains("Microphone"), "no microphone track");
        a.Layout = AudioLayout.Together;
        Assert.True(!RowAudio.NeedsListenOnlyMic(a, voiceOn: true), "together: its own microphone source");
    }
}
