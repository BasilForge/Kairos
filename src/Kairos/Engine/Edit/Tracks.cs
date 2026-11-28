namespace Kairos.Engine.Edit;

/// <summary>What a track holds: bars of one family only.</summary>
public enum TrackFamily { Effects, Text, Captions, Over, Blur, Sound }

/// <summary>
/// A track of the edit: bars of one family that do not overlap in time. The tracks' order is the order on the picture
/// (the first is on top); its eye, lock and mute are every bar's on it.
/// </summary>
/// <remarks>Named so because <c>Track</c> is an item's own track (<see cref="EditItem.Track"/>) and a sound track's number elsewhere.</remarks>
public sealed record EditTrack(Guid Id, TrackFamily Family)
{
    /// <summary>The name given by hand (null: the family's own).</summary>
    public string? Name { get; init; }

    /// <summary>Its bars are neither drawn nor saved.</summary>
    public bool Hidden { get; init; }

    /// <summary>Its bars cannot be chosen, moved or removed.</summary>
    public bool Locked { get; init; }

    /// <summary>Its sounds are not heard.</summary>
    public bool Muted { get; init; }
}

/// <summary>
/// The rules of an edit's tracks. An edit made before tracks (or by code that never asked for them) has none and draws
/// its items in their own order; <see cref="Packed"/> gives every item a track, and from then on new items are placed.
/// </summary>
public static class Tracks
{
    public static TrackFamily FamilyOf(EditItem item) => item switch
    {
        TextItem { Group: not null } => TrackFamily.Captions,
        TextItem => TrackFamily.Text,
        BlurItem => TrackFamily.Blur,
        SoundItem => TrackFamily.Sound,
        EffectItem => TrackFamily.Effects,
        _ => TrackFamily.Over,
    };

    /// <summary>On the picture: what order means something for (a sound is heard, a blur box is part of the picture).</summary>
    static bool Stacks(TrackFamily family) => family is not (TrackFamily.Sound or TrackFamily.Blur);

    /// <summary>
    /// A track above matters to one under it: what is drawn covers what is drawn, an effect comes after an effect. An effect
    /// changes the picture under everything drawn, so the two kinds never cover each other.
    /// </summary>
    static bool Over(TrackFamily above, TrackFamily under) =>
        Stacks(above) && Stacks(under) && (above == TrackFamily.Effects) == (under == TrackFamily.Effects);

    static bool Overlap(EditItem a, EditItem b) => a.Start < b.End - 1e-9 && b.Start < a.End - 1e-9;

    static EditTrack? Of(EditProject p, EditItem item) => p.Tracks.FirstOrDefault(t => t.Id == item.Track);

    /// <summary>
    /// The edit with every item on a track, in the same order on the picture as before: each item, bottom first, goes
    /// where <see cref="Place"/> puts a new one.
    /// </summary>
    public static EditProject Packed(EditProject p)
    {
        if (p.Tracked && p.Items.All(i => Of(p, i) != null))
            return p;
        var loose = p.Items.Where(i => Of(p, i) == null).ToList();
        var packed = p with { Tracked = true, Items = p.Items.Where(i => Of(p, i) != null).ToList() };
        foreach (var item in loose)
            packed = Place(packed, item);
        return packed;
    }

    /// <summary>
    /// The edit with <paramref name="item"/> added on <paramref name="wished"/> when it may go there, else on the top track
    /// of its family that is free at its time with nothing over it at that time, else on a new track: on top of all for
    /// what is drawn (the newest is seen), under the rest for sounds.
    /// </summary>
    public static EditProject Place(EditProject p, EditItem item, Guid? wished = null)
    {
        var family = FamilyOf(item);
        bool Free(EditTrack t) => !t.Locked && !p.Items.Any(i => i.Track == t.Id && i.Id != item.Id && Overlap(i, item)); // nothing lands on a locked track
        bool Covered(int index) => p.Tracks.Take(index).Any(above => Over(above.Family, family)
            && p.Items.Any(i => i.Track == above.Id && i.Id != item.Id && Overlap(i, item)));
        EditTrack? to = wished is { } id && p.Tracks.FirstOrDefault(t => t.Id == id) is { } asked && asked.Family == family && Free(asked) ? asked : null;
        if (to == null)
        {
            int top = p.Tracks.ToList().FindIndex(t => t.Family == family);
            if (top >= 0 && Free(p.Tracks[top]) && !Covered(top))
                to = p.Tracks[top];
        }
        var tracks = p.Tracks;
        if (to == null)
        {
            to = new EditTrack(Guid.NewGuid(), family);
            tracks = Stacks(family) ? [to, .. p.Tracks] : [.. p.Tracks, to];
        }
        var items = p.Items.Where(i => i.Id != item.Id).Append(item with { Track = to.Id }).ToList();
        return p with { Tracks = tracks, Items = items };
    }

