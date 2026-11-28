using System.Runtime.InteropServices;
using FFmpeg.AutoGen;

namespace Kairos.Engine.Share;

/// <summary>
/// Added sounds mixed into a 16-bit stereo sum at 48 kHz, each at its place and level, read from its own file as it comes
/// and faded in and out over 5 ms (a trimmed edge does not click). Pieces are asked for one after another; any other
/// moment starts the reading again from there. Not thread-safe.
/// </summary>
sealed unsafe class PlacedSoundMixer : IDisposable
{
    const int Rate = ClipPlayback.SampleRate;
    /// <summary>5 ms of frames: the fade at each end of a sound.</summary>
    const int RampFrames = Rate / 200;

    /// <summary>A sound being read, and how much of its last piece is used.</summary>
    sealed class Reader(SoundReader sound, Edit.SoundTempo? tempo) : IDisposable
    {
        public int Used;
        public bool Started;
        byte[] _paced = [];

        /// <summary>The piece <see cref="Next"/> gave: the file's own, or that at the sound's pace.</summary>
        public ReadOnlySpan<byte> Piece => tempo != null ? _paced : sound.Sound;

        /// <summary>The next piece; at another pace, the tempo is fed until it gives some (it holds a little back), and at the file's end what it still holds.</summary>
        public bool Next()
        {
            if (tempo == null)
                return sound.Next();
            while (sound.Next())
                if ((_paced = tempo.Push(sound.Sound)).Length > 0)
                    return true;
            return (_paced = tempo.Flush()).Length > 0;
        }

        public void Dispose()
        {
            sound.Dispose();
            tempo?.Dispose();
        }
    }

    /// <summary>Each sound's reader (by everything but its level: a level change goes on reading), null when it cannot be read.</summary>
    readonly Dictionary<PlacedSound, Reader?> _readers = [];
    double _next = double.NaN;

    /// <summary>Adds <paramref name="sounds"/> as they play from <paramref name="from"/> seconds on, into <paramref name="sum"/> (left, right, ...).</summary>
    public void Add(IReadOnlyList<PlacedSound> sounds, double from, Span<float> sum)
    {
        if (!double.IsNaN(_next) && Math.Abs(from - _next) > 1e-6)
            Drop(); // not the piece after the last one
        int frames = sum.Length / 2;
        double to = from + frames / (double)Rate;
        _next = to;
        var playing = new HashSet<PlacedSound>();
        foreach (var sound in sounds)
        {
            if (sound.End <= from || sound.Start >= to || sound.Level == 0)
                continue;
            var key = sound with { Level = 1, FadeIn = 0, FadeOut = 0, Edit = default, Span = null }; // a level or a fade changed: the reading goes on
            playing.Add(key);
            if (!_readers.TryGetValue(key, out var reader))
                _readers[key] = reader = Open(sound, Math.Max(from, sound.Start));
            if (reader == null)
                continue;
            double first = (sound.Start - from) * Rate, last = (sound.End - from) * Rate; // its ends, in frames of this piece
            int at = sound.Start > from ? (int)Math.Round(first) * 2 : 0, stop = sound.End < to ? (int)Math.Round(last) * 2 : sum.Length;
            float gain = (float)sound.Level;
            // Its fades in frames (SoundFade.Gain's own formula): with none, the 5 ms of RampFrames at each end.
            // A piece of a longer sound fades as the whole of it does, and eases at its own ends too.
            var (fadeStart, fadeEnd) = sound.Span ?? (sound.Start, sound.End);
            double fadeFirst = (fadeStart - from) * Rate, fadeLast = (fadeEnd - from) * Rate;
            var (rise, fall) = Edit.SoundFade.Fit(fadeEnd - fadeStart, sound.FadeIn, sound.FadeOut);
            double riseFrames = rise * Rate, fallFrames = fall * Rate;
            var whole = sound.Edit;
            bool fades = whole.In > 0 || whole.Out > 0;
            while (at < stop)
            {
                if (!reader.Started || reader.Used >= reader.Piece.Length)
                {
                    if (!reader.Next())
                        break;
                    reader.Used = 0;
                    reader.Started = true;
                }
                var piece = MemoryMarshal.Cast<byte, short>(reader.Piece[reader.Used..]);
                int count = Math.Min(piece.Length, stop - at);
                for (int i = 0; i < count; i++)
                {
                    double frame = (at + i) / 2;
                    float ramp = (float)Math.Clamp(Math.Min((frame - fadeFirst) / riseFrames, (fadeLast - frame) / fallFrames), 0, 1);
                    if (sound.Span != null)
                        ramp *= (float)Math.Clamp(Math.Min((frame - first) / RampFrames, (last - frame) / RampFrames), 0, 1);
                    if (fades)
                        ramp *= (float)Edit.SoundFade.Whole(from + frame / Rate, whole.Length, whole.In, whole.Out);
                    sum[at + i] += gain * ramp * piece[i];
                }
                at += count;
                reader.Used += count * 2;
            }
        }
        // Sounds that ended, went or were muted let go of their files.
        foreach (var gone in _readers.Keys.Where(k => !playing.Contains(k)).ToList())
        {
            _readers[gone]?.Dispose();
            _readers.Remove(gone);
        }
    }

    static Reader? Open(PlacedSound sound, double now)
    {
        AVFormatContext* format = null;
        string file = Edit.KairosSounds.Resolve(sound.File);
        try
        {
            ClipTranscoder.Check(ClipTranscoder.OpenInput(&format, file), "Opening the sound");
            ClipTranscoder.Check(ClipTranscoder.ReadStreams(format), "Reading the sound");
            int stream = ffmpeg.av_find_best_stream(format, AVMediaType.AVMEDIA_TYPE_AUDIO, -1, -1, null, 0);
            ffmpeg.avformat_close_input(&format);
            if (stream < 0)
                return null;
            var reader = new SoundReader(file, stream, 0, sound.Filter);
            try
            {
                reader.Seek(sound.From + (now - sound.Start) * sound.Tempo);
                return new Reader(reader, Math.Abs(sound.Tempo - 1) < 1e-9 ? null : new Edit.SoundTempo(sound.Tempo));
            }
            catch
            {
                reader.Dispose();
                throw;
            }
        }
        catch (ShareException)
        {
            // The file is gone: it stays silent here (the export says so).
            ffmpeg.avformat_close_input(&format);
            return null;
        }
    }

    void Drop()
    {
        foreach (var reader in _readers.Values)
            reader?.Dispose();
        _readers.Clear();
    }

    public void Dispose() => Drop();
}
