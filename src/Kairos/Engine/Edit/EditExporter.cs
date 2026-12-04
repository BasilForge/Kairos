using FFmpeg.AutoGen;
using Kairos.Engine.Share;

namespace Kairos.Engine.Edit;

/// <summary>An edit written to fit a size: the picture's and the sound's bitrates, and the most bytes the file may take.</summary>
public sealed record SizeTarget(long VideoBitrate, long AudioBitrate, long MaxBytes)
{
    /// <summary>A rate the user picked, with no size to hold to: written once, in the page's format (not H.264 as a share copy).</summary>
    public const long NoLimit = long.MaxValue;
}

/// <summary>
/// Writes an edited clip in one pass with the FFmpeg that OBS ships: the video decoded on the graphics card when it
/// can, through the edit's picture graph, encoded on the graphics card with Kairos's codec and quality; the sound
/// tracks the edit uses decoded, mixed and cut by its sound graph, encoded as one AAC track. Written through a part
/// file (index first) that is only renamed when everything succeeded; a failure or a cancel leaves nothing. Only the
/// source the parts use is read and filtered: long gaps between them are jumped over.
/// </summary>
public static unsafe class EditExporter
{
    static readonly AVRational Microseconds = new() { num = 1, den = ffmpeg.AV_TIME_BASE };

    static readonly Lock PriorityLock = new();
    static int _saving;
    static System.Diagnostics.ProcessPriorityClass _priorityBefore;

    /// <summary>
    /// While any save runs, the whole process runs below normal: FFmpeg's own decode, filter and encode threads as well,
    /// so a game in front keeps its CPU.
    /// </summary>
    static void LowerProcess()
    {
        lock (PriorityLock)
        {
            if (_saving++ > 0)
                return;
            try
            {
                using var self = System.Diagnostics.Process.GetCurrentProcess();
                _priorityBefore = self.PriorityClass;
                if (_priorityBefore is System.Diagnostics.ProcessPriorityClass.Normal or System.Diagnostics.ProcessPriorityClass.AboveNormal
                    or System.Diagnostics.ProcessPriorityClass.High)
                    self.PriorityClass = System.Diagnostics.ProcessPriorityClass.BelowNormal;
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                _priorityBefore = System.Diagnostics.ProcessPriorityClass.BelowNormal; // left as it is
            }
        }
    }

    static void RestoreProcess()
    {
        lock (PriorityLock)
        {
            if (--_saving > 0 || _priorityBefore == System.Diagnostics.ProcessPriorityClass.BelowNormal)
                return;
            try
            {
                using var self = System.Diagnostics.Process.GetCurrentProcess();
                if (self.PriorityClass == System.Diagnostics.ProcessPriorityClass.BelowNormal)
                    self.PriorityClass = _priorityBefore;
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
            }
        }
    }

    /// <param name="format">"h264", "hevc" or "av1"; null: <see cref="DefaultFormat"/>.</param>
    /// <param name="size">Written to fit a size in one pass, as a share copy is (H.264 at a bitrate); with <see cref="SizeTarget.NoLimit"/>,
    /// at its rate in <paramref name="format"/>; null: the plan's quality.</param>
    /// <param name="encoders">The encoders to try, in order (tests); null: the format's.</param>
    public static ShareResult Export(string source, string target, EditGraph graph, EncoderPlan plan, IProgress<double>? progress,
        CancellationToken ct, string? format = null, SizeTarget? size = null, IEnumerable<string>? encoders = null)
    {
        ClipTranscoder.RequireLoaded();
        string temp = $"{target}.{Guid.NewGuid():N}.part";
        var thread = Thread.CurrentThread;
        var priority = thread.Priority;
        thread.Priority = ThreadPriority.BelowNormal; // a game in front keeps its CPU
        LowerProcess();
        try
        {
            var failures = new List<string>();
            bool hardwareDecode = true;
            var info = ClipTranscoder.Probe(source);
            bool av1Plan = (format ?? DefaultFormat(info.VideoCodec, info.Width)) == "av1"; // the format the callers planned for
            foreach (string encoder in encoders ?? (size is { MaxBytes: not SizeTarget.NoLimit } ? ClipTranscoder.DefaultEncoders : Encoders(info.VideoCodec, info.Width, format)))
            {
                if (ffmpeg.avcodec_find_encoder_by_name(encoder) == null)
                    continue;
                var encoderPlan = ForEncoder(plan, av1Plan, encoder);
                try
                {
                    long bitrate = size?.VideoBitrate ?? 0;
                    for (int attempt = 0; ; attempt++)
                    {
                        long videoBytes;
                        try
                        {
                            videoBytes = Run(source, temp, graph, encoderPlan, encoder, hardwareDecode, progress, ct, size, bitrate, strict: attempt > 0);
                        }
                        catch (HardwareDecodeFailedException)
                        {
                            hardwareDecode = false;
                            ClipTranscoder.TryDelete(temp);
                            videoBytes = Run(source, temp, graph, encoderPlan, encoder, hardwareDecode, progress, ct, size, bitrate, strict: attempt > 0);
                        }
                        LastPasses = attempt + 1;
                        long bytes = new FileInfo(temp).Length;
                        if (size == null || bytes <= size.MaxBytes)
                        {
                            string final = ClipTranscoder.Place(temp, target);
                            progress?.Report(1);
                            return new ShareResult(final, bytes, encoder);
                        }
                        bitrate = ClipTranscoder.SizeRetry(encoder, bitrate, bytes, videoBytes, size.MaxBytes, attempt);
                        ClipTranscoder.TryDelete(temp);
                    }
                }
                catch (EncoderFailedException e)
                {
                    failures.Add($"{encoder}: {e.Message}");
                    ClipTranscoder.TryDelete(temp);
                }
            }
            throw new ShareException("No video encoder could be started. " + string.Join("; ", failures));
        }
        finally
        {
            ClipTranscoder.TryDelete(temp);
            thread.Priority = priority;
            RestoreProcess();
        }
    }

