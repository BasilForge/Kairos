using FFmpeg.AutoGen;

namespace Kairos.Engine.Share;

/// <summary>
/// Copies part of a clip as it is: the same video and the first sound track (the full mix), no conversion, so it
/// takes about as long as the disk needs. The part starts on the key frame at or before the asked start (Kairos's
/// clips have one every second). Written via a .part file, with the index first so it plays while downloading.
/// </summary>
public static unsafe class ClipCutter
{
    /// <param name="movflags">How the MP4 is laid out ("+faststart": index first; tests also write fragmented files).</param>
    /// <summary>
    /// A cut from <paramref name="start"/> can be copied exactly: a copy has to begin on a key frame, and an edit must begin
    /// where the user put it, not up to seconds before.
    /// </summary>
    public static bool StartsOnKeyFrame(string source, double start, double fps)
    {
        double frame = 1 / (fps > 0 ? fps : 60);
        if (start <= frame)
            return true;
        ClipTranscoder.RequireLoaded();
        AVFormatContext* input = null;
        AVPacket* packet = ffmpeg.av_packet_alloc();
        try
        {
            if (ClipTranscoder.OpenInput(&input, source) < 0 || ClipTranscoder.ReadStreams(input) < 0)
                return false;
            int video = ffmpeg.av_find_best_stream(input, AVMediaType.AVMEDIA_TYPE_VIDEO, -1, -1, null, 0);
            if (video < 0)
                return false;
            AVStream* v = input->streams[video];
            long origin = v->start_time == ffmpeg.AV_NOPTS_VALUE ? 0 : v->start_time;
            long target = (long)((start + frame / 2) / ffmpeg.av_q2d(v->time_base)) + origin;
            ffmpeg.avformat_seek_file(input, video, long.MinValue, target, target, 0);
            while (ffmpeg.av_read_frame(input, packet) >= 0)
            {
                try
                {
                    if (packet->stream_index == video && (packet->flags & ffmpeg.AV_PKT_FLAG_KEY) != 0)
                        return Math.Abs((packet->pts - origin) * ffmpeg.av_q2d(v->time_base) - start) <= frame;
                }
                finally
                {
                    ffmpeg.av_packet_unref(packet);
                }
            }
            return false;
        }
        finally
        {
            ffmpeg.av_packet_free(&packet);
            ffmpeg.avformat_close_input(&input);
        }
    }

