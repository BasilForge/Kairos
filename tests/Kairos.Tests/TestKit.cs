global using static Kairos.Tests.TestKit;
using Kairos.Engine.Edit;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

/// <summary>What many tests need: a folder of their own, a thread WPF can run on, an editor on a made-up clip.</summary>
public static class TestKit
{
    /// <summary>A new empty folder in this run's temp folder (the runner removes it when the run ends).</summary>
    public static string Folder() => Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))).FullName;

    /// <summary>Runs <paramref name="test"/> on a thread of its own WPF can use; what it threw fails the test.</summary>
    /// <summary>The repository's folder (where Kairos.sln is), above the tests' own.</summary>
    public static string Repo { get; } = Up(new DirectoryInfo(AppContext.BaseDirectory));

    static string Up(DirectoryInfo? dir) =>
        dir == null ? throw new DirectoryNotFoundException("Kairos.sln") : File.Exists(Path.Combine(dir.FullName, "Kairos.sln")) ? dir.FullName : Up(dir.Parent);

    public static void OnSta(Action test)
    {
        string? error = null, skip = null;
        var thread = new Thread(() =>
        {
            try
            {
                test();
            }
            catch (SkipException e)
            {
                skip = e.Message;
            }
            catch (Exception e)
            {
                error = e.ToString();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (skip != null)
            Assert.Skip(skip);
        Assert.True(error == null, error ?? "");
    }

    /// <summary>An editor on a made-up 30 s clip with Kairos's three sound tracks.</summary>
    public static EditorViewModel Video(EditorMode mode = EditorMode.Library, int audioStreams = 3) =>
        new(EditProject.For(@"C:\Clips\a.mp4", 30), isPicture: false, mode, aspect: 16 / 9.0, audioStreams);
}
