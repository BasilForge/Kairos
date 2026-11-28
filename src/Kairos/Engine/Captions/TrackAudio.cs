using FFmpeg.AutoGen;
using Kairos.Engine.Share;

namespace Kairos.Engine.Captions;

/// <summary>One sound track as Whisper hears it, and where it starts in the clip (source seconds).</summary>
public sealed record TrackSound(float[] Samples, double Start);

/// <summary>Reads audio streams of a clip as 16 kHz mono with the FFmpeg next to Kairos (load it first).</summary>
public static class TrackAudio
{
    public const int Rate = 16000;

    /// <param name="stream">Which audio stream (0 = the first, the full mix in Kairos's clips).</param>
    public static TrackSound Read(string clip, int stream, IProgress<double>? progress, CancellationToken ct)
    {
        if (!File.Exists(clip))
            throw new CaptionException("The clip was not found.", CaptionException.Clip); // no path: it holds the Windows user name
        using var reader = new Reader(clip, stream);
        return reader.Read(progress, ct);
    }

    /// <summary>
    /// Parts of one audio stream at <paramref name="rate"/> (mono): each window's sound (source seconds), without ever
    /// holding the rest of the track (an hour at 48 kHz would be 690 MB).
    /// </summary>
    public static IReadOnlyList<float[]> ReadPieces(string clip, int stream, IReadOnlyList<(double Start, double End)> windows, int rate, CancellationToken ct)
    {
        if (!File.Exists(clip))
            throw new CaptionException("The clip was not found.", CaptionException.Clip);
        using var reader = new Reader(clip, stream, rate, windows);
        reader.Read(null, ct);
        return reader.Kept;
    }

    /// <summary>Owns every native object it creates.</summary>
    sealed unsafe class Reader : IDisposable
    {
        AVFormatContext* _format;
        AVCodecContext* _decoder;
        SwrContext* _swr;
        (int Channels, int Format, int Rate) _swrInput; // what _swr was built for
        AVPacket* _packet;
        AVFrame* _frame;
        readonly AVStream* _audio;
        /// <summary>Source time 0: where the picture starts (as the players and the editor count it).</summary>
        readonly double _origin;
        readonly double _duration;
        double _start = double.NaN;
        float[] _chunk = new float[Rate];
        /// <summary>The whole track's sound, one array the clip's length (handed out as it is), and how much of it is read.</summary>
        float[] _all = [];
        int _count;
        readonly int _rate;
        /// <summary>With windows only their sound is kept, each in its own list; how many samples have gone by.</summary>
        readonly IReadOnlyList<(double Start, double End)>? _windows;
        readonly List<float>[] _kept;
        long _at;

        /// <summary>The windows' sound, in their order.</summary>
        public IReadOnlyList<float[]> Kept => [.. _kept.Select(k => k.ToArray())];

