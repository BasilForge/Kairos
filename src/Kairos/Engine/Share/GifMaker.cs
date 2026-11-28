using FFmpeg.AutoGen;
using Kairos.Engine.Edit;

namespace Kairos.Engine.Share;

/// <summary>
/// A short clip as a GIF: its pictures through FFmpeg's palette filters (one palette made for the whole clip, so colours
/// hold), in two passes over the clip: the palette from every picture, then the pictures drawn with it. In one pass every
/// picture waits in memory for the palette, which comes at the end (about 1 GB for 20 s at 480p). Sound has no place in a GIF.
/// </summary>
public static unsafe class GifMaker
{
    /// <summary>The range kept: the last <see cref="ExportRules.GifSeconds"/> of what was asked.</summary>
    public static (double Start, double End) Range(double start, double end) => (Math.Max(start, end - ExportRules.GifSeconds), end);

    static void Drain(AVFilterContext* sink, AVFrame* filtered, AVCodecContext* encoder, AVFormatContext* output, AVStream* stream, AVPacket* packet, bool flush)
    {
        while (ffmpeg.av_buffersink_get_frame(sink, filtered) >= 0)
        {
            filtered->pts = ffmpeg.av_rescale_q(filtered->pts, ffmpeg.av_buffersink_get_time_base(sink), encoder->time_base);
            ClipTranscoder.Check(ffmpeg.avcodec_send_frame(encoder, filtered), "Writing the GIF");
            ffmpeg.av_frame_unref(filtered);
            Packets(encoder, output, stream, packet);
        }
        if (flush)
        {
            ffmpeg.avcodec_send_frame(encoder, null);
            Packets(encoder, output, stream, packet);
        }
    }

    static void Packets(AVCodecContext* encoder, AVFormatContext* output, AVStream* stream, AVPacket* packet)
    {
        while (ffmpeg.avcodec_receive_packet(encoder, packet) >= 0)
        {
            ffmpeg.av_packet_rescale_ts(packet, encoder->time_base, stream->time_base);
            packet->stream_index = stream->index;
            ClipTranscoder.Check(ffmpeg.av_interleaved_write_frame(output, packet), "Writing the GIF");
        }
    }

    /// <summary>
    /// <paramref name="graph"/> made from <paramref name="text"/>: the clip's pictures come in at "in" (BGRA), the palette
    /// at "pal" when one is given, and "out" gives what it makes.
    /// </summary>
    static void Build(AVFilterGraph* graph, string text, int inW, int inH, AVFrame* palette, out AVFilterContext* src, out AVFilterContext* pal, out AVFilterContext* sink)
    {
        AVFilterContext* s = null, p = null, o = null;
        ClipTranscoder.Check(ffmpeg.avfilter_graph_create_filter(&s, ffmpeg.avfilter_get_by_name("buffer"), "in",
            $"video_size={inW}x{inH}:pix_fmt={(int)AVPixelFormat.AV_PIX_FMT_BGRA}:time_base=1/1000:pixel_aspect=1/1", null, graph), "GIF pictures");
        ClipTranscoder.Check(ffmpeg.avfilter_graph_create_filter(&o, ffmpeg.avfilter_get_by_name("buffersink"), "out", null, null, graph), "GIF pictures");
        AVFilterInOut* outs = ffmpeg.avfilter_inout_alloc(), ins = ffmpeg.avfilter_inout_alloc();
        outs->name = ffmpeg.av_strdup("in");
        outs->filter_ctx = s;
        if (palette != null)
        {
            ClipTranscoder.Check(ffmpeg.avfilter_graph_create_filter(&p, ffmpeg.avfilter_get_by_name("buffer"), "pal",
                $"video_size={palette->width}x{palette->height}:pix_fmt={palette->format}:time_base=1/1000:pixel_aspect=1/1", null, graph), "GIF palette");
            outs->next = ffmpeg.avfilter_inout_alloc();
            outs->next->name = ffmpeg.av_strdup("pal");
            outs->next->filter_ctx = p;
        }
        ins->name = ffmpeg.av_strdup("out");
        ins->filter_ctx = o;
        int parsed = ffmpeg.avfilter_graph_parse_ptr(graph, text, &ins, &outs, null);
        ffmpeg.avfilter_inout_free(&ins);
        ffmpeg.avfilter_inout_free(&outs);
        ClipTranscoder.Check(parsed, "GIF filters");
        ClipTranscoder.Check(ffmpeg.avfilter_graph_config(graph, null), "GIF filters");
        src = s;
        pal = p;
        sink = o;
    }

