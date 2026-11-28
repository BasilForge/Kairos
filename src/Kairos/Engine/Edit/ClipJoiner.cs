using FFmpeg.AutoGen;
using Kairos.Engine.Audio;
using Kairos.Engine.Share;
using Kairos.Settings;

namespace Kairos.Engine.Edit;

/// <summary>
/// Joins clips into one working file, so the editor keeps working on one source. Clips made the same way are copied
/// packet by packet (instant, untouched). Others are first written the same way as each other: an MP4 keeps one set of
/// decoder settings per track, so a copy is only safe when both files' settings are byte for byte the same.
/// </summary>
public static unsafe class ClipJoiner
{
    /// <summary>Where the added clip starts and ends in the joined file.</summary>
    public sealed record Joined(string Path, double AddedStart, double AddedEnd);

    /// <summary>What must match for packets of two files to play as one.</summary>
    internal sealed record Shape(string Codec, int Width, int Height, double Fps, string Names, string Settings);

    /// <param name="joining">The file so far (the editor's source).</param>
    /// <param name="added">The clip to put after it.</param>
    /// <param name="folder">Where the working files go.</param>
    public static Joined Join(string joining, string added, string folder, IProgress<double>? progress, CancellationToken ct)
    {
        ClipTranscoder.RequireLoaded();
        Directory.CreateDirectory(folder);
        string Temp() => Path.Combine(folder, Guid.NewGuid().ToString("N") + ".mp4");
        string target = Temp();
        var made = new List<string>();
        try
        {
            string first = joining, second = added;
            if (ShapeOf(first) != ShapeOf(second))
            {
                // Same settings give the same encoder setup: the new one to fit, and the first too unless it then matches.
                var keep = ClipTranscoder.Probe(joining);
                second = Normalize(added, keep, Temp(), new Scaled(progress, 0, 0.45), ct, made);
                if (ShapeOf(first) != ShapeOf(second))
                    first = Normalize(joining, keep, Temp(), new Scaled(progress, 0.45, 0.9), ct, made);
                if (ShapeOf(first) != ShapeOf(second))
                    throw new ShareException("These clips could not be joined.");
            }
            ct.ThrowIfCancellationRequested();
            var (start, end) = Copy(first, second, target, ct);
            progress?.Report(1);
            return new Joined(target, start, end);
        }
        catch
        {
            ClipTranscoder.TryDelete(target);
            throw;
        }
        finally
        {
            foreach (string file in made)
                ClipTranscoder.TryDelete(file);
        }
    }

    /// <summary>
    /// The free space joining needs where its working files go: the joined file, and when the two are written differently
    /// both written again first (<see cref="Join"/>), and 1 GB more so the drive never fills up because of it.
    /// </summary>
    public static long RoomFor(string joining, string added)
    {
        ClipTranscoder.RequireLoaded();
        long both = new FileInfo(joining).Length + new FileInfo(added).Length;
        return (ShapeOf(joining) == ShapeOf(added) ? both : 2 * both) + 1024L * 1024 * 1024;
    }

