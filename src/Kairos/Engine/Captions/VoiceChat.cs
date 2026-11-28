using System.Numerics;

namespace Kairos.Engine.Captions;

/// <summary>
/// Tells a player talking in a game's own voice chat from one of the game's characters, both heard in the game's sound
/// track. Voice chat is sent narrow (16 kHz), so a player's voice has nothing above 8 kHz; a character's line is
/// full-band, and short. Measured on two clips of one game (Apex Legends): players had at most 0.10 % of their energy
/// up there, characters at least 0.51 %. A player talking over loud gunfire was not among them, so what this takes is
/// kept under its own chip, never thrown away.
/// </summary>
public static class VoiceChat
{
    /// <summary>The rate the sound is read at to see above 8 kHz.</summary>
    public const int Rate = 48000;

    /// <summary>Above this (Hz) voice chat is empty.</summary>
    const double Edge = 8000;

    /// <summary>A character's line has at least this share of its energy above <see cref="Edge"/>…</summary>
    const double MinShare = 0.003;

    /// <summary>…and is shorter than this (s): longer speech is somebody talking.</summary>
    public const double MaxSeconds = 5;

    const int Frame = 2048;

    /// <param name="samples">The piece of speech, mono, at <paramref name="rate"/> (<see cref="Rate"/>).</param>
    /// <param name="seconds">How long the piece is.</param>
    public static bool IsCharacter(float[] samples, int rate, double seconds) => IsCharacter(HighShare(samples, rate), seconds);

    /// <param name="share"><see cref="HighShare"/> of the piece.</param>
    internal static bool IsCharacter(double share, double seconds) => seconds < MaxSeconds && share >= MinShare;

    /// <summary>
    /// The share of the sound's energy above <see cref="Edge"/>: the power of Hann frames of 2048 samples, half
    /// overlapped, summed over the piece. 0 for silence and for less than one frame.
    /// </summary>
    internal static double HighShare(float[] samples, int rate)
    {
        double all = 0, high = 0;
        int from = (int)(Edge * Frame / rate);
        var buffer = new Complex[Frame];
        for (int at = 0; at + Frame <= samples.Length; at += Frame / 2)
        {
            for (int i = 0; i < Frame; i++)
                buffer[i] = samples[at + i] * (0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (Frame - 1)));
            Fft(buffer);
            for (int i = 0; i < Frame / 2; i++)
            {
                double power = buffer[i].Real * buffer[i].Real + buffer[i].Imaginary * buffer[i].Imaginary;
                all += power;
                if (i >= from)
                    high += power;
            }
        }
        return all > 0 ? high / all : 0;
    }

    /// <summary>In place, for a length that is a power of two.</summary>
    static void Fft(Complex[] a)
    {
        int n = a.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1)
                j ^= bit;
            j ^= bit;
            if (i < j)
                (a[i], a[j]) = (a[j], a[i]);
        }
        for (int length = 2; length <= n; length <<= 1)
        {
            var turn = Complex.FromPolarCoordinates(1, -2 * Math.PI / length);
            for (int i = 0; i < n; i += length)
            {
                var x = Complex.One;
                for (int k = 0; k < length / 2; k++, x *= turn)
                {
                    Complex u = a[i + k], v = a[i + k + length / 2] * x;
                    a[i + k] = u + v;
                    a[i + k + length / 2] = u - v;
                }
            }
        }
    }
}
