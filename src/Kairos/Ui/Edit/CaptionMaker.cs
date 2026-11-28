using Kairos.Engine.Captions;

namespace Kairos.Ui.Edit;

/// <summary>What the editor's Auto captions button needs: the engine and models, and something that listens to a clip.</summary>
public interface ICaptionMaker
{
    /// <summary>All a run in this language needs is on this PC: the engine, Whisper, and the Arabic model when Arabic may be spoken.</summary>
    /// <param name="language">A <see cref="CaptionLanguage"/> code, or auto.</param>
    bool Ready(string language);
    /// <summary>What a download fetches (bytes): whatever of those is missing.</summary>
    long DownloadBytes(string language);
    /// <summary>Only called after the user agreed to the download.</summary>
    Task Download(string language, IProgress<double> progress, CancellationToken ct);
    /// <param name="streams">Which audio streams, each heard alone.</param>
    /// <param name="language">A <see cref="CaptionLanguage"/> code, or auto.</param>
    Task<IReadOnlyList<Caption>> Listen(string clip, IReadOnlyList<int> streams, string language, IProgress<double> progress, CancellationToken ct);
}

/// <summary>The real one: the downloaded engine and models, run in a hidden Kairos process of their own.</summary>
/// <param name="uiLanguage">Kairos's own language now: with "detected", Arabic is expected in an Arabic Kairos.</param>
public sealed class CaptionMaker(CaptionModel model, CaptionModel arabic, CaptionRuntime runtime, string exe, Func<string> uiLanguage) : ICaptionMaker
{
    /// <summary>What is missing for a run in <paramref name="language"/>, in the order it is fetched, each with its size.</summary>
    List<(long Bytes, Func<IProgress<double>, CancellationToken, Task> Fetch)> Missing(string language)
    {
        var missing = new List<(long, Func<IProgress<double>, CancellationToken, Task>)>();
        if (!runtime.IsPresent)
            missing.Add((CaptionRuntime.Bytes, (progress, ct) => runtime.Download(consent: true, progress, ct)));
        if (!model.IsPresent)
            missing.Add((model.File.Bytes, (progress, ct) => model.Download(consent: true, progress, ct)));
        if (!arabic.IsPresent && CaptionLanguage.NeedsArabic(language, uiLanguage()))
            missing.Add((arabic.File.Bytes, (progress, ct) => arabic.Download(consent: true, progress, ct)));
        return missing;
    }

    public bool Ready(string language) => Missing(language).Count == 0;

    public long DownloadBytes(string language) => Missing(language).Sum(m => m.Bytes);

    /// <summary>The engine first, then Whisper, then the Arabic model; one progress over all, by size.</summary>
    public async Task Download(string language, IProgress<double> progress, CancellationToken ct)
    {
        var missing = Missing(language);
        double total = Math.Max(1, missing.Sum(m => m.Bytes)), done = 0;
        foreach (var (bytes, fetch) in missing)
        {
            await fetch(new ScaledProgress(progress, done / total, (done + bytes) / total), ct);
            done += bytes;
        }
    }

    public Task<IReadOnlyList<Caption>> Listen(string clip, IReadOnlyList<int> streams, string language, IProgress<double> progress, CancellationToken ct) =>
        CaptionProcess.Run(exe, clip, streams, progress, ct, runtimeFolder: runtime.Folder, language: language, uiLanguage: uiLanguage());
}