    /// <summary>
    /// What is drawn first comes first: an edit without tracks in its items' order; else the blur boxes (part of the picture),
    /// then track by track from the bottom, each track's bars in time; what has no track (a sound's place means nothing) last.
    /// </summary>
    public static IReadOnlyList<EditItem> InDrawOrder(EditProject p)
    {
        if (!p.Tracked)
            return p.Items;
        var rank = new Dictionary<Guid, int>();
        for (int i = 0; i < p.Tracks.Count; i++)
            rank[p.Tracks[i].Id] = p.Tracks[i].Family == TrackFamily.Blur ? -1 : p.Tracks.Count - 1 - i;
        return [.. p.Items.Select((item, index) => (item, index))
            .OrderBy(x => rank.GetValueOrDefault(x.item.Track, int.MaxValue)).ThenBy(x => x.item.Start).ThenBy(x => x.index).Select(x => x.item)];
    }

    /// <summary>Its track's eye is open (an item on no track is always shown).</summary>
    public static bool Shown(EditProject p, EditItem item) => Of(p, item) is not { Hidden: true };

    public static bool Locked(EditProject p, EditItem item) => Of(p, item) is { Locked: true };

    /// <summary>Its track is not muted.</summary>
    public static bool Heard(EditProject p, EditItem item) => Of(p, item) is not { Muted: true };

    /// <summary>
    /// The bar on another track of its family that is free at its time; anything else (another family, a bar there, no such
    /// track, a lock on either) leaves the edit as it is, the same value.
    /// </summary>
    public static EditProject Moved(EditProject p, Guid item, Guid track)
    {
        if (p.Items.FirstOrDefault(i => i.Id == item) is not { } bar || bar.Track == track || p.Tracks.FirstOrDefault(t => t.Id == track) is not { } to
            || to.Family != FamilyOf(bar) || to.Locked || Locked(p, bar) || p.Items.Any(i => i.Track == track && i.Id != item && Overlap(i, bar)))
            return p;
        return Tidy(p with { Items = [.. p.Items.Select(i => i.Id == item ? i with { Track = track } : i)] });
    }

    /// <summary>
    /// The bar on a new track of its family: over that family's top track, or under its last one. Alone on that end track
    /// already (or locked), the edit as it is, the same value.
    /// </summary>
    public static EditProject MovedToNew(EditProject p, Guid item, bool above)
    {
        if (p.Items.FirstOrDefault(i => i.Id == item) is not { } bar || Locked(p, bar))
            return p;
        var family = FamilyOf(bar);
        var tracks = p.Tracks.ToList();
        int end = above ? tracks.FindIndex(t => t.Family == family) : tracks.FindLastIndex(t => t.Family == family);
        if (end >= 0 && tracks[end].Id == bar.Track && !p.Items.Any(i => i.Track == bar.Track && i.Id != item))
            return p;
        var made = new EditTrack(Guid.NewGuid(), family);
        tracks.Insert(end < 0 ? (Stacks(family) ? 0 : tracks.Count) : above ? end : end + 1, made);
        return Tidy(p with { Tracks = tracks, Items = [.. p.Items.Select(i => i.Id == item ? i with { Track = made.Id } : i)] });
    }

    /// <summary>Each of these bars that now lies over another on its track (it was moved or made longer) goes where a new one would.</summary>
    public static EditProject Settled(EditProject p, IEnumerable<Guid> items)
    {
        if (!p.Tracked)
            return p;
        foreach (var id in items)
            if (p.Items.FirstOrDefault(i => i.Id == id) is { } bar && p.Items.Any(i => i.Track == bar.Track && i.Id != id && Overlap(i, bar)))
                p = Tidy(Place(p, bar));
        return p;
    }

    /// <summary>The track with this id as given (its name, eye, lock, mute).</summary>
    public static EditProject WithTrack(EditProject p, EditTrack track) =>
        p with { Tracks = [.. p.Tracks.Select(t => t.Id == track.Id ? track : t)] };

    /// <summary>The track at place <paramref name="to"/> among the tracks (0: the top).</summary>
    public static EditProject Reordered(EditProject p, Guid track, int to)
    {
        var tracks = p.Tracks.ToList();
        int from = tracks.FindIndex(t => t.Id == track);
        if (from < 0)
            return p;
        var moved = tracks[from];
        tracks.RemoveAt(from);
        tracks.Insert(Math.Clamp(to, 0, tracks.Count), moved);
        return p with { Tracks = tracks };
    }

    /// <summary>Without the tracks that hold nothing any more.</summary>
    internal static EditProject Tidy(EditProject p) =>
        p.Tracks.All(t => p.Items.Any(i => i.Track == t.Id)) ? p : p with { Tracks = [.. p.Tracks.Where(t => p.Items.Any(i => i.Track == t.Id))] };
}
