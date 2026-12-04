using Kairos.Engine.Audio;

namespace Kairos.Tests;

/// <summary>
/// All PC sound from a playback device records Windows' default communications device too (Call of Duty's voice chat
/// can play there; SteelSeries Moments records it as its Chat track), only where that adds sound and nothing twice.
/// </summary>
public static class CallsDeviceTests
{
    const string Speakers = "{0.0.0.00000000}.{speakers}", Headset = "{0.0.0.00000000}.{headset}", Chat = "{0.0.0.00000000}.{chat}";

    static readonly Dictionary<string, string> Names = new()
    {
        [Speakers] = "Speakers (Realtek(R) Audio)",
        [Headset] = "Headset Earphone (HyperX Cloud Alpha)",
    };

    /// <summary>The rule with Windows' answers given: the speakers are Windows' default, the headset its communications device.</summary>
    static string? Calls(bool fromDevice = true, string systemDevice = "default", string? defaultId = Speakers, string? calls = Headset,
        bool handsFree = false, bool othersThere = true, Dictionary<string, string>? names = null, Func<string, bool>? software = null) =>
        ProcessAudioSupport.CallsToRecord(fromDevice, systemDevice, () => defaultId, () => calls, _ => handsFree,
            id => (names ?? Names).GetValueOrDefault(id), software ?? (_ => false), _ => othersThere);

    [Test]
    public static void The_calls_device_is_recorded_beside_the_device_while_another_app_plays_there()
    {
        Assert.Equal(Headset, Calls(), "voice chat on the headset, the game on the speakers");
        Assert.Equal(Headset, Calls(systemDevice: ""), "an empty choice is Default too");
        Assert.Equal(null, Calls(othersThere: false), "nothing but Kairos has sound there: not opened");
        Assert.Equal(null, Calls(fromDevice: false), "every app's sound but Kairos's takes every device already: it would be twice");
    }

    [Test]
    public static void The_device_already_recorded_is_not_recorded_again()
    {
        Assert.Equal(null, Calls(calls: Speakers), "Windows' default is its communications device too");
        Assert.Equal(null, Calls(calls: Speakers.ToUpperInvariant()), "ids compared with case aside");
        Assert.Equal(null, Calls(systemDevice: Headset), "the device chosen for the system sound is the communications one");
        Assert.Equal(null, Calls(systemDevice: Headset, calls: Speakers), "a chosen headset left Windows' default speakers out, music and all: calls there too");
        Assert.Equal(Chat, Calls(systemDevice: Headset, calls: Chat), "a chosen headset, calls on a third device: recorded beside it");
        Assert.Equal(null, Calls(calls: null), "no communications device");
        Assert.Equal(null, Calls(defaultId: null), "no default device to tell it from");
    }

    [Test]
    public static void A_bluetooth_call_link_is_never_opened()
    {
        Assert.Equal(null, Calls(handsFree: true), "a Bluetooth headset's Hands-Free device: opening it drops the headset to call quality");
        Assert.True(CoreAudio.HandsFreeLink(@"{2}.\\?\bthhfenum#{0000111e-0000-1000-8000-00805f9b34fb}_vid&0002054c_pid&0ce0#8&2a1b3c4d&0&acde48001122_c00000000#{6994ad04-93ef-11d0-a3cc-00a0c9223196}\bthhfaudio"),
            "its call playback device leads to the Hands-Free link, as its call microphone does");
        Assert.True(CoreAudio.HandsFreeLink(@"{2}.\\?\BTHHFENUM#{0000111E-0000-1000-8000-00805F9B34FB}_VID&0002054C"), "case aside");
        Assert.True(!CoreAudio.HandsFreeLink(@"{2}.\\?\bthenum#{0000110b-0000-1000-8000-00805f9b34fb}_vid&0002054c_pid&0ce0#8&2a1b3c4d&0&acde48001122_c00000000#{6994ad04-93ef-11d0-a3cc-00a0c9223196}\speaker"),
            "its stereo (A2DP) playback device is not");
        Assert.True(!CoreAudio.HandsFreeLink(@"{2}.\\?\usb#vid_1038&pid_12ad&mi_00#7&1f2e3d4c&0&0000#{6994ad04-93ef-11d0-a3cc-00a0c9223196}\headphones"),
            "a USB headset is not");
    }

    [Test]
    public static void A_mixer_apps_device_beside_a_real_one_is_not_recorded_twice()
    {
        const string gaming = "SteelSeries Sonar - Gaming (SteelSeries Sonar Virtual Audio Device)",
            chat = "SteelSeries Sonar - Chat (SteelSeries Sonar Virtual Audio Device)", headphones = "Headphones (Arctis Nova Pro Wireless)";
        string? With(string recorded, string calls) => Calls(names: new() { [Speakers] = recorded, [Headset] = calls });
        Assert.Equal(Headset, With(gaming, chat), "Sonar's Gaming the default, its Chat the communications device: neither has the other");
        Assert.Equal(null, With(headphones, chat), "the real headset recorded: Sonar plays Chat on it already");
        Assert.Equal(null, With(gaming, headphones), "Sonar plays Gaming on the real headset: it would be twice");
        Assert.Equal(null, With("Speakers (Realtek(R) Audio)", "Voicemeeter Input (VB-Audio Voicemeeter VAIO)"), "Voicemeeter plays its inputs on a real device");
        Assert.Equal(Headset, With("Headphones (SteelSeries Arctis 7 Game)", "Headset Earphone (SteelSeries Arctis 7 Chat)"),
            "an Arctis's own Game and Chat devices are its hardware: nothing twice");
        Assert.Equal(Headset, With("Speakers (Realtek(R) Audio)", "Headset Earphone (SteelSeries Arctis 7 Chat)"), "speakers and an Arctis's Chat device");
        Assert.Equal(Headset, Calls(names: new()), "names unread: two real devices");
    }

