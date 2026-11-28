using System.Runtime.InteropServices;
using FFmpeg.AutoGen;

namespace Kairos.Engine.Share;

/// <summary>A clip could not be prepared; the message says why (for the log), <see cref="Key"/> what the user reads (<see cref="App.UserErrors"/>).</summary>
public class ShareException(string message, string key = ShareException.Failed) : Exception(message)
{
    /// <summary>No cause of its own: the caller's line says it.</summary>
    public const string Failed = "share.err.failed";

    /// <summary>The text key of the line that tells the user what happened and what mends it.</summary>
    public string Key { get; } = key;
}

/// <summary>The H.264 encoder itself failed: the next encoder in the list gets a turn.</summary>
sealed class EncoderFailedException(string message) : ShareException(message);

/// <summary>The graphics card could not decode this clip: the pass runs again with a CPU decoder.</summary>
sealed class HardwareDecodeFailedException(string message) : ShareException(message);

/// <param name="Bytes">Size of the clip's file.</param>
/// <param name="AudioNames">Each sound track's name in the file (Kairos writes them: <see cref="Audio.Mp4TrackNames"/>).</param>
/// <param name="Hdr">The video is HDR10 (PQ): shared, copied and sent to phones as SDR (<see cref="HdrVideo"/>).</param>
public sealed record MediaInfo(double Duration, int Width, int Height, double Fps, string VideoCodec, string? AudioCodec,
    long AudioBitrate, int AudioStreams, long Bytes = 0, IReadOnlyList<string>? AudioNames = null, bool Hdr = false);

/// <param name="Passes">How many times the clip was written to fit its size (1, or 2 after <see cref="ClipTranscoder.SizeRetry"/>).</param>
public sealed record ShareResult(string Path, long Bytes, string Encoder, int Passes = 1);

/// <summary>
/// Converts a clip to H.264 + AAC MP4 with the FFmpeg that OBS ships (already next to Kairos), so sharing adds
/// nothing to the download. Video: hardware decode (needed for AV1), crop/scale/fps on the CPU, hardware H.264
/// encode when there is one. Audio: the first track (the full mix), copied as it is, or re-encoded to AAC at the
/// plan's bitrate when a size asks for less.
/// </summary>
public static unsafe class ClipTranscoder
{
    /// <summary>Hardware encoders first (seconds, no CPU load), then Media Foundation (Intel and others), then x264.</summary>
    public static readonly string[] DefaultEncoders = ["h264_nvenc", "h264_amf", "h264_mf", "libx264"];

    /// <summary>The MP4 tag "hvc1": iPhones refuse the "hev1" FFmpeg writes by default.</summary>
    public const uint Hvc1Tag = 0x31637668;

    static readonly AVRational Microseconds = new() { num = 1, den = ffmpeg.AV_TIME_BASE };
    static readonly object LoadLock = new();
    static bool _loaded;

    /// <summary>Binds the FFmpeg DLLs in <paramref name="libraryDir"/> (avcodec-62.dll and friends). Safe to call again.</summary>
    public static void Load(string libraryDir)
    {
        lock (LoadLock)
        {
            if (_loaded)
                return;
            if (!File.Exists(Path.Combine(libraryDir, "avcodec-62.dll")))
                throw new ShareException($"FFmpeg was not found in {libraryDir}", "share.err.reinstall");
            ffmpeg.RootPath = libraryDir;
            DynamicallyLoadedBindings.FunctionResolver = new FolderResolver(libraryDir);
            DynamicallyLoadedBindings.Initialize();
            ffmpeg.av_log_set_level(ffmpeg.AV_LOG_QUIET);
            _loaded = true;
        }
    }

    /// <summary>
    /// avformat_find_stream_info, with an AV1 video looked at by FFmpeg's own AV1 decoder, which takes the picture's format from
    /// the stream's header. Left to itself FFmpeg picked libaom, which decoded the whole first picture on the processor: about
    /// 85 ms on a 1440p clip each time one was opened, and the editor's Play opens one for every sound track (0.6 s for six). The
    /// fields it fills come out the same (measured 2026-11-08: start, duration, frame rate, picture format, sound).
    /// </summary>
    internal static int ReadStreams(AVFormatContext* format)
    {
        // FFmpeg takes the forced decoder for every video stream: only when each one is AV1 (a cover picture would get it too).
        bool av1 = false, other = false;
        for (int i = 0; i < format->nb_streams; i++)
        {
            AVCodecParameters* p = format->streams[i]->codecpar;
            if (p->codec_type == AVMediaType.AVMEDIA_TYPE_VIDEO)
            {
                av1 |= p->codec_id == AVCodecID.AV_CODEC_ID_AV1;
                other |= p->codec_id != AVCodecID.AV_CODEC_ID_AV1;
            }
        }
        if (av1 && !other)
            format->video_codec = ffmpeg.avcodec_find_decoder_by_name("av1"); // none (an FFmpeg without it): FFmpeg's own choice
        return ffmpeg.avformat_find_stream_info(format, null);
    }

    /// <summary>
    /// What Kairos opens: its clips and the editor's videos, sounds and pictures (the pickers' kinds), from files only. Left
    /// to itself FFmpeg takes any of its hundreds of formats by a file's content, whatever its name: a playlist, a stream
    /// description or a text named like a clip in the clips folder (Windows' Videos, downloads in it) would be read.
    /// </summary>
    const string Formats = "mov,matroska,avi,wav,mp3,ogg,flac,aac,image2,png_pipe,jpeg_pipe,gif";

