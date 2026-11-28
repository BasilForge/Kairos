using FFmpeg.AutoGen;
using Kairos.Engine.Share;

namespace Kairos.Engine.Edit;

/// <summary>
/// Plays sound faster or slower at the same pitch (FFmpeg's atempo, as the export does), for the preview of a part at
/// another speed: 48 kHz stereo 16-bit in, the same out. Not thread-safe: one caller.
/// </summary>
public sealed unsafe class SoundTempo : IDisposable
{
    const int Rate = 48_000, Channels = 2, FrameBytes = 4;

    AVFilterGraph* _graph;
    readonly AVFilterContext* _source;
    readonly AVFilterContext* _sink;
    AVFrame* _out;
    long _pts;
    bool _flushed;

    public SoundTempo(double factor) : this(EditGraph.TempoChain(factor))
    {
    }

    /// <summary>
    /// A part with a speed ramp, from <paramref name="from"/> source seconds into it: each of its steps
    /// (<see cref="SpeedRamp.Steps"/>) through a tempo of its own, which also reads <see cref="SpeedRamp.StepOverlap"/> around
    /// its stretch (atempo loses a little at both ends) and gives exactly its own stretch's sound, one after another.
    /// </summary>
    public SoundTempo(SpeedRamp ramp, double from)
    {
        _steps = ramp.Steps();
        _from = from;
        while (_next < _steps.Count - 1 && _steps[_next].To <= from)
            _next++;
        Begin([]);
    }

    /// <summary>A step being heard: its tempo, the sound it gives to leave out first (its lead-in), and the sound it still gives.</summary>
    sealed class Step(SoundTempo tempo, int skip, long budget)
    {
        public SoundTempo Tempo { get; } = tempo;
        public int Skip = skip;
        public long Budget = budget;
        public readonly List<byte> Held = [];
    }

    readonly IReadOnlyList<(double From, double To, double Rate)>? _steps;
    readonly double _from;
    int _next;
    readonly List<Step> _active = [];
    /// <summary>The sound last taken in (a step's lead-in), and how many samples were taken in so far.</summary>
    readonly List<byte> _history = [];
    long _taken;

