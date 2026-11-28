using FFmpeg.AutoGen;
using Kairos.Engine.Share;

namespace Kairos.Tests;

/// <summary>
/// What a moving layer's export rests on, asked of the shipped FFmpeg itself: a layer placed, sized, turned and faded
/// by expressions of its own time, with no command from outside (so the saved clip depends only on the graph's text).
/// </summary>
public static unsafe class EditLayerGraphTests
{
    const int W = 320, H = 180;

    /// <summary>The lit pixels of each of <paramref name="frames"/> pictures (60 a second) run through <paramref name="text"/> over black.</summary>
    static List<(int Left, int Top, int Right, int Bottom, int Peak)> Run(string text, int frames)
    {
        TestFfmpeg.Load();
        var seen = new List<(int, int, int, int, int)>();
        AVFilterGraph* graph = ffmpeg.avfilter_graph_alloc();
        AVFrame* picture = ffmpeg.av_frame_alloc();
        AVFrame* got = ffmpeg.av_frame_alloc();
        try
        {
            FilterChain.Build(graph, sound: false, $"video_size={W}x{H}:pix_fmt={(int)AVPixelFormat.AV_PIX_FMT_BGRA}:time_base=1/60:pixel_aspect=1/1:frame_rate=60/1",
                text, "Layer", out var source, out var sink);
            picture->width = W;
            picture->height = H;
            picture->format = (int)AVPixelFormat.AV_PIX_FMT_BGRA;
            ClipTranscoder.Check(ffmpeg.av_frame_get_buffer(picture, 0), "picture");
            for (int n = 0; n < frames + 8 && seen.Count < frames; n++)
            {
                ClipTranscoder.Check(ffmpeg.av_frame_make_writable(picture), "picture");
                for (int y = 0; y < H; y++)
                    System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(new Span<byte>(picture->data[0] + y * picture->linesize[0], W * 4)).Fill(0xFF000000); // black, not see-through
                picture->pts = n;
                ClipTranscoder.Check(ffmpeg.av_buffersrc_add_frame_flags(source, picture, 8), "push");
                while (ffmpeg.av_buffersink_get_frame(sink, got) >= 0)
                {
                    int left = W, top = H, right = -1, bottom = -1, peak = 0;
                    for (int y = 0; y < H; y++)
                    {
                        byte* row = got->data[0] + y * got->linesize[0];
                        for (int x = 0; x < W; x++)
                        {
                            int v = row[x * 4];
                            peak = Math.Max(peak, v);
                            if (v < 40)
                                continue;
                            (left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x), Math.Max(bottom, y));
                        }
                    }
                    seen.Add((left, top, right, bottom, peak));
                    ffmpeg.av_frame_unref(got);
                }
            }
        }
        finally
        {
            ffmpeg.av_frame_free(&picture);
            ffmpeg.av_frame_free(&got);
            ffmpeg.avfilter_graph_free(&graph);
        }
        return seen;
    }

    static string Layer(string chain, string overlay) =>
        $"[in]null[base];color=c=white:s=40x20:r=60,format=rgba,{chain}[o];[base][o]overlay={overlay}:eval=frame,format=bgra[out]";

    [Test]
    public static void A_layer_moves_by_its_overlays_expressions()
    {
        var seen = Run(Layer("null", "x='10+t*120':y=30"), 31);
        Assert.Equal(10, seen[0].Left, "where it starts");
        Assert.Equal(70, seen[30].Left, "half a second on");
        Assert.Equal(39, seen[30].Right - seen[30].Left, "its own width");
    }

    [Test]
    public static void A_layer_is_sized_picture_by_picture()
    {
        // Twice as big from a quarter of a second on, kept about its middle by the overlay's own size.
        var seen = Run(Layer("scale=w='40*if(lt(t,0.25),1,2)':h='20*if(lt(t,0.25),1,2)':eval=frame", "x='160-overlay_w/2':y='90-overlay_h/2'"), 31);
        Assert.Equal(39, seen[5].Right - seen[5].Left, "as it is");
        Assert.Equal(79, seen[30].Right - seen[30].Left, "twice as wide");
        Assert.Equal(39, seen[30].Bottom - seen[30].Top, "twice as high");
        Assert.Equal(120, seen[30].Left, "about its middle");
    }

    [Test]
    public static void A_layer_turns_by_an_expression_of_its_time()
    {
        // A quarter turn from a quarter of a second on, inside a see-through square that holds it at any angle (c=none would leave the last picture in it).
        var seen = Run(Layer("rotate=a='if(lt(t,0.25),0,PI/2)':ow=46:oh=46:c=black@0", "x=100:y=50"), 31);
        Assert.True(seen[5].Right - seen[5].Left > seen[5].Bottom - seen[5].Top + 10, $"lying: {seen[5]}");
        Assert.True(seen[30].Bottom - seen[30].Top > seen[30].Right - seen[30].Left + 10, $"standing: {seen[30]}");
    }

    [Test]
    public static void A_layer_fades_by_a_command_of_its_own_time()
    {
        // No filter takes an expression for a layer's opacity: sendcmd, in the layer's own chain, sets it picture by picture.
        var seen = Run(Layer("sendcmd=c='0.0-0.5 [expr] colorchannelmixer@k aa 1-TI',colorchannelmixer@k=aa=1", "x=100:y=50"), 31);
        Assert.True(seen[0].Peak > 240, $"whole at first: {seen[0].Peak}");
        Assert.True(seen[15].Peak is > 100 and < 160, $"half gone half way: {seen[15].Peak}");
        Assert.True(seen[29].Peak < 30, $"gone at the end: {seen[29].Peak}");
    }
}
