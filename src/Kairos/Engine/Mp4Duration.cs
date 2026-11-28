using System.Buffers.Binary;
using Kairos.Engine.Audio;

namespace Kairos.Engine;

/// <summary>
/// An MP4's length from its movie header (moov/mvhd), read without FFmpeg and without blocking the engine writing or
/// moving the file. A recording written in fragments (moov has an mvex) says 0 there.
/// </summary>
public static class Mp4Duration
{
    /// <summary>Never throws: a file that cannot be read, or is not an MP4, gives (false, 0, false).</summary>
    public static (bool IsMp4, double Seconds, bool Fragmented) Read(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            foreach (var moov in Mp4TrackNames.Boxes(file, 0, file.Length))
            {
                if (moov.Type != "moov")
                    continue;
                double seconds = 0;
                bool fragmented = false;
                foreach (var box in Mp4TrackNames.Boxes(file, moov.Body, moov.End))
                    if (box.Type == "mvex")
                        fragmented = true;
                    else if (box.Type == "mvhd" && box.End - box.Body >= 32)
                    {
                        var head = new byte[32];
                        file.Position = box.Body;
                        file.ReadExactly(head);
                        bool v1 = head[0] == 1;
                        uint scale = BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(v1 ? 20 : 12));
                        ulong length = v1 ? BinaryPrimitives.ReadUInt64BigEndian(head.AsSpan(24)) : BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(16));
                        seconds = scale > 0 ? length / (double)scale : 0;
                    }
                return (true, seconds, fragmented);
            }
            return (false, 0, false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return (false, 0, false); // EndOfStreamException is an IOException
        }
    }
}
