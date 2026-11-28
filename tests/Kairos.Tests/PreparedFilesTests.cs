using Kairos.Engine.Share;

namespace Kairos.Tests;

public static class PreparedFilesTests
{
    [Test]
    public static void A_copy_is_taken_again_only_while_it_and_its_clip_are_unchanged()
    {
        string dir = Path.Combine(Path.GetTempPath(), "kairos-prepared-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string clip = Path.Combine(dir, "Sam 2026-11-10.mp4"), copy = Path.Combine(dir, "copy.mp4");
            File.WriteAllText(clip, "clip");
            File.WriteAllText(copy, "copy");
            var plan = new SharePlan(0, 30, 1920, 1080, null, 60, 12_000_000);
            var made = new ShareResult(copy, new FileInfo(copy).Length, "h264_nvenc");
            var files = new PreparedFiles();
            Assert.Equal(null, files.Find(clip, plan, long.MaxValue), "nothing made yet");
            files.Remember(clip, plan, made);
            Assert.Equal(made, files.Find(clip, plan, long.MaxValue), "the same cut: the copy made before");
            Assert.Equal(null, files.Find(clip, plan with { Width = 1280, Height = 720 }, long.MaxValue), "another plan: its own copy");
            Assert.Equal(null, files.Find(clip, plan, made.Bytes - 1), "over a tighter size");
            File.WriteAllText(clip, "clip, edited");
            Assert.Equal(null, files.Find(clip, plan, long.MaxValue), "the clip changed");

            files.Remember(clip, plan, made);
            File.WriteAllText(copy, "another copy");
            Assert.Equal(null, files.Find(clip, plan, long.MaxValue), "the copy changed");
            files.Remember(clip, plan, made with { Bytes = new FileInfo(copy).Length });
            File.Delete(copy);
            Assert.Equal(null, files.Find(clip, plan, long.MaxValue), "the copy is gone");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