    /// <summary>
    /// The clip's pictures from <paramref name="start"/> to <paramref name="end"/> into <paramref name="into"/>, then its
    /// end; with an <paramref name="encoder"/>, what the graph gives is written after each one.
    /// </summary>
    static void Feed(string source, double start, double end, AVFrame* frame, AVFilterContext* into, AVFilterContext* sink, AVFrame* filtered,
        AVCodecContext* encoder, AVFormatContext* output, AVStream* stream, AVPacket* packet, IProgress<double>? progress, double from, double to, CancellationToken ct)
    {
        int inW = frame->width, inH = frame->height;
        var bgra = new byte[inW * inH * 4];
        using var player = new ClipPlayback(source, inW, inH);
        player.Seek(start);
        while (player.NextPicture() && player.PictureTime < end)
        {
            ct.ThrowIfCancellationRequested();
            player.CopyPicture(bgra);
            ClipTranscoder.Check(ffmpeg.av_frame_make_writable(frame), "GIF pictures");
            for (int row = 0; row < inH; row++)
                System.Runtime.InteropServices.Marshal.Copy(bgra, row * inW * 4, (IntPtr)(frame->data[0] + row * frame->linesize[0]), inW * 4);
            frame->pts = (long)((player.PictureTime - start) * 1000);
            ClipTranscoder.Check(ffmpeg.av_buffersrc_add_frame_flags(into, frame, 8 /* AV_BUFFERSRC_FLAG_KEEP_REF */), "GIF pictures");
            if (encoder != null)
                Drain(sink, filtered, encoder, output, stream, packet, false);
            progress?.Report(from + (to - from) * Math.Clamp((player.PictureTime - start) / Math.Max(0.001, end - start), 0, 1));
        }
        ClipTranscoder.Check(ffmpeg.av_buffersrc_add_frame_flags(into, null, 0), "GIF pictures");
    }

