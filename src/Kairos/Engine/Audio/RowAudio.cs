using Kairos.Settings;

namespace Kairos.Engine.Audio;

/// <summary>Separate sources: what a row's own switches make of its sound (its filters and its delay), and Smart Save's microphone.</summary>
public static class RowAudio
{
    /// <summary>libobs's filter ids.</summary>
    public const string NoiseSuppress = "noise_suppress_filter", NoiseGate = "noise_gate_filter";

    /// <summary>A row of this kind has a voice to clean: a microphone or an input device.</summary>
    public static bool HasFilters(AudioSourceKind kind) => kind is AudioSourceKind.Microphone or AudioSourceKind.Input;

    /// <summary>
    /// A microphone or input row's filters in the separate layout, in the order libobs runs them: the gate after the
    /// suppression, on what is left. The together layout's microphone has its own switch (<see cref="AudioSettings.NoiseSuppression"/>).
    /// </summary>
    public static IReadOnlyList<string> Filters(AudioSource row)
    {
        if (!HasFilters(row.Kind))
            return [];
        var filters = new List<string>();
        if (row.NoiseSuppression) filters.Add(NoiseSuppress);
        if (row.NoiseGate) filters.Add(NoiseGate);
        return filters;
    }

    /// <summary>A delay in ms as libobs's sync offset (ns), held inside the rows' range: the live pipe's values are not clamped.</summary>
    public static long OffsetNs(int offsetMs) => AudioSource.ClampOffset(offsetMs) * 1_000_000L;

    /// <summary>
    /// When a sound libobs timed at <paramref name="timestampNs"/> lands in the recording, its source delayed by
    /// <paramref name="offsetNs"/> (capture callbacks get the time before the delay); 0 (unknown) stays 0, and so is a time
    /// the delay would put before the clock began.
    /// </summary>
    public static ulong Delayed(ulong timestampNs, long offsetNs) =>
        timestampNs == 0 ? 0
        : offsetNs >= 0 ? timestampNs + (ulong)offsetNs
        : timestampNs > (ulong)-offsetNs ? timestampNs - (ulong)-offsetNs : 0;

    /// <summary>Smart Save listens with no Microphone row left: a microphone of its own, recorded on no track.</summary>
    public static bool NeedsListenOnlyMic(AudioSettings a, bool voiceOn) =>
        voiceOn && a.Layout == AudioLayout.Separate && !a.Sources.Any(r => r.Kind == AudioSourceKind.Microphone);
}
