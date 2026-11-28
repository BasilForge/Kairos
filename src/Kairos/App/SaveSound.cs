using System.IO;
using FFmpeg.AutoGen;
using Kairos.Engine.Share;
using Kairos.Settings;

namespace Kairos.App;

/// <summary>
/// The user's own save sound: any sound file (or a clip's sound) made into a short WAV beside the settings. The window
/// makes it; the engine only reads it, and plays its own built-in sound if the file is gone or damaged.
/// </summary>
public static unsafe class SaveSound
{
    /// <summary>Kept short: where the system sound is recorded from the device itself, it is muted while this plays.</summary>
    public const double MaxSeconds = 2;

    /// <summary>How long captured system sound stays muted for the built-in sound.</summary>
    const int BuiltInMuteMs = 650;
    const int SampleRate = 48000, Channels = 2, HeaderBytes = 44;

    public static string DefaultPath => Path.Combine(SettingsStore.AppDataDir, "save-sound.wav");

    /// <summary>The file's bytes when it is a WAV we can play; null otherwise.</summary>
    public static byte[]? ReadValid(string? path = null)
    {
        try
        {
            byte[] bytes = File.ReadAllBytes(path ?? DefaultPath);
            return bytes.Length > HeaderBytes && bytes.AsSpan(0, 4).SequenceEqual("RIFF"u8) && bytes.AsSpan(8, 4).SequenceEqual("WAVE"u8) ? bytes : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>How long to mute captured system sound: the sound's length and a little more.</summary>
    public static int MuteMs(byte[]? wav)
    {
        if (wav == null || wav.Length <= HeaderBytes)
            return BuiltInMuteMs;
        int bytesPerSecond = BitConverter.ToInt32(wav, 28);
        if (bytesPerSecond <= 0)
            return BuiltInMuteMs;
        double seconds = (wav.Length - HeaderBytes) / (double)bytesPerSecond;
        return (int)(Math.Min(seconds, MaxSeconds) * 1000) + 100;
    }

    /// <summary>Makes <paramref name="file"/>'s sound the save sound; false leaves the old one (not a sound file, or silent).</summary>
    /// <param name="gain">The loudness kept (another app's volume setting, 0..1), baked into the file.</param>
    /// <param name="maxSeconds">How much of it is kept.</param>
    public static bool Import(string file, string? target = null, double gain = 1, double maxSeconds = MaxSeconds)
    {
        byte[]? pcm;
        try
        {
            pcm = ReadSound(file, maxSeconds);
        }
        catch (Exception e) when (e is ShareException or IOException or UnauthorizedAccessException or DllNotFoundException or NotSupportedException or InvalidOperationException)
        {
            return false;
        }
        if (pcm == null || pcm.Length == 0)
            return false;
        if (gain < 1)
            Scale(pcm, Math.Max(0, gain));
        Fade(pcm);
        string path = target ?? DefaultPath;
        string part = path + ".part";
        try
        {
            using (var f = File.Create(part))
            using (var w = new BinaryWriter(f))
            {
                w.Write("RIFF"u8);
                w.Write(36 + pcm.Length);
                w.Write("WAVEfmt "u8);
                w.Write(16);
                w.Write((short)1);
                w.Write((short)Channels);
                w.Write(SampleRate);
                w.Write(SampleRate * Channels * 2);
                w.Write((short)(Channels * 2));
                w.Write((short)16);
                w.Write("data"u8);
                w.Write(pcm.Length);
                w.Write(pcm);
            }
            File.Move(part, path, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Back to the built-in sound.</summary>
    public static void Clear(string? path = null)
    {
        try
        {
            File.Delete(path ?? DefaultPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Still there: it stays the save sound, and the user can press again.
        }
    }

    /// <summary>The first sound track's first <paramref name="maxSeconds"/>, 16-bit stereo at 48 kHz; null with no sound.</summary>
    static byte[]? ReadSound(string file, double maxSeconds)
    {
        ClipTranscoder.RequireLoaded();
        int index = -1;
        AVFormatContext* format = null;
        ClipTranscoder.Check(ClipTranscoder.OpenInput(&format, file), "Opening the file");
        try
        {
            ClipTranscoder.Check(ClipTranscoder.ReadStreams(format), "Reading the file");
            index = ffmpeg.av_find_best_stream(format, AVMediaType.AVMEDIA_TYPE_AUDIO, -1, -1, null, 0);
        }
        finally
        {
            ffmpeg.avformat_close_input(&format);
        }
        if (index < 0)
            return null;
        using var reader = new SoundReader(file, index, 0);
        reader.Seek(0);
        int wanted = (int)(maxSeconds * SampleRate) * Channels * 2;
        using var pcm = new MemoryStream(wanted);
        while (pcm.Length < wanted && reader.Next())
        {
            var piece = reader.Sound;
            pcm.Write(piece[..Math.Min(piece.Length, wanted - (int)pcm.Length)]);
        }
        return pcm.ToArray();
    }

    /// <summary>Every sample times <paramref name="gain"/>: a browser's audio volume, which is linear.</summary>
    static void Scale(byte[] pcm, double gain)
    {
        var samples = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(pcm.AsSpan(0, pcm.Length & ~1));
        for (int i = 0; i < samples.Length; i++)
            samples[i] = (short)Math.Round(samples[i] * gain);
    }

    /// <summary>A short fade at the end: a sound cut at the limit would click.</summary>
    static void Fade(byte[] pcm)
    {
        int frames = pcm.Length / 4, fade = Math.Min(frames, SampleRate * 30 / 1000);
        for (int i = 0; i < fade; i++)
        {
            double gain = i / (double)fade;
            int at = (frames - 1 - i) * 4;
            for (int c = 0; c < 2; c++)
            {
                short v = BitConverter.ToInt16(pcm, at + c * 2);
                BitConverter.TryWriteBytes(pcm.AsSpan(at + c * 2), (short)(v * gain));
            }
        }
    }
}