    /// <summary>avformat_open_input with only <see cref="Formats"/>, by the file protocol only (never a URL); every reader opens through it.</summary>
    internal static int OpenInput(AVFormatContext** format, string path)
    {
        AVDictionary* options = null;
        ffmpeg.av_dict_set(&options, "format_whitelist", Formats, 0);
        ffmpeg.av_dict_set(&options, "protocol_whitelist", "file", 0);
        try
        {
            return ffmpeg.avformat_open_input(format, path, null, &options);
        }
        finally
        {
            ffmpeg.av_dict_free(&options);
        }
    }

    /// <summary>How long a file's sound lasts (any file with sound, a picture or not).</summary>
    public static double SoundSeconds(string path)
    {
        RequireLoaded();
        AVFormatContext* input = null;
        Check(OpenInput(&input, path), "Opening the file");
        try
        {
            Check(ReadStreams(input), "Reading the file");
            if (ffmpeg.av_find_best_stream(input, AVMediaType.AVMEDIA_TYPE_AUDIO, -1, -1, null, 0) < 0)
                throw new ShareException("This file has no sound.", "share.err.clip");
            return input->duration > 0 ? input->duration / (double)ffmpeg.AV_TIME_BASE : 0;
        }
        finally
        {
            ffmpeg.avformat_close_input(&input);
        }
    }

    /// <summary>The stream index of a file's <paramref name="track"/>th sound track (0-based among its sound).</summary>
    public static int AudioStreamIndex(string path, int track)
    {
        RequireLoaded();
        AVFormatContext* input = null;
        Check(OpenInput(&input, path), "Opening the clip");
        try
        {
            int seen = 0;
            for (int i = 0; i < input->nb_streams; i++)
                if (input->streams[i]->codecpar->codec_type == AVMediaType.AVMEDIA_TYPE_AUDIO && seen++ == track)
                    return i;
            throw new ShareException("The clip has no such sound track.", "share.err.clip");
        }
        finally
        {
            ffmpeg.avformat_close_input(&input);
        }
    }

    public static MediaInfo Probe(string path)
    {
        RequireLoaded();
        using var input = new Input(path);
        AVStream* v = input.Video;
        AVFormatContext* fmt = input.Format;
        double duration = fmt->duration > 0
            ? fmt->duration / (double)ffmpeg.AV_TIME_BASE
            : v->duration * ffmpeg.av_q2d(v->time_base);
        AVStream* a = input.Audio;
        return new MediaInfo(duration, v->codecpar->width, v->codecpar->height, Fps(v),
            ffmpeg.avcodec_get_name(v->codecpar->codec_id),
            a == null ? null : ffmpeg.avcodec_get_name(a->codecpar->codec_id),
            a == null ? 0 : a->codecpar->bit_rate, input.AudioStreams, new FileInfo(path).Length, input.AudioNames, HdrVideo.IsPq(v->codecpar->color_trc));
    }

    /// <summary>NVENC runs on the decoder's D3D11 device (tests turn it off to compare the files).</summary>
    internal static bool UseDecoderDevice = true;

    /// <summary>An encoder's settings, filled in before it opens (<see cref="OpenVideoEncoder"/>).</summary>
    internal delegate void EncoderFill(AVCodecContext* enc);

    /// <summary>
    /// The video encoder <paramref name="name"/>, as <paramref name="fill"/> sets it up, for the share copy and the editor's
    /// save alike: NVENC on the decoder's own D3D11 device first (<paramref name="device"/>: no second CUDA context on the
    /// card, a quarter to half a gigabyte less), then without; <paramref name="tuned"/> options first, plain defaults if an
    /// older card or driver refuses them. Throws the last refusal.
    /// </summary>
    internal static AVCodecContext* OpenVideoEncoder(string name, AVBufferRef* device, EncoderFill fill, (string, string)[] tuned)
    {
        AVCodec* codec = ffmpeg.avcodec_find_encoder_by_name(name);
        Exception? last = null;
        bool[] onDevice = UseDecoderDevice && device != null && name.EndsWith("_nvenc", StringComparison.Ordinal) ? [true, false] : [false];
        foreach (bool shared in onDevice)
        foreach (bool withOptions in new[] { true, false })
        {
            AVCodecContext* enc = ffmpeg.avcodec_alloc_context3(codec);
            if (shared)
                enc->hw_device_ctx = ffmpeg.av_buffer_ref(device);
            fill(enc);
            enc->flags |= ffmpeg.AV_CODEC_FLAG_GLOBAL_HEADER; // MP4 keeps SPS/PPS in the header
            AVDictionary* options = null;
            if (withOptions)
                foreach (var (key, value) in tuned)
                    ffmpeg.av_dict_set(&options, key, value, 0);
            int result = ffmpeg.avcodec_open2(enc, codec, &options);
            ffmpeg.av_dict_free(&options);
            if (result >= 0)
                return enc;
            last = new EncoderFailedException(ErrorText(result));
            ffmpeg.avcodec_free_context(&enc);
        }
        throw last!;
    }