    /// <summary>The widest picture NVENC's H.264 takes: a wider clip stays in its own codec, not on the CPU's slow x264.</summary>
    internal const int H264MaxWidth = 4096;

    /// <summary>What an edit is written as unless the user chose: H.264 opens everywhere.</summary>
    public static string DefaultFormat(string codec, int width) => width > H264MaxWidth ? codec : "h264";

    /// <summary>
    /// The plan as <paramref name="encoder"/> reads its CQ: an AV1 plan's is on AV1's 1-63 scale, so an AV1 export that falls
    /// to the H.264 encoders (a card without AV1) gets it on their 1-51 scale, as the same export in H.264 has it.
    /// </summary>
    internal static EncoderPlan ForEncoder(EncoderPlan plan, bool av1Plan, string encoder) =>
        av1Plan && !encoder.StartsWith("av1_", StringComparison.Ordinal) ? plan with { Cq = (int)EncoderCatalog.Cq51(plan.Cq, Settings.VideoCodec.Av1) } : plan;

    /// <summary>The chosen format on the graphics card first, then H.264 as sharing does.</summary>
    internal static IEnumerable<string> Encoders(string codec, int width, string? format = null)
    {
        string[] first = (format ?? DefaultFormat(codec, width)) switch
        {
            "av1" => ["av1_nvenc", "av1_amf", "av1_mf"],
            "hevc" => ["hevc_nvenc", "hevc_amf", "hevc_mf"],
            _ => [],
        };
        return first.Concat(ClipTranscoder.DefaultEncoders);
    }

    /// <summary>Pictures decoded by the last export (tests: a short part must not decode the whole clip).</summary>
    internal static long LastDecodedFrames;

    /// <summary>Pictures the last export put through its picture graph (tests: the ones between the parts are not).</summary>
    internal static long LastFramesFiltered;

    /// <summary>Jumps over a gap between the parts in the last export.</summary>
    internal static int LastSeeks;

    /// <summary>Times the last export was written (a size target written again once).</summary>
    internal static int LastPasses;

    /// <returns>The bytes of the video written.</returns>
    static long Run(string source, string temp, EditGraph graph, EncoderPlan plan, string encoder, bool hardwareDecode,
        IProgress<double>? progress, CancellationToken ct, SizeTarget? size, long bitrate, bool strict)
    {
        using var pass = new Pass(source, graph, plan) { Size = size, Bitrate = bitrate, Strict = strict };
        pass.Open(hardwareDecode, encoder, temp);
        pass.Convert(progress, ct);
        LastDecodedFrames = pass.FramesDecoded;
        LastFramesFiltered = pass.FramesFiltered;
        LastSeeks = pass.Seeks;
        return pass.VideoBytes;
    }

    /// <summary>Stage timing for the measuring harness (--perf export): where a save's time goes. Off, each call site costs one bool check.</summary>
    internal static bool Profile;
    internal static readonly string[] StageNames = ["read", "decode", "transfer", "filter", "encode", "write", "sound"];
    internal static readonly long[] StageTicks = new long[StageNames.Length];
    const int StRead = 0, StDecode = 1, StTransfer = 2, StFilter = 3, StEncode = 4, StWrite = 5, StSound = 6;
    static long Now() => Profile ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
    static void Took(int stage, long since)
    {
        if (Profile)
            StageTicks[stage] += System.Diagnostics.Stopwatch.GetTimestamp() - since;
    }

    internal sealed class Pass : IDisposable
    {
        readonly ClipTranscoder.Input _input;
        readonly EditGraph _graph;
        readonly EncoderPlan _plan;
        readonly double _duration;
        readonly AVRational _rate;
        readonly long _origin;
        /// <summary>Reading starts this far before the first kept moment (so the sound is there from it) and runs this
        /// far past the last (so every picture up to it is decoded).</summary>
        const double Lead = 2, Tail = 1;
        bool _videoEnded;
        readonly HashSet<int> _audioEnded = [];
        AVCodecContext* _videoDecoder;
        AVBufferRef* _device;
        AVCodecContext* _videoEncoder;

        AVFilterGraph* _videoGraph;
        AVFilterGraph* _audioGraph;
        AVFilterContext* _videoSource;
        AVFilterContext* _videoSink;

        readonly Dictionary<int, (IntPtr Decoder, IntPtr Source)> _audio = []; // stream index -> decoder, abuffer
        AVFormatContext* _output;
        AVStream* _outVideo;
        readonly List<SoundTrack> _sounds = []; // the MP4's sound tracks, in order
        AVFrame* _frame;
        AVFrame* _transfer;
        AVFrame* _filtered;
        AVPacket* _packet;
        long _framesDecoded;
        public long FramesDecoded => _framesDecoded;
        public long FramesFiltered { get; private set; }
        public int Seeks { get; private set; }
        public long VideoBytes { get; private set; }