    /// <summary>Whether <paramref name="path"/> is one of the editor's working files (a joined clip), never a user's clip.</summary>
    public static bool IsWorkFile(string path) =>
        Path.GetFileName(Path.GetDirectoryName(path)) is { } dir && dir.Equals(WorkName, StringComparison.OrdinalIgnoreCase)
        || Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(path))) is { } shared && shared.Equals(".kairos-" + WorkName, StringComparison.OrdinalIgnoreCase);

    /// <summary>The working folders' name (<see cref="Replay.DiskReplayPlace.Folder(string?, string, string)"/>).</summary>
    public const string WorkName = "EditTemp";

    sealed class Scaled(IProgress<double>? inner, double from, double to) : IProgress<double>
    {
        public void Report(double value) => inner?.Report(from + (to - from) * value);
    }

    internal static Shape ShapeOf(string path)
    {
        var info = ClipTranscoder.Probe(path);
        var layout = TrackLayout.Of(info);
        AVFormatContext* input = null;
        ClipTranscoder.Check(ClipTranscoder.OpenInput(&input, path), "Opening the clip");
        try
        {
            ClipTranscoder.Check(ClipTranscoder.ReadStreams(input), "Reading the clip");
            var settings = new System.Text.StringBuilder();
            for (int i = 0; i < input->nb_streams; i++)
            {
                AVCodecParameters* par = input->streams[i]->codecpar;
                settings.Append((int)par->codec_id).Append(':').Append(par->sample_rate).Append(':');
                settings.Append(Convert.ToHexString(new ReadOnlySpan<byte>(par->extradata, par->extradata == null ? 0 : par->extradata_size))).Append(';');
            }
            return new Shape(info.VideoCodec, info.Width, info.Height, Math.Round(info.Fps, 2), string.Join("|", layout.Labels), settings.ToString());
        }
        finally
        {
            ffmpeg.avformat_close_input(&input);
        }
    }

    /// <summary>
    /// A clip written at <paramref name="keep"/>'s picture and with its sound tracks: fitted inside with bars when the shape
    /// differs, tracks matched by what they are and silent where this clip has none.
    /// </summary>
    static string Normalize(string clip, MediaInfo keep, string target, IProgress<double> progress, CancellationToken ct, List<string> made)
    {
        var info = ClipTranscoder.Probe(clip);
        var from = TrackLayout.Of(info);
        var to = TrackLayout.Of(keep);
        int width = keep.Width & ~1, height = keep.Height & ~1;
        double fps = keep.Fps > 0 ? keep.Fps : 60;
        string video = FormattableString.Invariant(
            $"[vin]scale={width}:{height}:force_original_aspect_ratio=decrease:flags=bicubic,pad={width}:{height}:(ow-iw)/2:(oh-ih)/2,fps={fps}[vout]");
        var graph = new EditGraph(video, Sound(from, to, info, out var streams, out var outputs, out var names), streams)
        {
            AudioOutputs = outputs,
            AudioNames = names,
            OutputFps = fps,
        };
        string format = keep.VideoCodec is "hevc" or "av1" ? keep.VideoCodec : "h264";
        var codec = format switch { "av1" => VideoCodec.Av1, "hevc" => VideoCodec.Hevc, _ => VideoCodec.H264 };
        var plan = EncoderPresets.Plan(codec, QualityPreset.High, width, height, (int)Math.Round(fps), 18, 80, nvencAvailable: true);
        string path = EditExporter.Export(clip, target, graph, plan, progress, ct, format).Path;
        made.Add(path);
        return path;
    }

    /// <summary>The sound graph that gives <paramref name="to"/>'s tracks from <paramref name="from"/>'s.</summary>
    internal static string Sound(TrackLayout from, TrackLayout to, MediaInfo info, out IReadOnlyList<int> streams, out IReadOnlyList<string> outputs, out IReadOnlyList<string> names)
    {
        // The mix when this clip's tracks are not told apart: track 0 stands for any role it lacks only on the mix row.
        var used = new List<int>();
        var labels = new List<string>();
        var text = new System.Text.StringBuilder();
        var toNames = to.Labels.Count > 0 ? to.Labels : ["Mix"];
        var fromRoles = from.Roles.ToList();
        var toRoles = to.Roles.Count > 0 ? to.Roles.ToList() : [TrackRole.Mix];
        string seconds = info.Duration.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        for (int i = 0; i < toRoles.Count; i++)
        {
            string label = i == 0 ? "aout" : $"at{i - 1}";
            labels.Add(label);
            int source = info.AudioStreams > 0 ? fromRoles.IndexOf(toRoles[i]) : -1; // none at all: silence, whatever its layout says
            if (source < 0 && i == 0 && info.AudioStreams > 0)
                source = 0;
            if (source >= 0 && !used.Contains(source))
            {
                used.Add(source);
                text.Append($"[a{source}]anull[{label}];");
            }
            else
                text.Append($"anullsrc=r=48000:cl=stereo,atrim=duration={seconds}[{label}];");
        }
        streams = used;
        outputs = labels;
        names = toNames;
        return text.ToString().TrimEnd(';');
    }

    /// <summary>Every packet of both files, the second's moved to follow the first's end.</summary>
    static (double Start, double End) Copy(string first, string second, string target, CancellationToken ct)
    {
        string temp = target + ".part";
        AVFormatContext* a = null, b = null, output = null;
        AVPacket* packet = ffmpeg.av_packet_alloc();
        try
        {
            ClipTranscoder.Check(ClipTranscoder.OpenInput(&a, first), "Opening the clip");
            ClipTranscoder.Check(ClipTranscoder.ReadStreams(a), "Reading the clip");
            ClipTranscoder.Check(ClipTranscoder.OpenInput(&b, second), "Opening the clip");
            ClipTranscoder.Check(ClipTranscoder.ReadStreams(b), "Reading the clip");
            if (a->nb_streams != b->nb_streams)
                throw new ShareException("These clips could not be joined.");
            ClipTranscoder.Check(ffmpeg.avformat_alloc_output_context2(&output, null, "mp4", temp), "Preparing the file");
            int video = ffmpeg.av_find_best_stream(a, AVMediaType.AVMEDIA_TYPE_VIDEO, -1, -1, null, 0);
            for (int i = 0; i < a->nb_streams; i++)
                ClipTranscoder.CopyStream(output, a->streams[i], named: true);
            ClipTranscoder.WriteHeader(output, temp, "+faststart");
            var ends = new double[a->nb_streams];
            double end = CopyAll(a, output, packet, 0, video, ends, ct);
            double total = CopyAll(b, output, packet, end, video, ends, ct);
            ClipTranscoder.Check(ffmpeg.av_write_trailer(output), "Finishing the file");
            ffmpeg.avio_closep(&output->pb);
            File.Move(temp, target, overwrite: true);
            return (end, total);
        }
        finally
        {
            ffmpeg.av_packet_free(&packet);
            ffmpeg.avformat_close_input(&a);
            ffmpeg.avformat_close_input(&b);
            if (output != null)
            {
                if (output->pb != null)
                    ffmpeg.avio_closep(&output->pb);
                ffmpeg.avformat_free_context(output);
            }
            ClipTranscoder.TryDelete(temp);
        }
    }

    /// <summary>One file's packets starting at <paramref name="offset"/> seconds; returns where its pictures end.</summary>
    static double CopyAll(AVFormatContext* input, AVFormatContext* output, AVPacket* packet, double offset, int video, double[] ends, CancellationToken ct)
    {
        double origin = input->start_time == ffmpeg.AV_NOPTS_VALUE ? 0 : input->start_time / (double)ffmpeg.AV_TIME_BASE;
        double end = offset;
        var shifts = new long?[ends.Length];
        while (ClipTranscoder.Next(input, packet))
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                int index = packet->stream_index;
                AVRational from = input->streams[index]->time_base, to = output->streams[index]->time_base;
                double unit = ffmpeg.av_q2d(from);
                if (shifts[index] is not { } shift)
                {
                    // Each track carries on after its own last packet: sound runs a little past the pictures, and an MP4 refuses going back.
                    shift = (long)Math.Round((offset - origin) / unit);
                    long first = packet->dts != ffmpeg.AV_NOPTS_VALUE ? packet->dts : packet->pts;
                    if ((first + shift) * unit < ends[index])
                        shift += (long)Math.Ceiling((ends[index] - (first + shift) * unit) / unit);
                    shifts[index] = shift;
                }
                if (packet->pts != ffmpeg.AV_NOPTS_VALUE)
                    packet->pts += shift;
                if (packet->dts != ffmpeg.AV_NOPTS_VALUE)
                    packet->dts += shift;
                long stamp = packet->pts != ffmpeg.AV_NOPTS_VALUE ? packet->pts : packet->dts;
                if (index == video)
                    end = Math.Max(end, (stamp + packet->duration) * unit);
                long decode = packet->dts != ffmpeg.AV_NOPTS_VALUE ? packet->dts : stamp;
                ends[index] = Math.Max(ends[index], (decode + Math.Max(1, packet->duration)) * unit);
                ffmpeg.av_packet_rescale_ts(packet, from, to);
                packet->pos = -1;
                ClipTranscoder.Check(ffmpeg.av_interleaved_write_frame(output, packet), "Writing the file");
            }
            finally
            {
                ffmpeg.av_packet_unref(packet);
            }
        }
        return end;
    }
}
