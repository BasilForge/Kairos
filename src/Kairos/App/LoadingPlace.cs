using System.IO;
using System.Text.Json;
using Kairos.Settings;

namespace Kairos.App;

/// <summary>
/// Where the window shows when it opens, in screen pixels, as it last closed: the engine draws its loading screen there
/// (<see cref="LoadingWindow"/>) the moment the tray is clicked, the window's own shape, until the window's first frame.
/// A small file of its own; nothing in it but the place, the scale and the reading side.
/// </summary>
public sealed record LoadingPlace(int X, int Y, int Width, int Height, double Scale, bool RightToLeft)
{
    /// <summary>The window drew its first frame: the engine's loading screen goes (Local\: this Windows session).</summary>
    public const string ReadyEvent = @"Local\Kairos.Settings.Ready";

    static string DefaultPath => Path.Combine(SettingsStore.AppDataDir, "loading.json");

    public static LoadingPlace? Load(string? path = null)
    {
        try
        {
            return JsonSerializer.Deserialize<LoadingPlace>(File.ReadAllText(path ?? DefaultPath)) is { Width: > 0, Height: > 0, Scale: > 0 } place ? place : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null; // none yet, or damaged: no loading screen this time
        }
    }

    public void Save(string? path = null)
    {
        try
        {
            File.WriteAllText(path ?? DefaultPath, JsonSerializer.Serialize(this));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Only the loading screen is missed next time.
        }
    }

    /// <summary>Tells the engine the window is drawn (nothing when no loading screen waits).</summary>
    public static void SignalReady()
    {
        if (EventWaitHandle.TryOpenExisting(ReadyEvent, out var ready))
            using (ready)
                ready.Set();
    }
}