        /// <summary>Written to a size (null: at the plan's quality), at <see cref="Bitrate"/>; <see cref="Strict"/>: a retry's buffer.</summary>
        public SizeTarget? Size { get; init; }
        public long Bitrate { get; init; }
        public bool Strict { get; init; }

        int _lastPercent = -1;
        string _encoderName = "";

        public Pass(string source, EditGraph graph, EncoderPlan plan)
        {
            _input = new ClipTranscoder.Input(source);
            _graph = graph;
            _plan = plan;
            AVFormatContext* f = _input.Format;
            _duration = f->duration > 0 ? f->duration / (double)ffmpeg.AV_TIME_BASE : 0;
            AVStream* v = _input.Video;
            double fps = ffmpeg.av_q2d(v->avg_frame_rate);
            if (!(fps > 0) || !double.IsFinite(fps))
                fps = ffmpeg.av_q2d(v->r_frame_rate);
            _rate = ffmpeg.av_d2q(graph.OutputFps > 0 ? graph.OutputFps : fps > 0 ? fps : 60, 100_000);
            _origin = ClipTranscoder.VideoOrigin(v);
            _sourceFps = fps > 0 ? fps : 60;
            // A zoomed still's copies sit a fraction of a frame apart: microseconds tell them apart.
            _graphBase = graph.ZoomedStills.Count > 0 ? Microseconds : v->time_base;
        }

        readonly double _sourceFps;
        /// <summary>The picture graph's clock (the clip's own, or microseconds for zoomed stills).</summary>
        readonly AVRational _graphBase;
        /// <summary>The zoomed stills already handed over (each by its start).</summary>
        readonly HashSet<double> _stillsGiven = [];

        public void Open(bool hardwareDecode, string encoder, string temp)
        {
            _encoderName = encoder;
            _videoDecoder = HardwareDecoding.OpenVideo(_input.Video, hardwareDecode, out _device);
            _frame = ffmpeg.av_frame_alloc();
            _transfer = ffmpeg.av_frame_alloc();
            _filtered = ffmpeg.av_frame_alloc();
            _packet = ffmpeg.av_packet_alloc();
            OpenAudio();
            OpenOutput(temp);
        }

        /// <summary>A decoder and a graph input per sound track the edit uses, and the AAC encoder for the mix.</summary>
        void OpenAudio()
        {
            if (_graph.Audio.Length == 0)
                return;
            var streams = new List<int>();
            for (int i = 0; i < _input.Format->nb_streams; i++)
                if (_input.Format->streams[i]->codecpar->codec_type == AVMediaType.AVMEDIA_TYPE_AUDIO)
                    streams.Add(i);
            _audioGraph = ffmpeg.avfilter_graph_alloc();
            AVFilterInOut* outputs = null;
            foreach (int n in _graph.AudioStreams)
            {
                if (n >= streams.Count)
                    throw new ShareException($"The clip has no sound track {n + 1}.");
                AVStream* s = _input.Format->streams[streams[n]];
                AVCodecContext* decoder = SoundCodecs.OpenDecoder(s);
                _audio[s->index] = ((IntPtr)decoder, IntPtr.Zero); // kept at once: a sound input that fails next still frees it (Dispose)
                string args = SoundCodecs.BufferArgs(decoder, s->time_base);
                AVFilterContext* abuffer = null;
                ClipTranscoder.Check(ffmpeg.avfilter_graph_create_filter(&abuffer, ffmpeg.avfilter_get_by_name("abuffer"), $"a{n}", args, null,
                    _audioGraph), "Sound input");
                _audio[s->index] = ((IntPtr)decoder, (IntPtr)abuffer);

                AVFilterInOut* o = ffmpeg.avfilter_inout_alloc();
                o->name = ffmpeg.av_strdup($"a{n}");
                o->filter_ctx = abuffer;
                o->pad_idx = 0;
                o->next = outputs;
                outputs = o;
            }

            AVFilterInOut* inputs = null;
            string text = _graph.Audio;
            for (int o = _graph.AudioOutputs.Count - 1; o >= 0; o--)
            {
                string label = _graph.AudioOutputs[o];
                var track = new SoundTrack { Encoder = SoundCodecs.OpenAac(Size?.AudioBitrate ?? 192_000), Name = o < _graph.AudioNames.Count ? _graph.AudioNames[o] : null };
                _sounds.Insert(0, track);

                AVFilterContext* sink = null;
                ClipTranscoder.Check(ffmpeg.avfilter_graph_create_filter(&sink, ffmpeg.avfilter_get_by_name("abuffersink"), label, null, null,
                    _audioGraph), "Sound output");
                track.Sink = sink;
                AVFilterInOut* input = ffmpeg.avfilter_inout_alloc();
                input->name = ffmpeg.av_strdup(label);
                input->filter_ctx = sink;
                input->pad_idx = 0;
                input->next = inputs;
                inputs = input;
                text = text.Replace($"[{label}]", $",{SoundCodecs.LimitedAac}[{label}]");
            }
            try
            {
                ClipTranscoder.Check(ffmpeg.avfilter_graph_parse_ptr(_audioGraph, text, &inputs, &outputs, null), "Sound edit");
                ClipTranscoder.Check(ffmpeg.avfilter_graph_config(_audioGraph, null), "Sound edit");
            }
            finally
            {
                ffmpeg.avfilter_inout_free(&inputs);
                ffmpeg.avfilter_inout_free(&outputs);
            }
            foreach (var track in _sounds)
                ffmpeg.av_buffersink_set_frame_size(track.Sink, (uint)track.Encoder->frame_size);
        }