    /// <summary>
    /// Writes <paramref name="target"/> (via a .part file, so a half file never appears). When the result is over
    /// <paramref name="maxBytes"/>, it is written once more by <see cref="SizeRetry"/>'s rule (a strict buffer, never a third time).
    /// </summary>
    public static ShareResult Transcode(string source, string target, SharePlan plan, long maxBytes, IProgress<double>? progress,
        CancellationToken ct, string[]? encoders = null, bool gpuDecode = true)
    {
        RequireLoaded();
        // Unique per run: a cancelled run may still be closing its own file when the next one starts.
        string temp = $"{target}.{Guid.NewGuid():N}.part";
        var failures = new List<string>();
        bool hardwareDecode = gpuDecode;
        try
        {
            foreach (string encoder in encoders ?? DefaultEncoders)
            {
                if (ffmpeg.avcodec_find_encoder_by_name(encoder) == null)
                    continue;
                long bitrate = plan.VideoBitrate;
                try
                {
                    for (int attempt = 0; ; attempt++)
                    {
                        PassStats stats;
                        try
                        {
                            stats = Pass.Run(source, temp, plan with { VideoBitrate = bitrate }, encoder, hardwareDecode, progress, ct, strict: attempt > 0);
                        }
                        catch (HardwareDecodeFailedException) when (hardwareDecode)
                        {
                            hardwareDecode = false;
                            attempt--;
                            continue;
                        }
                        long size = new FileInfo(temp).Length;
                        if (size <= maxBytes)
                        {
                            string final = Place(temp, target);
                            progress?.Report(1);
                            return new ShareResult(final, size, encoder, attempt + 1);
                        }
                        bitrate = SizeRetry(encoder, bitrate, size, stats.VideoBytes, maxBytes, attempt, plan.Duration);
                    }
                }
                catch (EncoderFailedException e)
                {
                    failures.Add($"{encoder}: {e.Message}");
                }
            }
            throw new ShareException("No H.264 encoder could be started. " + string.Join("; ", failures), "share.err.encoder");
        }
        finally
        {
            TryDelete(temp);
        }
    }

    /// <summary>A share copy's H.264 options at its bitrate (the editor's size target writes with them too).</summary>
    internal static (string, string)[] ShareEncoderOptions(string name) => name switch
    {
        "h264_nvenc" => [("preset", "p6"), ("tune", "hq"), ("rc", "vbr"), ("multipass", "qres"), ("spatial-aq", "1"),
            ("rc-lookahead", "20"), ("profile", "high")],
        "h264_amf" => [("usage", "transcoding"), ("quality", "quality"), ("rc", "vbr_peak"), ("profile", "high")],
        "h264_mf" => [("hw_encoding", "1"), ("rate_control", "pc_vbr")],
        "libx264" => [("preset", "faster"), ("profile", "high")],
        // An edit written at a rate the user picked, in the page's own format (EditExporter).
        "hevc_nvenc" or "av1_nvenc" => [("preset", "p6"), ("tune", "hq"), ("rc", "vbr"), ("multipass", "qres"), ("spatial-aq", "1"), ("rc-lookahead", "20")],
        "hevc_amf" or "av1_amf" => [("usage", "transcoding"), ("quality", "quality"), ("rc", "vbr_peak")],
        "hevc_mf" or "av1_mf" => [("hw_encoding", "1"), ("rate_control", "pc_vbr")],
        _ => [],
    };

    /// <summary>
    /// The peak rate and buffer a file written to a size gets: the first pass a loose 1.5x peak over 2 s; a retry
    /// (<paramref name="strict"/>) one second at the bitrate itself, so it cannot overshoot again.
    /// </summary>
    internal static (long MaxRate, int Buffer) SizeVbv(long bitrate, bool strict) =>
        strict ? (bitrate, (int)Math.Min(int.MaxValue, bitrate)) : (bitrate * 3 / 2, (int)Math.Min(int.MaxValue, bitrate * 2));

    /// <summary>
    /// The one rule for a file over its size (the editor's size target and every share conversion):
    /// written once more at the bitrate the overshoot measured, with <see cref="SizeVbv"/>'s strict buffer, never a third
    /// time. Media Foundation does not hold to a buffer, so it gets up to three more tries.
    /// </summary>
    /// <param name="attempt">The pass just written, from 0.</param>
    /// <returns>The next pass's bitrate.</returns>
    /// <exception cref="ShareException">No pass is left, or the size leaves no room for the picture.</exception>
    /// <param name="seconds">The part's length, when known: an encoder that stayed under its asked bitrate (a calm picture)
    /// is then given the budget's own rate, not a cut of the rate it did not use.</param>
    internal static long SizeRetry(string encoder, long bitrate, long bytes, long videoBytes, long maxBytes, int attempt, double seconds = 0)
    {
        long videoBudget = maxBytes - (bytes - videoBytes);
        long next = (long)(bitrate * Math.Min(0.95 * videoBudget / Math.Max(1, videoBytes), 0.9));
        if (seconds > 0)
            next = Math.Min(next, (long)(0.95 * videoBudget * 8 / (seconds + 1))); // + the strict buffer's second, which a pass may also fill
        if (attempt >= (encoder == "h264_mf" ? 3 : 1) || videoBudget <= 0 || next < 50_000)
            throw new ShareException($"The clip does not fit in {maxBytes / 1_000_000.0:0.#} MB, even at a low quality. Choose a shorter length.", "share.err.tooLong");
        return next;
    }

    /// <summary>
    /// Loads each DLL by full path so Windows also finds its dependencies (libx264, zlib...) in that folder,
    /// whichever folder the process started from.
    /// </summary>
    sealed class FolderResolver(string dir) : FunctionResolverBase
    {
        protected override string GetNativeLibraryName(string libraryName, int version) => $"{libraryName}-{version}.dll";

