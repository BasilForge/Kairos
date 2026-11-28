using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Kairos.Engine.Captions;

/// <summary>
/// Runs <see cref="Transcriber"/> in a hidden Kairos process of its own (Kairos.exe --captions): the model, the graphics
/// card's memory and the runtime are all gone the moment it ends, and a crash in the native code cannot take the editor
/// with it. It ends by itself if the window that started it closes.
/// </summary>
public static class CaptionProcess
{
    const string Command = "--captions";

    /// <param name="exe">Kairos.exe.</param>
    /// <param name="ffmpegFolder">Where the FFmpeg DLLs are (default: beside Kairos.exe).</param>
    /// <param name="runtimeFolder">Where the engine's DLLs are (default: the downloaded engine).</param>
    /// <param name="streams">The audio streams, each heard alone (written "2,3").</param>
    /// <param name="language">A <see cref="CaptionLanguage"/> code, or auto.</param>
    /// <param name="uiLanguage">Kairos's own language (what "detected" expects to hear, beside English).</param>
    public static async Task<IReadOnlyList<Caption>> Run(string exe, string clip, IReadOnlyList<int> streams, IProgress<double>? progress, CancellationToken ct,
        string? ffmpegFolder = null, string? runtimeFolder = null, string language = CaptionLanguage.Auto, string uiLanguage = "en")
    {
        ct.ThrowIfCancellationRequested();
        string output = Path.Combine(TempFolder.Default, "captions-" + Guid.NewGuid().ToString("N") + ".json");
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (string arg in new[] { Command, clip, string.Join(",", streams.Select(s => s.ToString(CultureInfo.InvariantCulture))), output,
                     Environment.ProcessId.ToString(CultureInfo.InvariantCulture) })
            start.ArgumentList.Add(arg);
        if (ffmpegFolder != null || runtimeFolder != null)
            start.ArgumentList.Add(ffmpegFolder ?? Share.ClipTranscoder.DefaultFolder);
        if (runtimeFolder != null)
            start.ArgumentList.Add(runtimeFolder);
        start.ArgumentList.Add(LanguageFlag + CaptionLanguage.Known(language));
        start.ArgumentList.Add(UiFlag + uiLanguage);

        using var process = Process.Start(start) ?? throw new CaptionException("Auto captions could not start.");
        try
        {
            process.PriorityClass = ProcessPriorityClass.BelowNormal;
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // It already ended (it says why below).
        }
        string? error = null;
        try
        {
            using (ct.Register(() => Stop(process)))
            {
                while (await process.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
                {
                    if (line.StartsWith("progress ", StringComparison.Ordinal) &&
                        double.TryParse(line.AsSpan(9), NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
                        progress?.Report(value);
                    else if (line.StartsWith("error ", StringComparison.Ordinal))
                        error = line[6..];
                    else if (line.StartsWith("note ", StringComparison.Ordinal))
                        ObsLog.Info("captions: " + line[5..]); // a piece's track, time and language: never what was said
                }
                await process.WaitForExitAsync(ct).ConfigureAwait(false);
            }
            ct.ThrowIfCancellationRequested();
            if (process.ExitCode != 0 || !File.Exists(output))
                throw Failure(error, process.ExitCode);
            return JsonSerializer.Deserialize<List<Caption>>(await File.ReadAllTextAsync(output, ct).ConfigureAwait(false)) ?? [];
        }
        finally
        {
            Stop(process);
            try
            {
                File.Delete(output);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>The helper's "error &lt;key&gt; &lt;message&gt;" as the editor's exception (a line without a key, or none: the general one).</summary>
    internal static CaptionException Failure(string? error, int exitCode)
    {
        if (error == null)
            return new CaptionException($"Auto captions stopped ({exitCode}).");
        int space = error.IndexOf(' ');
        string first = space < 0 ? error : error[..space];
        return first.StartsWith("editor.captions.", StringComparison.Ordinal)
            ? new CaptionException(space < 0 ? "" : error[(space + 1)..], first)
            : new CaptionException(error);
    }

    static void Stop(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
        }
    }

    /// <summary>
    /// The captions engine's folder: an installed Kairos uses the downloaded one (null) whatever it is told; a development
    /// build may be pointed at another (tests).
    /// </summary>
    internal static string? RuntimeFolder(string appDir, string? asked) => Share.ClipTranscoder.Installed(appDir) ? null : asked;

    const string LanguageFlag = "--language=", UiFlag = "--ui=";

    /// <summary>The command line's --language=&lt;code&gt; (auto when absent or unknown) and --ui=&lt;code&gt; (Kairos's own
    /// language; English when absent), anywhere, and the rest in order.</summary>
    internal static (string Language, string Ui, string[] Others) Arguments(string[] args)
    {
        string language = CaptionLanguage.Auto, ui = "en";
        var rest = new List<string>(args.Length);
        foreach (string arg in args)
        {
            if (arg.StartsWith(LanguageFlag, StringComparison.Ordinal))
                language = CaptionLanguage.Known(arg[LanguageFlag.Length..]);
            else if (arg.StartsWith(UiFlag, StringComparison.Ordinal))
                ui = arg[UiFlag.Length..];
            else
                rest.Add(arg);
        }
        return (language, ui, rest.ToArray());
    }

    /// <summary>The tracks behind the streams asked for, named as the clip names them (a stream it does not name is heard as a mix).</summary>
    internal static IReadOnlyList<CaptionSource> Sources(IReadOnlyList<string> names, IReadOnlyList<int> streams)
    {
        var layout = Audio.TrackLayout.Of(names, names.Count);
        return [.. streams.Select(s => s < layout.Roles.Count
            ? new CaptionSource(s, layout.Roles[s], layout.Labels[s], true)
            : new CaptionSource(s, Audio.TrackRole.Mix, Audio.TrackLayout.FileName(Audio.TrackRole.Mix), true))];
    }

    /// <summary>Kairos.exe --captions &lt;clip&gt; &lt;streams, as 2,3&gt; &lt;output.json&gt; &lt;window pid&gt; [ffmpeg folder [engine folder]]
    /// [--language=&lt;code&gt;] [--ui=&lt;code&gt;]. It says "progress &lt;0..1&gt;" as it goes, "note &lt;a piece's track, time and
    /// language&gt;" for the log, and "error &lt;key&gt; &lt;message&gt;" when it fails.</summary>
    public static int Helper(string[] commandLine)
    {
        // crispasr/ggml crashing in here ends this process only, never with Windows's error box over the game (as the Steam helpers)
        Trophies.TrophyHelper.SetErrorMode(0x0001 | 0x0002); // SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX
        using var say = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        var (language, ui, args) = Arguments(commandLine);
        var streams = args.Length > 2 ? args[2].Split(',').Select(s => int.TryParse(s, CultureInfo.InvariantCulture, out int n) ? n : -1).ToList() : [];
        if (args.Length < 5 || args[0] != Command || streams.Count == 0 || streams.Any(s => s < 0) || !int.TryParse(args[4], out int parent))
        {
            say.WriteLine($"error {CaptionException.Failed} usage: --captions <clip> <streams> <output.json> <pid> [ffmpeg folder]");
            return 2;
        }
        WatchParent(parent);
        try
        {
            Share.ClipTranscoder.Load(Share.ClipTranscoder.FfmpegFolder(AppContext.BaseDirectory, args.Length > 5 ? args[5] : null));
            int percent = -1;
            var progress = new InlineProgress(value =>
            {
                int now = (int)(value * 100);
                if (now == percent)
                    return;
                percent = now;
                say.WriteLine("progress " + value.ToString("0.###", CultureInfo.InvariantCulture));
            });
            using var engine = new CrispEngine(CaptionModel.Default.Path, CaptionModel.DefaultArabic.IsPresent ? CaptionModel.DefaultArabic.Path : null,
                RuntimeFolder(AppContext.BaseDirectory, args.Length > 6 ? args[6] : null) ?? CaptionRuntime.Default.Folder);
            var captions = Transcriber.Run(args[1], Sources(Audio.Mp4TrackNames.Read(args[1]), streams), language, ui, progress, CancellationToken.None, engine,
                note: line => say.WriteLine("note " + line));
            File.WriteAllText(args[3], JsonSerializer.Serialize(captions));
            return 0;
        }
        catch (Exception e) when (e is CaptionException or Share.ShareException or IOException or UnauthorizedAccessException)
        {
            // FFmpeg's failures (ShareException) are about reading the clip's sound.
            string key = e is CaptionException c ? c.Key : e is Share.ShareException ? CaptionException.Clip : CaptionException.Failed;
            say.WriteLine($"error {key} {e.Message.ReplaceLineEndings(" ")}");
            return 1;
        }
    }

    /// <summary>Ends this process when the window that asked for the captions is gone.</summary>
    static void WatchParent(int pid)
    {
        Process parent;
        try
        {
            parent = Process.GetProcessById(pid);
        }
        catch (ArgumentException)
        {
            Environment.Exit(3);
            return;
        }
        var watcher = new Thread(() =>
        {
            parent.WaitForExit();
            Environment.Exit(3);
        }) { IsBackground = true, Name = "captions: window watch" };
        watcher.Start();
    }

}