        /// <summary>The picture graph, built from the first decoded picture (its size and format).</summary>
        void OpenVideoGraph(AVFrame* first)
        {
            AVRational tb = _graphBase;
            string args = $"video_size={first->width}x{first->height}:pix_fmt={first->format}:time_base={tb.num}/{tb.den}:pixel_aspect=1/1" +
                $":colorspace={(int)first->colorspace}:range={(int)first->color_range}";
            _videoGraph = ffmpeg.avfilter_graph_alloc();
            string text = _graph.Video.Replace("[vout]", ",format=nv12,setsar=1[vout]");
            if (HdrVideo.IsPq(first->color_trc))
                text = $"[vin]{HdrVideo.SdrFilter}[vsdr];" + text.Replace("[vin]", "[vsdr]"); // the edit's looks work on SDR, as its preview shows
            FilterChain.Build(_videoGraph, sound: false, args, text, "Picture edit", out _videoSource, out _videoSink, "vin", "vout");
        }

        void OpenVideoEncoder(AVFrame* first)
        {
            var (range, space, primaries, trc) = (first->color_range, first->colorspace, first->color_primaries, first->color_trc);
            _videoEncoder = ClipTranscoder.OpenVideoEncoder(_encoderName, _device, enc =>
            {
                enc->width = ffmpeg.av_buffersink_get_w(_videoSink); // what the graph gives: a chosen height differs from the clip
                enc->height = ffmpeg.av_buffersink_get_h(_videoSink);
                enc->pix_fmt = AVPixelFormat.AV_PIX_FMT_NV12;
                enc->sample_aspect_ratio = new AVRational { num = 1, den = 1 };
                enc->framerate = _rate;
                enc->time_base = new AVRational { num = _rate.den, den = _rate.num };
                long max = (long)_plan.MaxBitrateKbps * 1000;
                // Media Foundation and x264 take a mean bitrate: half the cap, the cap as the peak.
                enc->bit_rate = _encoderName is "libx264" or "h264_mf" or "hevc_mf" or "av1_mf" ? max / 2 : 0;
                enc->rc_max_rate = max;
                enc->rc_buffer_size = (int)Math.Min(int.MaxValue, max * 2);
                enc->gop_size = Math.Max(1, (int)Math.Round(ffmpeg.av_q2d(_rate)));
                if (Size != null)
                {
                    // As a share copy is written (the same settings as before, when the edit was converted after it).
                    enc->bit_rate = Bitrate;
                    (enc->rc_max_rate, enc->rc_buffer_size) = ClipTranscoder.SizeVbv(Bitrate, Strict);
                    enc->gop_size = Math.Max(1, (int)Math.Round(ffmpeg.av_q2d(_rate) * 2));
                }
                (enc->color_range, enc->colorspace, enc->color_primaries, enc->color_trc) = (range, space, primaries, trc);
                if (HdrVideo.IsPq(trc))
                    HdrVideo.TagSdr(enc); // OpenVideoGraph made it SDR
            }, Size != null ? ClipTranscoder.ShareEncoderOptions(_encoderName) : Options(_encoderName, _plan));
        }

        /// <summary>Constant quality at the recording's CQ, capped at its bitrate (like Kairos's own recordings).</summary>
        internal static (string, string)[] Options(string name, EncoderPlan plan)
        {
            string cq = plan.Cq.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string preset = plan.Preset.StartsWith('p') ? plan.Preset : "p5";
            // AMF's level runs the other way (EncoderCatalog.AmfQvbrLevel); an AV1 plan's CQ is on its 1-63 scale, the others' on 1-51.
            string amfLevel = EncoderCatalog.AmfQvbrLevel(plan.Cq, name == "av1_amf" ? Settings.VideoCodec.Av1 : Settings.VideoCodec.H264)
                .ToString(System.Globalization.CultureInfo.InvariantCulture);
            return name switch
            {
                "av1_nvenc" or "hevc_nvenc" or "h264_nvenc" => [("preset", preset), ("tune", "hq"), ("rc", "vbr"), ("cq", cq), ("spatial-aq", "1")],
                "av1_amf" or "hevc_amf" or "h264_amf" => [("usage", "transcoding"), ("quality", "quality"), ("rc", "qvbr"), ("qvbr_quality_level", amfLevel)],
                "h264_mf" or "hevc_mf" or "av1_mf" => [("hw_encoding", "1"), ("rate_control", "pc_vbr")],
                "libx264" => [("preset", "faster"), ("crf", cq)],
                _ => [],
            };
        }

        void OpenOutput(string path)
        {
            AVFormatContext* output = null;
            ClipTranscoder.Check(ffmpeg.avformat_alloc_output_context2(&output, null, "mp4", path), "Creating the MP4");
            _output = output;
        }

