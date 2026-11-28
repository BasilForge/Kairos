using Kairos.App;
using Kairos.Engine.Audio;
using Kairos.Settings;
using Kairos.Ui;

namespace Kairos.Tests;

/// <summary>
/// The microphone's Default never opens a Bluetooth headset's call microphone (it turns the headset's sound to call
/// quality) while another real microphone is here; when it is the only one, or chosen by hand, the Audio page says so.
/// </summary>
public static class MicChoiceTests
{
    static readonly List<NameValue> Devices =
    [
        new("Default", "default"), new("Headset (Sam's Bluetooth Headset)", "bt"), new("Microphone (USB Microphone)", "usb"),
        new("Stereo Mix (Realtek(R) Audio)", "mix"), new("Broadcast Stream Mix (TC-Helicon GoXLR)", "goxlr"), new("Microphone (Webcam)", "cam"),
    ];

    static MicFacts Facts(string? comms, string? console, params string[] real) => new(comms, console, ["bt"], [.. real]);

    [Test]
    public static void Default_on_a_bluetooth_headset_opens_windows_other_default()
    {
        Assert.Equal("usb", MicChoice.Opened("default", Facts("bt", "usb", "bt", "cam", "usb"), Devices), "Windows' other default");
        Assert.Equal("usb", MicChoice.Opened("", Facts("bt", "usb", "bt", "usb"), Devices), "an empty choice is Default");
        Assert.Equal(null, MicChoice.HandsFreeOpened("default", Facts("bt", "usb", "bt", "usb"), Devices), "avoided: no warning");
    }

    [Test]
    public static void Default_on_a_bluetooth_headset_opens_the_first_real_microphone()
    {
        Assert.Equal("cam", MicChoice.Opened("default", Facts("bt", null, "bt", "cam", "usb"), Devices), "no other default");
        Assert.Equal("cam", MicChoice.Opened("default", Facts("bt", "bt", "bt", "cam", "usb"), Devices), "both defaults on the headset");
    }

    [Test]
    public static void Stereo_mix_and_whole_mixes_are_never_taken_for_a_microphone()
    {
        Assert.Equal("usb", MicChoice.Opened("default", Facts("bt", "mix", "bt", "goxlr", "usb"), Devices),
            "Stereo Mix is no real microphone, GoXLR's full mix holds every sound");
        Assert.Equal("default", MicChoice.Opened("default", Facts("bt", "goxlr", "bt", "goxlr"), Devices), "only the mix besides: Default stays");
        Assert.Equal("default", MicChoice.Opened("default", Facts("bt", "gone", "bt", "gone"), Devices), "a device libobs does not list");
    }

    [Test]
    public static void The_bluetooth_microphone_opens_when_it_is_the_only_one()
    {
        var facts = Facts("bt", "bt", "bt");
        Assert.Equal("default", MicChoice.Opened("default", facts, Devices), "Default stays: libobs follows Windows");
        Assert.Equal("bt", MicChoice.HandsFreeOpened("default", facts, Devices), "it is the headset's");
    }

    [Test]
    public static void A_microphone_chosen_by_hand_is_kept()
    {
        var facts = Facts("bt", "usb", "bt", "usb");
        Assert.Equal("bt", MicChoice.Opened("bt", facts, Devices), "the headset, chosen");
        Assert.Equal("bt", MicChoice.HandsFreeOpened("bt", facts, Devices), "said");
        Assert.Equal("cam", MicChoice.Opened("cam", facts, Devices), "another, chosen");
        Assert.Equal(null, MicChoice.HandsFreeOpened("cam", facts, Devices), "nothing to say");
        Assert.Equal("default", MicChoice.Opened("default", Facts("usb", "bt", "bt", "usb"), Devices), "Default not on the headset: kept");
    }

