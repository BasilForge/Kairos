using Kairos.Engine.Share;

namespace Kairos.Tests;

/// <summary>The editor preview's added sounds, mixed at their places on the edit's time (made-up tones, never the user's files).</summary>
public static class PlacedSoundMixerTests
{
    [Test]
    public static void A_sound_is_mixed_at_its_place_and_ramps_in()
    {
        TestFfmpeg.Load();
        string dir = Path.Combine(Path.GetTempPath(), "kairos-mixer-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string tone = Path.Combine(dir, "tone.wav");
            AddMediaTests.Tone(tone, 2);
            // Played from 0.5 to 0.8 s of the edit, from a quarter of a second into its file (a steady tone there: a hard start would click).
            var sound = new PlacedSound(tone, 0.5, 0.8, 0.25, 1);
            var sum = new float[48000 * 2];
            using (var mixer = new PlacedSoundMixer())
            {
                mixer.Add([sound], 0, sum.AsSpan(0, 48000)); // the first half second, then the next
                mixer.Add([sound], 0.5, sum.AsSpan(48000));
            }
            double Loudest(double from, double to)
            {
                double peak = 0;
                for (int i = (int)(from * 48000) * 2; i < (int)(to * 48000) * 2; i++)
                    peak = Math.Max(peak, Math.Abs(sum[i]));
                return peak / 32768;
            }
            Assert.True(Loudest(0, 0.5) == 0, "nothing before its place");
            Assert.True(Math.Abs(sum[48000]) < 1 && Math.Abs(sum[48001]) < 1, $"its first sample comes in from silence ({sum[48000]})");
            Assert.True(Loudest(0.5, 0.502) < 0.15, $"and fades in over 5 ms ({Loudest(0.5, 0.502):0.000})");
            Assert.True(Loudest(0.51, 0.79) > 0.18, $"then the tone at its level, 0.3 shared by both sides (0.21) ({Loudest(0.51, 0.79):0.000})");
            Assert.True(Loudest(0.799, 0.8) < 0.1, $"it fades out at its end ({Loudest(0.799, 0.8):0.000})");
            Assert.True(Loudest(0.8, 1) == 0, "nothing after it");
            var again = new float[sum.Length];
            using (var mixer = new PlacedSoundMixer())
            {
                mixer.Add([sound], 0.5, again.AsSpan(48000)); // straight to its place: the same sound there
                Assert.True(again.AsSpan(48000).SequenceEqual(sum.AsSpan(48000)), "read the same from wherever it starts");
                var half = new float[48000];
                mixer.Add([sound with { Level = 0.5 }], 0.5, half); // back there, at half its level
                Assert.True(Math.Abs(half[24000] - sum[48000 + 24000] / 2) < 2, "a level change is heard as it is");
            }
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