        /// <summary>The MP4's tracks and header, once the video encoder exists (it needs the first picture's size).</summary>
        void StartOutput(string path)
        {
            _outVideo = ffmpeg.avformat_new_stream(_output, null);
            ClipTranscoder.Check(ffmpeg.avcodec_parameters_from_context(_outVideo->codecpar, _videoEncoder), "Video track");
            if (_outVideo->codecpar->codec_id == AVCodecID.AV_CODEC_ID_HEVC)
                _outVideo->codecpar->codec_tag = ClipTranscoder.Hvc1Tag;
            _outVideo->time_base = _videoEncoder->time_base;
            _outVideo->avg_frame_rate = _rate;
            foreach (var track in _sounds)
            {
                track.Stream = ffmpeg.avformat_new_stream(_output, null);
                ClipTranscoder.Check(ffmpeg.avcodec_parameters_from_context(track.Stream->codecpar, track.Encoder), "Audio track");
                track.Stream->time_base = track.Encoder->time_base;
                if (track.Name != null)
                    ffmpeg.av_dict_set(&track.Stream->metadata, "handler_name", track.Name, 0); // the track's name, as Kairos records it
            }
            ClipTranscoder.Check(ffmpeg.avio_open(&_output->pb, path, ffmpeg.AVIO_FLAG_WRITE), "Writing the MP4");
            AVDictionary* options = null;
            ffmpeg.av_dict_set(&options, "movflags", "+faststart", 0);
            int result = ffmpeg.avformat_write_header(_output, &options);
            ffmpeg.av_dict_free(&options);
            ClipTranscoder.Check(result, "Writing the MP4 header");
        }

        string _path = "";

        public void Convert(IProgress<double>? progress, CancellationToken ct)
        {
            _path = Marshal(_output->url);
            int videoIndex = _input.Video->index;
            SeekNearStart();
            // The streams still needed: the pictures and each sound track the edit uses, until they pass the last kept
            // moment or their part of the edit has ended.
            var needed = new HashSet<int>(_audio.Keys) { videoIndex };
            var readTo = new Dictionary<int, double>(); // how far each needed stream has been read (source seconds)
            while (needed.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                long t0 = Now();
                int read = ffmpeg.av_read_frame(_input.Format, _packet);
                Took(StRead, t0);
                if (read == ffmpeg.AVERROR_EOF)
                    break;
                ClipTranscoder.Check(read, "Reading the clip");
                try
                {
                    int index = _packet->stream_index;
                    if (!needed.Contains(index))
                        continue;
                    if (Seconds(_packet) is { } seconds)
                        readTo[index] = seconds;
                    if (index == videoIndex && _packet->dts != ffmpeg.AV_NOPTS_VALUE)
                        _lastVideoDts = _packet->dts;
                    if (PastEnd(_packet))
                        needed.Remove(index);
                    else if (index == videoIndex)
                    {
                        long t1 = Now();
                        CheckDecode(ffmpeg.avcodec_send_packet(_videoDecoder, _packet));
                        Took(StDecode, t1);
                        ReceiveVideo(progress, ct);
                        if (_videoEnded)
                            needed.Remove(index);
                    }
                    else if (_audio.TryGetValue(index, out var a))
                    {
                        long t1 = Now();
                        FeedAudio(index, a, _packet);
                        Took(StSound, t1);
                        if (_audioEnded.Contains(index))
                            needed.Remove(index);
                    }
                }
                finally
                {
                    ffmpeg.av_packet_unref(_packet);
                }
                SkipGap(needed, readTo);
            }

            ffmpeg.avcodec_send_packet(_videoDecoder, null);
            ReceiveVideo(progress, ct);
            if (_videoGraph == null)
                throw new ShareException("The clip has no pictures.");
            if (!_videoEnded)
                Finished(ffmpeg.av_buffersrc_add_frame(_videoSource, null), "Finishing the picture");
            DrainVideo(progress, ct);
            foreach (var (index, a) in _audio)
            {
                FeedAudio(index, a, null);
                if (!_audioEnded.Contains(index))
                    Finished(ffmpeg.av_buffersrc_add_frame((AVFilterContext*)a.Source, null), "Finishing the sound");
            }
            DrainAudio(ct, all: true);
            EncodeVideo(null);
            foreach (var track in _sounds)
                EncodeAudio(track, null);
            ClipTranscoder.Check(ffmpeg.av_write_trailer(_output), "Finishing the MP4");
        }

        static string Marshal(byte* text) => System.Runtime.InteropServices.Marshal.PtrToStringUTF8((IntPtr)text) ?? "";

        /// <summary>Jumps to the keyframe a little before the first kept moment (from the clip's start, nothing to do).</summary>
        void SeekNearStart()
        {
            double from = _graph.From - Lead;
            if (from <= 0)
                return;
            AVStream* v = _input.Video;
            long at = ffmpeg.av_rescale_q(_origin + (long)(from * ffmpeg.AV_TIME_BASE), Microseconds, v->time_base);
            if (ffmpeg.avformat_seek_file(_input.Format, v->index, long.MinValue, at, at, 0) < 0)
                ffmpeg.avformat_seek_file(_input.Format, -1, long.MinValue, 0, 0, 0); // reading it all is slower, not wrong
        }

        /// <summary>A packet well past the last kept moment: its stream has given all the edit needs.</summary>
        bool PastEnd(AVPacket* packet) => !double.IsPositiveInfinity(_graph.To) && Seconds(packet) > _graph.To + Tail;

        /// <summary>A packet's source time from 0 (null: it has none).</summary>
        double? Seconds(AVPacket* packet)
        {
            long ts = packet->pts != ffmpeg.AV_NOPTS_VALUE ? packet->pts : packet->dts;
            if (ts == ffmpeg.AV_NOPTS_VALUE)
                return null;
            AVStream* s = _input.Format->streams[packet->stream_index];
            return ts * ffmpeg.av_q2d(s->time_base) - _origin / (double)ffmpeg.AV_TIME_BASE;
        }