        protected override IntPtr LoadNativeLibrary(string libraryName) =>
            NativeLibrary.TryLoad(Path.Combine(dir, libraryName), out IntPtr handle) ? handle : IntPtr.Zero;

        protected override IntPtr FindFunctionPointer(IntPtr nativeLibraryHandle, string functionName) =>
            NativeLibrary.TryGetExport(nativeLibraryHandle, functionName, out IntPtr address) ? address : IntPtr.Zero;
    }

    /// <summary>
    /// Replaces an older copy; if that one is still open (an upload in progress), takes "name (2).mp4" at once. The new
    /// file held a moment (an antivirus reading it) is waited for under its own name (<see cref="HeldFile"/>): another
    /// name cannot help that.
    /// </summary>
    internal static string Place(string temp, string target)
    {
        string stem = Path.Combine(Path.GetDirectoryName(target)!, Path.GetFileNameWithoutExtension(target));
        string ext = Path.GetExtension(target);
        string candidate = target;
        for (int n = 2; ; n++)
        {
            try
            {
                HeldFile.Retry(() => File.Move(temp, candidate, overwrite: true), unless: () => HeldFile.InUse(candidate));
                return candidate;
            }
            catch (Exception e) when ((e is IOException or UnauthorizedAccessException) && n < 50 && HeldFile.InUse(candidate))
            {
                candidate = $"{stem} ({n}){ext}";
            }
        }
    }

    /// <summary>Kairos's FFmpeg: beside Kairos.exe (KAIROS_FFMPEG points a development build at another copy).</summary>
    public static string DefaultFolder => FfmpegFolder(AppContext.BaseDirectory, Environment.GetEnvironmentVariable("KAIROS_FFMPEG"));

    /// <summary>
    /// Whether <paramref name="appDir"/> has FFmpeg of its own: an installed Kairos, which loads DLLs only from its own
    /// folders, so no setting or argument can make it (or a signed copy) load another program's DLLs.
    /// </summary>
    internal static bool Installed(string appDir) => Directory.EnumerateFiles(appDir, "avformat-*.dll").Any();

    /// <summary>The FFmpeg folder: <paramref name="appDir"/>, or the one <paramref name="asked"/> for in a development build.</summary>
    internal static string FfmpegFolder(string appDir, string? asked) => Installed(appDir) || string.IsNullOrEmpty(asked) ? appDir : asked;

    /// <summary>Loads FFmpeg from <see cref="DefaultFolder"/> on first use (a screenshot can be the first thing edited).</summary>
    internal static void RequireLoaded()
    {
        if (!_loaded)
            Load(DefaultFolder);
    }

