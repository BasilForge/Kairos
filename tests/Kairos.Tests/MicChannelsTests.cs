using Kairos.Engine.Audio;

namespace Kairos.Tests;

/// <summary>
/// What Smart Save hears of a microphone's two channels (the same samples as before for every microphone that worked),
/// and the probe that finds a microphone on one input of a stereo interface.
/// </summary>
public static class MicChannelsTests
{
    const int Block = 480; // 10 ms at 48 kHz

    static float[] Speech(float amplitude = 0.1f, int phase = 0) =>
        [.. Enumerable.Range(0, Block).Select(i => amplitude * MathF.Sin((i + phase) * 0.13f))];

    static float[] Silent() => new float[Block];

    static string Heard(float[] left, float[] right, float scale = 1) =>
        string.Join(",", MicChannels.Voice(left, right, new float[Block], scale).ToArray());

    [Test]
    public static void Smart_save_hears_a_microphone_on_either_input()
    {
        float[] voice = Speech();
        Assert.Equal(string.Join(",", voice), Heard(Silent(), voice), "left silent, right speech: the right");
        Assert.Equal(string.Join(",", voice), Heard(voice, Silent()), "the left, as always");
        Assert.Equal(string.Join(",", voice), Heard(Speech(0.0005f), voice), "left 46 dB under the right: the right");
    }

    [Test]
    public static void Identical_channels_are_heard_exactly_as_today()
    {
        float[] voice = Speech();
        Assert.Equal(string.Join(",", voice), Heard(voice, (float[])voice.Clone()), "the left channel, the same samples");
        Assert.Equal(string.Join(",", Silent()), Heard(Silent(), Silent()), "silence: the left");
    }

    [Test]
    public static void A_stereo_microphone_is_heard_as_today()
    {
        float[] left = Speech(0.05f), right = Speech(0.1f, phase: 7);
        Assert.Equal(string.Join(",", left), Heard(left, right), "right 6 dB louder: still the left");
        Assert.Equal(string.Join(",", left), Heard(left, Speech(0.002f)), "right quieter: the left");
        Assert.Equal(string.Join(",", left), Heard(left, Speech(4)), "right 38 dB louder, short of 40: the left");
    }

    [Test]
    public static void A_microphone_forced_to_mono_keeps_its_level()
    {
        float[] voice = Speech(), half = [.. voice.Select(v => v / 2)];
        Assert.Equal(string.Join(",", voice), Heard(half, (float[])half.Clone(), scale: 2), "mono halves it: heard twice as loud");
    }

    [Test]
    public static void One_input_is_found_after_three_seconds_of_voice()
    {
        var probe = new MicChannels();
        float[] voice = Speech(), silent = Silent();
        for (int i = 0; i < 299; i++)
            Assert.Equal(MicChannels.Verdict.Undecided, probe.Add(silent, voice), $"block {i}");
        Assert.Equal(MicChannels.Verdict.OneSided, probe.Add(silent, voice), "300 voiced blocks on the right only");

        var left = new MicChannels();
        for (int i = 0; i < 299; i++)
            left.Add(voice, silent);
        for (int i = 0; i < 500; i++)
            left.Add(silent, silent); // pauses between words decide nothing
        Assert.Equal(MicChannels.Verdict.OneSided, left.Add(voice, silent), "left only, with pauses");
    }

    [Test]
    public static void Two_inputs_with_voice_stay_stereo()
    {
        var probe = new MicChannels();
        float[] voice = Speech();
        var verdict = MicChannels.Verdict.Undecided;
        for (int i = 0; i < 300; i++)
            verdict = probe.Add(voice, voice);
        Assert.Equal(MicChannels.Verdict.Both, verdict, "sound on both inputs");

        var mixed = new MicChannels();
        for (int i = 0; i < 999; i++)
            Assert.Equal(MicChannels.Verdict.Undecided, i % 10 < 7 ? mixed.Add(voice, Silent()) : mixed.Add(voice, voice), $"70% one-sided, block {i}");
        Assert.Equal(MicChannels.Verdict.Both, mixed.Add(voice, voice), "at 10 s of voice, short of 90%: stereo");
    }

    [Test]
    public static void Quiet_alone_decides_nothing()
    {
        var probe = new MicChannels();
        float[] hiss = Speech(0.001f); // about -63 dBFS
        for (int i = 0; i < 10_000; i++)
            Assert.Equal(MicChannels.Verdict.Undecided, i % 2 == 0 ? probe.Add(Silent(), Silent()) : probe.Add(hiss, Silent()), $"block {i}");
    }
}
