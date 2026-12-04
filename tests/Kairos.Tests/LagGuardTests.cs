using Kairos.App;
using Kairos.Engine;
using Kairos.Settings;

namespace Kairos.Tests;

/// <summary>
/// A game that takes the graphics card made a user's clips stutter (4-15 new pictures a second) and come minutes late, so
/// saves failed (1.0.1, 2026-10-19/20: 22-95 % of the frames skipped while playing, none without the game).
/// Kairos now notices within 20 s, records lighter once that lasts a minute (a loading screen's stall does not), and says so.
/// </summary>
public static class LagGuardTests
{
    static readonly DateTime T0 = new(2026, 10, 22, 20, 0, 0, DateTimeKind.Utc);

    /// <summary>The encoder's counters only: <paramref name="bad"/> of <paramref name="all"/> frames skipped, none lagged.</summary>
    static FrameCount Skipped(ulong bad, ulong all) => new(0, 0, bad, all);

    /// <summary>Samples every 5 s at 60 fps with <paramref name="share"/> of them lagged or skipped; the last decision.</summary>
    static (bool Lighter, int At) Feed(LagGuard guard, double share, int seconds, ref ulong bad, ref ulong all, int from = 0)
    {
        bool lighter = false;
        int at = -1;
        for (int s = from; s <= from + seconds; s += 5)
        {
            if (guard.Add(T0.AddSeconds(s), Skipped(bad, all)) is not null && at < 0)
            {
                lighter = true;
                at = s - from;
            }
            all += 300;
            bad += (ulong)(300 * share);
        }
        return (lighter, at);
    }

    [Test]
    public static void A_sleeping_pc_is_not_skipped_frames()
    {
        var guard = new LagGuard(0.02, 20);
        for (int s = 0; s <= 60; s += 5)
            guard.Add(T0.AddSeconds(s), Skipped(0, (ulong)s * 60));
        // two hours asleep: the counters jump with almost every frame skipped (a user's Automatic fell to 30 fps this way)
        Assert.True(guard.Add(T0.AddHours(2), Skipped(432_000, 432_000)) == null && !guard.Behind, "the look after waking");
        Assert.True(guard.Add(T0.AddHours(2).AddSeconds(5), Skipped(432_000, 432_300)) == null, "the next: only what came since");
    }

    [Test]
    public static void One_burst_does_not_step_Automatic_down_and_steady_skipping_does()
    {
        var guard = new LagGuard(0.02, 20);
        ulong bad = 0, all = 0;
        bool sustained = false;
        for (int s = 0; s <= 180; s += 5)
        {
            guard.Add(T0.AddSeconds(s), Skipped(bad, all));
            sustained |= guard.BehindFor(T0.AddSeconds(s), TimeSpan.FromMinutes(1));
            all += 300;
            bad += s == 60 ? 130UL : 0; // about 2 s lost once
        }
        Assert.True(!sustained, "one burst: as it is");
        var steady = new LagGuard(0.02, 20);
        (bad, all) = (0, 0);
        for (int s = 0; s <= 100; s += 5)
        {
            steady.Add(T0.AddSeconds(s), Skipped(bad, all));
            all += 300;
            bad += 15; // 5 %
        }
        Assert.True(steady.BehindFor(T0.AddSeconds(100), TimeSpan.FromMinutes(1)), "5 % all the time: a step");
    }

    [Test]
    public static void A_replay_of_nothing_but_repeats_is_built_again_at_once()
    {
        Assert.True(LagRelief.RebuildNow(recording: false, saving: false, gameInReplay: true, savedSince: false, nothingToKeep: true), "nothing to keep");
        Assert.True(!LagRelief.RebuildNow(recording: true, saving: false, gameInReplay: true, savedSince: false, nothingToKeep: true), "never during a recording");
        Assert.True(!LagRelief.RebuildNow(recording: false, saving: true, gameInReplay: true, savedSince: false, nothingToKeep: true), "nor while a clip is written");
    }

    [Test]
    public static void A_few_skipped_frames_never_make_it_lighter()
    {
        var guard = new LagGuard();
        ulong bad = 0, all = 0;
        Assert.True(!Feed(guard, 0.03, 120, ref bad, ref all).Lighter, "3 % for two minutes: as it is");
        Assert.True(!guard.Behind, "and not behind");
    }

