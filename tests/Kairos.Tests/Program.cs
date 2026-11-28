using System.Reflection;

namespace Kairos.Tests;

[AttributeUsage(AttributeTargets.Method)]
public sealed class TestAttribute : Attribute;

public static class Assert
{
    public static void Equal<T>(T expected, T actual, string? what = null)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"{what ?? "value"}: expected <{expected}> but was <{actual}>");
    }

    public static void True(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }

    public static void Near(double expected, double actual, double tolerance, string? what = null)
    {
        if (Math.Abs(expected - actual) > tolerance)
            throw new Exception($"{what ?? "value"}: expected {expected}±{tolerance} but was {actual}");
    }

    /// <summary>The test cannot run on this PC (no graphics card, no model): said as SKIP, never counted as passed.</summary>
    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    public static void Skip(string why) => throw new SkipException(why);
}

public sealed class SkipException(string why) : Exception(why);

public static class Program
{
    public static int Main(string[] args)
    {
        // A temp folder of this run's own, for every test and every helper it starts (Path.GetTempPath reads TMP each time):
        // gone at the end, and one a run that died left goes at the next start. Left in %TEMP%, runs left 11 GB in 3 days.
        string root = Path.Combine(Path.GetTempPath(), "kairos-tests"), run = Path.Combine(root, $"run-{Environment.ProcessId}");
        foreach (string old in Directory.Exists(root) ? Directory.GetDirectories(root, "run-*") : [])
            if (int.TryParse(Path.GetFileName(old)[4..], out int pid) && !Alive(pid))
                Remove(old);
        Directory.CreateDirectory(run);
        Environment.SetEnvironmentVariable("TMP", run);
        Environment.SetEnvironmentVariable("TEMP", run);
        // Speech on the processor unless the run says otherwise: a game may be running on this PC.
        if (Environment.GetEnvironmentVariable(Kairos.Engine.Captions.CrispNative.ProcessorSwitch) == null)
            Environment.SetEnvironmentVariable(Kairos.Engine.Captions.CrispNative.ProcessorSwitch, "1");
        // A data folder and an engine pipe of this run's own, set before anything reads them (each is read once): no test
        // reads or writes the installed Kairos's settings, clips list or window, or talks to its running engine.
        string data = Path.Combine(run, "data");
        Environment.SetEnvironmentVariable("KAIROS_DATA", data);
        Environment.SetEnvironmentVariable("KAIROS_PIPE", $"KairosTests{Environment.ProcessId}");

        string? filter = args.Length > 0 ? args[0] : null;
        var tests = typeof(Program).Assembly.GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .Where(m => m.GetCustomAttribute<TestAttribute>() != null)
            .Where(m => filter == null || $"{m.DeclaringType!.Name}.{m.Name}".Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(m => m.DeclaringType!.Name).ThenBy(m => m.Name)
            .ToList();
        // CI leaves out the classes a build machine cannot run (no GPU, FFmpeg DLLs, windows or engine): tools\ci\test-skip.ps1.
        var skip = (Environment.GetEnvironmentVariable("KAIROS_TEST_SKIP") ?? "")
            .Split([',', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        int skipped = tests.RemoveAll(m => skip.Contains(m.DeclaringType!.Name));

        int failed = 0, notRun = 0;
        foreach (var test in tests)
        {
            string name = $"{test.DeclaringType!.Name}.{test.Name}";
            Empty(data); // each test starts like a new install
            try
            {
                test.Invoke(null, null);
                Console.WriteLine($"PASS {name}");
            }
            catch (TargetInvocationException e) when (e.InnerException is SkipException cannot)
            {
                notRun++;
                Console.WriteLine($"SKIP {name}: {cannot.Message}");
            }
            catch (TargetInvocationException ex)
            {
                failed++;
                Console.WriteLine($"FAIL {name}: {ex.InnerException?.Message}");
                if (Environment.GetEnvironmentVariable("KAIROS_TEST_TRACE") == "1")
                    Console.WriteLine(ex.InnerException);
            }
        }

        Console.WriteLine($"{tests.Count - failed - notRun}/{tests.Count} passed" + (notRun > 0 ? $", {notRun} could not run here" : "")
                          + (skipped > 0 ? $" ({skipped} skipped by KAIROS_TEST_SKIP)" : ""));
        Remove(run);
        return failed;
    }

    static bool Alive(int pid)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    static void Remove(string folder)
    {
        try { Directory.Delete(folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>The data folder, emptied: what a test's background thread still holds is left.</summary>
    static void Empty(string folder)
    {
        // Its entries only: an earlier test's watcher may still hold the folder, and Windows makes no new one there until it lets go.
        Directory.CreateDirectory(folder);
        foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos())
        {
            try
            {
                if (entry is DirectoryInfo dir)
                    dir.Delete(recursive: true);
                else
                    entry.Delete();
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
