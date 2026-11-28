using FFmpeg.AutoGen;

namespace Kairos.Engine.Share;

/// <summary>An added sound played from Start to End (seconds of the edit), read from From seconds into its file.</summary>
public sealed record PlacedSound(string File, double Start, double End, double From, double Level)
{
    /// <summary>Seconds it rises and falls over at its ends (0: the 5 ms every sound has).</summary>
    public double FadeIn { get; init; }

    public double FadeOut { get; init; }

    /// <summary>The whole edit's own fade and length, laid over every sound (none: all zero).</summary>
    public (double In, double Out, double Length) Edit { get; init; }

    /// <summary>Its cleaning as FFmpeg text (<see cref="Edit.SoundCleaning"/>), on its whole file before its piece is cut out; null: none.</summary>
    public string? Filter { get; init; }

    /// <summary>How fast it plays (a video's sound over a faster or slower part): its file read that much faster, at the same pitch. 1: as it is.</summary>
    public double Tempo { get; init; } = 1;

    /// <summary>
    /// A piece of a longer sound (a video over the picture, cut with the part under it): the whole sound's ends on this
    /// piece's clock, which its fades are of; its own ends ease over 5 ms. Null: its own ends.
    /// </summary>
    public (double Start, double End)? Span { get; init; }
}

/// <summary>Sound tracks a player plays mixed, each at a gain that may change while it plays (set on any thread).</summary>
public sealed class TrackMix(IReadOnlyList<int> tracks, IReadOnlyList<double> gains)
{
    double[] _gains = [.. gains];

    /// <summary>The clip's sound tracks, 0-based (0: the first).</summary>
    public IReadOnlyList<int> Tracks { get; } = tracks;

    /// <summary>Each track's gain, in the order of <see cref="Tracks"/>; a new value is heard from the next piece on.</summary>
    public IReadOnlyList<double> Gains
    {
        get => Volatile.Read(ref _gains);
        set => Volatile.Write(ref _gains, [.. value]);
    }

    /// <summary>Each track's cleaning as FFmpeg text (null: none), in the order of <see cref="Tracks"/>; empty: none at all.</summary>
    public IReadOnlyList<string?> Filters { get; init; } = [];
}

/// <summary>
/// One sound track of a clip as 16-bit stereo at 48 kHz from a point on, trimmed (or led by silence) to start exactly
/// there. It reads its own open file, so it keeps ahead of the pictures however the file stores them. Not thread-safe.
/// With a filter the track goes through it as it is in the file, as the saved clip's sound graph filters a track before it
/// cuts it: the reading starts <see cref="Lead"/> before the seek point, so the filter has heard what comes before it and a
/// sample sounds the same wherever the playing started.
/// </summary>
sealed unsafe class SoundReader : IDisposable
{
    AVFormatContext* _format;
    AVCodecContext* _decoder;
    AVFrame* _samples;
    AVPacket* _packet;
    SwrContext* _swr;
    (int Channels, int Format, int Rate) _swrInput; // what _swr was built for
    readonly int _index;
    readonly AVRational _base;
    /// <summary>Clip time 0 (the video's first timestamp), in seconds.</summary>
    readonly double _origin;
    double _from;
    /// <summary>Time of the next sound sample once sound has started (pieces follow on without gaps).</summary>
    double _soundAt = double.NaN;
    byte[] _sound = [];
    int _soundLength;
    bool _eof, _done;

    /// <summary>
    /// What a filter hears before the seek point, in seconds: a little more than an even loudness weighs before a sample
    /// (<see cref="Edit.SoundCleaning.Even"/>: 14 pieces of 250 ms).
    /// </summary>
    public const double Lead = 4;

    readonly string? _filter;
    SoundFilter? _filtered;
    /// <summary>Where the sound given starts (the seek point); the file is read from <see cref="_from"/>, at or before it.</summary>
    double _wanted;
    /// <summary>The filter's piece being given.</summary>
    byte[] _clean = [];
    bool _ended;