    /// <summary>
    /// A sound enhancer's virtual device as Windows' default (FxSound, Razer THX Spatial) plays its whole processed mix
    /// again on the real device under it, often kept as the communications device: recording that one too held every
    /// sound twice. A virtual device is told by where its connector leads (a root-enumerated sound card), whatever its name.
    /// </summary>
    [Test]
    public static void An_unknown_virtual_device_beside_the_real_one_it_plays_on_is_not_recorded_twice()
    {
        var names = new Dictionary<string, string> { [Speakers] = "FxSound Speakers (FxSound Audio Enhancer)", [Headset] = "Speakers (Realtek(R) Audio)" };
        Assert.Equal(null, Calls(names: names, software: id => id == Speakers), "FxSound plays its whole mix again on the real speakers: twice");
        Assert.Equal(null, Calls(names: names, software: id => id == Headset), "a virtual communications device beside a real default");
        Assert.Equal(Headset, Calls(names: names, software: _ => true), "two virtual devices: as two of a mixer's");
        Assert.True(CoreAudio.SoftwareLink(@"{2}.\\?\root#media#0000#{6994ad04-93ef-11d0-a3cc-00a0c9223196}\wave"), "a root-enumerated virtual sound card");
        Assert.True(CoreAudio.SoftwareLink(@"{2}.\\?\ROOT#MEDIA#0001#{6994AD04-93EF-11D0-A3CC-00A0C9223196}\WAVE"), "case aside");
        Assert.True(!CoreAudio.SoftwareLink(@"{2}.\\?\hdaudio#func_01&ven_10ec&dev_0897#{6994ad04-93ef-11d0-a3cc-00a0c9223196}\ewave"), "a sound card");
        Assert.True(!CoreAudio.SoftwareLink(@"{2}.\\?\usb#vid_1038&pid_12ad&mi_00#7&1f2e3d4c&0&0000#{6994ad04-93ef-11d0-a3cc-00a0c9223196}\headphones"), "a USB headset");
    }

    /// <summary>
    /// Default follows Windows' default device (libobs's own): once the player moves it onto the communications device
    /// recorded beside it (the taskbar's sound menu, the speakers switched off), that device would be in the clip twice,
    /// so it leaves; a chosen device never follows.
    /// </summary>
    [Test]
    public static void The_calls_device_goes_once_windows_default_moves_onto_it()
    {
        Assert.True(ProcessAudioSupport.CallsNowRecorded("default", Headset, Headset), "Default follows Windows' default onto the headset: twice");
        Assert.True(ProcessAudioSupport.CallsNowRecorded("", Headset, Headset.ToUpperInvariant()), "an empty choice is Default, ids with case aside");
        Assert.True(!ProcessAudioSupport.CallsNowRecorded("default", Headset, Speakers), "still apart: kept");
        Assert.True(!ProcessAudioSupport.CallsNowRecorded("default", Headset, null), "no default device now: kept");
        Assert.True(!ProcessAudioSupport.CallsNowRecorded(Speakers, Headset, Headset), "a chosen device does not follow Windows' default");
    }

    [Test]
    public static void Windows_is_asked_only_as_far_as_the_answer_needs()
    {
        var asked = new List<string>();
        string Ask(bool fromDevice = true, string calls = Headset, bool handsFree = false, string callsName = "Headset Earphone (HyperX Cloud Alpha)")
        {
            asked.Clear();
            ProcessAudioSupport.CallsToRecord(fromDevice, "default",
                () => { asked.Add("default"); return Speakers; },
                () => { asked.Add("calls"); return calls; },
                _ => { asked.Add("hands-free"); return handsFree; },
                id => { asked.Add("name"); return id == Speakers ? Names[Speakers] : callsName; },
                _ => { asked.Add("software"); return false; },
                _ => { asked.Add("sessions"); return true; });
            return string.Join(",", asked);
        }
        Assert.Equal("", Ask(fromDevice: false), "every app's sound but Kairos's: Windows not asked");
        Assert.Equal("calls,default", Ask(calls: Speakers), "the same device: nothing more");
        Assert.Equal("calls,default,hands-free", Ask(handsFree: true), "a call link: nothing more");
        Assert.Equal("calls,default,hands-free,name,name,software", Ask(callsName: "SteelSeries Sonar - Chat (SteelSeries Sonar Virtual Audio Device)"),
            "twice through a mixer (its name says so, the real one's link is read): no sessions walked");
        Assert.Equal("calls,default,hands-free,name,software,name,software,sessions", Ask(), "the walk over every device's sessions last");
    }
}
