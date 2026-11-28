using Kairos.Settings;

namespace Kairos.Engine.Audio;

/// <summary>One track of a clip: its libobs mix (0 = track 1), what it holds and the name written into the file.</summary>
public sealed record PlannedTrack(int Mixer, TrackRole Role, string Name)
{
    public PlannedTrack(int mixer, TrackRole role) : this(mixer, role, TrackLayout.FileName(role)) { }
}

/// <summary>The tracks a pipeline records, and which of them each sound source feeds.</summary>
public sealed class TrackPlan(IReadOnlyList<PlannedTrack> tracks, IReadOnlyDictionary<string, uint> mixers)
{
    public IReadOnlyList<PlannedTrack> Tracks { get; } = tracks;
    public IReadOnlyList<string> Names { get; } = tracks.Select(t => t.Name).ToList();

    /// <summary>The libobs mixer bits for a source (a row's id; "system" and "mic" in the together layout); 0 for none.</summary>
    public uint MixersFor(string sourceId) => mixers.TryGetValue(sourceId, out uint m) ? m : 0;
}

/// <summary>
/// Turns the audio settings into tracks. Track 1 is everything (what any player plays). After it, each row gets a track
/// of its own, in row order (a track a source is what the layout is for: no switch asks), so tracks 2 and on add up to
/// track 1 and an edit can set each apart. libobs has six mixes: five rows at most (<see cref="AudioSettings.MaxSources"/>).
/// </summary>
public static class TrackPlanner
{
    public static TrackPlan Plan(AudioSettings a) => a.Layout == AudioLayout.Separate ? Separate(a) : Together(a);

    /// <summary>Kairos 1.0's tracks: the mix, then (separate tracks) the system sound and the microphone.</summary>
    static TrackPlan Together(AudioSettings a)
    {
        var tracks = new List<PlannedTrack> { new(0, TrackRole.Mix) };
        uint systemBit = 0, micBit = 0;
        if (a.SeparateTracks)
        {
            if (a.System || a.SourceAudioOnly)
            {
                tracks.Add(new(1, TrackRole.System));
                systemBit = 2;
            }
            if (a.Mic)
            {
                tracks.Add(new(2, TrackRole.Microphone));
                micBit = 4;
            }
        }
        return new TrackPlan(tracks, new Dictionary<string, uint>
        {
            ["system"] = 1u | systemBit,
            // Smart Save hears the microphone even when it is not recorded: then it feeds no track.
            ["mic"] = a.Mic ? 1u | micBit : 0,
        });
    }

    static TrackPlan Separate(AudioSettings a)
    {
        var tracks = new List<PlannedTrack> { new(0, TrackRole.Mix) };
        var mixers = new Dictionary<string, uint>();
        foreach (var row in a.Sources.Take(AudioSettings.MaxSources)) // AppSettings.Normalize keeps no more
        {
            int mixer = tracks.Count;
            tracks.Add(new(mixer, Role(row.Kind), Name(row)));
            mixers[row.Id] = 1u | (1u << mixer);
        }
        return new TrackPlan(tracks, mixers);
    }

    /// <summary>What a row's track holds: the built-in rows' own; an added app or device is known by its name.</summary>
    public static TrackRole Role(AudioSourceKind kind) => kind switch
    {
        AudioSourceKind.Game => TrackRole.Game,
        AudioSourceKind.Discord => TrackRole.Discord,
        AudioSourceKind.Microphone => TrackRole.Microphone,
        AudioSourceKind.OtherSounds => TrackRole.Other,
        _ => TrackRole.App,
    };

    /// <summary>The track's name in the file: the built-in rows' own, an added app's or device's label.</summary>
    public static string Name(AudioSource row) => Role(row.Kind) is var role and not TrackRole.App ? TrackLayout.FileName(role)
        : row.Label.Length > 0 ? row.Label : row.Target;
}
