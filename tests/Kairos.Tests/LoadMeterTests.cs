using Kairos.App;
using Kairos.Engine;
using Kairos.Ui;

namespace Kairos.Tests;

/// <summary>The Status page's load line: honest figures, read only while that page is looked at.</summary>
public static class LoadMeterTests
{
    [Test]
    public static void Cpu_is_a_share_of_the_whole_machine()
    {
        Assert.Equal(2.5, LoadMeter.CpuShare(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(10), 8), "2 s of CPU in 10 s on 8 threads");
        Assert.Equal(0.0, LoadMeter.CpuShare(TimeSpan.Zero, TimeSpan.FromSeconds(1), TimeSpan.Zero, 8), "no time passed: nothing said");
    }

    /// <summary>
    /// The encoder figure on every maker's card: NVIDIA's VideoEncode, AMD's Video Codec, and Intel's encoder reported as a
    /// Video Decode node (measured on a UHD 770); never the 3D or Video Processing engines, nor another process's.
    /// </summary>
    [Test]
    public static void The_encoder_figure_reads_every_makers_video_engine()
    {
        (string, double)[] Engines(string type) =>
        [
            ($"pid_100_luid_0x0_0x1_phys_0_eng_6_engtype_{type}", 8.5),
            ("pid_100_luid_0x0_0x1_phys_0_eng_0_engtype_3D", 15), // the drawing: not the encoder
            ("pid_100_luid_0x0_0x1_phys_0_eng_4_engtype_VideoProcessing", 20),
            ($"pid_1000_luid_0x0_0x1_phys_0_eng_6_engtype_{type}", 60), // another app (a game's video, a stream)
            ($"pid_10_luid_0x0_0x1_phys_0_eng_6_engtype_{type}", 40), // "pid_10_" is not "pid_100_"
        ];
        Assert.Equal(8.5, LoadMeter.BusiestVideoEngine(Engines("VideoEncode"), 100), "NVIDIA");
        Assert.Equal(8.5, LoadMeter.BusiestVideoEngine(Engines("VideoCodec"), 100), "AMD (VCN)");
        Assert.Equal(8.5, LoadMeter.BusiestVideoEngine(Engines("VideoDecode"), 100), "Intel (Quick Sync shows as Video Decode)");
        Assert.Equal(8.5, LoadMeter.BusiestVideoEngine(Engines("VideoEncode_1"), 100), "a second engine of the same kind");
        Assert.Equal(8.5, LoadMeter.BusiestVideoEngine(Engines("videoencode"), 100), "any letter case");
        Assert.Equal(null, LoadMeter.BusiestVideoEngine(Engines("VideoEncode"), 200), "no video engine of its own: no figure");
        Assert.Equal(null, LoadMeter.BusiestVideoEngine(Engines("Copy"), 100), "only the drawing and processing: no figure");
        Assert.Equal(100.0, LoadMeter.BusiestVideoEngine([("pid_1_x_engtype_VideoEncode", 130)], 1), "at most 100");
    }

    /// <summary>A real reading of this process (as if it were the recorder): what Task Manager would show, and cheap to take.</summary>
    [Test]
    public static void A_reading_says_cpu_and_memory_and_costs_little()
    {
        using var meter = new LoadMeter(Environment.ProcessId);
        var first = meter.Read();
        Assert.Equal(null, first.CpuPercent, "one reading has no CPU share yet");
        Thread.Sleep(300);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        LoadReading second = first;
        for (int i = 0; i < 5; i++)
            second = meter.Read();
        double perRead = watch.Elapsed.TotalMilliseconds / 5;
        Console.WriteLine($"load reading: {perRead:0.0} ms each (cpu {second.CpuPercent:0.00}%, encoder {second.EncoderPercent?.ToString("0") ?? "none"}, memory {second.MemoryBytes >> 20} MB)");
        Assert.True(second.CpuPercent is >= 0 and <= 100, $"a share of the machine ({second.CpuPercent})");
        Assert.True(second.MemoryBytes > 10L << 20, $"its memory ({second.MemoryBytes >> 20} MB)");
        // None when this process never touched a video encoder; earlier tests in the same run may have (then 0 to 100).
        Assert.True(second.EncoderPercent is null or (>= 0 and <= 100), $"the encoder figure ({second.EncoderPercent})");
        Assert.True(perRead < 40, $"a reading takes {perRead:0.0} ms: once a second, while the page shows");
    }

    [Test]
    public static void A_recorder_that_is_gone_cannot_be_read()
    {
        bool refused = false;
        try
        {
            new LoadMeter(int.MaxValue - 1).Dispose();
        }
        catch (InvalidOperationException)
        {
            refused = true;
        }
        Assert.True(refused, "no such process: refused, never a meter of nothing");
    }

    static StatusDto Online(int pid) => new(new EngineStatus(true, false, 60, 0, 0, 1000, 30, 300, "obs_nvenc_av1_tex", 2560, 1440, 700, 600, @"D:\Clips", false, null),
        null, null, false, false, "1.2.0", EnginePid: pid);

    [Test]
    public static void The_load_is_read_only_while_the_status_page_shows() => TestKit.OnSta(() =>
    {
        var factory = SettingsViewModel.PreviewFactory;
        SettingsViewModel.PreviewFactory = () => new PreviewStream("kairos-test-nobody-" + Guid.NewGuid().ToString("N"));
        try
        {
            Text.Language = "en";
            var vm = new SettingsViewModel();
            vm.SeedReplay(true);
            vm.OnStatusPage = true;
            vm.SeedStatus(Online(Environment.ProcessId));
            Assert.True(!vm.LoadRunning && !vm.PreviewOpen, "the window is not on screen yet: nothing runs");
            vm.WindowShown = true;
            Assert.True(vm.LoadRunning && vm.PreviewOpen, "the Status page shows: the load line and the preview run");
            Assert.True(vm.LoadMemoryText != "–", vm.LoadMemoryText);
            vm.OnStatusPage = false;
            Assert.True(!vm.LoadRunning && !vm.PreviewOpen, "another page: both stop");
            vm.OnStatusPage = true;
            Assert.True(vm.LoadRunning && vm.LoadCpuText != "–" && vm.LoadMemoryText != "–",
                $"back on the page: the processor's share at once, measured from the last reading ({vm.LoadCpuText})");
            vm.WindowShown = false;
            Assert.True(!vm.LoadRunning && !vm.PreviewOpen, "minimised or under the player: both stop");
            vm.WindowShown = true;
            vm.Seed(null, null);
            Assert.True(!vm.LoadRunning && !vm.PreviewOpen, "the recorder is gone: both stop");
        }
        finally
        {
            SettingsViewModel.PreviewFactory = factory;
        }
    });

    [Test]
    public static void The_frame_rate_warns_when_frames_were_lost_lately() => TestKit.OnSta(() =>
    {
        Text.Language = "en";
        var vm = new SettingsViewModel();
        Assert.True(!vm.FramesLosing, "nothing written yet");
        vm.FrameHistory.Add(new FrameCount(0, 0, 0, 0), 0);
        vm.FrameHistory.Add(new FrameCount(0, 60, 0, 60), 1);
        Assert.True(!vm.FramesLosing, "none lost: not in the warning colour");
        vm.FrameHistory.Add(new FrameCount(0, 120, 3, 120), 2);
        Assert.True(vm.FramesLosing, "3 of 120 lost: the warning colour");
    });
}
