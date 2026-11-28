namespace Kairos.Engine.Audio;

/// <summary>
/// A microphone's two channels: what Smart Save hears of them, and, over its first seconds of voice, whether one input
/// is silent (a stereo interface with the microphone on one input), so it is recorded in mono.
/// </summary>
public sealed class MicChannels
{
    public enum Verdict { Undecided, OneSided, Both }

    /// <summary>40 dB, as a ratio of energies.</summary>
    const double Apart = 1e-4;
    /// <summary>A block's mean energy from about -50 dBFS RMS up is voice (or at least sound) for the probe.</summary>
    const double VoicedEnergy = 1e-5;
    const int DecideAfter = 300, DecideBy = 1000; // voiced 10 ms blocks: 3 s, then at most 10 s

    int _voiced, _leftOnly, _rightOnly;

    /// <summary>
    /// What Smart Save hears of a block: the left channel, as it always did (the same samples for every microphone that
    /// worked), or the right one when the left is at least 40 dB quieter (a microphone on the second input); times
    /// <paramref name="scale"/> into <paramref name="scaled"/> (2 once recorded in mono, which halves a one-input voice).
    /// </summary>
    public static ReadOnlySpan<float> Voice(ReadOnlySpan<float> left, ReadOnlySpan<float> right, Span<float> scaled, float scale = 1)
    {
        double el = Energy(left), er = Energy(right);
        var side = er > 0 && el <= er * Apart ? right : left;
        if (scale == 1)
            return side;
        for (int i = 0; i < side.Length; i++)
            scaled[i] = side[i] * scale;
        return scaled[..side.Length];
    }

    /// <summary>
    /// One more block of the probe: after 3 s of voice, one-sided when at least 90% of the voiced blocks have sound on the
    /// same input only, two-sided when under half have it on one; else it listens on, up to 10 s of voice. Silence decides
    /// nothing. Allocates nothing.
    /// </summary>
    public Verdict Add(ReadOnlySpan<float> left, ReadOnlySpan<float> right)
    {
        double el = Energy(left), er = Energy(right), most = Math.Max(el, er);
        if (left.Length == 0 || most / left.Length < VoicedEnergy)
            return Verdict.Undecided;
        _voiced++;
        if (er <= el * Apart)
            _leftOnly++;
        else if (el <= er * Apart)
            _rightOnly++;
        if (_voiced < DecideAfter)
            return Verdict.Undecided;
        if (Math.Max(_leftOnly, _rightOnly) >= 0.9 * _voiced)
            return Verdict.OneSided;
        if (_voiced >= DecideBy || _leftOnly + _rightOnly < 0.5 * _voiced)
            return Verdict.Both;
        return Verdict.Undecided;
    }

    static double Energy(ReadOnlySpan<float> samples)
    {
        double sum = 0;
        foreach (float s in samples)
            sum += s * s;
        return sum;
    }
}