        /// <summary>A gap between two ranges longer than this is jumped over, not read.</summary>
        const double GapSeek = 3;
        /// <summary>The range being read (an index into the graph's ranges).</summary>
        int _range;
        long _lastVideoDts = ffmpeg.AV_NOPTS_VALUE;

        /// <summary>
        /// Once every stream still needed has been read a second past the range (the decoders' delay), jumps to the key frame
        /// before the next range when that is more than <see cref="GapSeek"/> ahead. Never back: only to a key frame after what
        /// was read; with none in the gap it reads on (its pictures are dropped unfiltered).
        /// </summary>
        void SkipGap(HashSet<int> needed, Dictionary<int, double> readTo)
        {
            var ranges = _graph.Ranges;
            if (_range + 1 >= ranges.Count || needed.Count == 0)
                return;
            double read = double.PositiveInfinity;
            foreach (int s in needed)
                read = Math.Min(read, readTo.TryGetValue(s, out double t) ? t : double.NegativeInfinity);
            double target = ranges[_range + 1].From - Lead;
            if (read >= target)
            {
                _range++; // read up to the next range: nothing to jump over
                return;
            }
            if (read <= ranges[_range].To + Tail || target - read <= GapSeek)
                return;
            _range++;
            AVStream* v = _input.Video;
            long at = ffmpeg.av_rescale_q(_origin + (long)(target * ffmpeg.AV_TIME_BASE), Microseconds, v->time_base);
            AVIndexEntry* key = ffmpeg.avformat_index_get_entry_from_timestamp(v, at, ffmpeg.AVSEEK_FLAG_BACKWARD);
            if (key == null || _lastVideoDts == ffmpeg.AV_NOPTS_VALUE || key->timestamp <= _lastVideoDts
                || ffmpeg.avformat_seek_file(_input.Format, v->index, _lastVideoDts + 1, key->timestamp, key->timestamp, 0) < 0)
                return;
            ffmpeg.avcodec_flush_buffers(_videoDecoder);
            foreach (var a in _audio.Values)
                ffmpeg.avcodec_flush_buffers((AVCodecContext*)a.Decoder);
            readTo.Clear();
            Seeks++;
        }

        /// <summary>A graph input that says its part of the edit is over (the last kept piece has ended) is fine.</summary>
        static int Finished(int result, string what) => result == ffmpeg.AVERROR_EOF ? 0 : ClipTranscoder.Check(result, what);

        int CheckDecode(int result)
        {
            if (result < 0 && _device != null && _framesDecoded == 0)
                throw new HardwareDecodeFailedException(ClipTranscoder.ErrorText(result));
            return ClipTranscoder.Check(result, "Decoding the video");
        }

        void ReceiveVideo(IProgress<double>? progress, CancellationToken ct)
        {
            while (true)
            {
                long t0 = Now();
                int result = ffmpeg.avcodec_receive_frame(_videoDecoder, _frame);
                Took(StDecode, t0);
                if (result == ffmpeg.AVERROR(ffmpeg.EAGAIN) || result == ffmpeg.AVERROR_EOF)
                    return;
                CheckDecode(result);
                _framesDecoded++;
                long pts = _frame->best_effort_timestamp;
                if (pts == ffmpeg.AV_NOPTS_VALUE)
                    pts = _frame->pts;
                // Source time from 0, the clock the edit's times use.
                long start = ffmpeg.av_rescale_q(_origin, Microseconds, _input.Video->time_base);
                double at = (pts - start) * ffmpeg.av_q2d(_input.Video->time_base);
                Report(progress, at);
                if (!Needed(at))
                {
                    ffmpeg.av_frame_unref(_frame); // between the parts: never copied off the card nor filtered
                    continue;
                }
                AVFrame* picture = _frame;
                if (_frame->hw_frames_ctx != null)
                {
                    long t1 = Now();
                    ClipTranscoder.Check(ffmpeg.av_hwframe_transfer_data(_transfer, _frame, 0), "Reading the decoded picture");
                    Took(StTransfer, t1);
                    ffmpeg.av_frame_copy_props(_transfer, _frame);
                    ffmpeg.av_frame_unref(_frame);
                    picture = _transfer;
                }
                picture->pts = ffmpeg.av_rescale_q(pts - start, _input.Video->time_base, _graphBase);
                if (_videoGraph == null)
                {
                    OpenVideoGraph(picture);
                    OpenVideoEncoder(picture);
                    StartOutput(_path);
                }
                if (ZoomedStillAt(at) is not { } still)
                    Give(picture, at, progress, ct);
                else if (_stillsGiven.Add(still.Start))
                {
                    // A still that zooms: its one picture once for each moment it holds, each at that moment's area.
                    double from = Math.Max(at, still.Start);
                    int copies = (int)Math.Clamp(Math.Ceiling(still.Seconds * _sourceFps), 1, Math.Max(1, (still.End - from) * ffmpeg.AV_TIME_BASE));
                    for (int k = 0; k < copies; k++)
                    {
                        double moment = from + k * (still.End - from) / copies;
                        AVFrame* copy = ffmpeg.av_frame_clone(picture);
                        copy->pts = (long)Math.Round(moment * ffmpeg.AV_TIME_BASE); // the graph's clock is microseconds here
                        Give(copy, moment, progress, ct);
                        ffmpeg.av_frame_free(&copy);
                    }
                    ffmpeg.av_frame_unref(picture);
                }
                else
                    ffmpeg.av_frame_unref(picture); // the still's other frames: it shows its first
            }
        }