        public Reader(string clip, int stream, int rate = Rate, IReadOnlyList<(double Start, double End)>? windows = null)
        {
            _rate = rate;
            _windows = windows;
            _kept = [.. (windows ?? []).Select(_ => new List<float>())];
            ClipTranscoder.RequireLoaded();
            _packet = ffmpeg.av_packet_alloc();
            _frame = ffmpeg.av_frame_alloc();
            try
            {
                AVFormatContext* format = null;
                ClipTranscoder.Check(ClipTranscoder.OpenInput(&format, clip), "Opening the clip");
                _format = format;
                ClipTranscoder.Check(ClipTranscoder.ReadStreams(format), "Reading the clip");
                AVStream* video = null;
                int seen = 0;
                for (int i = 0; i < format->nb_streams; i++)
                {
                    AVStream* s = format->streams[i];
                    if (s->codecpar->codec_type == AVMediaType.AVMEDIA_TYPE_AUDIO && seen++ == stream)
                        _audio = s;
                    else if (s->codecpar->codec_type == AVMediaType.AVMEDIA_TYPE_VIDEO && video == null &&
                             (s->disposition & ffmpeg.AV_DISPOSITION_ATTACHED_PIC) == 0)
                        video = s;
                    // Only the one sound track is read from the file.
                    if (s != _audio)
                        s->discard = AVDiscard.AVDISCARD_ALL;
                }
                if (_audio == null)
                    throw new CaptionException("The clip has no such sound track.", CaptionException.Clip);

                _decoder = SoundCodecs.OpenDecoder(_audio);

                AVStream* clock = video != null ? video : _audio;
                _origin = (clock->start_time == ffmpeg.AV_NOPTS_VALUE ? 0 : clock->start_time) * ffmpeg.av_q2d(clock->time_base);
                _duration = format->duration > 0 ? format->duration / (double)ffmpeg.AV_TIME_BASE : 0;
                if (windows == null)
                    _all = new float[_duration > 0 ? (int)Math.Min(int.MaxValue / 2, Math.Ceiling(_duration * _rate)) : _rate * 60];
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public TrackSound Read(IProgress<double>? progress, CancellationToken ct)
        {
            int percent = -1;
            while (ffmpeg.av_read_frame(_format, _packet) >= 0)
            {
                try
                {
                    ct.ThrowIfCancellationRequested();
                    if (_packet->stream_index != _audio->index)
                        continue;
                    if (ffmpeg.avcodec_send_packet(_decoder, _packet) >= 0)
                        Drain();
                    if (_duration > 0 && progress != null && _packet->pts != ffmpeg.AV_NOPTS_VALUE)
                    {
                        int now = (int)Math.Clamp((_packet->pts * ffmpeg.av_q2d(_audio->time_base) - _origin) / _duration * 100, 0, 99);
                        if (now != percent)
                            progress.Report((percent = now) / 100.0);
                    }
                }
                finally
                {
                    ffmpeg.av_packet_unref(_packet);
                }
            }
            ffmpeg.avcodec_send_packet(_decoder, null);
            Drain();
            if (_swr != null)
                Convert(null); // what the resampler still holds
            progress?.Report(1);
            // Up to a second short of the clip's length (its sound ends early): silence to its end, no second copy; else cut to it
            return new TrackSound(_all.Length - _count <= _rate ? _all : _all[.._count], double.IsNaN(_start) ? 0 : _start);
        }

        void Drain()
        {
            while (ffmpeg.avcodec_receive_frame(_decoder, _frame) >= 0)
            {
                Convert(_frame);
                ffmpeg.av_frame_unref(_frame);
            }
        }

        /// <param name="frame">null: flush the resampler.</param>
        void Convert(AVFrame* frame)
        {
            // Sound that changes in the middle of a file (another channel count, rate or sample format) gets a converter of
            // its own: the first frames' one reads past this frame's buffers
            if (frame != null)
            {
                var input = (frame->ch_layout.nb_channels, frame->format, frame->sample_rate);
                if (_swr != null && input != _swrInput)
                {
                    SwrContext* old = _swr;
                    ffmpeg.swr_free(&old);
                    _swr = null;
                }
                _swrInput = input;
            }
            if (_swr == null)
            {
                AVChannelLayout mono;
                ffmpeg.av_channel_layout_default(&mono, 1);
                SwrContext* swr = null;
                ClipTranscoder.Check(ffmpeg.swr_alloc_set_opts2(&swr, &mono, AVSampleFormat.AV_SAMPLE_FMT_FLT, _rate,
                    &frame->ch_layout, (AVSampleFormat)frame->format, frame->sample_rate, 0, null), "Preparing the sound");
                _swr = swr;
                ClipTranscoder.Check(ffmpeg.swr_init(_swr), "Preparing the sound");
            }
            if (frame != null && double.IsNaN(_start))
            {
                long pts = frame->best_effort_timestamp == ffmpeg.AV_NOPTS_VALUE ? frame->pts : frame->best_effort_timestamp;
                _start = pts == ffmpeg.AV_NOPTS_VALUE ? 0 : pts * ffmpeg.av_q2d(_audio->time_base) - _origin;
            }
            int room = ffmpeg.swr_get_out_samples(_swr, frame == null ? 0 : frame->nb_samples);
            if (room <= 0)
                return;
            if (_chunk.Length < room)
                _chunk = new float[room * 2];
            int got;
            fixed (float* outData = _chunk)
            {
                byte* outPtr = (byte*)outData;
                got = frame == null
                    ? ffmpeg.swr_convert(_swr, &outPtr, room, null, 0)
                    : ffmpeg.swr_convert(_swr, &outPtr, room, frame->extended_data, frame->nb_samples);
            }
            if (_windows == null)
            {
                if (_count + got > _all.Length) // longer than the clip said
                    Array.Resize(ref _all, Math.Max(_all.Length * 2, _count + got));
                _chunk.AsSpan(0, got).CopyTo(_all.AsSpan(_count));
                _count += got;
                return;
            }
            // Only what falls inside a window is kept: this chunk is samples _at.._at + got of the track, which starts at _start.
            double start = double.IsNaN(_start) ? 0 : _start;
            for (int w = 0; w < _windows.Count; w++)
            {
                long first = Math.Max(_at, (long)Math.Round((_windows[w].Start - start) * _rate));
                long last = Math.Min(_at + got, (long)Math.Round((_windows[w].End - start) * _rate));
                for (long i = first; i < last; i++)
                    _kept[w].Add(_chunk[i - _at]);
            }
            _at += got;
        }

        public void Dispose()
        {
            SwrContext* swr = _swr;
            ffmpeg.swr_free(&swr);
            _swr = null;
            AVFrame* frame = _frame;
            ffmpeg.av_frame_free(&frame);
            _frame = null;
            AVPacket* packet = _packet;
            ffmpeg.av_packet_free(&packet);
            _packet = null;
            AVCodecContext* decoder = _decoder;
            ffmpeg.avcodec_free_context(&decoder);
            _decoder = null;
            AVFormatContext* format = _format;
            if (format != null)
                ffmpeg.avformat_close_input(&format);
            _format = null;
        }
    }
}
