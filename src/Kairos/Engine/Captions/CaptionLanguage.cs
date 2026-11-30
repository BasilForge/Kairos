namespace Kairos.Engine.Captions;

/// <summary>The language the captions listen for: detected (auto), or one the user chose, remembered on this PC.</summary>
public static class CaptionLanguage
{
    public const string Auto = "auto";

    /// <summary>Whisper's codes for Kairos's own languages (Text.Languages, cut at "-").</summary>
    public static IReadOnlyList<string> Codes { get; } = ["ar", "en", "zh", "ru", "es", "pt", "de", "fr", "it"];

    static string DefaultPath => Path.Combine(Settings.SettingsStore.LocalDataDir, "captions", "language.txt");

    /// <summary>A known code as it is; anything else (junk from a file or a command line) is auto.</summary>
    public static string Known(string? code) => code != null && Codes.Contains(code) ? code : Auto;

    /// <summary>
    /// The languages a piece of speech may be in: the chosen one (detected: Kairos's own), then English, then, when
    /// detected, what the clip mostly speaks (<see cref="Dominant"/>). Whisper's guess is held to these: left free, it
    /// hears a short "GG" as Icelandic.
    /// </summary>
    /// <param name="uiLanguage">Kairos's language ("pt-BR" counts as "pt"; one captions do not know counts as English).</param>
    public static IReadOnlyList<string> Candidates(string chosen, string uiLanguage, string? dominant = null)
    {
        bool detected = Known(chosen) == Auto;
        string own = Known(uiLanguage.Split('-')[0]);
        string?[] all = [detected ? own == Auto ? "en" : own : chosen, "en", detected ? dominant : null];
        return all.Where(code => code != null).Select(code => code!).Distinct().ToList();
    }

    /// <summary>
    /// What a clip mostly speaks, in any language Whisper knows ("detected" has always meant any language): each piece's
    /// chances weighed by how long it talks (null: nothing said).
    /// </summary>
    public static string? Dominant(IEnumerable<(double Seconds, IReadOnlyDictionary<string, float> Chances)> pieces)
    {
        var weights = new Dictionary<string, double>();
        foreach (var (seconds, chances) in pieces)
            foreach (var (code, chance) in chances)
                weights[code] = weights.GetValueOrDefault(code) + seconds * chance;
        return weights.Count > 0 && weights.MaxBy(w => w.Value) is { Value: > 0 } best ? best.Key : null;
    }

    /// <summary>The likeliest of the candidates for one piece (the first when none is likelier).</summary>
    public static string Pick(IReadOnlyList<string> candidates, IReadOnlyDictionary<string, float> chances) =>
        candidates.Count == 1 ? candidates[0] : candidates.MaxBy(code => chances.GetValueOrDefault(code))!;

    /// <summary>Arabic may be spoken in a run with these settings: its own model is wanted.</summary>
    public static bool NeedsArabic(string chosen, string uiLanguage) => Candidates(chosen, uiLanguage).Contains("ar");

    public static string Load(string? path = null)
    {
        try
        {
            return Known(File.ReadAllText(path ?? DefaultPath).Trim());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Auto;
        }
    }

    public static void Save(string code, string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, Known(code));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Not remembered: the next editor starts with the last one that was.
        }
    }
}