        /// <summary>A source moment some part uses (two pictures' margin at each end of its range).</summary>
        bool Needed(double at)
        {
            if (_graph.Ranges.Count == 0)
                return true;
            double margin = 2 / _sourceFps;
            foreach (var (from, to) in _graph.Ranges)
                if (at >= from - margin && at <= to + margin)
                    return true;
            return false;
        }

        /// <summary>The zoomed still a source moment falls in (the first of its frames is the one it shows), or null.</summary>
        (double Start, double End, double Seconds)? ZoomedStillAt(double at)
        {
            foreach (var still in _graph.ZoomedStills)
                if (at >= still.Start - 5e-7 && at < still.End)
                    return still;
            return null;
        }

        /// <summary>A picture into the graph at source moment <paramref name="at"/> (its zoomed area set first), then what comes out.</summary>
        void Give(AVFrame* picture, double at, IProgress<double>? progress, CancellationToken ct)
        {
            if (_graph.ZoomAt is { } zoomAt && !_videoEnded)
            {
                var (w, h) = _graph.Frame ?? (picture->width, picture->height); // a 9:16 edit zooms into its frame
                SetZoom(VideoZoom.Crop(zoomAt(at), w, h));
            }
            long t2 = Now();
            if (!_videoEnded)
                FramesFiltered++;
            int added = _videoEnded ? ffmpeg.AVERROR_EOF : ffmpeg.av_buffersrc_add_frame(_videoSource, picture);
            Took(StFilter, t2);
            ffmpeg.av_frame_unref(picture);
            if (added == ffmpeg.AVERROR_EOF)
                _videoEnded = true; // the last kept piece is over: the rest is not needed
            else
                ClipTranscoder.Check(added, "Preparing the picture");
            DrainVideo(progress, ct);
            long t3 = Now();
            DrainAudio(ct);
            Took(StSound, t3);
        }

        (int W, int H, int X, int Y)? _zoom;

        /// <summary>The graph's <c>crop@zoom</c> shows this area from the next picture on (only what changed is sent).</summary>
        void SetZoom((int W, int H, int X, int Y) zoom)
        {
            if (_zoom == zoom)
                return;
            foreach (var (name, value) in new[] { ("w", zoom.W), ("h", zoom.H), ("x", zoom.X), ("y", zoom.Y) })
                ClipTranscoder.Check(ffmpeg.avfilter_graph_send_command(_videoGraph, "crop@zoom", name, value.ToString(System.Globalization.CultureInfo.InvariantCulture), null, 0, 0),
                    "Zooming the picture");
            _zoom = zoom;
        }

        void DrainVideo(IProgress<double>? progress, CancellationToken ct)
        {
            while (true)
            {
                long t0 = Now();
                int result = ffmpeg.av_buffersink_get_frame(_videoSink, _filtered);
                Took(StFilter, t0);
                if (result == ffmpeg.AVERROR(ffmpeg.EAGAIN) || result == ffmpeg.AVERROR_EOF)
                    return;
                ClipTranscoder.Check(result, "Preparing the picture");
                ct.ThrowIfCancellationRequested();
                _filtered->pict_type = AVPictureType.AV_PICTURE_TYPE_NONE;
                _videoSeconds = _filtered->pts * ffmpeg.av_q2d(ffmpeg.av_buffersink_get_time_base(_videoSink));
                _filtered->pts = ffmpeg.av_rescale_q(_filtered->pts, ffmpeg.av_buffersink_get_time_base(_videoSink), _videoEncoder->time_base);
                EncodeVideo(_filtered);
                ffmpeg.av_frame_unref(_filtered);
            }
        }

        void FeedAudio(int index, (IntPtr Decoder, IntPtr Source) a, AVPacket* packet)
        {
            var decoder = (AVCodecContext*)a.Decoder;
            int sent = ffmpeg.avcodec_send_packet(decoder, packet);
            if (sent < 0 && sent != ffmpeg.AVERROR_EOF)
                return; // a damaged sound packet is skipped, like players do
            AVStream* s = _input.Format->streams[index];
            long start = ffmpeg.av_rescale_q(_origin, Microseconds, s->time_base);
            while (true)
            {
                int result = ffmpeg.avcodec_receive_frame(decoder, _frame);
                if (result == ffmpeg.AVERROR(ffmpeg.EAGAIN) || result == ffmpeg.AVERROR_EOF)
                    return;
                ClipTranscoder.Check(result, "Decoding the sound");
                long pts = _frame->best_effort_timestamp;
                if (pts == ffmpeg.AV_NOPTS_VALUE)
                    pts = _frame->pts;
                _frame->pts = pts - start;
                int added = _audioEnded.Contains(index) ? ffmpeg.AVERROR_EOF : ffmpeg.av_buffersrc_add_frame((AVFilterContext*)a.Source, _frame);
                ffmpeg.av_frame_unref(_frame);
                if (added == ffmpeg.AVERROR_EOF)
                    _audioEnded.Add(index); // its part of the edit is over
                else
                    ClipTranscoder.Check(added, "Preparing the sound");
            }
        }

        /// <summary>The edit's time the pictures have been written up to.</summary>
        double _videoSeconds;

