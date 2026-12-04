using Kairos.App;
using Kairos.Engine;
using Kairos.Engine.Audio;
using Kairos.Settings;
using Kairos.Ui;

namespace Kairos.Tests;

/// <summary>
/// Spatial sound (Windows Sonic, Dolby Atmos, DTS): Windows leaves a game's voices out of a process's own sound. All PC
/// sound then records the device (SaveSoundTests); one app's own sound stays as chosen and the Status page says why.
/// </summary>
public static class SpatialSoundTests
{
    [Test]
    public static void Spatial_sound_is_on_while_windows_gives_spatial_objects_but_not_over_hdmi_or_spdif()
    {
        Assert.True(CoreAudio.SpatialOn(128, 3), "headphones with Windows Sonic, Dolby Atmos or DTS");
        Assert.True(CoreAudio.SpatialOn(128, 1), "speakers (Dolby Atmos for built-in speakers)");
        Assert.True(CoreAudio.SpatialOn(16, -1), "an older Windows' count, the form factor unread");
        Assert.True(!CoreAudio.SpatialOn(0, 3), "spatial sound off: no objects");
        Assert.True(!CoreAudio.SpatialOn(20, 9), "HDMI or DisplayPort (Dolby Atmos for home theatre): untested, left as it is");
        Assert.True(!CoreAudio.SpatialOn(32, 8), "S/PDIF: the same");
    }

    static AppSettings With(AudioLayout layout, bool sourceOnly, CaptureMode mode, params AudioSourceKind[] rows) => new()
    {
        Capture = { Mode = mode },
        Audio = { Layout = layout, SourceAudioOnly = sourceOnly, Sources = [.. rows.Select(k => new AudioSource { Id = k.ToString(), Kind = k })] },
    };

    [Test]
    public static void Only_one_apps_own_sound_gets_the_spatial_sound_notice()
    {
        var game = With(AudioLayout.Together, true, CaptureMode.Screen);
        Assert.True(ProcessAudioSupport.OneAppsSound(game, CaptureMode.Screen), "Games and screen: the game's sound alone");
        var apps = With(AudioLayout.Together, true, CaptureMode.Window);
        Assert.True(ProcessAudioSupport.OneAppsSound(apps, CaptureMode.Window), "Apps: the apps' sound alone");
        Assert.True(!ProcessAudioSupport.OneAppsSound(apps, CaptureMode.Screen), "Apps with no app chosen records the screen and all PC sound");
        Assert.True(!ProcessAudioSupport.OneAppsSound(With(AudioLayout.Together, false, CaptureMode.Screen), CaptureMode.Screen),
            "all PC sound: the device's own capture once spatial sound is on, no notice");
        Assert.True(!ProcessAudioSupport.OneAppsSound(With(AudioLayout.Together, false, CaptureMode.Window), CaptureMode.Window), "Apps with all PC sound");
        var rows = With(AudioLayout.Separate, false, CaptureMode.Screen, AudioSourceKind.Microphone, AudioSourceKind.Game, AudioSourceKind.Discord, AudioSourceKind.OtherSounds);
        Assert.True(ProcessAudioSupport.OneAppsSound(rows, CaptureMode.Screen), "each app on its own: the game row");
        Assert.True(ProcessAudioSupport.OneAppsSound(With(AudioLayout.Separate, false, CaptureMode.Window, AudioSourceKind.App), CaptureMode.Window),
            "an added app's row (a game added by hand)");
        Assert.True(ProcessAudioSupport.OneAppsSound(With(AudioLayout.Separate, false, CaptureMode.Screen, AudioSourceKind.OtherSounds), CaptureMode.Screen),
            "Other sounds holds a game no row has");
        Assert.True(!ProcessAudioSupport.OneAppsSound(With(AudioLayout.Separate, true, CaptureMode.Screen, AudioSourceKind.Microphone, AudioSourceKind.Discord,
            AudioSourceKind.Output), CaptureMode.Screen), "no row holds a game: voice chat in stereo and a device's own capture lose nothing");
    }

    [Test]
    public static void The_status_page_says_spatial_sound_leaves_the_voices_out()
    {
        Text.Language = "en";
        var engine = new EngineStatus(true, false, 60, 0, 0, 0, 300, 300, "x", 1920, 1080, 0, 0, @"D:\Clips", false, null);
        Assert.Equal("", StatusLogic.CaptureWarning(engine), "spatial sound off: nothing to say");
        Assert.Equal(Text.Get("status.spatialSound"), StatusLogic.CaptureWarning(engine with { SpatialSound = true }), "the notice");
        Assert.True(Text.Get("status.spatialSound").Contains("Dolby Atmos", StringComparison.Ordinal), "a text, naming what to turn off");
        Assert.Equal(Text.Get("status.captureGone"), StatusLogic.CaptureWarning(engine with { SpatialSound = true, CaptureNotice = "status.captureGone" }),
            "the picture's own notice comes first");
    }
}