    [Test]
    public static void Recording_that_falls_behind_is_made_lighter_after_20_s()
    {
        var guard = new LagGuard();
        ulong bad = 0, all = 0;
        var (lighter, at) = Feed(guard, 0.3, 60, ref bad, ref all);
        Assert.True(lighter && at == 20, $"30 % skipped: lighter once 20 s show it (at {at} s)");
        Assert.True(guard.Behind, "behind (a save now says why it is late)");
    }

    [Test]
    public static void A_stall_of_a_loading_screen_is_not_behind_for_a_minute()
    {
        var guard = new LagGuard();
        ulong bad = 0, all = 0;
        bool sustained = false;
        for (int s = 0; s <= 180; s += 5)
        {
            guard.Add(T0.AddSeconds(s), Skipped(bad, all));
            sustained |= guard.BehindFor(T0.AddSeconds(s), TimeSpan.FromMinutes(1));
            all += 300;
            bad += s is >= 40 and < 80 ? 300UL : 0; // 40 s with every frame late (shaders built as a game starts)
        }
        Assert.True(!sustained, "a 40 s stall: a moment, the recording stays as chosen");
    }

    [Test]
    public static void Recording_behind_for_a_minute_is_made_lighter()
    {
        var guard = new LagGuard();
        ulong bad = 0, all = 0;
        int at = -1;
        for (int s = 0; s <= 120 && at < 0; s += 5)
        {
            guard.Add(T0.AddSeconds(s), Skipped(bad, all));
            if (guard.BehindFor(T0.AddSeconds(s), TimeSpan.FromMinutes(1)))
                at = s;
            all += 300;
            bad += 90; // 30 %
        }
        Assert.Equal(80, at, "behind from 20 s on: lighter a minute later");
        guard.Reset();
        Assert.True(!guard.BehindFor(T0.AddSeconds(200), TimeSpan.Zero), "reset: not behind");
    }

    [Test]
    public static void A_new_pipeline_is_judged_on_its_own_frames()
    {
        var guard = new LagGuard();
        ulong bad = 0, all = 0;
        Feed(guard, 0.3, 15, ref bad, ref all);
        ulong freshBad = 0, freshAll = 0; // built again: the counters start from zero
        var (lighter, at) = Feed(guard, 0.3, 30, ref freshBad, ref freshAll, from: 20);
        Assert.True(lighter && at == 20, $"a full 20 s of the new one first (at {at} s)");
        guard.Reset();
        Assert.True(!guard.Behind, "reset: not behind");
    }

    [Test]
    public static void Late_pictures_and_the_repeats_skipped_for_them_count_once()
    {
        // A user's 1.1 log: "246 % of the frames lagged or skipped". A picture the graphics thread is late with reaches the
        // encoder as a repeat that it skips: the same frame in both counters, each out of its own total.
        var guard = new LagGuard();
        double? share = null;
        for (int s = 0; s <= 20; s += 5)
        {
            ulong n = (ulong)s * 60;
            share = guard.Add(T0.AddSeconds(s), new FrameCount(Lagged: n * 6 / 10, Rendered: n, Skipped: n * 6 / 10, Encoded: n));
        }
        Assert.True(share is { } x && Math.Abs(x - 0.6) < 0.001, $"60 % late and skipped: 60 %, not 120 % ({share:P1})");
        Assert.True(guard.Behind, "behind");
        var later = new LagGuard();
        for (int s = 0; s <= 20; s += 5)
        {
            ulong n = (ulong)s * 60;
            share = later.Add(T0.AddSeconds(s), new FrameCount(Lagged: n / 4, Rendered: n, Skipped: n / 20, Encoded: n));
        }
        Assert.True(share is { } y && Math.Abs(y - 0.25) < 0.001, $"the larger share: 25 % late, 5 % skipped ({share:P1})");
        var quiet = new LagGuard();
        for (int s = 0; s <= 20; s += 5)
            share = quiet.Add(T0.AddSeconds(s), new FrameCount(Lagged: 40_000, Rendered: 2_000_000 + (ulong)s * 60, Skipped: 0, Encoded: (ulong)s * 60));
        Assert.True(share == null && !quiet.Behind, "late pictures from before (the session-long counter) are not this window's");
    }

