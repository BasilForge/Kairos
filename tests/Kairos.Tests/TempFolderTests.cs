namespace Kairos.Tests;

/// <summary>%TEMP%\Kairos: what a window ended mid-way left there goes after a day, what is in use stays (review 2026-11-14).</summary>
public static class TempFolderTests
{
    [Test]
    public static void What_a_day_old_goes_and_what_is_in_use_stays()
    {
        string folder = Path.Combine(Path.GetTempPath(), "kairos-temp-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var now = DateTime.UtcNow;
            string oldFile = Path.Combine(folder, "captions-old.json"), freshFile = Path.Combine(folder, "captions-fresh.json");
            string oldDir = Path.Combine(folder, "edit-old"), freshDir = Path.Combine(folder, "edit-fresh");
            File.WriteAllText(oldFile, "[]");
            File.WriteAllText(freshFile, "[]");
            Directory.CreateDirectory(oldDir);
            File.WriteAllText(Path.Combine(oldDir, "word.png"), "x");
            Directory.CreateDirectory(freshDir);
            File.SetLastWriteTimeUtc(oldFile, now.AddDays(-2));
            Directory.SetLastWriteTimeUtc(oldDir, now.AddDays(-2));

            int gone = Engine.TempFolder.ClearOld(folder, now);

            Assert.Equal(2, gone, "the two left a day ago");
            Assert.True(!File.Exists(oldFile) && !Directory.Exists(oldDir), "an old captions answer and an old edit's pictures go");
            Assert.True(File.Exists(freshFile) && Directory.Exists(freshDir), "what is being made now stays");
            Assert.Equal(0, Engine.TempFolder.ClearOld(Path.Combine(folder, "none"), now), "no folder: nothing");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
