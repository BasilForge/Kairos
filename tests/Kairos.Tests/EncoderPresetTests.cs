using Kairos.Engine;
using Kairos.Settings;

namespace Kairos.Tests;

public static class EncoderPresetTests
{
    [Test]
    public static void Av1_ultra_1440p60_uses_reference_values()
    {
        var p = EncoderPresets.Plan(VideoCodec.Av1, QualityPreset.Ultra, 2560, 1440, 60, 22, 40);
        Assert.Equal(22, p.Cq, "cq");
        Assert.Equal(60000, p.MaxBitrateKbps, "max bitrate");
        Assert.Equal(1, p.KeyintSec, "keyint");
        Assert.Equal("p5", p.Preset, "preset");
        Assert.Equal(2, p.BFrames, "b-frames");
    }

    [Test]
    public static void Hevc_scales_cq_to_51_range_and_bitrate_by_1_15()
    {
        var p = EncoderPresets.Plan(VideoCodec.Hevc, QualityPreset.Ultra, 2560, 1440, 60, 22, 40);
        Assert.Equal(18, p.Cq, "cq");
        Assert.Equal(69000, p.MaxBitrateKbps, "max bitrate");
    }

    [Test]
    public static void H264_high_1080p60_scales_by_pixel_rate()
    {
        var p = EncoderPresets.Plan(VideoCodec.H264, QualityPreset.High, 1920, 1080, 60, 22, 40);
        Assert.Equal(21, p.Cq, "cq");
        double expected = 40000 * 1.5 * Math.Pow(1920.0 * 1080 / (2560.0 * 1440), 0.75);
        Assert.Near(expected, p.MaxBitrateKbps, expected * 0.01, "max bitrate");
    }

    [Test]
    public static void Custom_uses_user_values_without_scaling()
    {
        var p = EncoderPresets.Plan(VideoCodec.Av1, QualityPreset.Custom, 1920, 1080, 60, 30, 25);
        Assert.Equal(30, p.Cq, "cq");
        Assert.Equal(25000, p.MaxBitrateKbps, "max bitrate");
    }

    [Test]
    public static void Small_light_output_keeps_a_4_mbps_floor()
    {
        var p = EncoderPresets.Plan(VideoCodec.Av1, QualityPreset.Light, 1280, 720, 30, 22, 40);
        Assert.Equal(4000, p.MaxBitrateKbps, "max bitrate");
    }

    [Test]
    public static void The_plan_carries_the_encoder_speed_for_every_encoder()
    {
        var p = EncoderPresets.Plan(VideoCodec.H264, QualityPreset.Ultra, 2560, 1440, 60, 22, 40);
        Assert.Equal(18, p.Cq, "H.264's 1-51 scale (x264's CRF too)");
        Assert.Equal("p5", p.Preset, "the encoder speed: x264 takes its own steps from it (EncoderCatalog.Settings)");
        Assert.Equal("p2", EncoderPresets.Plan(VideoCodec.H264, QualityPreset.Ultra, 1920, 1080, 30, 22, 40, preset: "p2").Preset, "as chosen");
    }

    [Test]
    public static void Nvenc_preset_comes_from_settings()
    {
        var p = EncoderPresets.Plan(VideoCodec.Av1, QualityPreset.Ultra, 2560, 1440, 60, 22, 40, preset: "p7");
        Assert.Equal("p7", p.Preset, "preset");
    }

    [Test]
    public static void Buffer_estimate_for_60_mbps_over_5_minutes()
    {
        Assert.Equal(2146, EncoderPresets.EstimateBufferMb(60000, 300), "MB");
    }
}
