using Kairos.Engine.Audio;

namespace Kairos.Engine.Captions;

/// <summary>
/// One track captions can listen to, alone: its audio stream, what it holds, its name in the file, and whether it is heard
/// without being asked.
/// </summary>
public sealed record CaptionSource(int Stream, TrackRole Role, string Label, bool On)
{
    /// <summary>The source of game lines taken as the game's own characters, not players.</summary>
    public const string Characters = "Game.Characters";

    /// <summary>A line heard in the game's own sound (players in its voice chat, or its characters): marked in the editor.</summary>
    public static bool FromGame(string? key) => key is nameof(TrackRole.Game) or Characters;

    /// <summary>What a line remembers of where it was heard: the role, and an app's name so two apps stay two sources.</summary>
    public string Key => Role == TrackRole.App ? "App:" + Label : Role.ToString();

    /// <summary>Its name in the log: what it is and, for an added app or device, which stream — never the app's or the device's name.</summary>
    public string LogName => Role == TrackRole.App ? FormattableString.Invariant($"App {Stream}") : Role.ToString();
}
