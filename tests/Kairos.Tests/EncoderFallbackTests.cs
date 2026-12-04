using Kairos.Engine;

namespace Kairos.Tests;

/// <summary>An encoder that could not start is left out, and tried again later in the same run: a driver reset passes.</summary>
public static class EncoderFallbackTests
{
    static readonly DateTime Start = new(2026, 11, 21, 12, 0, 0, DateTimeKind.Utc);
    static readonly string[] All = ["jim_nvenc", "obs_x264"];

    [Test]
    public static void An_excluded_encoder_is_tried_again_after_half_an_hour()
    {
        var f = new EncoderFallback();
        Assert.True(f.Failed("jim_nvenc", now: Start), "another encoder is worth a try");
        Assert.True(!f.Forgive(Start.AddMinutes(29)), "not before half an hour");
        Assert.Equal("obs_x264", string.Join(",", f.Usable(All)), "left out meanwhile");
        Assert.True(f.Forgive(Start.AddMinutes(30)), "half an hour later");
        Assert.Equal("jim_nvenc,obs_x264", string.Join(",", f.Usable(All)), "it may be picked again");
        Assert.True(!f.Forgive(Start.AddHours(5)), "nothing left to forgive");
    }

    [Test]
    public static void A_format_the_user_picks_gets_its_failed_encoders_tried_again()
    {
        var f = new EncoderFallback(["obs_nvenc_av1_tex", "obs_nvenc_hevc_tex"], []);
        Assert.True(f.Retry(Kairos.Settings.VideoCodec.Av1), "AV1 picked: its encoders back");
        Assert.Equal("obs_nvenc_av1_tex,obs_x264", string.Join(",", f.Usable(["obs_nvenc_av1_tex", "obs_nvenc_hevc_tex", "obs_x264"])), "HEVC still left out");
        Assert.True(!f.Retry(Kairos.Settings.VideoCodec.H264), "nothing of H.264 was left out");
        Assert.True(EncoderCatalog.IdsOf(Kairos.Settings.VideoCodec.Av1).SequenceEqual(["obs_nvenc_av1_tex", "obs_nvenc_av1_soft", "av1_texture_amf", "av1_fallback_amf", "obs_qsv11_av1"]),
            "every AV1 encoder, of each card");
    }

    [Test]
    public static void One_that_fails_again_waits_twice_as_long()
    {
        var f = new EncoderFallback();
        f.Failed("jim_nvenc", now: Start);
        f.Forgive(Start.AddMinutes(30));
        Assert.Equal(1, f.Retries("jim_nvenc"), "tried again once");
        var again = Start.AddMinutes(31);
        Assert.True(f.Failed("jim_nvenc", now: again), "it failed again: left out again");
        Assert.True(!f.Forgive(again.AddMinutes(59)), "an hour this time");
        Assert.True(f.Forgive(again.AddMinutes(60)), "after the hour");
        Assert.Equal(TimeSpan.FromHours(24), EncoderFallback.Wait(40), "never longer than a day");
    }

    [Test]
    public static void B_frame_and_HDR_limits_are_kept_for_the_run()
    {
        List<string> keeper = [];
        var f = new EncoderFallback([], keeper);
        Assert.True(f.Failed("jim_nvenc", withBFrames: true, hdr: true, now: Start), "first without B-frames");
        Assert.True(f.Failed("jim_nvenc", hdr: true, now: Start), "then in SDR");
        Assert.True(!f.Forgive(Start.AddDays(2)), "neither limit is an exclusion to forgive");
        Assert.True(f.NoBFrames("jim_nvenc") && f.NoHdr("jim_nvenc") && !f.NoHdr("obs_x264"), "both kept, HDR for that encoder");
        Assert.True(keeper.SequenceEqual(["jim_nvenc"]), "HDR's in the keeper's list (hardware.json), B-frames this run only");
    }

    /// <summary>
    /// One start that failed for another reason (NVENC's session limit, a full graphics card memory) failed in HDR, then in
    /// SDR: HDR was kept off for good, and the Status page blamed a card that records HDR fine.
    /// </summary>
    [Test]
    public static void An_encoder_that_fails_in_SDR_too_keeps_HDR()
    {
        List<string> keeper = [];
        var f = new EncoderFallback([], keeper);
        Assert.True(f.Failed("obs_nvenc_hevc_tex", withBFrames: true, hdr: true, now: Start), "first without B-frames");
        Assert.True(f.Failed("obs_nvenc_hevc_tex", hdr: true, now: Start) && f.NoHdr("obs_nvenc_hevc_tex"), "then in SDR");
        Assert.True(f.Failed("obs_nvenc_hevc_tex", now: Start), "it failed in SDR too: the next encoder");
        Assert.True(!f.NoHdr("obs_nvenc_hevc_tex") && keeper.Count == 0, "so HDR was not why: not kept");
        Assert.True(f.Excluded.SequenceEqual(["obs_nvenc_hevc_tex"]), "left out as any failed encoder");
    }

    [Test]
    public static void One_left_out_for_good_is_not_tried_again_in_the_run()
    {
        var f = new EncoderFallback(["jim_nvenc"], []);
        Assert.True(!f.Forgive(Start.AddDays(2)), "what failed in two runs waits for its week (the kept state's)");
        Assert.Equal("obs_x264", string.Join(",", f.Usable(All)), "still left out");
    }
}