    /// <param name="allTracks">Every sound track with its name, as an edit keeps them; otherwise the first, the full mix.</param>
    public static ShareResult Cut(string source, string target, double start, double end, IProgress<double>? progress, CancellationToken ct,
        string movflags = "+faststart", bool allTracks = false)
    {
        ClipTranscoder.RequireLoaded();
        if (!File.Exists(source))
            throw new ShareException($"The clip was not found: {source}", "share.err.gone");
        string temp = $"{target}.{Guid.NewGuid():N}.part";
        AVFormatContext* input = null;
        AVFormatContext* output = null;
        AVPacket* packet = ffmpeg.av_packet_alloc();
        try
        {
            ClipTranscoder.Check(ClipTranscoder.OpenInput(&input, source), "Opening the clip");
            ClipTranscoder.Check(ClipTranscoder.ReadStreams(input), "Reading the clip");
            int video = ffmpeg.av_find_best_stream(input, AVMediaType.AVMEDIA_TYPE_VIDEO, -1, -1, null, 0);
            if (video < 0)
                throw new ShareException("The clip has no video.", "share.err.clip");
            var audio = new List<int>();
            for (int i = 0; i < input->nb_streams && (allTracks || audio.Count == 0); i++)
            {
                if (input->streams[i]->codecpar->codec_type == AVMediaType.AVMEDIA_TYPE_AUDIO)
                    audio.Add(i);
            }

            ClipTranscoder.Check(ffmpeg.avformat_alloc_output_context2(&output, null, "mp4", temp), "Preparing the file");
            var map = new Dictionary<int, int>();
            foreach (int index in audio.Prepend(video))
                map[index] = ClipTranscoder.CopyStream(output, input->streams[index], named: allTracks);
            ClipTranscoder.WriteHeader(output, temp, movflags);

            // Back to the key frame at or before the start.
            AVStream* v = input->streams[video];
            long target_ts = (long)(start / ffmpeg.av_q2d(v->time_base)) + (v->start_time == ffmpeg.AV_NOPTS_VALUE ? 0 : v->start_time);
            ffmpeg.avformat_seek_file(input, video, long.MinValue, target_ts, target_ts, 0);

            double origin = double.NaN; // seconds: the first key frame's decode time = 0 in the copy
            double zero = ClipTranscoder.VideoOrigin(v) / (double)ffmpeg.AV_TIME_BASE; // start and end count from here
            double endAt = zero + end;
            bool videoDone = false;
            var audioLeft = new HashSet<int>(audio);
            double span = Math.Max(0.001, end - start);
            while (!(videoDone && audioLeft.Count == 0))
            {
                ct.ThrowIfCancellationRequested();
                if (!ClipTranscoder.Next(input, packet))
                    break;
                try
                {
                    int index = packet->stream_index;
                    if (!map.TryGetValue(index, out int outIndex))
                        continue;
                    AVRational tb = input->streams[index]->time_base;
                    long stamp = packet->pts != ffmpeg.AV_NOPTS_VALUE ? packet->pts : packet->dts;
                    double time = stamp * ffmpeg.av_q2d(tb);
                    if (index == video)
                    {
                        if (double.IsNaN(origin))
                        {
                            if ((packet->flags & ffmpeg.AV_PKT_FLAG_KEY) == 0)
                                continue; // never start between key frames
                            origin = (packet->dts != ffmpeg.AV_NOPTS_VALUE ? packet->dts : packet->pts) * ffmpeg.av_q2d(tb);
                        }
                        // From the first picture past the end on, none: a B-frame decoded after it needs it.
                        if (videoDone || time >= endAt)
                        {
                            videoDone = true;
                            continue;
                        }
                        progress?.Report(Math.Clamp((time - zero - start) / span, 0, 1));
                    }
                    else
                    {
                        // Sound from the first picture on, up to the end.
                        if (double.IsNaN(origin) || time < origin)
                            continue;
                        if (time >= endAt)
                        {
                            audioLeft.Remove(index);
                            continue;
                        }
                    }
                    long shift = (long)Math.Round(origin / ffmpeg.av_q2d(tb));
                    if (packet->pts != ffmpeg.AV_NOPTS_VALUE)
                        packet->pts -= shift;
                    if (packet->dts != ffmpeg.AV_NOPTS_VALUE)
                        packet->dts -= shift;
                    packet->pos = -1;
                    packet->stream_index = outIndex;
                    ffmpeg.av_packet_rescale_ts(packet, tb, output->streams[outIndex]->time_base);
                    ClipTranscoder.Check(ffmpeg.av_interleaved_write_frame(output, packet), "Writing the file");
                }
                finally
                {
                    ffmpeg.av_packet_unref(packet);
                }
            }
            ClipTranscoder.Check(ffmpeg.av_write_trailer(output), "Finishing the file");
            ffmpeg.avio_closep(&output->pb);
            string final = ClipTranscoder.Place(temp, target);
            progress?.Report(1);
            return new ShareResult(final, new FileInfo(final).Length, "copy");
        }
        finally
        {
            ffmpeg.av_packet_free(&packet);
            if (output != null)
            {
                if (output->pb != null)
                    ffmpeg.avio_closep(&output->pb);
                ffmpeg.avformat_free_context(output);
            }
            if (input != null)
                ffmpeg.avformat_close_input(&input);
            ClipTranscoder.TryDelete(temp);
        }
    }
}
