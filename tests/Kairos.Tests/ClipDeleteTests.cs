using Kairos.App;

namespace Kairos.Tests;

public static class ClipDeleteTests
{
    static List<string> MakeFiles(int n)
    {
        string dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "kairos-tests", Guid.NewGuid().ToString("N"))).FullName;
        return Enumerable.Range(0, n).Select(i =>
        {
            string p = Path.Combine(dir, $"clip{i}.mp4");
            File.WriteAllText(p, "x");
            return p;
        }).ToList();
    }

    [Test]
    public static void Permanent_delete_removes_every_selected_file()
    {
        var files = MakeFiles(3);
        int deleted = ClipDeleter.Delete(files, permanent: true, recycle: _ => throw new Exception("must not recycle"));
        Assert.Equal(3, deleted, "count");
        Assert.True(files.All(f => !File.Exists(f)), "all gone");
    }

    /// <summary>All of them in one shell call: one question for files too big for the bin, not one per file.</summary>
    [Test]
    public static void Recycle_mode_hands_every_file_to_the_recycle_bin_at_once()
    {
        var files = MakeFiles(2);
        var calls = new List<IReadOnlyList<string>>();
        int deleted = ClipDeleter.Delete(files, permanent: false, recycle: list =>
        {
            calls.Add(list);
            foreach (string f in list)
                File.Delete(f);
        });
        Assert.Equal(2, deleted, "count");
        Assert.Equal(1, calls.Count, "one call");
        Assert.Equal(2, calls[0].Count, "with both files");
    }

    /// <summary>No at Windows's "too big for the Recycle Bin" question: the rest stay, and none is asked about again.</summary>
    [Test]
    public static void A_no_at_windows_question_keeps_the_rest()
    {
        var files = MakeFiles(3);
        int calls = 0;
        int deleted = ClipDeleter.Delete(files, permanent: false, recycle: list =>
        {
            calls++;
            File.Delete(list[0]); // the first went before the question
            throw new OperationCanceledException("the user kept the files");
        });
        Assert.Equal((1, 1), (deleted, calls), "one gone, asked once");
        Assert.True(File.Exists(files[1]) && File.Exists(files[2]), "the rest kept");
    }

    [Test]
    public static void Missing_or_locked_files_are_skipped_not_fatal()
    {
        var files = MakeFiles(2);
        File.Delete(files[0]);
        using var locked = new FileStream(files[1], FileMode.Open, FileAccess.Read, FileShare.None);
        int deleted = ClipDeleter.Delete(files, permanent: true, recycle: _ => { });
        Assert.Equal(0, deleted, "nothing deleted");
    }
}