    public static ShareResult Make(string source, string target, double start, double end, IProgress<double>? progress, CancellationToken ct)
    {
        ClipTranscoder.RequireLoaded();
        var info = ClipTranscoder.Probe(source);
        (start, end) = Range(start, end);
        double fps = Math.Min(ExportRules.GifFps, info.Fps > 0 ? info.Fps : ExportRules.GifFps);
        bool wide = info.Width >= info.Height;
        int width = wide ? -2 : ExportRules.GifShortSide, height = wide ? ExportRules.GifShortSide : -2;
        int inW = info.Width & ~1, inH = info.Height & ~1;
        // Scaling is left to the filter: pictures come in at the clip's size, or a smaller one when it is huge.
        string pictures = FormattableString.Invariant($"fps={fps},scale={width}:{height}:flags=lanczos");
        string temp = $"{target}.{Guid.NewGuid():N}.part";
        AVFilterGraph* stats = ffmpeg.avfilter_graph_alloc(), graph = ffmpeg.avfilter_graph_alloc();
        AVFormatContext* output = null;
        AVCodecContext* encoder = null;
        AVFrame* frame = ffmpeg.av_frame_alloc(), filtered = ffmpeg.av_frame_alloc(), palette = ffmpeg.av_frame_alloc();
        AVPacket* packet = ffmpeg.av_packet_alloc();
        try
        {
            frame->format = (int)AVPixelFormat.AV_PIX_FMT_BGRA;
            frame->width = inW;
            frame->height = inH;
            ClipTranscoder.Check(ffmpeg.av_frame_get_buffer(frame, 0), "GIF pictures");

            Build(stats, pictures + ",palettegen=stats_mode=diff", inW, inH, null, out AVFilterContext* statsIn, out AVFilterContext* _, out AVFilterContext* statsOut);
            Feed(source, start, end, frame, statsIn, null, null, null, null, null, null, progress, 0, 0.45, ct);
            ClipTranscoder.Check(ffmpeg.av_buffersink_get_frame(statsOut, palette), "GIF palette");
            palette->pts = 0; // it holds from the first picture on

            Build(graph, $"[in]{pictures}[v];[v][pal]paletteuse=dither=bayer:bayer_scale=4", inW, inH, palette,
                out AVFilterContext* src, out AVFilterContext* pal, out AVFilterContext* sink);
            ClipTranscoder.Check(ffmpeg.av_buffersrc_add_frame_flags(pal, palette, 8 /* AV_BUFFERSRC_FLAG_KEEP_REF */), "GIF palette");
            ClipTranscoder.Check(ffmpeg.av_buffersrc_add_frame_flags(pal, null, 0), "GIF palette");

            ClipTranscoder.Check(ffmpeg.avformat_alloc_output_context2(&output, null, "gif", temp), "Preparing the GIF");
            AVCodec* codec = ffmpeg.avcodec_find_encoder(AVCodecID.AV_CODEC_ID_GIF);
            if (codec == null)
                throw new ShareException("This FFmpeg has no GIF encoder.");
            encoder = ffmpeg.avcodec_alloc_context3(codec);
            encoder->width = ffmpeg.av_buffersink_get_w(sink);
            encoder->height = ffmpeg.av_buffersink_get_h(sink);
            encoder->pix_fmt = AVPixelFormat.AV_PIX_FMT_PAL8;
            encoder->time_base = new AVRational { num = 1, den = 100 }; // a GIF's delays are in hundredths of a second
            ClipTranscoder.Check(ffmpeg.avcodec_open2(encoder, codec, null), "Starting the GIF");
            AVStream* stream = ffmpeg.avformat_new_stream(output, null);
            ClipTranscoder.Check(ffmpeg.avcodec_parameters_from_context(stream->codecpar, encoder), "Preparing the GIF");
            stream->time_base = encoder->time_base;
            ClipTranscoder.Check(ffmpeg.avio_open(&output->pb, temp, ffmpeg.AVIO_FLAG_WRITE), "Creating the GIF");
            ClipTranscoder.Check(ffmpeg.avformat_write_header(output, null), "Writing the GIF");

            Feed(source, start, end, frame, src, sink, filtered, encoder, output, stream, packet, progress, 0.45, 0.9, ct);
            Drain(sink, filtered, encoder, output, stream, packet, true);
            ClipTranscoder.Check(ffmpeg.av_write_trailer(output), "Finishing the GIF");
            ffmpeg.avio_closep(&output->pb);
            string final = ClipTranscoder.Place(temp, target);
            progress?.Report(1);
            return new ShareResult(final, new FileInfo(final).Length, "gif");
        }
        finally
        {
            ffmpeg.av_packet_free(&packet);
            ffmpeg.av_frame_free(&frame);
            ffmpeg.av_frame_free(&filtered);
            ffmpeg.av_frame_free(&palette);
            ffmpeg.avcodec_free_context(&encoder);
            if (output != null)
            {
                if (output->pb != null)
                    ffmpeg.avio_closep(&output->pb);
                ffmpeg.avformat_free_context(output);
            }
            ffmpeg.avfilter_graph_free(&stats);
            ffmpeg.avfilter_graph_free(&graph);
            ClipTranscoder.TryDelete(temp);
        }
    }
}
