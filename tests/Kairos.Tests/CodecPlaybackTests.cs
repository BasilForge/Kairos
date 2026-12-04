using Kairos.Engine;
using Kairos.Settings;
using Kairos.App;
using Kairos.Ui;
using Microsoft.Win32;

namespace Kairos.Tests;

/// <summary>
/// A user (GTX 1660 Ti): Automatic chose HEVC, and Windows without the HEVC extension shows such clips black. The format
/// chain: AV1 when the card records it (its free extension offered), HEVC only when Windows plays it, else H.264.
/// </summary>
public static class CodecPlaybackTests
{
    /// <summary>A Store package of this name is installed for this user (the registry's package list).</summary>
    static bool PackageInstalled(params string[] names)
    {
        using var key = Registry.CurrentUser.OpenSubKey(
            @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages");
        return key?.GetSubKeyNames().Any(full => names.Any(n => full.StartsWith(n + "_", StringComparison.OrdinalIgnoreCase))) == true;
    }

    [Test]
    public static void Windows_playing_a_format_follows_its_extension()
    {
        Assert.True(CodecPlayback.CanPlay(VideoCodec.H264), "H.264 is built into Windows");
        Assert.Equal(PackageInstalled("Microsoft.AV1VideoExtension"), CodecPlayback.CanPlay(VideoCodec.Av1), "AV1: its Store extension");
        Assert.Equal(PackageInstalled("Microsoft.HEVCVideoExtension", "Microsoft.HEVCVideoExtensions"), CodecPlayback.CanPlay(VideoCodec.Hevc),
            "HEVC: the paid extension or the PC maker's");
    }
}

public static class Av1ExtensionNoteTests
{
    [Test]
    public static void A_pc_recording_av1_that_windows_cannot_play_is_offered_the_free_extension()
    {
        Text.Language = "en";
        var s = new AppSettings();
        s.Video.Auto = false;
        s.Video.Codec = VideoCodec.Av1;
        s.Normalize();
        var vm = new SettingsViewModel();
        vm.SeedSettings(s);
        SettingsViewModel.Plays = c => c != VideoCodec.Av1;
        try
        {
            Assert.True(vm.Av1NeedsExtension, "AV1 recorded, Windows cannot play it: offered");
            vm.Codec = VideoCodec.H264;
            Assert.True(!vm.Av1NeedsExtension, "H.264: nothing to install");
            vm.RecordHdr = true;
            vm.SeedStatus(Recording("obs_nvenc_av1_tex"));
            Assert.True(vm.Av1NeedsExtension, "H.264 with HDR clips on, AV1 recording under Windows HDR: offered");
            vm.Codec = VideoCodec.Hevc;
            Assert.True(!vm.Av1NeedsExtension, "HEVC with HDR clips on: HEVC, nothing to install");
            SettingsViewModel.Plays = _ => true;
            vm.Codec = VideoCodec.Av1;
            Assert.True(!vm.Av1NeedsExtension, "the extension is there: no note");
        }
        finally
        {
            SettingsViewModel.Plays = CodecPlayback.CanPlay;
        }
    }

    /// <summary>A status as the engine sends it while it records with <paramref name="encoder"/>.</summary>
    static StatusDto Recording(string encoder) =>
        new(new EngineStatus(true, false, 60, 0, 0, 0, 300, 300, encoder, 1920, 1080, 0, 0, "", false, null), null, null, false, false, "test");

    /// <summary>
    /// H.264 with HDR clips on records AV1 only under Windows HDR on a card with AV1: the extension was offered on any PC
    /// with such a card, where every clip stays H.264 (no screen in Windows HDR), and for a moment before the card was known.
    /// </summary>
    [Test]
    public static void HDR_clips_on_H264_offer_the_AV1_extension_only_while_AV1_records()
    {
        Text.Language = "en";
        var s = new AppSettings();
        s.Video.Auto = false;
        s.Video.Codec = VideoCodec.H264;
        s.Video.Hdr = true;
        s.Normalize();
        var vm = new SettingsViewModel();
        vm.SeedSettings(s);
        SettingsViewModel.Plays = c => c != VideoCodec.Av1;
        try
        {
            Assert.True(!vm.Av1NeedsExtension, "before the card and the engine are known: nothing offered");
            vm.Seed(null, new Kairos.App.CapsDto([], [], [], [], ["obs_nvenc_av1_tex", "obs_nvenc_hevc_tex", "obs_nvenc_h264_tex", "obs_x264"], "32.2.2"));
            vm.SeedStatus(Recording("obs_nvenc_h264_tex"));
            Assert.True(!vm.Av1NeedsExtension, "no screen in Windows HDR: H.264 records, nothing to install");
            vm.SeedStatus(Recording("obs_nvenc_av1_tex"));
            Assert.True(vm.Av1NeedsExtension, "under Windows HDR its HDR clips are AV1: offered");
            vm.SeedStatus(Recording("obs_nvenc_hevc_tex"));
            Assert.True(!vm.Av1NeedsExtension, "no AV1 on the card (or a failed 10-bit start): HEVC or H.264, nothing to install");
        }
        finally
        {
            SettingsViewModel.Plays = CodecPlayback.CanPlay;
        }
    }

    [Test]
    public static void The_page_shows_what_a_card_without_the_chosen_format_records()
    {
        Text.Language = "en";
        var s = new AppSettings();
        s.Video.Auto = false;
        s.Video.Codec = VideoCodec.Av1;
        s.Normalize();
        var vm = new SettingsViewModel();
        vm.SeedSettings(s);
        vm.Seed(null, new Kairos.App.CapsDto([], [], [], [], ["obs_nvenc_hevc_tex", "obs_nvenc_h264_tex", "obs_x264"], "32.2.2"));
        Assert.Equal(VideoCodec.H264, vm.Codec, "AV1 chosen, the card has none: H.264 ticked, as the engine records");
        Assert.True(!vm.Av1Available && vm.HevcAvailable && vm.H264Available, "AV1 greyed out; HEVC a choice");
        Assert.Equal(VideoCodec.H264, new AppSettings().Video.Codec, "a new install: H.264");
    }

    [Test]
    public static void Each_format_says_only_its_size_and_one_the_card_lacks_is_greyed()
    {
        Text.Language = "en";
        var s = new AppSettings();
        s.Normalize();
        var vm = new SettingsViewModel();
        vm.SeedSettings(s);
        try
        {
            // A GTX 1660 Ti on a Windows without the HEVC extension: no notes (owner, 2026-11-26: read as "not supported").
            SettingsViewModel.Plays = c => c == VideoCodec.H264;
            vm.Seed(null, new Kairos.App.CapsDto([], [], [], [], ["obs_nvenc_hevc_tex", "obs_nvenc_h264_tex", "obs_x264"], "32.2.2"));
            Assert.Equal(Text.Get("quality.codecAv1Tip"), vm.Av1Tip, "no AV1 on the card: its size, the card greyed");
            Assert.True(!vm.Av1Available && vm.HevcAvailable, "greyed: AV1 only");
            Assert.Equal(Text.Get("quality.codecHevcTip"), vm.HevcTip, "HEVC: its size, nothing of an extension");
            Assert.Equal(Text.Get("quality.codecH264Tip"), vm.H264Tip, "H.264: plays everywhere");
        }
        finally
        {
            SettingsViewModel.Plays = CodecPlayback.CanPlay;
        }
    }
}
