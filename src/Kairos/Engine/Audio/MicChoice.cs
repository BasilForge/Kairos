using Kairos.App;

namespace Kairos.Engine.Audio;

/// <summary>
/// The recording devices as Windows has them (<see cref="CoreAudio.Mics"/>): its default for calls (the one the
/// microphone's Default opens) and its other default, the real microphones (a microphone, headset or handset; not a
/// loopback such as Stereo Mix) and the Bluetooth hands-free ones. Ids only, never names.
/// </summary>
public sealed record MicFacts(string? CommsDefault, string? ConsoleDefault, List<string> HandsFree, List<string> Real);

/// <summary>Which microphone opens for a choice, around a Bluetooth headset's call microphone.</summary>
public static class MicChoice
{
    /// <summary>
    /// The device the microphone opens: the one chosen; for Default, the one Windows gives, unless that is a Bluetooth
    /// headset's and another real microphone is here (opening it turns the headset's sound to call quality): Windows'
    /// other default, else the first real microphone. Never a mixer's whole mix.
    /// </summary>
    public static string Opened(string chosen, MicFacts? facts, IReadOnlyList<NameValue> mics)
    {
        if (chosen is not ("" or "default") || facts is not { CommsDefault: { } comms } || !facts.HandsFree.Contains(comms))
            return chosen;
        bool Usable(string? id) => id != null && id != comms && !facts.HandsFree.Contains(id) && facts.Real.Contains(id)
                                   && mics.FirstOrDefault(m => m.Value == id) is { } mic && VirtualAudio.WholeMixOf(mic.Name) == null;
        return Usable(facts.ConsoleDefault) ? facts.ConsoleDefault! : facts.Real.FirstOrDefault(Usable) ?? chosen;
    }

    /// <summary>The device that really opens (<see cref="Opened"/>, Default as the one Windows gives), or null when unknown.</summary>
    public static string? Heard(string chosen, MicFacts? facts, IReadOnlyList<NameValue> mics, string? defaultMic = null)
    {
        string opened = Opened(chosen, facts, mics);
        return opened is "" or "default" ? facts?.CommsDefault ?? defaultMic : opened;
    }

    /// <summary>The device that opens when it is a Bluetooth hands-free one (for the warning), else null.</summary>
    public static string? HandsFreeOpened(string chosen, MicFacts? facts, IReadOnlyList<NameValue> mics) =>
        Heard(chosen, facts, mics) is { } id && facts?.HandsFree.Contains(id) == true ? id : null;
}
