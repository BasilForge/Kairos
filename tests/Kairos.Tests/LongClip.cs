using Kairos.Engine.Edit;
using Kairos.Engine.Share;

namespace Kairos.Tests;

/// <summary>A long clip for the tests that read far into one: a fixture joined to itself (packets copied) until it is long enough.</summary>
static class LongClip
{
    /// <summary>At least <paramref name="seconds"/> long, made once and kept in the temp folder.</summary>
    public static string Of(string fixture, double seconds)
    {
        string folder = Path.Combine(Path.GetTempPath(), "kairos-long-clips");
        string path = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(fixture)}-{seconds:0}s.mp4");
        if (File.Exists(path))
            return path;
        Directory.CreateDirectory(folder);
        var made = new List<string>();
        try
        {
            string clip = fixture;
            while (ClipTranscoder.Probe(clip).Duration < seconds)
            {
                clip = ClipJoiner.Join(clip, clip, folder, null, CancellationToken.None).Path;
                made.Add(clip);
            }
            File.Copy(clip, path + ".part", overwrite: true);
            File.Move(path + ".part", path, overwrite: true);
            return path;
        }
        finally
        {
            foreach (string file in made)
                ClipTranscoder.TryDelete(file);
        }
    }
}