    /// <summary>The owner's order (2026-11-21): what the encoder asks of the card, 60 fps, then 1080p before 30 fps, quality last.</summary>
    [Test]
    public static void Lighter_means_the_encoder_then_60_fps_then_1080p_then_30_fps_then_quality_then_the_cpu()
    {
        var mine = new VideoSettings { Auto = true, Fps = 120, Resolution = OutputResolution.P1440, Quality = QualityPreset.High, Codec = VideoCodec.Hevc };
        Assert.True(ReferenceEquals(mine, LagRelief.Video(mine, 0)), "none: as chosen");
        Assert.True(ReferenceEquals(mine, LagRelief.Video(mine, LagRelief.LightEncoder)), "the light encoder: the same size and rate");
        Assert.True(LagRelief.Video(mine, LagRelief.Fps60) is { Fps: 60, Resolution: OutputResolution.P1440, Quality: QualityPreset.High, Codec: VideoCodec.Hevc },
            "60 fps, the same size, quality and encoder");
        Assert.True(LagRelief.Video(mine, LagRelief.P1080) is { Fps: 60, Resolution: OutputResolution.P1080, Quality: QualityPreset.High }, "then 1080p, still 60 fps");
        Assert.True(LagRelief.Video(mine, LagRelief.HalfRate) is { Fps: 30, Resolution: OutputResolution.P1080 }, "then 30 fps");
        Assert.True(LagRelief.P1080 < LagRelief.HalfRate, "1080p60 comes before 1440p30");
        Assert.True(LagRelief.Video(mine, LagRelief.LighterQuality) is { Fps: 30, Resolution: OutputResolution.P1080, Quality: QualityPreset.Balanced },
            "then Automatic's quality one lighter");
        var chosenByHand = mine with { Auto = false };
        Assert.Equal(QualityPreset.High, LagRelief.Video(chosenByHand, LagRelief.LighterQuality).Quality, "a quality chosen by hand is kept");
        Assert.True(mine is { Fps: 120, Resolution: OutputResolution.P1440, Quality: QualityPreset.High }, "the user's own settings stay as they are");
        var small = new VideoSettings { Fps = 30, Resolution = OutputResolution.P720 };
        Assert.True(LagRelief.Video(small, LagRelief.HalfRate) is { Fps: 30, Resolution: OutputResolution.P720 }, "already lighter: kept");
        Assert.Equal(LagRelief.Cpu, LagRelief.Max(cpuThreads: 16, software: false), "a CPU with room: at last the CPU encodes");
        Assert.Equal(LagRelief.LighterQuality, LagRelief.Max(cpuThreads: 8, software: false), "a user's 8 threads: the graphics card's steps only");
        Assert.Equal(LagRelief.LighterQuality, LagRelief.Max(cpuThreads: 16, software: true), "already on the CPU: its own steps there");
    }

    /// <summary>
    /// A user's RTX 3060 Ti in ARC Raiders: 43 % skipped with nothing lighter left ("already as light as it goes": 1080p60
    /// with 8 threads). Every step that changes something comes in turn: the light encoder (NVIDIA's only), then the
    /// picture. REALTIME is no step: the recording has it from the start.
    /// </summary>
    [Test]
    public static void A_step_that_would_change_nothing_is_skipped()
    {
        var p1080 = new VideoSettings { Fps = 60, Resolution = OutputResolution.P1080 };
        int Next(VideoSettings v, int relief, int max = LagRelief.Cpu, bool card = true, int native = int.MaxValue) =>
            LagRelief.Next(v, relief, max, card, native);
        Assert.Equal(LagRelief.LightEncoder, Next(p1080, 0), "a graphics card's encoder (NVIDIA's, AMD's, Intel's): the light encoder first");
        Assert.Equal(LagRelief.HalfRate, Next(p1080, LagRelief.LightEncoder), "already 1080p60: 60 fps and 1080p change nothing, 30 fps next");
        Assert.Equal(LagRelief.Cpu, Next(p1080, LagRelief.HalfRate), "a quality chosen by hand: then the CPU, with room for it");
        Assert.Equal(LagRelief.HalfRate, Next(p1080, 0, card: false), "the CPU's encoder has no light step: 30 fps first");
        Assert.Equal(LagRelief.HalfRate, Next(p1080, LagRelief.HalfRate, LagRelief.LighterQuality), "nothing lighter left without the CPU");
        var p30 = new VideoSettings { Fps = 30, Resolution = OutputResolution.P720 };
        Assert.Equal(LagRelief.LightEncoder, Next(p30, LagRelief.LightEncoder, LagRelief.LighterQuality), "720p30: nothing lighter after the encoder");
        // Native on a 1080p screen is 1080p already (Automatic records Native on a 1440p screen).
        var native = new VideoSettings { Auto = true, Fps = 60, Resolution = OutputResolution.Native, Quality = QualityPreset.High };
        Assert.Equal(LagRelief.HalfRate, Next(native, LagRelief.LightEncoder, native: 1080), "a 1080p screen: no 1080p step, 30 fps next");
        Assert.Equal(LagRelief.P1080, Next(native, LagRelief.LightEncoder, native: 1440), "a 1440p screen: 1080p next, before 30 fps");
        Assert.Equal(LagRelief.LighterQuality, Next(native, LagRelief.HalfRate, native: 1440), "after 30 fps: Automatic's quality");
    }