    /// <summary>Deletes <paramref name="path"/> if it can, waiting for it while it is held a moment (no half file left).</summary>
    internal static void TryDelete(string path)
    {
        try
        {
            HeldFile.Retry(() => File.Delete(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    static double Fps(AVStream* v)
    {
        double fps = ffmpeg.av_q2d(v->avg_frame_rate);
        return fps > 0 && double.IsFinite(fps) ? fps : ffmpeg.av_q2d(v->r_frame_rate);
    }

    /// <summary>
    /// The clip's time 0 in microseconds: its first picture, as the player and the editor count it. An imported file's
    /// sound can start before its pictures, or both well past 0; an edit's times are from this point.
    /// </summary>
    internal static long VideoOrigin(AVStream* video) =>
        video->start_time == ffmpeg.AV_NOPTS_VALUE ? 0 : ffmpeg.av_rescale_q(video->start_time, video->time_base, Microseconds);

    /// <summary>A stream of <paramref name="output"/> copied as it is from <paramref name="from"/> (with its track name when <paramref name="named"/>); its index.</summary>
    internal static int CopyStream(AVFormatContext* output, AVStream* from, bool named)
    {
        AVStream* to = ffmpeg.avformat_new_stream(output, null);
        Check(ffmpeg.avcodec_parameters_copy(to->codecpar, from->codecpar), "Preparing the file");
        to->codecpar->codec_tag = to->codecpar->codec_id == AVCodecID.AV_CODEC_ID_HEVC ? Hvc1Tag : 0;
        to->time_base = from->time_base;
        if (named)
            ffmpeg.av_dict_copy(&to->metadata, from->metadata, 0);
        return to->index;
    }

    /// <summary>The MP4 at <paramref name="path"/> opened for <paramref name="output"/> and its header written, laid out by <paramref name="movflags"/>.</summary>
    internal static void WriteHeader(AVFormatContext* output, string path, string movflags)
    {
        Check(ffmpeg.avio_open(&output->pb, path, ffmpeg.AVIO_FLAG_WRITE), "Creating the file");
        AVDictionary* options = null;
        ffmpeg.av_dict_set(&options, "movflags", movflags, 0);
        try
        {
            Check(ffmpeg.avformat_write_header(output, &options), "Writing the file");
        }
        finally
        {
            ffmpeg.av_dict_free(&options);
        }
    }

    /// <summary>The next packet; false at the file's end. A read that fails throws: a copy cut short would look whole.</summary>
    internal static bool Next(AVFormatContext* input, AVPacket* packet)
    {
        int read = ffmpeg.av_read_frame(input, packet);
        return read != ffmpeg.AVERROR_EOF && Check(read, "Reading the clip") >= 0;
    }

    internal static int Check(int result, string what)
    {
        if (result < 0)
            throw new ShareException($"{what}: {ErrorText(result)}");
        return result;
    }

    internal static string ErrorText(int code)
    {
        byte* buffer = stackalloc byte[256];
        ffmpeg.av_strerror(code, buffer, 256);
        return Marshal.PtrToStringUTF8((IntPtr)buffer) ?? code.ToString();
    }

    /// <summary>The source file: its video stream and the first audio stream (track 1 = the full mix).</summary>
    internal sealed class Input : IDisposable
    {
        AVFormatContext* _format;
        public AVFormatContext* Format => _format;
        public AVStream* Video { get; }
        public AVStream* Audio { get; }
        public int AudioStreams { get; }
        /// <summary>Each sound track's name (its handler name; "" when it has none).</summary>
        public List<string> AudioNames { get; } = [];

        public Input(string path)
        {
            if (!File.Exists(path))
                throw new ShareException($"The clip was not found: {path}", "share.err.gone");
            AVFormatContext* format = null;
            Check(OpenInput(&format, path), "Opening the clip");
            _format = format;
            try
            {
                Check(ReadStreams(format), "Reading the clip");
                for (int i = 0; i < format->nb_streams; i++)
                {
                    AVStream* s = format->streams[i];
                    if (s->codecpar->codec_type == AVMediaType.AVMEDIA_TYPE_VIDEO && Video == null && (s->disposition & ffmpeg.AV_DISPOSITION_ATTACHED_PIC) == 0)
                        Video = s;
                    else if (s->codecpar->codec_type == AVMediaType.AVMEDIA_TYPE_AUDIO)
                    {
                        if (Audio == null)
                            Audio = s;
                        AudioStreams++;
                        AVDictionaryEntry* name = ffmpeg.av_dict_get(s->metadata, "handler_name", null, 0);
                        AudioNames.Add(name == null ? "" : Marshal.PtrToStringUTF8((IntPtr)name->value) ?? "");
                    }
                }
                if (Video == null)
                    throw new ShareException("The clip has no video.", "share.err.clip");
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            AVFormatContext* format = _format;
            if (format != null)
                ffmpeg.avformat_close_input(&format);
            _format = null;
        }
    }

    sealed record PassStats(long VideoBytes, long AudioBytes);

    /// <summary>One conversion attempt with one encoder at one bitrate. Owns every native object it creates.</summary>
    sealed class Pass : IDisposable
    {
        readonly SharePlan _plan;
        readonly Input _input;
        readonly AVRational _rate;
        AVCodecContext* _decoder;
        AVBufferRef* _device;
        AVCodecContext* _encoder;
        AVFilterGraph* _graph;
        AVFilterContext* _source;
        AVFilterContext* _sink;
        AVFormatContext* _output;
        AVStream* _outVideo;
        AVStream* _outAudio;
        // Only when the plan re-encodes the sound (a size to fit): its decoder, graph (to 48 kHz stereo) and AAC encoder.
        AVCodecContext* _soundDecoder;
        AVCodecContext* _soundEncoder;
        AVFilterGraph* _soundGraph;
        AVFilterContext* _soundSource;
        AVFilterContext* _soundSink;
        AVFrame* _sound;
        AVFrame* _soundOut;
        AVFrame* _frame;
        AVFrame* _transfer;
        AVFrame* _filtered;
        AVPacket* _packet;
        long _videoStart, _videoEnd, _audioStart, _audioEnd;
        long _videoBytes, _audioBytes, _framesOut, _framesDecoded;
        int _lastPercent = -1;

        /// <summary>The clip is HDR10: its copy is made SDR.</summary>
        bool Hdr => HdrVideo.IsPq(_input.Video->codecpar->color_trc);

        Pass(string source, SharePlan plan)
        {
            _plan = plan;
            _input = new Input(source);
            _rate = ffmpeg.av_d2q(plan.Fps, 100_000);
        }

        public static PassStats Run(string source, string temp, SharePlan plan, string encoder, bool hardwareDecode,
            IProgress<double>? progress, CancellationToken ct, bool strict)
        {
            using var pass = new Pass(source, plan);
            pass.OpenDecoder(hardwareDecode);
            pass.OpenEncoder(encoder, strict);
            pass.OpenOutput(temp);
            pass.Convert(progress, ct);
            return new PassStats(pass._videoBytes, pass._audioBytes);
        }

        void OpenDecoder(bool hardwareDecode)
        {
            AVStream* v = _input.Video;
            _decoder = HardwareDecoding.OpenVideo(v, hardwareDecode, out _device);

            _frame = ffmpeg.av_frame_alloc();
            _transfer = ffmpeg.av_frame_alloc();
            _filtered = ffmpeg.av_frame_alloc();
            _packet = ffmpeg.av_packet_alloc();

            // One time origin for both streams keeps them in sync after the cut.
            long startUs = VideoOrigin(v) + (long)(_plan.Start * 1_000_000);
            long endUs = startUs + (long)(_plan.Duration * 1_000_000);
            _videoStart = ffmpeg.av_rescale_q(startUs, Microseconds, v->time_base);
            _videoEnd = ffmpeg.av_rescale_q(endUs, Microseconds, v->time_base);
            if (_input.Audio != null)
            {
                _audioStart = ffmpeg.av_rescale_q(startUs, Microseconds, _input.Audio->time_base);
                _audioEnd = ffmpeg.av_rescale_q(endUs, Microseconds, _input.Audio->time_base);
            }
            if (_plan.Start > 0)
            {
                // Lands on the keyframe at or before the start; frames before it are decoded and dropped.
                Check(ffmpeg.avformat_seek_file(_input.Format, v->index, long.MinValue, _videoStart, _videoStart, 0), "Seeking in the clip");
            }
        }

        /// <summary>A decode error before the first picture on the graphics card means: try the CPU decoder.</summary>
        int CheckDecode(int result)
        {
            if (result < 0 && _device != null && _framesDecoded == 0)
                throw new HardwareDecodeFailedException(ErrorText(result));
            return Check(result, "Decoding the video");
        }

        void OpenEncoder(string name, bool strict)
        {
            var (range, space, primaries, trc) = (_decoder->color_range, _decoder->colorspace, _decoder->color_primaries, _decoder->color_trc);
            _encoder = OpenVideoEncoder(name, _device, enc =>
            {
                enc->width = _plan.Width;
                enc->height = _plan.Height;
                enc->pix_fmt = AVPixelFormat.AV_PIX_FMT_NV12;
                enc->sample_aspect_ratio = new AVRational { num = 1, den = 1 };
                enc->framerate = _rate;
                enc->time_base = new AVRational { num = _rate.den, den = _rate.num };
                enc->bit_rate = _plan.VideoBitrate;
                (enc->rc_max_rate, enc->rc_buffer_size) = SizeVbv(_plan.VideoBitrate, strict);
                enc->gop_size = Math.Max(1, (int)Math.Round(_plan.Fps * 2));
                (enc->color_range, enc->colorspace, enc->color_primaries, enc->color_trc) = (range, space, primaries, trc);
                if (Hdr)
                    HdrVideo.TagSdr(enc); // the copy is SDR (OpenFilter)
            }, ShareEncoderOptions(name));
        }

        void OpenOutput(string path)
        {
            AVFormatContext* output = null;
            Check(ffmpeg.avformat_alloc_output_context2(&output, null, "mp4", path), "Creating the MP4");
            _output = output;

            _outVideo = ffmpeg.avformat_new_stream(output, null);
            Check(ffmpeg.avcodec_parameters_from_context(_outVideo->codecpar, _encoder), "Video track");
            _outVideo->time_base = _encoder->time_base;
            _outVideo->avg_frame_rate = _rate;

            if (_input.Audio != null)
            {
                _outAudio = ffmpeg.avformat_new_stream(output, null);
                if (_plan.AudioBitrate > 0)
                {
                    OpenSound();
                    Check(ffmpeg.avcodec_parameters_from_context(_outAudio->codecpar, _soundEncoder), "Audio track");
                    _outAudio->time_base = _soundEncoder->time_base;
                }
                else
                {
                    Check(ffmpeg.avcodec_parameters_copy(_outAudio->codecpar, _input.Audio->codecpar), "Audio track");
                    _outAudio->codecpar->codec_tag = 0;
                    _outAudio->time_base = _input.Audio->time_base;
                }
            }

            Check(ffmpeg.avio_open(&output->pb, path, ffmpeg.AVIO_FLAG_WRITE), "Writing the MP4");
            AVDictionary* options = null;
            // The index goes to the front so sites can start playing (and checking) the upload right away.
            ffmpeg.av_dict_set(&options, "movflags", "+faststart", 0);
            int result = ffmpeg.avformat_write_header(output, &options);
            ffmpeg.av_dict_free(&options);
            Check(result, "Writing the MP4 header");
        }

        void OpenSound()
        {
            AVStream* a = _input.Audio;
            _soundDecoder = SoundCodecs.OpenDecoder(a);
            _soundEncoder = SoundCodecs.OpenAac(_plan.AudioBitrate);
            _soundGraph = ffmpeg.avfilter_graph_alloc();
            FilterChain.Build(_soundGraph, sound: true, SoundCodecs.BufferArgs(_soundDecoder, a->time_base), SoundCodecs.LimitedAac,
                "Sound filters", out _soundSource, out _soundSink);
            ffmpeg.av_buffersink_set_frame_size(_soundSink, (uint)_soundEncoder->frame_size);
            _sound = ffmpeg.av_frame_alloc();
            _soundOut = ffmpeg.av_frame_alloc();
        }

        void Convert(IProgress<double>? progress, CancellationToken ct)
        {
            int videoIndex = _input.Video->index;
            int audioIndex = _input.Audio == null ? -1 : _input.Audio->index;
            bool videoDone = false, audioDone = audioIndex < 0;

            while (!(videoDone && audioDone))
            {
                ct.ThrowIfCancellationRequested();
                int read = ffmpeg.av_read_frame(_input.Format, _packet);
                if (read == ffmpeg.AVERROR_EOF)
                    break;
                Check(read, "Reading the clip");
                try
                {
                    if (_packet->stream_index == videoIndex && !videoDone)
                    {
                        CheckDecode(ffmpeg.avcodec_send_packet(_decoder, _packet));
                        videoDone = ReceiveDecoded(progress, ct);
                    }
                    else if (_packet->stream_index == audioIndex && !audioDone)
                        audioDone = _soundEncoder != null ? DecodeSound() : CopyAudio();
                }
                finally
                {
                    ffmpeg.av_packet_unref(_packet);
                }
            }

            if (!videoDone)
            {
                ffmpeg.avcodec_send_packet(_decoder, null);
                ReceiveDecoded(progress, ct);
            }
            if (_graph != null)
            {
                Check(ffmpeg.av_buffersrc_add_frame(_source, null), "Finishing the picture");
                DrainFilter(progress, ct);
            }
            if (_soundEncoder != null)
            {
                ffmpeg.avcodec_send_packet(_soundDecoder, null);
                ReceiveSound();
                Check(ffmpeg.av_buffersrc_add_frame(_soundSource, null), "Finishing the sound");
                DrainSound();
                EncodeSound(null);
            }
            Encode(null);
            Check(ffmpeg.av_write_trailer(_output), "Finishing the MP4");
        }

        /// <summary>Feeds every frame the decoder has ready; true once the cut's end is reached.</summary>
        bool ReceiveDecoded(IProgress<double>? progress, CancellationToken ct)
        {
            while (true)
            {
                int result = ffmpeg.avcodec_receive_frame(_decoder, _frame);
                if (result == ffmpeg.AVERROR(ffmpeg.EAGAIN) || result == ffmpeg.AVERROR_EOF)
                    return false;
                CheckDecode(result);
                _framesDecoded++;

                long pts = _frame->best_effort_timestamp;
                if (pts == ffmpeg.AV_NOPTS_VALUE)
                    pts = _frame->pts;
                if (pts >= _videoEnd)
                {
                    ffmpeg.av_frame_unref(_frame);
                    return true;
                }
                if (pts < _videoStart)
                {
                    ffmpeg.av_frame_unref(_frame);
                    continue;
                }

                AVFrame* picture = _frame;
                if (_frame->hw_frames_ctx != null)
                {
                    Check(ffmpeg.av_hwframe_transfer_data(_transfer, _frame, 0), "Reading the decoded picture");
                    ffmpeg.av_frame_copy_props(_transfer, _frame);
                    ffmpeg.av_frame_unref(_frame);
                    picture = _transfer;
                }
                picture->pts = pts - _videoStart;
                if (_graph == null)
                    OpenFilter(picture);
                Check(ffmpeg.av_buffersrc_add_frame(_source, picture), "Preparing the picture");
                ffmpeg.av_frame_unref(picture);
                DrainFilter(progress, ct);
            }
        }

        /// <summary>fps, then the 9:16 window, then the size, in the encoders' common format (NV12).</summary>
        void OpenFilter(AVFrame* first)
        {
            AVRational tb = _input.Video->time_base;
            string args = $"video_size={first->width}x{first->height}:pix_fmt={first->format}:time_base={tb.num}/{tb.den}:pixel_aspect=1/1" +
                $":colorspace={(int)first->colorspace}:range={(int)first->color_range}";
            var chain = new List<string> { $"fps={_rate.num}/{_rate.den}" };
            if (_plan.Crop is { } c)
                chain.Add($"crop={c.Width}:{c.Height}:{c.X}:{c.Y}:exact=1");
            // Enlarging (a 4K copy) uses Lanczos, which keeps edges sharper than bicubic; shrinking stays bicubic.
            int sourceWidth = _plan.Crop?.Width ?? first->width;
            chain.Add(_plan.Background ? SharePlanner.BackgroundGraph(_plan.Width, _plan.Height)
                : $"scale={_plan.Width}:{_plan.Height}:flags={(_plan.Width > sourceWidth ? "lanczos" : "bicubic")}");
            if (Hdr)
                chain.Add(HdrVideo.SdrFilter); // an HDR clip's copy in SDR: uploads never look washed out
            chain.Add("format=nv12");
            chain.Add("setsar=1");

            _graph = ffmpeg.avfilter_graph_alloc();
            FilterChain.Build(_graph, sound: false, args, string.Join(',', chain), "Picture filters", out _source, out _sink);
        }

        void DrainFilter(IProgress<double>? progress, CancellationToken ct)
        {
            while (true)
            {
                int result = ffmpeg.av_buffersink_get_frame(_sink, _filtered);
                if (result == ffmpeg.AVERROR(ffmpeg.EAGAIN) || result == ffmpeg.AVERROR_EOF)
                    return;
                Check(result, "Preparing the picture");
                ct.ThrowIfCancellationRequested();
                _filtered->pict_type = AVPictureType.AV_PICTURE_TYPE_NONE;
                _filtered->pts = ffmpeg.av_rescale_q(_filtered->pts, ffmpeg.av_buffersink_get_time_base(_sink), _encoder->time_base);
                Encode(_filtered);
                ffmpeg.av_frame_unref(_filtered);
                _framesOut++;
                Report(progress);
            }
        }

        void Report(IProgress<double>? progress)
        {
            if (progress == null || _plan.Duration <= 0)
                return;
            double done = Math.Clamp(_framesOut / _plan.Fps / _plan.Duration, 0, 0.99);
            int percent = (int)(done * 100);
            if (percent != _lastPercent)
            {
                _lastPercent = percent;
                progress.Report(done);
            }
        }

        /// <summary>A picture to the H.264 encoder (null: the end); its failures let the next encoder try.</summary>
        void Encode(AVFrame* frame) => Write(_encoder, _outVideo, frame, ref _videoBytes, e => new EncoderFailedException(ErrorText(e)));

        /// <summary>A piece of sound to the AAC encoder (null: the end).</summary>
        void EncodeSound(AVFrame* frame) => Write(_soundEncoder, _outAudio, frame, ref _audioBytes, e => new ShareException($"Encoding the sound: {ErrorText(e)}"));

        /// <summary>Sends <paramref name="frame"/> to <paramref name="encoder"/> and writes what it gives into <paramref name="stream"/>.</summary>
        void Write(AVCodecContext* encoder, AVStream* stream, AVFrame* frame, ref long bytes, Func<int, Exception> failed)
        {
            int sent = ffmpeg.avcodec_send_frame(encoder, frame);
            if (sent < 0 && sent != ffmpeg.AVERROR_EOF)
                throw failed(sent);
            while (true)
            {
                int result = ffmpeg.avcodec_receive_packet(encoder, _packet);
                if (result == ffmpeg.AVERROR(ffmpeg.EAGAIN) || result == ffmpeg.AVERROR_EOF)
                    return;
                if (result < 0)
                    throw failed(result);
                _packet->stream_index = stream->index;
                ffmpeg.av_packet_rescale_ts(_packet, encoder->time_base, stream->time_base);
                bytes += _packet->size;
                Check(ffmpeg.av_interleaved_write_frame(_output, _packet), stream == _outVideo ? "Writing the video" : "Writing the audio");
            }
        }

        /// <summary>Decodes one sound packet (its pieces inside the cut go on to the AAC encoder); true once past the end.</summary>
        bool DecodeSound()
        {
            if (_packet->pts != ffmpeg.AV_NOPTS_VALUE && _packet->pts >= _audioEnd)
                return true;
            Check(ffmpeg.avcodec_send_packet(_soundDecoder, _packet), "Decoding the sound");
            ReceiveSound();
            return false;
        }

        void ReceiveSound()
        {
            while (true)
            {
                int result = ffmpeg.avcodec_receive_frame(_soundDecoder, _sound);
                if (result == ffmpeg.AVERROR(ffmpeg.EAGAIN) || result == ffmpeg.AVERROR_EOF)
                    return;
                Check(result, "Decoding the sound");
                long pts = _sound->best_effort_timestamp;
                if (pts == ffmpeg.AV_NOPTS_VALUE)
                    pts = _sound->pts;
                if (pts == ffmpeg.AV_NOPTS_VALUE || pts < _audioStart || pts >= _audioEnd)
                {
                    ffmpeg.av_frame_unref(_sound);
                    continue;
                }
                _sound->pts = pts - _audioStart;
                Check(ffmpeg.av_buffersrc_add_frame(_soundSource, _sound), "Preparing the sound");
                ffmpeg.av_frame_unref(_sound);
                DrainSound();
            }
        }

        void DrainSound()
        {
            while (true)
            {
                int result = ffmpeg.av_buffersink_get_frame(_soundSink, _soundOut);
                if (result == ffmpeg.AVERROR(ffmpeg.EAGAIN) || result == ffmpeg.AVERROR_EOF)
                    return;
                Check(result, "Preparing the sound");
                _soundOut->pts = ffmpeg.av_rescale_q(_soundOut->pts, ffmpeg.av_buffersink_get_time_base(_soundSink), _soundEncoder->time_base);
                EncodeSound(_soundOut);
                ffmpeg.av_frame_unref(_soundOut);
            }
        }

        /// <summary>Copies one audio packet if it is inside the cut; true once past the end.</summary>
        bool CopyAudio()
        {
            long pts = _packet->pts;
            if (pts == ffmpeg.AV_NOPTS_VALUE)
                return false;
            if (pts >= _audioEnd)
                return true;
            if (pts < _audioStart)
                return false;
            _packet->pts -= _audioStart;
            if (_packet->dts != ffmpeg.AV_NOPTS_VALUE)
                _packet->dts -= _audioStart;
            _packet->stream_index = _outAudio->index;
            _packet->pos = -1;
            ffmpeg.av_packet_rescale_ts(_packet, _input.Audio->time_base, _outAudio->time_base);
            _audioBytes += _packet->size;
            Check(ffmpeg.av_interleaved_write_frame(_output, _packet), "Writing the audio");
            return false;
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
            AVFilterGraph* graph = _graph;
            if (graph != null)
                ffmpeg.avfilter_graph_free(&graph);
            _graph = null;
            graph = _soundGraph;
            if (graph != null)
                ffmpeg.avfilter_graph_free(&graph);
            _soundGraph = null;
            AVCodecContext* sound = _soundEncoder;
            if (sound != null)
                ffmpeg.avcodec_free_context(&sound);
            sound = _soundDecoder;
            if (sound != null)
                ffmpeg.avcodec_free_context(&sound);
            _soundEncoder = _soundDecoder = null;
            AVCodecContext* encoder = _encoder;
            if (encoder != null)
                ffmpeg.avcodec_free_context(&encoder);
            _encoder = null;
            AVCodecContext* decoder = _decoder;
            if (decoder != null)
                ffmpeg.avcodec_free_context(&decoder);
            _decoder = null;
            HardwareDecoding.Return(_device);
            _device = null;
            AVFrame* frame = _frame;
            ffmpeg.av_frame_free(&frame);
            frame = _transfer;
            ffmpeg.av_frame_free(&frame);
            frame = _filtered;
            ffmpeg.av_frame_free(&frame);
            frame = _sound;
            ffmpeg.av_frame_free(&frame);
            frame = _soundOut;
            ffmpeg.av_frame_free(&frame);
            AVPacket* packet = _packet;
            ffmpeg.av_packet_free(&packet);
            _frame = _transfer = _filtered = _sound = _soundOut = null;
            _packet = null;
            _input.Dispose();
        }
    }
}
