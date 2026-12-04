namespace Kairos.Settings;

/// <summary>
/// The audio settings set on the running sources, without a rebuild: the volumes and the rows' mutes. The settings
/// window sends them while a slider moves (the "live" pipe command); a change to only these keeps the replay going
/// (<see cref="SettingsDiff"/>).
/// </summary>
public sealed record LiveAudio(double SystemVolume, double MicVolume, List<LiveAudio.Row> Rows)
{
    public sealed record Row(string Id, double Volume, bool Muted, int OffsetMs = 0);

    public static LiveAudio Of(AudioSettings a) => new(a.SystemVolume, a.MicVolume, [.. a.Sources.Select(r => new Row(r.Id, r.Volume, r.Muted, r.OffsetMs))]);

    /// <summary>A row's volume, mute and delay (a row not named here: as recorded).</summary>
    public (double Volume, bool Muted, int OffsetMs) For(string rowId) =>
        Rows?.FirstOrDefault(r => r.Id == rowId) is { } row ? (Limit(row.Volume), row.Muted, row.OffsetMs) : (1, false, 0);

    /// <summary>A volume as the sources take it (0..2).</summary>
    public static double Limit(double volume) => Math.Clamp(volume, 0, 2);

    /// <summary>
    /// A volume as a limited source takes it: up to full on the source itself, the part above full as its gain filter's
    /// dB, before its limiter (libobs applies a source's own volume after its filters, too late for a limiter).
    /// </summary>
    public static (float Volume, double GainDb) Split(double volume)
    {
        double v = Limit(volume);
        return v <= 1 ? ((float)v, 0) : (1f, 20 * Math.Log10(v));
    }

    /// <summary>Sets these on <paramref name="a"/> (a row it does not name keeps its own).</summary>
    public void SetOn(AudioSettings a)
    {
        a.SystemVolume = Limit(SystemVolume);
        a.MicVolume = Limit(MicVolume);
        foreach (var row in Rows ?? [])
            if (a.Sources.FirstOrDefault(r => r.Id == row.Id) is { } same)
            {
                same.Volume = Limit(row.Volume);
                same.Muted = row.Muted;
                same.OffsetMs = AudioSource.ClampOffset(row.OffsetMs);
            }
    }
}
