using Kairos.Engine.Edit;

namespace Kairos.Ui.Edit;

/// <summary>How two parts' pictures cross, for the preview: the same movement as the export's xfade.</summary>
public static class TransitionPainter
{
    /// <summary>Where a meeting is at at an edit time (0: all the first part, 1: all the next), or null outside any.</summary>
    public static (PartMeeting Meeting, double Progress)? At(EditProject p, double output)
    {
        foreach (var meeting in p.Meetings())
        {
            double half = meeting.Seconds / 2;
            if (meeting.Seconds > 0 && output >= meeting.At - half && output < meeting.At + half)
                return (meeting, (output - (meeting.At - half)) / meeting.Seconds);
        }
        return null;
    }

    /// <summary>
    /// The first picture <paramref name="a"/> going over to <paramref name="b"/>, written to <paramref name="into"/> (which may be either).
    /// All BGRA, all the same size.
    /// </summary>
    public static void Paint(TransitionKind kind, double progress, byte[] a, byte[] b, int width, int height, byte[] into)
    {
        progress = Math.Clamp(progress, 0, 1);
        int stride = width * 4;
        switch (kind)
        {
            case TransitionKind.Wipe:
                {
                    // The next picture uncovered from the right edge.
                    int keep = (int)Math.Round(width * (1 - progress)) * 4;
                    for (int y = 0; y < height; y++)
                    {
                        int row = y * stride;
                        if (!ReferenceEquals(into, a))
                            Buffer.BlockCopy(a, row, into, row, keep);
                        if (!ReferenceEquals(into, b))
                            Buffer.BlockCopy(b, row + keep, into, row + keep, stride - keep);
                    }
                    break;
                }
            case TransitionKind.Slide:
                {
                    // The first picture pushed off to the left by the next.
                    int moved = (int)Math.Round(width * progress) * 4, left = stride - moved;
                    bool nextFirst = ReferenceEquals(into, b); // it is moved within itself: the right part goes before it is overwritten
                    for (int y = 0; y < height; y++)
                    {
                        int row = y * stride;
                        if (nextFirst)
                            Buffer.BlockCopy(b, row, into, row + left, moved);
                        Buffer.BlockCopy(a, row + moved, into, row, left);
                        if (!nextFirst)
                            Buffer.BlockCopy(b, row, into, row + left, moved);
                    }
                    break;
                }
            case TransitionKind.FadeBlack:
                {
                    // Down to black, up from it, as the saved clip has it: FFmpeg's xfade fadeblack (its progress runs 1 to 0),
                    // darkest a fifth of the way. Its weights add up to 256 at most.
                    double q = 1 - progress;
                    int ka = (int)Math.Round(256 * Smooth(0.8, q) * q), kb = (int)Math.Round(256 * (1 - Smooth(0.2, q)) * (1 - q));
                    for (int i = 0; i < into.Length; i += 4)
                    {
                        into[i] = (byte)((a[i] * ka + b[i] * kb) >> 8);
                        into[i + 1] = (byte)((a[i + 1] * ka + b[i + 1] * kb) >> 8);
                        into[i + 2] = (byte)((a[i + 2] * ka + b[i + 2] * kb) >> 8);
                        into[i + 3] = 255;
                    }
                    break;
                }
            default:
                {
                    int k = (int)Math.Round(256 * progress), l = 256 - k;
                    for (int i = 0; i < into.Length; i += 4)
                    {
                        into[i] = (byte)((a[i] * l + b[i] * k) >> 8);
                        into[i + 1] = (byte)((a[i + 1] * l + b[i + 1] * k) >> 8);
                        into[i + 2] = (byte)((a[i + 2] * l + b[i + 2] * k) >> 8);
                        into[i + 3] = 255;
                    }
                    break;
                }
        }
    }

    /// <summary>The source moment of a part's first picture.</summary>
    public static double FirstOf(ClipSpan part) => part.Reversed ? Math.Max(part.Start, part.End - 0.03) : part.Start;

    /// <summary>GLSL's and FFmpeg's smoothstep from <paramref name="edge"/> to 1.</summary>
    static double Smooth(double edge, double x)
    {
        double t = Math.Clamp((x - edge) / (1 - edge), 0, 1);
        return t * t * (3 - 2 * t);
    }

    /// <summary>The source moment of a part's last picture.</summary>
    public static double LastOf(ClipSpan part) => part.Hold > 0 || part.Reversed ? part.Start : Math.Max(part.Start, part.End - 0.03);
}