    /// <summary>Automatic's 2 % watch (frames skipped, not falling behind) takes the graphics card's steps, never the CPU's.</summary>
    [Test]
    public static void The_two_percent_watch_never_moves_recording_onto_the_cpu()
    {
        Assert.Equal(LagRelief.HalfRate, LagRelief.Step(LagRelief.LightEncoder, LagRelief.HalfRate, soft: true), "a step on the card: taken");
        Assert.Equal(LagRelief.LighterQuality, LagRelief.Step(LagRelief.P1080, LagRelief.LighterQuality, soft: true), "up to Automatic's quality");
        Assert.Equal(LagRelief.P1080, LagRelief.Step(LagRelief.P1080, LagRelief.Cpu, soft: true), "the CPU next: no step");
        Assert.Equal(LagRelief.Cpu, LagRelief.Step(LagRelief.P1080, LagRelief.Cpu, soft: false), "falling behind (10 %): the CPU");
    }

    /// <summary>
    /// The desktop is made lighter only when recording really falls behind (the 10 % watch): an Automatic user who
    /// skips a few frames on the desktop records it as chosen, as before. A game keeps both watches.
    /// </summary>
    [Test]
    public static void Automatics_two_percent_watch_never_steps_the_desktop()
    {
        Assert.True(!LagRelief.SoftSteps(LagRelief.Desktop), "the desktop: the 10 % watch only");
        Assert.True(LagRelief.SoftSteps("r5apex"), "a game: the 2 % watch too");
        Assert.True(!LagRelief.WillStep(LagRelief.Desktop, soft: true, relief: 0, next: LagRelief.LightEncoder, kept: LagRelief.Fps60, noFurther: false),
            "the desktop on the 2 % watch: no step comes, not even its kept one");
        Assert.True(LagRelief.WillStep("r5apex", soft: true, relief: 0, next: LagRelief.LightEncoder, kept: 0, noFurther: false), "a game on it: one does");
        Assert.True(!LagRelief.WillStep("r5apex", soft: true, relief: LagRelief.LighterQuality, next: LagRelief.Cpu, kept: 0, noFurther: false),
            "but never the CPU's");
    }

    /// <summary>
    /// A game launched from the desktop records with the desktop's step until its own comes: on the CPU's encoder that
    /// would take the CPU the game needs, so the desktop goes no further than Automatic's quality.
    /// </summary>
    [Test]
    public static void The_desktop_never_moves_onto_the_cpu()
    {
        Assert.Equal(LagRelief.LighterQuality, LagRelief.Step(LagRelief.HalfRate, LagRelief.LighterQuality, soft: false, LagRelief.Desktop), "up to Automatic's quality");
        Assert.Equal(LagRelief.LighterQuality, LagRelief.Step(LagRelief.LighterQuality, LagRelief.Cpu, soft: false, LagRelief.Desktop), "then no step: never the CPU");
        Assert.Equal(LagRelief.Cpu, LagRelief.Step(LagRelief.LighterQuality, LagRelief.Cpu, soft: false, "r5apex"), "a game falling behind: the CPU at last");
        Assert.True(LagRelief.Warn(true, LagRelief.WillStep(LagRelief.Desktop, soft: false, relief: LagRelief.LighterQuality, next: LagRelief.Cpu, kept: LagRelief.LighterQuality, noFurther: false)),
            "the desktop still behind there: the Status page says so");
    }