    [Test]
    public static void No_facts_change_nothing()
    {
        Assert.Equal("default", MicChoice.Opened("default", null, Devices), "Windows not asked");
        Assert.Equal(null, MicChoice.HandsFreeOpened("default", null, Devices), "no warning");
        Assert.Equal("default", MicChoice.Opened("default", new MicFacts(null, null, [], []), Devices), "no defaults");
    }

    [Test]
    public static void The_facts_cross_the_pipe()
    {
        var caps = new CapsDto([], [], Devices, [], [], "32.2.2", MicFacts: Facts("bt", "usb", "bt", "usb"));
        var back = System.Text.Json.JsonSerializer.Deserialize<CapsDto>(System.Text.Json.JsonSerializer.Serialize(caps, Ipc.Json), Ipc.Json)!;
        Assert.Equal("bt|usb|bt|bt,usb", $"{back.MicFacts!.CommsDefault}|{back.MicFacts.ConsoleDefault}|{string.Join(",", back.MicFacts.HandsFree)}|{string.Join(",", back.MicFacts.Real)}",
            "the settings window gets them");
    }

    static SettingsViewModel Page(AudioLayout layout, MicFacts facts, bool mic = true, bool voice = false)
    {
        Text.Language = "en";
        var s = new AppSettings();
        s.Audio.Layout = layout;
        s.Audio.Mic = mic;
        s.Voice.Enabled = voice;
        s.Normalize();
        var vm = new SettingsViewModel();
        vm.SeedSettings(s);
        vm.Seed(null, new CapsDto([], [], Devices, [new("Default", "default")], [], "32.2.2", MicFacts: facts));
        return vm;
    }

    [Test]
    public static void A_bluetooth_microphone_says_what_it_does_to_the_headset()
    {
        const string said = "Headset (Sam's Bluetooth Headset) is a Bluetooth headset microphone: while Kairos uses it, the headset plays all "
                            + "sound at call quality. Choose another microphone if you have one.";
        var only = Facts("bt", "bt", "bt");
        Assert.Equal(said, Page(AudioLayout.Together, only).MicDeviceWarning, "the only microphone, recorded");
        Assert.Equal(said, Page(AudioLayout.Separate, only, mic: false).MicDeviceWarning, "separate sources open it even muted");
        Assert.Equal(said, Page(AudioLayout.Together, only, mic: false, voice: true).MicDeviceWarning, "Smart Save listens to it");
        Assert.Equal("", Page(AudioLayout.Together, only, mic: false).MicDeviceWarning, "no microphone opens: nothing to say");
        Assert.Equal("", Page(AudioLayout.Together, Facts("bt", "usb", "bt", "usb")).MicDeviceWarning, "another real one opens instead");
    }

    [Test]
    public static void The_smart_save_page_names_the_microphone_it_hears()
    {
        Assert.Equal("Listens to: Microphone (USB Microphone)", Page(AudioLayout.Together, Facts("usb", "usb", "usb")).VoiceListensTo,
            "Default: the one Windows gives");
        Assert.Equal("Listens to: Microphone (USB Microphone)", Page(AudioLayout.Together, Facts("bt", "usb", "bt", "usb")).VoiceListensTo,
            "Default on a Bluetooth headset: the microphone opened instead");
        var chosen = Page(AudioLayout.Together, Facts("usb", "usb", "usb"));
        chosen.MicDevice = "cam";
        Assert.Equal("Listens to: Microphone (Webcam)", chosen.VoiceListensTo, "one chosen by hand");
        var off = new SettingsViewModel();
        off.SeedSettings(new AppSettings());
        Assert.Equal("", off.VoiceListensTo, "the engine off: no line");
    }

    [Test]
    public static void The_microphone_line_opens_the_audio_page()
    {
        var vm = Page(AudioLayout.Together, Facts("usb", "usb", "usb"));
        string? page = null;
        vm.NavigateRequested += p => page = p;
        vm.ShowAudioCommand.Execute(null);
        Assert.Equal("audio", page, "the Audio page, where the microphone is chosen");
    }
}
