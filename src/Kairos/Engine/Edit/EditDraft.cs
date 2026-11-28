using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Windows;
using Kairos.Settings;

namespace Kairos.Engine.Edit;

/// <summary>
/// An edit kept by itself while it is made, so closing Kairos (or a crash) does not lose it: one small file per clip on
/// this PC only, named by a hash (the clip's path is not written in it), the newest <see cref="Kept"/> kept.
/// </summary>
public static class EditDraft
{
    public const int Version = 1, Kept = 20;

    public static string DefaultFolder => Path.Combine(SettingsStore.LocalDataDir, "Drafts");

    /// <summary>The draft of <paramref name="clip"/> as it is now: another length or time of change is another file.</summary>
    internal static string PathFor(string folder, string clip) => PathFor(folder, clip, new FileInfo(clip));

    static string PathFor(string folder, string clip, FileInfo file)
    {
        string key = $"{Path.GetFullPath(clip).ToUpperInvariant()}|{file.Length}|{file.LastWriteTimeUtc.Ticks}";
        return Path.Combine(folder, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..32] + ".json");
    }

    /// <summary>
    /// <paramref name="from"/> was renamed <paramref name="to"/> (<see cref="App.ClipRenamer"/>): its draft and voice-over
    /// takes follow it, the draft's takes pointing at their new place (a move keeps the length and the time of change).
    /// </summary>
    public static void Rename(string folder, string from, string to)
    {
        try
        {
            var file = new FileInfo(to);
            string was = PathFor(folder, from, file), now = PathFor(folder, to, file);
            string wasTakes = TakesOf(was), nowTakes = TakesOf(now);
            if (Directory.Exists(wasTakes))
                Directory.Move(wasTakes, nowTakes);
            if (!File.Exists(was) || JsonSerializer.Deserialize<Draft>(File.ReadAllText(was), Options) is not { V: Version, Project.Items: { } items } draft)
                return; // none, or one Load would throw away
            var moved = draft.Project with
            {
                Items = [.. items.Select(i => i is SoundItem { Kind: SoundKind.Voice } s && Path.GetDirectoryName(s.File) is { } at
                    && at.Equals(wasTakes, StringComparison.OrdinalIgnoreCase) ? s with { File = Path.Combine(nowTakes, Path.GetFileName(s.File)) } : i)],
            };
            string temp = now + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(draft with { Project = moved }, Options));
            File.Move(temp, now, overwrite: true);
            File.Delete(was);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or ArgumentException)
        {
            ObsLog.Warn($"rename: the clip's draft stayed behind: {e.Message}");
        }
    }

    /// <summary>
    /// Where the voice-over takes recorded for <paramref name="clip"/>'s draft are kept: a folder named as the draft, beside
    /// the drafts. They go when the draft goes.
    /// </summary>
    public static string TakesFolder(string folder, string clip) => TakesOf(PathFor(folder, clip));

    static string TakesOf(string draft) => Path.Combine(Path.GetDirectoryName(draft)!, "Voice", Path.GetFileNameWithoutExtension(draft));

    sealed record Draft(int V, EditProject Project);

    /// <summary>Writes the draft (whole, or not at all) and lets the oldest beyond <see cref="Kept"/> go.</summary>
    public static void Save(string folder, string clip, EditProject p)
    {
        Directory.CreateDirectory(folder);
        string path = PathFor(folder, clip), temp = path + ".tmp";
        // What comes from the clip's own files (its pointer file, its camera file's path) is read again when the clip opens.
        var kept = p with { Source = "", Export = null, Pointer = null, Frame = p.Frame is { } f ? f with { Camera = null } : null };
        File.WriteAllText(temp, JsonSerializer.Serialize(new Draft(Version, kept), Options));
        File.Move(temp, path, overwrite: true);
        foreach (var old in new DirectoryInfo(folder).GetFiles("*.json").OrderByDescending(f => f.LastWriteTimeUtc).Skip(Kept))
            Delete(old.FullName);
    }

    /// <summary>
    /// The draft of <paramref name="clip"/> (<paramref name="duration"/> seconds long), or null: none, or one that is damaged,
    /// of another version or does not fit the clip (that one is removed).
    /// </summary>
    public static EditProject? Load(string folder, string clip, double duration)
    {
        string path;
        try
        {
            path = PathFor(folder, clip);
            if (!File.Exists(path))
                return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null; // the clip is gone or cannot be read
        }
        EditProject? p = null;
        try
        {
            if (JsonSerializer.Deserialize<Draft>(File.ReadAllText(path), Options) is { V: Version } draft)
                p = draft.Project;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null; // held a moment by another program: kept, with its takes, for the next time
        }
        catch (Exception e) when (e is JsonException or NotSupportedException or ArgumentException or InvalidOperationException or FormatException)
        {
        }
        if (p != null && Fits(p, duration))
            return p with { Source = clip };
        Delete(path);
        return null;
    }

    /// <summary>Removes the draft of <paramref name="clip"/> (none there: nothing happens) and, unless told to keep them, its takes.</summary>
    public static void Delete(string folder, string clip, bool takes = true)
    {
        try
        {
            Delete(PathFor(folder, clip), takes);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
        }
    }

    /// <summary>Removes the draft at <paramref name="path"/> (<see cref="PathFor"/>); none there: nothing happens.</summary>
    internal static void DeleteFile(string path) => Delete(path);

    /// <summary>The takes of <paramref name="clip"/> go when its draft is not there (an edit undone to nothing, the editor closing).</summary>
    public static void DropLoneTakes(string folder, string clip)
    {
        try
        {
            if (PathFor(folder, clip) is { } path && !File.Exists(path))
                Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
        }
    }

    static void Delete(string path, bool takes = true)
    {
        try
        {
            File.Delete(path);
            if (takes && Directory.Exists(TakesOf(path)))
                Directory.Delete(TakesOf(path), recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>The draft is whole and made for a clip this long: parts inside it, in order, none overlapping.</summary>
    static bool Fits(EditProject p, double duration)
    {
        if (p.Kept is not { Count: > 0 } || p.Items is null || p.Sound is null || p.TrackSplits is null || p.TrackCuts is null || p.Tracks is null || p.Markers is null
            || p.OffCaptions is null || p.HeardSources is null || p.OffCaptions.Any(i => i is null)
            || p.Items.Any(i => i is null) || Math.Abs(p.Duration - duration) > 0.05)
            return false;
        double end = 0;
        foreach (var k in p.Kept)
        {
            // A picture's one part is 0..0; a clip's parts each take some of it.
            if (k is null || k.Start < end - 1e-6 || k.End > p.Duration + 1e-6 || k.End < k.Start || (k.End == k.Start && p.Duration > 0))
                return false;
            end = k.End;
        }
        return true;
    }

    internal static readonly JsonSerializerOptions Options = CreateOptions();

    static int s_warmed;

    /// <summary>
    /// Builds the drafts' JSON shapes once, off the window's thread: the first draft, a second after the first edit, built
    /// them there and the editor stood still ~40 ms (measured 2026-11-27). Writes nothing; the same JSON comes out after.
    /// </summary>
    public static void Warm(EditProject p)
    {
        if (Interlocked.Exchange(ref s_warmed, 1) == 1)
            return;
        Task.Run(() =>
        {
            JsonSerializer.Serialize(new Draft(Version, p), Options);
            foreach (var kind in Options.GetTypeInfo(typeof(EditItem)).PolymorphismOptions?.DerivedTypes ?? [])
                Options.GetTypeInfo(kind.DerivedType);
        });
    }

    static JsonSerializerOptions CreateOptions()
    {
        var o = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            IncludeFields = true, // the track splits' (track, second) pairs
            IgnoreReadOnlyProperties = true, // what is worked out from the rest (lengths, plain or not)
            TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { Shape } },
        };
        o.Converters.Add(new SettingsStore.TolerantEnumConverterFactory());
        o.Converters.Add(new RectConverter());
        o.Converters.Add(new PointConverter());
        o.Converters.Add(new TrackLevelsConverter());
        o.Converters.Add(new ItemsConverter());
        return o;
    }

    /// <summary>Each kind of item by name, and no export choice (it is asked again on each save).</summary>
    static void Shape(JsonTypeInfo t)
    {
        if (t.Type == typeof(EditItem))
            t.PolymorphismOptions = new JsonPolymorphismOptions
            {
                TypeDiscriminatorPropertyName = "$kind",
                DerivedTypes =
                {
                    new JsonDerivedType(typeof(TextItem), "text"),
                    new JsonDerivedType(typeof(StrokeItem), "line"),
                    new JsonDerivedType(typeof(ShapeItem), "shape"),
                    new JsonDerivedType(typeof(BlurItem), "blur"),
                    new JsonDerivedType(typeof(SoundItem), "sound"),
                    new JsonDerivedType(typeof(ImageItem), "image"),
                    new JsonDerivedType(typeof(EffectItem), "effect"),
                    new JsonDerivedType(typeof(VideoItem), "video"),
                },
            };
        else if (t.Type == typeof(EditProject) && t.Properties.FirstOrDefault(p => p.Name == "export") is { } export)
            t.Properties.Remove(export);
    }

    /// <summary>
    /// The edit's items one by one: an item of a kind this Kairos does not know (a draft from a newer one), or with no kind,
    /// is left out and the rest are read. Read all at once, one such item threw the whole draft away.
    /// </summary>
    sealed class ItemsConverter : JsonConverter<IReadOnlyList<EditItem>>
    {
        public override IReadOnlyList<EditItem> Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            using var all = JsonDocument.ParseValue(ref reader);
            var items = new List<EditItem>();
            foreach (var one in all.RootElement.EnumerateArray())
            {
                try
                {
                    if (one.Deserialize<EditItem>(options) is { } item)
                        items.Add(item);
                }
                catch (Exception e) when (e is JsonException or NotSupportedException)
                {
                }
            }
            return items;
        }

        public override void Write(Utf8JsonWriter writer, IReadOnlyList<EditItem> value, JsonSerializerOptions options)
        {
            writer.WriteStartArray();
            foreach (var item in value)
                JsonSerializer.Serialize(writer, item, options);
            writer.WriteEndArray();
        }
    }

    /// <summary>A box as [x, y, width, height].</summary>
    sealed class RectConverter : JsonConverter<Rect>
    {
        public override Rect Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            var v = Numbers(ref reader, 4);
            return new Rect(v[0], v[1], v[2], v[3]);
        }

        public override void Write(Utf8JsonWriter writer, Rect r, JsonSerializerOptions options) => Array(writer, r.X, r.Y, r.Width, r.Height);
    }

    /// <summary>A point as [x, y].</summary>
    sealed class PointConverter : JsonConverter<Point>
    {
        public override Point Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            var v = Numbers(ref reader, 2);
            return new Point(v[0], v[1]);
        }

        public override void Write(Utf8JsonWriter writer, Point p, JsonSerializerOptions options) => Array(writer, p.X, p.Y);
    }

    /// <summary>A part's track levels as {"levels":[5 numbers],"muted":[5 true/false]}.</summary>
    sealed class TrackLevelsConverter : JsonConverter<TrackLevels>
    {
        public override TrackLevels Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            var levels = new TrackLevels();
            if (reader.TokenType != JsonTokenType.StartObject)
                throw new JsonException("track levels");
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                string name = reader.GetString()!;
                reader.Read();
                if (name == "levels")
                {
                    var v = Numbers(ref reader, TrackLevels.Count);
                    for (int i = 0; i < v.Length; i++)
                        levels = levels.With(i, v[i]);
                }
                else if (name == "muted")
                {
                    if (reader.TokenType != JsonTokenType.StartArray)
                        throw new JsonException("muted");
                    for (int i = 0; reader.Read() && reader.TokenType != JsonTokenType.EndArray; i++)
                        levels = levels.WithMuted(i, reader.GetBoolean());
                }
                else
                    reader.Skip();
            }
            return levels;
        }

        public override void Write(Utf8JsonWriter writer, TrackLevels t, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            writer.WritePropertyName("levels");
            Array(writer, [.. Enumerable.Range(0, TrackLevels.Count).Select(i => t[i])]);
            writer.WriteStartArray("muted");
            for (int i = 0; i < TrackLevels.Count; i++)
                writer.WriteBooleanValue(t.Muted(i));
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
    }

    static double[] Numbers(ref Utf8JsonReader reader, int count)
    {
        if (reader.TokenType != JsonTokenType.StartArray)
            throw new JsonException("numbers");
        var v = new List<double>(count);
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            v.Add(reader.GetDouble());
        return v.Count == count ? [.. v] : throw new JsonException("numbers");
    }

    static void Array(Utf8JsonWriter writer, params double[] values)
    {
        writer.WriteStartArray();
        foreach (double v in values)
            writer.WriteNumberValue(v);
        writer.WriteEndArray();
    }
}
