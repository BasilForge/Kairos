using Kairos.Engine.Share;

namespace Kairos.Engine.Edit;

/// <summary>A sound track's loudness along the clip, for its waveform on the timeline.</summary>
public static class WavePeaks
{
    /// <summary>Peaks a second: enough for a zoomed-in timeline, little to keep.</summary>
    public const int PerSecond = 50;

    /// <summary>Each bucket's loudest sample, 0..1. Read off the window's thread: it decodes the whole track.</summary>
    /// <param name="stream">The sound stream's index among the file's streams.</param>
    public static float[] Read(string file, int stream, double duration, CancellationToken ct)
    {
        var peaks = new float[Math.Max(1, (int)Math.Ceiling(duration * PerSecond))];
        using var reader = new SoundReader(file, stream, 0);
        reader.Seek(0);
        while (reader.Next())
        {
            ct.ThrowIfCancellationRequested();
            var sound = reader.Sound; // 16-bit stereo at 48 kHz
            double at = reader.Time;
            for (int i = 0; i + 1 < sound.Length; i += 2)
            {
                int bucket = (int)((at + i / 4 / 48000.0) * PerSecond);
                if (bucket >= peaks.Length)
                    break;
                if (bucket < 0)
                    continue;
                // In int: Math.Abs of the short -32768 (a clipped sample) overflows and closed the editor in 1.2.0.
                float value = Math.Abs((int)(short)(sound[i] | sound[i + 1] << 8)) / 32768f;
                if (value > peaks[bucket])
                    peaks[bucket] = value;
            }
        }
        return peaks;
    }
}
