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
/// Turns the audio settings into tracks. Track 1 is everything (what any player plays). After it, rows take tracks 2–6:
/// the one a row chose (rows may share), else the first free in row order. libobs has six mixes, so rows past
/// <see cref="AudioSettings.OwnTracks"/> with none free are only in track 1.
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
        var assigned = Assign(a);
        foreach (var group in a.Sources.Where(r => assigned[r.Id] > 1).GroupBy(r => assigned[r.Id]).OrderBy(g => g.Key))
        {
            int mixer = group.Key - 1;
            // A chosen Track N is file track N: each unused mixer below it records a silent track.
            for (int gap = tracks.Count; gap < mixer; gap++)
                tracks.Add(new(gap, TrackRole.App, $"Track {gap + 1}"));
            var roles = group.Select(r => Role(r.Kind)).Distinct().ToList();
            tracks.Add(new(mixer, roles.Count == 1 ? roles[0] : TrackRole.App, string.Join(" + ", group.Select(Name))));
            foreach (var row in group) mixers[row.Id] = 1u | (1u << mixer);
        }
        foreach (var row in a.Sources.Where(r => assigned[r.Id] == 1)) mixers[row.Id] = 1u;
        return new TrackPlan(tracks, mixers);
    }

    /// <summary>The track (as people count: 1 = only in the mix, 2–6 = a file track) a row is on in the separate layout.</summary>
    public static int TrackOf(AudioSettings a, string rowId) => Assign(a).GetValueOrDefault(rowId, 1);

    /// <summary>Chosen tracks first (rows may share one), then each automatic row takes the lowest track no row holds; none left: only the mix.</summary>
    static Dictionary<string, int> Assign(AudioSettings a)
    {
        var track = new Dictionary<string, int>();
        var held = new HashSet<int>();
        foreach (var row in a.Sources)
            if (row.Track is >= 2 and <= AudioSettings.OwnTracks + 1) { track[row.Id] = row.Track; held.Add(row.Track); }
        foreach (var row in a.Sources.Where(r => !track.ContainsKey(r.Id)))
            track[row.Id] = row.Track == 0 ? Enumerable.Range(2, AudioSettings.OwnTracks).Where(t => held.Add(t)).FirstOrDefault(1) : 1;
        return track;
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
    public static string Name(AudioSource row) => !string.IsNullOrWhiteSpace(row.Name) ? row.Name
        : Role(row.Kind) is var role and not TrackRole.App ? TrackLayout.FileName(role)
        : row.Label.Length > 0 ? row.Label : row.Target;
}