    /// <summary>
    /// A game launched from the desktop: the replay holds desktop time and the game's launch only, so the desktop's step
    /// drops at once (the engine asks whether the game started under a minute ago). An alt-tab back into a game
    /// that ran all along waits for the next saved clip, as a game's steps do.
    /// </summary>
    [Test]
    public static void A_game_in_front_drops_the_desktops_step()
    {
        Assert.True(LagRelief.DropsDesktopStep(relief: LagRelief.P1080, wanted: 0, desktop: LagRelief.P1080, onDesktop: false), "a game in front of the desktop's step");
        Assert.True(LagRelief.DropsDesktopStep(relief: LagRelief.P1080, wanted: LagRelief.LightEncoder, desktop: LagRelief.P1080, onDesktop: false), "for its own lighter one too");
        Assert.True(!LagRelief.DropsDesktopStep(relief: LagRelief.P1080, wanted: 0, desktop: LagRelief.P1080, onDesktop: true), "still on the desktop: kept");
        Assert.True(!LagRelief.DropsDesktopStep(relief: LagRelief.HalfRate, wanted: 0, desktop: LagRelief.P1080, onDesktop: false), "a game's own step, not the desktop's");
        Assert.True(!LagRelief.DropsDesktopStep(relief: LagRelief.P1080, wanted: LagRelief.HalfRate, desktop: LagRelief.P1080, onDesktop: false), "a lighter step for the game: no drop");
    }

    /// <summary>The verdict on the 2026-11-08 tests: make sure a step helped before going to the next.</summary>
    [Test]
    public static void A_step_that_did_not_help_is_the_last_one()
    {
        Assert.True(LagRelief.Helped(0.40, 0.29) && LagRelief.Helped(0.5, 0.375), "a quarter less lost or more: helped");
        Assert.True(!LagRelief.Helped(0.40, 0.31), "less than a quarter: did not");
        Assert.True(!LagRelief.Helped(0.40, 0.55), "more lost: did not");
    }

    /// <summary>
    /// A recorder starts again when no packets come for a while: NVIDIA's encoder frozen at REALTIME
    /// (hardware scheduling with a full graphics card memory, Sunshine's notes) leaves the sound going on over one picture
    /// in every clip. Pictures that stop reaching the replay for 10 s are noticed.
    /// </summary>
    [Test]
    public static void Pictures_that_stop_reaching_the_replay_are_noticed_within_ten_seconds()
    {
        var watch = new PictureWatch();
        Assert.True(!watch.Stopped(T0, 0) && !watch.Stopped(T0.AddSeconds(1), 60) && !watch.Stopped(T0.AddSeconds(2), 120), "pictures come");
        Assert.True(!watch.Stopped(T0.AddSeconds(11), 120), "9 s without one: not yet");
        Assert.True(watch.Stopped(T0.AddSeconds(12), 120), "10 s without a picture: stopped");
        Assert.True(watch.Stopped(T0.AddSeconds(17), 120), "and still, a clip being written meanwhile: told again at the next look");
        watch.Reset();
        Assert.True(!watch.Stopped(T0.AddSeconds(18), 120), "built again: watched anew from its first look");
        Assert.True(!watch.Stopped(T0.AddSeconds(19), null), "no replay (paused, being built): nothing to watch");
        Assert.True(!watch.Stopped(T0.AddSeconds(20), 0) && !watch.Stopped(T0.AddSeconds(29), 0), "a new replay is timed from its first look");
        Assert.True(watch.Stopped(T0.AddSeconds(30), 0), "one that never gives a picture: stopped too");
        var fresh = new PictureWatch();
        Assert.True(!fresh.Stopped(T0, 900) && !fresh.Stopped(T0.AddSeconds(9), 900) && !fresh.Stopped(T0.AddSeconds(10), 3), "a count that starts again is pictures coming");
    }

