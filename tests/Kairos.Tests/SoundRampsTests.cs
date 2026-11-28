using Kairos.Engine.Share;

namespace Kairos.Tests;

/// <summary>The preview's ways around a click: eased ends, eased level changes, and a ceiling instead of clipping.</summary>
public static class SoundRampsTests
{
    static short[] Tone(int frames, short value) => Enumerable.Repeat(value, frames * 2).ToArray();

    [Test]
    public static void Fades_reach_silence_and_full_level()
    {
        var fadeIn = Tone(1000, 10000);
        SoundRamps.FadeIn(fadeIn);
        Assert.Equal((short)0, fadeIn[0], "starts silent");
        Assert.True(fadeIn[2 * (SoundRamps.Frames / 2)] is > 4000 and < 6000, "halfway at half");
        Assert.Equal((short)10000, fadeIn[2 * SoundRamps.Frames], "full after 5 ms");
        var fadeOut = Tone(1000, 10000);
        SoundRamps.FadeOut(fadeOut);
        Assert.Equal((short)0, fadeOut[^1], "ends silent");
        Assert.Equal((short)10000, fadeOut[2 * (1000 - SoundRamps.Frames) - 1], "full until its last 5 ms");
        var shortPiece = Tone(10, 10000);
        SoundRamps.FadeOut(shortPiece);
        Assert.Equal((short)0, shortPiece[^1], "a piece shorter than the fade still ends silent");
    }

    [Test]
    public static void A_new_level_eases_in()
    {
        var sum = new float[2000];
        SoundRamps.MixIn(sum, Tone(1000, 1000), 0, 1);
        Assert.True(sum[0] < 10, "starts near the old level: " + sum[0]);
        Assert.Near(1000, sum[2 * SoundRamps.Frames - 1], 0.01, "at the new one after 5 ms");
        Assert.Near(1000, sum[^1], 0.01, "and stays");
        var same = new float[2000];
        SoundRamps.MixIn(same, Tone(1000, 1000), 0.5f, 0.5f);
        Assert.Near(500, same[0], 0.01, "an unchanged level is not ramped");
    }

    [Test]
    public static void The_limiter_holds_the_ceiling_and_recovers()
    {
        float gain = 1;
        var loud = Enumerable.Repeat(40000f, 4800).ToArray();
        SoundRamps.Limit(loud, ref gain);
        Assert.True(gain < 1, "turned down");
        Assert.True(loud.Skip(2 * 48).All(s => s <= SoundRamps.Ceiling + 1), "under the ceiling after a millisecond: " + loud.Max());
        var quiet = new float[4800];
        for (int piece = 0; piece < 10; piece++)
        {
            Array.Fill(quiet, 1000f);
            SoundRamps.Limit(quiet, ref gain);
        }
        Assert.Equal(1f, gain, "back to full level within half a second");
        Assert.Near(1000, quiet[^1], 0.01, "and the sound as it was");
        var plain = Enumerable.Repeat(1000f, 100).ToArray();
        float one = 1;
        SoundRamps.Limit(plain, ref one);
        Assert.True(plain.All(s => s == 1000f) && one == 1, "a quiet mix is untouched");
    }
}
