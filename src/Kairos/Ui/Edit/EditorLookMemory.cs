using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Kairos.Settings;

namespace Kairos.Ui.Edit;

/// <summary>
/// The editor opens in the look it was last left in, with Advanced's panels at the sizes last dragged: a small file of its own
/// beside window.json (the engine never needs it).
/// </summary>
public static class EditorLookMemory
{
    /// <param name="PropertiesWidth">The properties panel's dragged width; null (left out of the file): the size level's own.</param>
    /// <param name="TimelineHeight">The timeline panel's dragged height; null: the size level's own.</param>
    /// <param name="PickerFolders">The folder the picker last added from, by what it was picking (Video, Sound, Image).</param>
    /// <param name="PickerDetails">The picker shows Details (true) or Large icons (false or null, the first time).</param>
    /// <param name="LibraryWidth">The library card's dragged width; null: the size level's own.</param>
    sealed record Saved(EditorLook Look, double? PropertiesWidth = null, double? TimelineHeight = null,
        Dictionary<string, string>? PickerFolders = null, bool? PickerDetails = null, double? LibraryWidth = null);

    static readonly JsonSerializerOptions Options = new()
    {
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, // a file without dragged sizes stays {"Look":...}
    };

    static string DefaultPath => Path.Combine(SettingsStore.AppDataDir, "editor.json");

    /// <summary>The look last used; Simple on the first open, or when the file is missing or damaged.</summary>
    public static EditorLook Load(string? path = null) => Read(path).Look == EditorLook.Advanced ? EditorLook.Advanced : EditorLook.Simple;

    /// <summary>The look, keeping the sizes saved beside it.</summary>
    public static void Save(EditorLook look, string? path = null) => Write(Read(path) with { Look = look }, path);

    /// <summary>The panels' sizes last dragged; (null, null) on the first open, from an older file, or when it is missing or damaged.</summary>
    public static (double? PanelWidth, double? TimelineHeight) LoadSizes(string? path = null)
    {
        var saved = Read(path);
        return (saved.PropertiesWidth, saved.TimelineHeight);
    }

    /// <summary>The panels' sizes (null: back to the size level's own), keeping the look.</summary>
    public static void SaveSizes(double? panelWidth, double? timelineHeight, string? path = null) =>
        Write(Read(path) with { PropertiesWidth = panelWidth, TimelineHeight = timelineHeight }, path);

    /// <summary>The library card's width last dragged; null: the size level's own.</summary>
    public static double? LibraryWidth(string? path = null) => Read(path).LibraryWidth;

    public static void SaveLibraryWidth(double? width, string? path = null) => Write(Read(path) with { LibraryWidth = width }, path);

    /// <summary>The folder the picker last added videos, sounds or pictures from; null the first time.</summary>
    public static string? PickerFolder(PickKind kind, string? path = null) => Read(path).PickerFolders?.GetValueOrDefault(kind.ToString());

    /// <summary>The folder files were just added from, for the picker's next open for the same kind.</summary>
    public static void SavePickerFolder(PickKind kind, string folder, string? path = null)
    {
        var saved = Read(path);
        var folders = saved.PickerFolders is { } known ? new Dictionary<string, string>(known) : new Dictionary<string, string>();
        folders[kind.ToString()] = folder;
        Write(saved with { PickerFolders = folders }, path);
    }

    /// <summary>The picker's view: Details (true) or Large icons.</summary>
    public static bool PickerDetails(string? path = null) => Read(path).PickerDetails == true;

    public static void SavePickerDetails(bool details, string? path = null) => Write(Read(path) with { PickerDetails = details }, path);

    static Saved Read(string? path)
    {
        try
        {
            return JsonSerializer.Deserialize<Saved>(File.ReadAllText(path ?? DefaultPath), Options) ?? new(EditorLook.Simple);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return new(EditorLook.Simple);
        }
    }

    static void Write(Saved saved, string? path)
    {
        try
        {
            File.WriteAllText(path ?? DefaultPath, JsonSerializer.Serialize(saved, Options));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Only this change is lost: the next open shows the one before.
        }
    }
}