        /// <summary>
        /// Writes the sound the graph has ready, at most two seconds past the pictures (added sounds, and a clip without sound
        /// of its own, come from the graph's own sources and would otherwise all come at once, far ahead of the pictures in the
        /// file); <paramref name="all"/>: everything that is left, at the end.
        /// </summary>
        void DrainAudio(CancellationToken ct, bool all = false)
        {
            if (_sounds.Count == 0 || _outVideo == null)
                return; // the MP4 header waits for the first picture
            foreach (var track in _sounds)
                while (all || track.Samples <= (_videoSeconds + 2) * 48_000)
                {
                    int result = ffmpeg.av_buffersink_get_frame(track.Sink, _filtered);
                    if (result == ffmpeg.AVERROR(ffmpeg.EAGAIN) || result == ffmpeg.AVERROR_EOF)
                        break;
                    ClipTranscoder.Check(result, "Preparing the sound");
                    ct.ThrowIfCancellationRequested();
                    _filtered->pts = track.Samples;
                    track.Samples += _filtered->nb_samples;
                    EncodeAudio(track, _filtered);
                    ffmpeg.av_frame_unref(_filtered);
                }
        }

        void EncodeVideo(AVFrame* frame)
        {
            if (_videoEncoder == null)
                return;
            long t0 = Now();
            int sent = ffmpeg.avcodec_send_frame(_videoEncoder, frame);
            Took(StEncode, t0);
            if (sent < 0 && sent != ffmpeg.AVERROR_EOF)
                throw new EncoderFailedException(ClipTranscoder.ErrorText(sent));
            long t1 = Now();
            Write(_videoEncoder, _outVideo);
            Took(StWrite, t1);
        }

        void EncodeAudio(SoundTrack track, AVFrame* frame)
        {
            int sent = ffmpeg.avcodec_send_frame(track.Encoder, frame);
            if (sent < 0 && sent != ffmpeg.AVERROR_EOF)
                ClipTranscoder.Check(sent, "Encoding the sound");
            Write(track.Encoder, track.Stream);
        }

        /// <summary>One sound track of the MP4: its graph output, encoder and stream, and the samples written.</summary>
        sealed class SoundTrack
        {
            public AVFilterContext* Sink;
            public AVCodecContext* Encoder;
            public AVStream* Stream;
            public string? Name;
            public long Samples;
        }

        void Write(AVCodecContext* encoder, AVStream* stream)
        {
            while (true)
            {
                int result = ffmpeg.avcodec_receive_packet(encoder, _packet);
                if (result == ffmpeg.AVERROR(ffmpeg.EAGAIN) || result == ffmpeg.AVERROR_EOF)
                    return;
                if (result < 0)
                {
                    if (encoder == _videoEncoder)
                        throw new EncoderFailedException(ClipTranscoder.ErrorText(result));
                    ClipTranscoder.Check(result, "Encoding the sound");
                }
                if (encoder == _videoEncoder)
                    VideoBytes += _packet->size;
                _packet->stream_index = stream->index;
                ffmpeg.av_packet_rescale_ts(_packet, encoder->time_base, stream->time_base);
                ClipTranscoder.Check(ffmpeg.av_interleaved_write_frame(_output, _packet), "Writing the clip");
            }
        }

        void Report(IProgress<double>? progress, double seconds)
        {
            if (progress == null || _duration <= 0)
                return;
            // Over the source the edit reads (a 10-second end of a long clip runs 0 to 100, not 97 to 100; the gaps take none).
            double total = 0, read = 0;
            foreach (var (from, to) in _graph.Ranges)
            {
                double length = Math.Max(0, Math.Min(to, _duration) - from);
                total += length;
                read += Math.Clamp(seconds - from, 0, length);
            }
            double done = Math.Clamp(total > 0.01 ? read / total : seconds / _duration, 0, 0.99);
            int percent = (int)(done * 100);
            if (percent != _lastPercent)
            {
                _lastPercent = percent;
                progress.Report(done);
            }
        }

        public void Dispose()
        {
            if (_output != null)
            {
                if (_output->pb != null)
                    ffmpeg.avio_closep(&_output->pb);
                ffmpeg.avformat_free_context(_output);
                _output = null;
            }
            AVFilterGraph* graph = _videoGraph;
            if (graph != null)
                ffmpeg.avfilter_graph_free(&graph);
            graph = _audioGraph;
            if (graph != null)
                ffmpeg.avfilter_graph_free(&graph);
            _videoGraph = _audioGraph = null;
            foreach (var a in _audio.Values)
            {
                var decoder = (AVCodecContext*)a.Decoder;
                ffmpeg.avcodec_free_context(&decoder);
            }
            _audio.Clear();
            AVCodecContext* context = _videoEncoder;
            if (context != null)
                ffmpeg.avcodec_free_context(&context);
            foreach (var track in _sounds)
            {
                context = track.Encoder;
                if (context != null)
                    ffmpeg.avcodec_free_context(&context);
                track.Encoder = null;
            }
            _sounds.Clear();
            context = _videoDecoder;
            if (context != null)
                ffmpeg.avcodec_free_context(&context);
            _videoEncoder = _videoDecoder = null;
            HardwareDecoding.Return(_device);
            _device = null;
            AVFrame* frame = _frame;
            ffmpeg.av_frame_free(&frame);
            frame = _transfer;
            ffmpeg.av_frame_free(&frame);
            frame = _filtered;
            ffmpeg.av_frame_free(&frame);
            AVPacket* packet = _packet;
            ffmpeg.av_packet_free(&packet);
            _frame = _transfer = _filtered = null;
            _packet = null;
            _input.Dispose();
        }
    }
}