    /// <summary>
    /// The PC asleep (or the engine's tick held up) between two looks is no stop: on waking, the tick came before the
    /// rebuild after sleep and read the same count hours later, which built the pipeline again for nothing and left
    /// REALTIME off for a week.
    /// </summary>
    [Test]
    public static void A_long_gap_between_looks_is_no_stop()
    {
        var watch = new PictureWatch();
        Assert.True(!watch.Stopped(T0, 500) && !watch.Stopped(T0.AddSeconds(5), 800), "pictures come");
        Assert.True(!watch.Stopped(T0.AddHours(3), 800), "woken after three hours: the same count is no stop");
        Assert.True(!watch.Stopped(T0.AddHours(3).AddSeconds(5), 800), "timed from the waking");
        Assert.True(watch.Stopped(T0.AddHours(3).AddSeconds(10), 800), "10 s after it with no picture: stopped");
    }

    /// <summary>The light encoder drops NVIDIA's CUDA passes (the same CQ measured as good or better); nothing else changes.</summary>
    [Test]
    public static void The_light_encoder_turns_off_nvidias_cuda_passes_only()
    {
        var plan = new EncoderPlan(24, 24000, 1, "p5", 2);
        var nvenc = new EncoderChoice("obs_nvenc_h264_tex", EncoderVendor.Nvidia, VideoCodec.H264);
        var full = EncoderCatalog.Settings(plan, nvenc);
        var light = EncoderCatalog.Settings(plan, nvenc, light: true);
        Assert.True(full["multipass"] is "qres" && full["adaptive_quantization"] is true && full["target_quality"] is 24L, "as chosen: full");
        Assert.True(light["multipass"] is "disabled" && light["adaptive_quantization"] is false, "light: no multipass, no AQ");
        Assert.True(light["target_quality"].Equals(full["target_quality"]) && light["preset"].Equals(full["preset"]) && light["bf"].Equals(full["bf"])
                    && light["max_bitrate"].Equals(full["max_bitrate"]), "the same CQ, preset, B-frames and cap");
        var amd = new EncoderChoice("h264_texture_amf", EncoderVendor.Amd, VideoCodec.H264);
        Assert.Equal(EncoderCatalog.Settings(plan, amd).Count, EncoderCatalog.Settings(plan, amd, light: true).Count, "other vendors: as they are");
    }

    /// <summary>
    /// Kairos solves problems without telling what it does inside. A lighter step is taken silently, in
    /// every language: no Status note (it said "a game is using most of the graphics card" hours after the game was left)
    /// and no toast. The Status page speaks only when the user can do something.
    /// </summary>
    [Test]
    public static void Lighter_recording_is_never_shown_to_the_user()
    {
        Text.Language = "en";
        var engine = new EngineStatus(true, false, 60, 0, 0, 0, 300, 300, "x", 1920, 1080, 0, 0, @"D:\Clips", false, null);
        Assert.Equal("", Ui.StatusLogic.CaptureWarning(engine), "nothing to say");
        Assert.Equal(Text.Get("status.behind"), Ui.StatusLogic.CaptureWarning(engine with { Behind = true }), "still behind with nothing lighter left: what the user can do");
        Assert.True(!Text.AllKeys().Any(k => k.StartsWith("status.relief", StringComparison.Ordinal) || k == "toast.relief"), "no words for it in any language");
    }

    /// <summary>
    /// A user at 1440p120 had the encoder skip nearly every frame for hours, with no game too, and the Status page said
    /// "running": it speaks whenever recording keeps falling behind and no lighter step will come, game or desktop.
    /// </summary>
    [Test]
    public static void Behind_is_warned_when_no_further_step_will_come()
    {
        Assert.True(LagRelief.Warn(true, LagRelief.WillStep("r5apex", soft: false, relief: LagRelief.Cpu, next: LagRelief.Cpu, kept: LagRelief.Cpu, noFurther: false)),
            "as light as it goes");
        Assert.True(LagRelief.Warn(true, LagRelief.WillStep(LagRelief.Desktop, soft: false, relief: LagRelief.Fps60, next: LagRelief.P1080, kept: LagRelief.Fps60, noFurther: true)),
            "its last step did not help: no further step this run");
        Assert.True(LagRelief.Warn(true, LagRelief.WillStep("r5apex", soft: false, relief: LagRelief.HalfRate, next: LagRelief.HalfRate, kept: LagRelief.LightEncoder, noFurther: false)),
            "a kept step no lighter than the one recorded with, nothing lighter left");
        Assert.True(!LagRelief.Warn(false, false), "keeping up: nothing to say");
    }

