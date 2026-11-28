namespace Kairos.Engine.Share;

/// <summary>
/// The preview's ways around a click (the export's are in its sound graph), on 16-bit stereo at 48 kHz: a part's sound eased
/// in and out where it starts and stops, a track's new level eased in rather than switched, and a mix that would pass the
/// ceiling turned down for a moment instead of clipped.
/// </summary>
static class SoundRamps
{
    /// <summary>5 ms of frames: how long each ease takes.</summary>
    public const int Frames = ClipPlayback.SampleRate / 200;

    /// <summary>The loudest a preview mix plays, in 16-bit steps: -1 dBFS, as the saved sound.</summary>
    public const float Ceiling = SoundCodecs.LimitLevel * short.MaxValue;

    /// <summary>A turned-down mix comes back up within half a second (no pumping); it goes down within a millisecond.</summary>
    const float RecoverPerFrame = 2f / ClipPlayback.SampleRate;
    const int DownFrames = ClipPlayback.SampleRate / 1000;

    /// <summary>Eases the first <paramref name="frames"/> frames in from silence.</summary>
    public static void FadeIn(Span<short> stereo, int frames = Frames)
    {
        frames = Math.Min(frames, stereo.Length / 2);
        for (int f = 0; f < frames; f++)
            Scale(stereo, f, f / (float)frames);
    }

    /// <summary>Eases the last <paramref name="frames"/> frames out to silence (the very last is silent).</summary>
    public static void FadeOut(Span<short> stereo, int frames = Frames)
    {
        int length = stereo.Length / 2;
        frames = Math.Min(frames, length);
        for (int f = length - frames; f < length; f++)
            Scale(stereo, f, (length - 1 - f) / (float)frames);
    }

    static void Scale(Span<short> stereo, int frame, float gain)
    {
        stereo[2 * frame] = (short)MathF.Round(stereo[2 * frame] * gain);
        stereo[2 * frame + 1] = (short)MathF.Round(stereo[2 * frame + 1] * gain);
    }

    /// <summary>Adds <paramref name="piece"/> into <paramref name="sum"/> at a gain eased from <paramref name="from"/> to <paramref name="to"/> over its first <see cref="Frames"/>.</summary>
    public static void MixIn(Span<float> sum, ReadOnlySpan<short> piece, float from, float to)
    {
        int ramp = from == to ? 0 : Math.Min(Frames, piece.Length / 2);
        for (int f = 0; f < ramp; f++)
        {
            float gain = from + (to - from) * (f + 1) / ramp;
            sum[2 * f] += gain * piece[2 * f];
            sum[2 * f + 1] += gain * piece[2 * f + 1];
        }
        if (to != 0)
            for (int i = 2 * ramp; i < piece.Length; i++)
                sum[i] += to * piece[i];
    }

    /// <summary>
    /// Holds <paramref name="sum"/> under <paramref name="ceiling"/>: when its piece's peak would pass it, the gain goes down to
    /// just fit within a millisecond; afterwards it comes back slowly. <paramref name="gain"/> carries on to the next piece
    /// (start at 1). What still passes full scale is clamped by the caller, as before.
    /// </summary>
    public static void Limit(Span<float> sum, ref float gain, float ceiling = Ceiling)
    {
        int frames = sum.Length / 2;
        if (frames == 0)
            return;
        float peak = 0;
        foreach (float s in sum)
            peak = Math.Max(peak, Math.Abs(s));
        float target = Math.Min(peak > ceiling ? ceiling / peak : 1, gain + RecoverPerFrame * frames);
        if (gain == 1 && target == 1)
            return;
        int ease = target < gain ? Math.Min(DownFrames, frames) : frames;
        for (int f = 0; f < frames; f++)
        {
            float g = f < ease ? gain + (target - gain) * (f + 1) / ease : target;
            sum[2 * f] *= g;
            sum[2 * f + 1] *= g;
        }
        gain = target;
    }
}