    /// <param name="index">The track's stream in the file (it has a decoder).</param>
    /// <param name="filter">FFmpeg filter text the track goes through (<see cref="Edit.SoundCleaning"/>); null: none.</param>
    public SoundReader(string path, int index, double origin, string? filter = null)
    {
        _index = index;
        _origin = origin;
        _filter = filter;
        AVFormatContext* format = null;
        ClipTranscoder.Check(ClipTranscoder.OpenInput(&format, path), "Opening the clip");
        _format = format;
        try
        {
            ClipTranscoder.Check(ClipTranscoder.ReadStreams(format), "Reading the clip");
            AVStream* stream = format->streams[index];
            _base = stream->time_base;
            _decoder = SoundCodecs.OpenDecoder(stream);
            ClipPlayback.ReadOnly(format, index);
            _samples = ffmpeg.av_frame_alloc();
            _packet = ffmpeg.av_packet_alloc();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>Time of the piece <see cref="Next"/> gave.</summary>
    public double Time { get; private set; }

    /// <summary>The piece <see cref="Next"/> gave (valid until the next call).</summary>
    public ReadOnlySpan<byte> Sound => _filter != null ? _clean : _sound.AsSpan(0, _soundLength);

    public void Seek(double from)
    {
        _wanted = from;
        _from = _filter != null ? Math.Min(from, Math.Max(0, from - Lead)) : from;
        _filtered?.Dispose(); // the filter starts again with the reading
        _filtered = null;
        _ended = false;
        long target = (long)((_origin + _from) / ffmpeg.av_q2d(_base));
        if (ffmpeg.avformat_seek_file(_format, _index, long.MinValue, target, target, 0) < 0)
            ffmpeg.avformat_seek_file(_format, _index, long.MinValue, target, long.MaxValue, 0);
        ffmpeg.avcodec_flush_buffers(_decoder);
        SwrContext* swr = _swr;
        ffmpeg.swr_free(&swr);
        _swr = null;
        _soundAt = double.NaN;
        _soundLength = 0;
        _eof = _done = false;
    }

    /// <summary>The next piece at or after the seek point; false when the track has no more.</summary>
    public bool Next()
    {
        if (_filter == null)
            return Read();
        // Left out of what the filter gives: the lead, and what the filter itself gives late.
        _filtered ??= new SoundFilter(_filter, (long)Math.Round((_wanted - _from + Edit.SoundCleaning.Delay(_filter)) * ClipPlayback.SampleRate));
        long given = _filtered.Given;
        byte[] clean = [];
        // The filter holds sound back (an even loudness about two seconds): it is fed until it gives some, and at the
        // track's end it gives what it still holds.
        while (clean.Length == 0 && !_ended)
        {
            if (Read())
                clean = _filtered.Push(_sound.AsSpan(0, _soundLength));
            else
            {
                clean = _filtered.Flush();
                _ended = true;
            }
        }
        if (clean.Length == 0)
            return false; // the piece given last stays, as without a filter
        _clean = clean;
        Time = _wanted + given / (double)ClipPlayback.SampleRate;
        return true;
    }

    /// <summary>The next piece as the file has it.</summary>
    bool Read()
    {
        while (!_done)
        {
            if (Receive())
                return true;
            if (_eof)
            {
                _done = true;
                break;
            }
            if (!ClipPlayback.Feed(_format, _packet, _index, _decoder))
                _eof = true;
        }
        return false;
    }

    bool Receive()
    {
        while (true)
        {
            int got = ffmpeg.avcodec_receive_frame(_decoder, _samples);
            if (got == ffmpeg.AVERROR_EOF)
                _done = true;
            if (got < 0)
                return false;
            try
            {
                if (Convert(_samples))
                    return true;
            }
            finally
            {
                ffmpeg.av_frame_unref(_samples);
            }
        }
    }

    bool Convert(AVFrame* frame)
    {
        // Sound that changes in the middle of a file (another channel count, rate or sample format) gets a converter of its
        // own: the first frames' one reads past this frame's buffers
        var input = (frame->ch_layout.nb_channels, frame->format, frame->sample_rate);
        if (_swr != null && input != _swrInput)
        {
            SwrContext* old = _swr;
            ffmpeg.swr_free(&old);
            _swr = null;
        }
        _swrInput = input;
        if (_swr == null)
        {
            AVChannelLayout stereo;
            ffmpeg.av_channel_layout_default(&stereo, 2);
            SwrContext* swr = null;
            ClipTranscoder.Check(ffmpeg.swr_alloc_set_opts2(&swr, &stereo, AVSampleFormat.AV_SAMPLE_FMT_S16, ClipPlayback.SampleRate,
                &frame->ch_layout, (AVSampleFormat)frame->format, frame->sample_rate, 0, null), "Preparing the sound");
            _swr = swr;
            ClipTranscoder.Check(ffmpeg.swr_init(_swr), "Preparing the sound");
        }
        const int bytesPerFrame = ClipPlayback.BytesPerFrame;
        int room = ffmpeg.swr_get_out_samples(_swr, frame->nb_samples);
        if (_sound.Length < room * bytesPerFrame)
            _sound = new byte[room * bytesPerFrame * 2];
        int samples;
        fixed (byte* outData = _sound)
        {
            byte* outPtr = outData;
            samples = ffmpeg.swr_convert(_swr, &outPtr, room, frame->extended_data, frame->nb_samples);
        }
        if (samples <= 0)
            return false;

        double start = _soundAt;
        if (double.IsNaN(start))
        {
            long pts = frame->best_effort_timestamp == ffmpeg.AV_NOPTS_VALUE ? frame->pts : frame->best_effort_timestamp;
            start = pts * ffmpeg.av_q2d(_base) - _origin;
        }
        double end = start + samples / (double)ClipPlayback.SampleRate;
        if (end <= _from)
        {
            // Before the seek point: dropped, but the clock follows it.
            _soundAt = end;
            return false;
        }
        _soundLength = samples * bytesPerFrame;
        if (start < _from)
        {
            // Starts before the seek point: cut its head off so the sound begins exactly there.
            int skip = Math.Min(samples, (int)Math.Round((_from - start) * ClipPlayback.SampleRate)) * bytesPerFrame;
            Buffer.BlockCopy(_sound, skip, _sound, 0, _soundLength - skip);
            _soundLength -= skip;
            start = _from;
        }
        else if (double.IsNaN(_soundAt) && start > _from + 0.0005)
        {
            // The first sound comes a little after the seek point: silence before it keeps it in step with the pictures.
            int pad = (int)Math.Round((start - _from) * ClipPlayback.SampleRate) * bytesPerFrame;
            var padded = new byte[Math.Max(_sound.Length, pad + _soundLength)];
            Buffer.BlockCopy(_sound, 0, padded, pad, _soundLength);
            _sound = padded;
            _soundLength += pad;
            start = _from;
        }
        _soundAt = end;
        Time = start;
        return _soundLength > 0;
    }

    public void Dispose()
    {
        SwrContext* swr = _swr;
        ffmpeg.swr_free(&swr);
        _swr = null;
        AVFrame* f = _samples;
        ffmpeg.av_frame_free(&f);
        _samples = null;
        AVPacket* p = _packet;
        ffmpeg.av_packet_free(&p);
        _packet = null;
        _filtered?.Dispose();
        _filtered = null;
        AVCodecContext* c = _decoder;
        if (c != null)
            ffmpeg.avcodec_free_context(&c);
        _decoder = null;
        AVFormatContext* format = _format;
        if (format != null)
            ffmpeg.avformat_close_input(&format);
        _format = null;
    }
}