    [Test]
    public static void Behind_is_not_warned_while_a_step_is_coming()
    {
        Assert.True(!LagRelief.Warn(true, LagRelief.WillStep(LagRelief.Desktop, soft: false, relief: 0, next: LagRelief.LightEncoder, kept: 0, noFurther: false)),
            "a lighter step left, the desktop's too: it comes after a minute behind");
        Assert.True(!LagRelief.Warn(true, LagRelief.WillStep("r5apex", soft: false, relief: 0, next: LagRelief.LightEncoder, kept: LagRelief.P1080, noFurther: true)),
            "its kept step is lighter: built at the next rebuild");
        Assert.True(!LagRelief.Warn(true, LagRelief.WillStep("r5apex", soft: false, relief: LagRelief.Fps60, next: LagRelief.P1080, kept: LagRelief.Fps60, noFurther: false)),
            "a step taken, not yet judged: the next may come");
    }

    /// <summary>A step waits for a recording to end (<see cref="LagRelief.RebuildNow"/>): falling behind during one is warned at once.</summary>
    [Test]
    public static void Behind_is_warned_during_a_recording()
    {
        Assert.True(LagRelief.Warn(true, LagRelief.WillStep("r5apex", soft: false, relief: 0, next: LagRelief.LightEncoder, kept: 0, noFurther: false, recording: true)),
            "a lighter step left, none before the recording ends");
        Assert.True(LagRelief.Warn(true, LagRelief.WillStep(LagRelief.Desktop, soft: false, relief: 0, next: LagRelief.LightEncoder, kept: LagRelief.P1080, noFurther: false, recording: true)),
            "a kept lighter step waits for it too");
        Assert.True(!LagRelief.Warn(true, LagRelief.WillStep("r5apex", soft: false, relief: 0, next: LagRelief.LightEncoder, kept: 0, noFurther: false, recording: false)),
            "no recording: the step comes");
    }

    [Test]
    public static void A_save_that_waits_for_a_lagging_encoder_says_so()
    {
        var watch = new SaveWatch();
        watch.Requested(SaveWatch.Request.Started, T0, 0, null);
        Assert.True(watch.Pending, "waiting for the clip");
        Assert.Equal("toast.notSaved.behind", watch.Tick(T0.AddMinutes(5), behind: true), "the recording is behind, not the disk");
        watch.Requested(SaveWatch.Request.Started, T0, 0, null);
        Assert.Equal("toast.notSaved.write", watch.Tick(T0.AddMinutes(5), behind: false), "keeping up: a write that never finished");
        watch.Requested(SaveWatch.Request.Started, T0, 0, null);
        watch.Cancel();
        Assert.True(!watch.Pending && watch.Tick(T0.AddMinutes(5), behind: false) == null, "built again: the old save is not reported later");
    }

    /// <summary>
    /// A step that builds the pipeline again starts the replay empty: with a game in front it waits for the next saved
    /// clip, so the minutes the player may still save are never thrown away (a user saved 2 s after the step: a 2 s clip).
    /// </summary>
    [Test]
    public static void A_lighter_step_that_empties_the_replay_waits_for_a_save_while_a_game_is_in_front()
    {
        Assert.True(!LagRelief.RebuildNow(recording: false, saving: false, gameInReplay: true, savedSince: false), "playing, nothing saved: wait");
        Assert.True(LagRelief.RebuildNow(recording: false, saving: false, gameInReplay: true, savedSince: true), "a clip just saved: now");
        Assert.True(LagRelief.RebuildNow(recording: false, saving: false, gameInReplay: false, savedSince: false), "no game in front: now");
        Assert.True(!LagRelief.RebuildNow(recording: true, saving: false, gameInReplay: false, savedSince: true), "never during a recording");
        Assert.True(!LagRelief.RebuildNow(recording: false, saving: true, gameInReplay: false, savedSince: true), "nor while a clip is written");
    }
}
