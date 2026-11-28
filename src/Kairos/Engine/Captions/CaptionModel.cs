namespace Kairos.Engine.Captions;

/// <summary>One model file as it is downloaded: its name, exact size and fingerprint, and the one fixed revision of its
/// repository it comes from (a change on the main branch cannot break the download).</summary>
/// <param name="What">Its name in the log.</param>
public sealed record CaptionModelFile(string FileName, long Bytes, string Sha256, Uri Source, string What)
{
    /// <summary>Whisper large-v3-turbo, quantized: every language but Arabic, and each piece's language.</summary>
    public static CaptionModelFile Whisper { get; } = new(CaptionModel.FileName, CaptionModel.Bytes,
        "394221709cd5ad1f40c46e6031ca61bce88931e6e088c188294c6d5a55ffa7e2",
        new("https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/" + CaptionModel.FileName),
        "captions model");

    const string ArabicName = "cohere-transcribe-arabic-q8_0.gguf";

    /// <summary>Cohere Transcribe Arabic 07-2026 (Apache-2.0), quantized: Arabic as it is spoken, dialects too.</summary>
    public static CaptionModelFile Arabic { get; } = new(ArabicName, 2_423_806_208,
        "06c8d0acc4350b325dc9677760601c7ac16281fc3c31b09960513b3bb99a2552",
        new("https://huggingface.co/cstr/cohere-transcribe-arabic-07-2026-GGUF/resolve/dfd6d279cd26c4a8862e5af601976e5c552e709e/" + ArabicName),
        "Arabic captions model");
}

/// <summary>
/// A model auto captions use, kept in Kairos's local folder (it goes when Kairos is removed): Whisper, or the Arabic
/// model. Not shipped with the app: downloaded once, only after the user agreed, and removable in Settings.
/// </summary>
/// <param name="file">Default: Whisper.</param>
public sealed class CaptionModel(string folder, CaptionModelFile? file = null)
{
    /// <summary>Whisper's file (the model every run needs).</summary>
    public const string FileName = "ggml-large-v3-turbo-q5_0.bin";
    public const long Bytes = 574_041_195;
    public static Uri Source => CaptionModelFile.Whisper.Source;

    /// <summary>A part nobody carried on for this long is cleared.</summary>
    static readonly TimeSpan PartKept = TimeSpan.FromDays(14);

    public static CaptionModel Default { get; } = new(System.IO.Path.Combine(CaptionFiles.Root, "model"));

    /// <summary>The Arabic model, beside Whisper.</summary>
    public static CaptionModel DefaultArabic { get; } = new(System.IO.Path.Combine(CaptionFiles.Root, "model"), CaptionModelFile.Arabic);
    /// <summary>Where Kairos kept the model before it moved to the local folder.</summary>
    public static string OldFolder => System.IO.Path.Combine(Settings.SettingsStore.AppDataDir, "models");

    /// <summary>Which model this is.</summary>
    public CaptionModelFile File { get; } = file ?? CaptionModelFile.Whisper;

    public string Folder => folder;
    public string Path => System.IO.Path.Combine(folder, File.FileName);
    /// <summary>A download under way or cut short: the next try carries on from it.</summary>
    public string PartPath => Path + ".part";

    /// <summary>Downloaded in full (a partial file does not count).</summary>
    public bool IsPresent
    {
        get
        {
            var info = new FileInfo(Path);
            return info.Exists && info.Length == File.Bytes;
        }
    }

    /// <summary>
    /// Fetches the model into its part file, carrying on from what a download cut short left there, checks its size and
    /// fingerprint, then gives it its name. A part cut short or cancelled stays for the next try; a damaged one goes.
    /// </summary>
    /// <param name="consent">The user agreed to this download (it is refused otherwise).</param>
    public async Task Download(bool consent, IProgress<double>? progress, CancellationToken ct)
    {
        if (!consent)
            throw new InvalidOperationException("The captions model is only downloaded after the user agreed.");
        Directory.CreateDirectory(folder);
        await VerifiedDownload.To(PartPath, File.Source.ToString(), File.Bytes, File.Sha256, File.What, progress, ct).ConfigureAwait(false);
        HeldFile.Retry(() => System.IO.File.Move(PartPath, Path, overwrite: true)); // just downloaded: an antivirus reads it
    }

    /// <summary>Moves a model from <paramref name="oldFolder"/> here, unless one is here already; true when it moved.</summary>
    public bool MoveFrom(string oldFolder)
    {
        string old = System.IO.Path.Combine(oldFolder, File.FileName);
        if (!System.IO.File.Exists(old) || System.IO.File.Exists(Path))
            return false;
        Directory.CreateDirectory(folder);
        System.IO.File.Move(old, Path);
        return true;
    }

    /// <summary>Deletes the model (Settings); auto captions ask to download it again next time.</summary>
    public void Remove()
    {
        RemoveParts();
        foreach (string path in new[] { PartPath, Path })
            if (System.IO.File.Exists(path))
                System.IO.File.Delete(path);
    }

    /// <summary>
    /// Clears what old downloads left: the parts earlier versions named anew each time, and a part nobody carried on for
    /// two weeks (a fresher one stays: the next download carries on from it).
    /// </summary>
    public void RemoveParts()
    {
        if (!Directory.Exists(folder))
            return;
        foreach (string part in Directory.EnumerateFiles(folder, File.FileName + ".*.part"))
            VerifiedDownload.Quietly(() => System.IO.File.Delete(part));
        if (System.IO.File.Exists(PartPath) && DateTime.UtcNow - System.IO.File.GetLastWriteTimeUtc(PartPath) > PartKept)
            VerifiedDownload.Quietly(() => System.IO.File.Delete(PartPath));
    }
}
