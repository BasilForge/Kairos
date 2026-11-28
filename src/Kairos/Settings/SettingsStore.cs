using System.Text.Json;
using System.Text.Json.Serialization;

namespace Kairos.Settings;

public static class SettingsStore
{
    /// <summary>%AppData%\Kairos; KAIROS_DATA points a development run (renders of the project page) at another folder.</summary>
    public static string AppDataDir { get; } = Environment.GetEnvironmentVariable("KAIROS_DATA") is { Length: > 0 } dev
        ? dev
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppInfo.Name);

    /// <summary>For big working files: stays on this PC, not carried with the roaming profile.</summary>
    public static string LocalDataDir { get; } = Environment.GetEnvironmentVariable("KAIROS_DATA") is { Length: > 0 } local
        ? local
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppInfo.Name);

    public static string DefaultPath { get; } = Path.Combine(AppDataDir, "settings.json");

    /// <summary>
    /// A run with a data folder of its own (KAIROS_DATA: a test or development run): it never touches what belongs to the
    /// installed Kairos outside that folder (Windows's start-up entry, the installer's language).
    /// </summary>
    public static bool OwnDataFolder { get; } = !WritesSystemSettings(Environment.GetEnvironmentVariable("KAIROS_DATA"));

    /// <summary>Whether a run may write Windows's start-up entry and the installer's language (<see cref="OwnDataFolder"/>: no).</summary>
    public static bool WritesSystemSettings(string? dataFolderVariable) => string.IsNullOrEmpty(dataFolderVariable);

    static readonly JsonSerializerOptions Options = CreateOptions();

    static JsonSerializerOptions CreateOptions()
    {
        var o = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };
        o.Converters.Add(new TolerantEnumConverterFactory());
        return o;
    }

    public static AppSettings Load(string path)
    {
        AppSettings settings;
        // The other process saving swaps the files (settings.json to .bak, the new one in): the name is gone for a moment.
        // Read then, a new install's choices would be merged with an edit and saved over everything the user chose.
        if (!File.Exists(path) && File.Exists(path + ".bak"))
            for (int i = 0; i < 10 && !File.Exists(path); i++)
                Thread.Sleep(50);
        if (!File.Exists(path))
        {
            settings = NewInstall();
        }
        else
        {
            string json = ReadShared(path);
            if (Parse(json) is { } read)
                settings = read;
            else
            {
                // Broken (a power cut during a save, a hand edit): its last good copy, quietly, else a new install's
                // choices. Copied back as it is: a save here would rotate the broken file into the backup.
                File.WriteAllText(Path.Combine(Path.GetDirectoryName(path)!, "settings.bad.json"), json);
                string backup = path + ".bak";
                if (File.Exists(backup) && Parse(ReadShared(backup)) is { } good)
                {
                    try { File.Copy(backup, path, overwrite: true); } catch (IOException) { } // the next save writes it then
                    Engine.ObsLog.Warn("settings: settings.json could not be read: its last good copy was loaded");
                    settings = good;
                }
                else
                {
                    Engine.ObsLog.Warn("settings: settings.json could not be read and has no good copy: a new install's settings");
                    settings = NewInstall();
                }
            }
        }

        settings.Normalize();
        return settings;
    }

    /// <summary>
    /// A new install's settings: the Windows language and the choices made for new installs (also what a broken file
    /// without a good copy becomes). Every new-install default goes here.
    /// </summary>
    public static AppSettings NewInstall()
    {
        var settings = new AppSettings();
        settings.General.Language = AppSettings.DefaultLanguage(System.Globalization.CultureInfo.CurrentUICulture);
        settings.Audio.Layout = AudioLayout.Separate; // every source on its own row and track
        settings.Video.Quality = QualityPreset.High; // H.264 at 1440p60 (Automatic's old picks; owner, 2026-11-26)
        settings.Output.FreeLocalCopies = true; // in a cloud folder, the disk keeps only what is not uploaded yet
        settings.General.WelcomeSince = DateTime.UtcNow; // its first clip gets the Status page's "first clip ready" card
        settings.Share.VerticalFor = [Engine.Share.SharePlatform.TikTok, Engine.Share.SharePlatform.Instagram]; // TikTok and Reels fill the phone
        settings.Share.VerticalBackground = true; // and nothing of the picture is cut
        settings.General.OnlyWhenGaming = true; // records only while a game is played (the desktop too on request)
        return settings;
    }

    /// <summary>A settings file's text brought up to date; null when it is no settings file (broken).</summary>
    static AppSettings? Parse(string json)
    {
        try
        {
            var settings = Deserialize(json); // with what an older Kairos's file needs (its one app)
            // 1.0.1 wrote no version: its file is version 1 (the property starts at the current one for settings made
            // here, so a 1.0.1 file read as current was never brought up to date).
            if (!Holds(json, "Version"))
                settings.Version = 1;
            Enum.TryParse(Said(json, "Capture", "Mode"), ignoreCase: true, out CaptureMode mode); // none or unknown: Full screen, as read
            settings.Upgrade(autoInFile: Holds(json, "Video", "Auto"), modeInFile: mode);
            return settings;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Whether a settings file says <paramref name="path"/> at all, any case ("Version"; "Video", "Auto"): 1.0.1's says
    /// neither.
    /// </summary>
    static bool Holds(string json, params string[] path) => Said(json, path) != null;

    /// <summary>What a settings file says at <paramref name="path"/> (any case), as text; null when it says nothing there.</summary>
    static string? Said(string json, params string[] path)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var at = doc.RootElement;
        foreach (string name in path)
        {
            if (at.ValueKind != JsonValueKind.Object)
                return null;
            var found = at.EnumerateObject().FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (found.Value.ValueKind == JsonValueKind.Undefined)
                return null;
            at = found.Value;
        }
        return at.ToString();
    }

    /// <summary>
    /// Reads without blocking a concurrent save (which replaces the file) and retries briefly while
    /// something else (an antivirus scan, the other Kairos process) holds it. Falling back to defaults here
    /// would let the next Apply overwrite the user's real settings, so a lasting lock still throws.
    /// </summary>
    static string ReadShared(string path)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                return reader.ReadToEnd();
            }
            catch (IOException) when (attempt < 20 && File.Exists(path))
            {
                Thread.Sleep(50);
            }
        }
    }

    /// <summary>
    /// Writes the settings whole (on the disk itself before they replace the file: a power cut leaves the old file or the
    /// new one, never half of one) and keeps the file they replace as settings.json.bak, its last good copy.
    /// </summary>
    public static void Save(string path, AppSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = $"{path}.{Environment.ProcessId}.tmp"; // the engine and the window each save: a name of its own
        try
        {
            using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, settings, Options);
                stream.Flush(flushToDisk: true);
            }
            if (!File.Exists(path))
                File.Move(tmp, path, overwrite: true);
            else
            {
                try
                {
                    Engine.HeldFile.Retry(() => File.Replace(tmp, path, path + ".bak", ignoreMetadataErrors: true));
                }
                catch (IOException)
                {
                    File.Move(tmp, path, overwrite: true); // a backup that cannot be written: the settings still are
                }
            }
        }
        finally
        {
            try { File.Delete(tmp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// <paramref name="change"/> made to the settings as saved, and saved: an engine's own change (a game told about
    /// Borderless, a mixer set up), never its whole copy, which can be older than the file (a Save whose "apply" never
    /// reached it: writing that copy undid the user's change).
    /// </summary>
    public static void Update(string path, Action<AppSettings> change)
    {
        var settings = Load(path);
        change(settings);
        settings.Normalize();
        Save(path, settings);
    }

    public static string Serialize(AppSettings settings) => JsonSerializer.Serialize(settings, Options);

    /// <summary>A deep copy, as saved and read back.</summary>
    public static AppSettings Copy(AppSettings settings) => Deserialize(Serialize(settings));

    public static AppSettings Deserialize(string json)
    {
        var s = JsonSerializer.Deserialize<AppSettings>(json, Options) ?? new AppSettings();
        // A file from before 1.1: its one app becomes the first of the apps.
        if (s.Capture is { Apps: null or [], Window.Length: > 0 } c)
            c.Apps = [c.Window];
        s.Normalize();
        return s;
    }

    /// <summary>Reads enums as strings and maps unknown names to the enum's first member.</summary>
    internal sealed class TolerantEnumConverterFactory : JsonConverterFactory
    {
        public override bool CanConvert(Type t) => t.IsEnum;

        public override JsonConverter CreateConverter(Type t, JsonSerializerOptions o) =>
            (JsonConverter)Activator.CreateInstance(typeof(TolerantEnumConverter<>).MakeGenericType(t))!;
    }

    sealed class TolerantEnumConverter<T> : JsonConverter<T> where T : struct, Enum
    {
        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String &&
                Enum.TryParse(reader.GetString(), ignoreCase: true, out T value) &&
                Enum.IsDefined(value))
                return value;
            if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int n) &&
                Enum.IsDefined(typeof(T), n))
                return (T)Enum.ToObject(typeof(T), n);
            return default;
        }

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString());
    }
}
