using FFmpeg.AutoGen;

namespace Kairos.Engine.Share;

/// <summary>
/// Runs an FFmpeg sound filter (less noise, an even loudness) on 16-bit stereo sound at 48 kHz, with the same filter text
/// the export uses: the sound twin of <see cref="Edit.FrameFilter"/>. Sound goes in piece by piece and comes out when the
/// filter has it (these filters hold some back, an even loudness about two seconds), every sample at the place it went in
/// at. Not thread-safe: one caller.
/// </summary>
sealed unsafe class SoundFilter : IDisposable
{
    const int Rate = ClipPlayback.SampleRate, FrameBytes = ClipPlayback.BytesPerFrame;

    AVFilterGraph* _graph;
    readonly AVFilterContext* _source;
    readonly AVFilterContext* _sink;
    AVFrame* _in;
    AVFrame* _out;
    /// <summary>Samples taken in (the next piece's timestamp), and the sample the next piece given starts with.</summary>
    long _taken, _next;
    readonly long _skip;
    bool _flushed;

    /// <param name="skip">Samples left out of what it gives first (sound taken in only so the filter hears what came before).</param>
    public SoundFilter(string filter, long skip = 0)
    {
        ClipTranscoder.RequireLoaded();
        _next = _skip = skip;
        _graph = ffmpeg.avfilter_graph_alloc();
        _graph->nb_threads = 1; // small pieces, many calls: no thread start-up each time
        try
        {
            FilterChain.Build(_graph, sound: true, $"time_base=1/{Rate}:sample_rate={Rate}:sample_fmt=s16:channel_layout=stereo",
                filter + $",aformat=sample_fmts=s16:sample_rates={Rate}:channel_layouts=stereo", "Sound filter", out _source, out _sink);
            _in = ffmpeg.av_frame_alloc();
            _out = ffmpeg.av_frame_alloc();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>Samples given so far.</summary>
    public long Given => _next - _skip;

    /// <summary>Takes a piece of sound and returns what is ready (nothing while the filter still holds it back).</summary>
    public byte[] Push(ReadOnlySpan<byte> pcm)
    {
        int samples = pcm.Length / FrameBytes;
        if (samples == 0 || _flushed)
            return [];
        _in->format = (int)AVSampleFormat.AV_SAMPLE_FMT_S16;
        _in->sample_rate = Rate;
        ffmpeg.av_channel_layout_default(&_in->ch_layout, 2);
        _in->nb_samples = samples;
        ClipTranscoder.Check(ffmpeg.av_frame_get_buffer(_in, 0), "Preparing the sound");
        pcm[..(samples * FrameBytes)].CopyTo(new Span<byte>(_in->data[0], samples * FrameBytes));
        _in->pts = _taken;
        _taken += samples;
        int sent = ffmpeg.av_buffersrc_add_frame_flags(_source, _in, 0);
        ffmpeg.av_frame_unref(_in);
        ClipTranscoder.Check(sent, "Sound filter");
        return Drain();
    }

    /// <summary>The end of the sound: what the filter still held back.</summary>
    public byte[] Flush()
    {
        if (_flushed)
            return [];
        _flushed = true;
        ClipTranscoder.Check(ffmpeg.av_buffersrc_add_frame_flags(_source, null, 0), "Sound filter");
        return Drain();
    }

    byte[] Drain()
    {
        var result = new List<byte>();
        while (true)
        {
            int got = ffmpeg.av_buffersink_get_frame(_sink, _out);
            if (got == ffmpeg.AVERROR(ffmpeg.EAGAIN) || got == ffmpeg.AVERROR_EOF)
                break;
            ClipTranscoder.Check(got, "Sound filter");
            // Each sample at its own place, by the filter's timestamps: what comes before the next one wanted is left out,
            // and a stretch the filter never gave is silence.
            long at = _out->pts == ffmpeg.AV_NOPTS_VALUE ? _next
                : ffmpeg.av_rescale_q(_out->pts, ffmpeg.av_buffersink_get_time_base(_sink), new AVRational { num = 1, den = Rate });
            int skip = (int)Math.Clamp(_next - at, 0, _out->nb_samples);
            if (at > _next)
            {
                result.AddRange(new byte[(at - _next) * FrameBytes]);
                _next = at;
            }
            result.AddRange(new ReadOnlySpan<byte>(_out->data[0] + skip * FrameBytes, (_out->nb_samples - skip) * FrameBytes));
            _next += _out->nb_samples - skip;
            ffmpeg.av_frame_unref(_out);
        }
        return [.. result];
    }

    public void Dispose()
    {
        AVFrame* frame = _in;
        ffmpeg.av_frame_free(&frame);
        frame = _out;
        ffmpeg.av_frame_free(&frame);
        _in = _out = null;
        AVFilterGraph* graph = _graph;
        if (graph != null)
            ffmpeg.avfilter_graph_free(&graph);
        _graph = null;
    }
}