    /// <summary>The next step starts: its lead-in from what was taken in last.</summary>
    void Begin(List<byte> result)
    {
        var (stepFrom, to, rate) = _steps![_next++];
        double from = Math.Max(stepFrom, _from);
        int lead = Math.Min(_history.Count / FrameBytes, (int)Math.Round(SpeedRamp.StepOverlap * Rate));
        var step = new Step(new SoundTempo(rate), (int)Math.Round(lead / rate) * FrameBytes, (long)Math.Round((to - from) / rate * Rate) * FrameBytes);
        _active.Add(step);
        if (lead > 0)
            Give(step, step.Tempo.Push(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_history)[^(lead * FrameBytes)..]), result);
    }

    /// <summary>A step's sound: past its lead-in, up to its own length, in order (a later step's waits for the one before).</summary>
    void Give(Step step, ReadOnlySpan<byte> sound, List<byte> result)
    {
        int skip = Math.Min(step.Skip, sound.Length);
        step.Skip -= skip;
        sound = sound[skip..];
        int keep = (int)Math.Min(sound.Length, step.Budget);
        step.Budget -= keep;
        (_active[0] == step ? result : step.Held).AddRange(sound[..keep].ToArray());
        while (_active.Count > 0 && _active[0].Budget == 0 && _active[0].Skip == 0)
        {
            _active[0].Tempo.Dispose();
            _active.RemoveAt(0);
            if (_active.Count > 0)
            {
                result.AddRange(_active[0].Held);
                _active[0].Held.Clear();
            }
        }
    }

    byte[] PushSteps(ReadOnlySpan<byte> pcm)
    {
        var result = new List<byte>();
        int at = 0, total = pcm.Length / FrameBytes * FrameBytes;
        while (at < total)
        {
            long start = _next < _steps!.Count ? (long)Math.Round((_steps[_next].From - _from) * Rate) : long.MaxValue;
            if (_taken >= start)
            {
                Begin(result);
                continue;
            }
            int take = (int)Math.Min((total - at) / FrameBytes, start - _taken) * FrameBytes;
            var slice = pcm.Slice(at, take);
            foreach (var step in _active.ToList())
                if (_active.Contains(step))
                    Give(step, step.Tempo.Push(slice), result);
            _history.AddRange(slice.ToArray());
            int keep = (int)Math.Round(SpeedRamp.StepOverlap * Rate) * FrameBytes;
            if (_history.Count > keep)
                _history.RemoveRange(0, _history.Count - keep);
            _taken += take / FrameBytes;
            at += take;
        }
        return [.. result];
    }

    /// <summary>The end: each step still going gives what its tempo held back.</summary>
    byte[] FlushSteps()
    {
        var result = new List<byte>();
        foreach (var step in _active.ToList())
            if (_active.Contains(step))
                Give(step, step.Tempo.Flush(), result);
        foreach (var step in _active)
        {
            result.AddRange(step.Held); // its tempo gave less than its length: what there is
            step.Tempo.Dispose();
        }
        _active.Clear();
        return [.. result];
    }
    SoundTempo(string tempo)
    {
        ClipTranscoder.RequireLoaded();
        _graph = ffmpeg.avfilter_graph_alloc();
        _graph->nb_threads = 1;
        string args = $"time_base=1/{Rate}:sample_rate={Rate}:sample_fmt=s16:channel_layout=stereo";
        string text = tempo + $",aformat=sample_fmts=s16:sample_rates={Rate}:channel_layouts=stereo";
        FilterChain.Build(_graph, sound: true, args, text, "Sound speed", out _source, out _sink);
        _out = ffmpeg.av_frame_alloc();
    }

    /// <summary>Takes a piece of sound and returns what is ready at the new speed (atempo holds a little back).</summary>
    public byte[] Push(ReadOnlySpan<byte> pcm)
    {
        if (_steps != null)
            return _flushed ? [] : PushSteps(pcm);
        int samples = pcm.Length / FrameBytes;
        if (samples == 0 || _flushed)
            return [];
        AVFrame* frame = ffmpeg.av_frame_alloc();
        try
        {
            frame->format = (int)AVSampleFormat.AV_SAMPLE_FMT_S16;
            frame->sample_rate = Rate;
            ffmpeg.av_channel_layout_default(&frame->ch_layout, Channels);
            frame->nb_samples = samples;
            ClipTranscoder.Check(ffmpeg.av_frame_get_buffer(frame, 0), "Preparing the sound");
            pcm[..(samples * FrameBytes)].CopyTo(new Span<byte>(frame->data[0], samples * FrameBytes));
            frame->pts = _pts;
            _pts += samples;
            ClipTranscoder.Check(ffmpeg.av_buffersrc_add_frame_flags(_source, frame, 0), "Sound speed");
        }
        finally
        {
            ffmpeg.av_frame_free(&frame);
        }
        return Drain();
    }

    /// <summary>The sound still held back, at the end of the part.</summary>
    public byte[] Flush()
    {
        if (_flushed)
            return [];
        _flushed = true;
        if (_steps != null)
            return FlushSteps();
        ClipTranscoder.Check(ffmpeg.av_buffersrc_add_frame_flags(_source, null, 0), "Sound speed");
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
            ClipTranscoder.Check(got, "Sound speed");
            result.AddRange(new ReadOnlySpan<byte>(_out->data[0], _out->nb_samples * FrameBytes).ToArray());
            ffmpeg.av_frame_unref(_out);
        }
        return [.. result];
    }

    public void Dispose()
    {
        foreach (var step in _active)
            step.Tempo.Dispose();
        _active.Clear();
        AVFrame* frame = _out;
        ffmpeg.av_frame_free(&frame);
        _out = null;
        AVFilterGraph* graph = _graph;
        if (graph != null)
            ffmpeg.avfilter_graph_free(&graph);
        _graph = null;
    }
}
