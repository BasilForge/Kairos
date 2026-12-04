using Kairos.Settings;

namespace Kairos.Engine;

/// <summary>
/// libobs's frame counters: pictures the graphics thread was late with out of all it rendered (for the whole session: a
/// rebuild does not reset them), and pictures the encoder skipped out of all it was given (each pipeline's own). A late
/// picture comes to the encoder as a repeat it skips too, so the two shares are never added (a log said "246 %").
/// </summary>
public readonly record struct FrameCount(ulong Lagged, ulong Rendered, ulong Skipped, ulong Encoded)
{
    /// <summary>A counter went back: a new pipeline (or libobs) counts from zero.</summary>
    public bool WentBack(FrameCount before) =>
        Lagged < before.Lagged || Rendered < before.Rendered || Skipped < before.Skipped || Encoded < before.Encoded;

    /// <summary>The larger share since <paramref name="before"/>: late pictures, or skipped ones; null with none encoded since.</summary>
    public double? ShareSince(FrameCount before) =>
        Encoded <= before.Encoded ? null : Math.Max(SkippedSince(before), LaggedSince(before));

    /// <summary>Pictures the encoder skipped out of those it was given since <paramref name="before"/> (0 with none).</summary>
    public double SkippedSince(FrameCount before) => Share(Skipped, Encoded, before.Skipped, before.Encoded);

    /// <summary>Pictures rendered late out of all rendered since <paramref name="before"/> (0 with none).</summary>
    public double LaggedSince(FrameCount before) => Share(Lagged, Rendered, before.Lagged, before.Rendered);

    /// <summary>A part out of its whole since the last look, from zero when the whole went back (counted anew).</summary>
    static double Share(ulong part, ulong whole, ulong partWas, ulong wholeWas)
    {
        bool anew = whole < wholeWas;
        ulong frames = whole - (anew ? 0 : wholeWas);
        return frames == 0 ? 0 : (double)(part - (anew ? 0 : Math.Min(partWas, part))) / frames;
    }
}

/// <summary>
/// Whether recording keeps up while it runs, from libobs's frame counters sampled every few seconds: over
/// <paramref name="share"/> of the frames lagged or skipped for <paramref name="windowSeconds"/>. With the defaults
/// (10 % for 20 s) the clip stutters and falls further behind real time each second (libobs encodes every repeat of a
/// late picture), so saves wait minutes: a game taking the graphics card (a user's PC, 2026-10-19: 22-95 % while
/// playing, none without the game). Automatic also steps at 2 % in each 20 s for a minute. Counters that went
/// back (a new pipeline) or a long gap between samples start it again.
/// </summary>
public sealed class LagGuard(double share = 0.10, int windowSeconds = 20)
{
    static readonly TimeSpan MaxGap = TimeSpan.FromSeconds(15);
    readonly TimeSpan _window = TimeSpan.FromSeconds(windowSeconds);
    readonly List<(DateTime At, FrameCount Frames)> _samples = [];
    DateTime? _behindSince;

    /// <summary>The last full window was over the share: a save now waits for a late encoder.</summary>
    public bool Behind { get; private set; }

    /// <summary>
    /// Behind on every sample for <paramref name="span"/>: not a moment (a loading screen, shaders built as a game starts,
    /// which with a 20 s window stay behind some 10 s longer than they last).
    /// </summary>
    public bool BehindFor(DateTime now, TimeSpan span) => _behindSince is { } since && now - since >= span;

    /// <summary>Takes a sample; the share over the last full window when it is over the limit, else null.</summary>
    public double? Add(DateTime now, FrameCount frames)
    {
        // A new pipeline has its own counters; a gap is the PC asleep or the tick held up, whose jump in the counters says nothing.
        if (_samples.Count > 0 && (frames.WentBack(_samples[^1].Frames) || now - _samples[^1].At > MaxGap))
            Reset();
        _samples.Add((now, frames));
        while (_samples.Count > 1 && now - _samples[1].At >= _window)
            _samples.RemoveAt(0);
        var first = _samples[0];
        if (now - first.At < _window || frames.ShareSince(first.Frames) is not { } over)
            return null;
        Behind = over > share;
        _behindSince = Behind ? _behindSince ?? now : null;
        return Behind ? over : null;
    }

    public void Reset()
    {
        _samples.Clear();
        Behind = false;
        _behindSince = null;
    }
}

/// <summary>
/// Recording lighter when it falls behind a game (<see cref="LagGuard"/>), a step after each minute behind, kept for that
/// game only (any other game records as chosen; with no game in front the desktop has its own, <see cref="Desktop"/>) and
/// eased after a quiet day (a week when it came back).
/// One ladder, in the owner's order: what the encoder asks of the card, then the frame rate, then the size, quality last.
/// <list type="number">
/// <item>NVIDIA's encoder without its multipass and adaptive quantization, which NVIDIA runs on the shader cores the game
/// fills (the same kind as the p6 look-ahead that skipped 55-86 % of a user's frames): at the same CQ its gameplay VMAF
/// was as high or higher, the clips about 5 % larger.</item>
/// <item>60 fps at most.</item>
/// <item>30 fps: half the work on the graphics card.</item>
/// <item>1080p at most.</item>
/// <item>Automatic's quality one lighter (a quality chosen by hand is kept).</item>
/// <item>The CPU's encoder (12 threads or more), which needs no time on the graphics card: Medal's own advice. A game's
/// only, never the desktop's (<see cref="Step"/>).</item>
/// </list>
/// The user's settings stay as they are. The REALTIME GPU class, 1.1.1's second step, runs from the start now where the
/// card's hardware scheduling is off (<see cref="GpuPriority"/>).
/// </summary>
public static class LagRelief
{
    /// <summary>
    /// The card's encoder asked for less (kept by every later step): NVIDIA's without the passes it runs on the shader
    /// cores, AMD's and Intel's one speed faster than chosen (<see cref="EncoderCatalog.Settings"/>; no such step at their
    /// fastest, <see cref="EncoderCatalog.LightStepHelps"/>).
    /// </summary>
    public const int LightEncoder = 1;

    /// <summary>60 fps at most.</summary>
    public const int Fps60 = 2;

    /// <summary>1080p at most: before 30 fps, as a clip at 1080p60 looks better in play than one at 1440p30 (the owner's order, 2026-11-21).</summary>
    public const int P1080 = 3;

    /// <summary>30 fps.</summary>
    public const int HalfRate = 4;

    /// <summary>Automatic's quality one lighter (a quality chosen by hand is kept).</summary>
    public const int LighterQuality = 5;

    /// <summary>The step that records on the CPU.</summary>
    public const int Cpu = 6;

    /// <summary>
    /// These step numbers, kept with the steps in hardware.json: 1.1.0 and the first 1.1.1 tests numbered them otherwise
    /// (0 there), 1.1.1 with REALTIME second (1), 1.1.2-1.2 beta with 60 fps and 1080p in one step for the whole PC (2),
    /// then 30 fps before 1080p (3). One more whenever the steps change.
    /// </summary>
    public const int Numbering = 4;

    /// <summary>Automatic's 2 % watch goes no further: it never moves recording onto the CPU.</summary>
    public const int SoftMax = LighterQuality;

    public static bool OnCpu(int relief) => relief >= Cpu;

    /// <summary>How light it can go: the CPU step only with 12 threads or more, and not when the CPU already encodes.</summary>
    public static int Max(int cpuThreads, bool software) => cpuThreads >= 12 && !software ? Cpu : LighterQuality;

    /// <summary>
    /// The first step past <paramref name="relief"/>, up to <paramref name="max"/>, that records lighter than it (the light
    /// encoder is a graphics card's only, <paramref name="lightStep"/>: the CPU's has none; 60 fps changes nothing for a
    /// 60 fps choice, 1080p nothing on a screen of 1080 or less (<paramref name="native"/>), quality nothing for one chosen
    /// by hand); <paramref name="relief"/> when none does.
    /// </summary>
    public static int Next(VideoSettings chosen, int relief, int max, bool lightStep, int native = int.MaxValue)
    {
        for (int next = relief + 1; next <= max; next++)
            if (OnCpu(next) || (next == LightEncoder && lightStep) || Video(chosen, next, native) != Video(chosen, relief, native))
                return next;
        return relief;
    }

    /// <summary>
    /// The step to take: <paramref name="next"/> (<see cref="Next"/>); none when that is the CPU's step for Automatic's 2 %
    /// watch (<paramref name="soft"/>), as no step before it changes anything, nor for the desktop (<paramref name="subject"/>),
    /// whose step a game launched from it records with until its own comes.
    /// </summary>
    public static int Step(int relief, int next, bool soft, string? subject = null) =>
        (soft || subject == Desktop) && next > SoftMax ? relief : next;

    /// <summary>A step helped when the share lost a minute later is at least a quarter lower; else it was the game's last.</summary>
    public static bool Helped(double before, double after) => after <= before * 0.75;

    /// <summary>The desktop's own step, kept beside the games' (a '*' no exe name holds: desktop.exe is a game like any other).</summary>
    public const string Desktop = "*desktop";

    /// <summary>Whether Automatic's 2 % watch steps <paramref name="subject"/>: a game, never the desktop (only falling behind does).</summary>
    public static bool SoftSteps(string subject) => subject != Desktop;

    /// <summary>
    /// Whether a lighter step can still come for <paramref name="subject"/>, what recording falls behind for, on the watch that
    /// sees it (<paramref name="soft"/>, <see cref="SoftSteps"/>): its <paramref name="kept"/> step is lighter than the
    /// <paramref name="relief"/> recorded with (built at the next rebuild), or <paramref name="next"/> is a step it may take
    /// (<see cref="Step"/>) and none of its steps was found not to help this run (<paramref name="noFurther"/>, <see cref="Helped"/>).
    /// None while <paramref name="recording"/>: a step waits for the recording to end (<see cref="RebuildNow"/>).
    /// </summary>
    public static bool WillStep(string subject, bool soft, int relief, int next, int kept, bool noFurther, bool recording = false) =>
        !recording && (!soft || SoftSteps(subject)) && (kept > relief || !noFurther && Step(relief, next, soft, subject) > relief);

    /// <summary>
    /// A game in front (not <paramref name="onDesktop"/>) records with the desktop's step (<paramref name="relief"/>, the
    /// <paramref name="desktop"/>'s) and wants its own, less light: built at once when the game just started, as the replay
    /// holds only desktop time and its launch; else after the next saved clip, as a game's steps.
    /// </summary>
    public static bool DropsDesktopStep(int relief, int wanted, int desktop, bool onDesktop) => !onDesktop && relief == desktop && wanted < relief;

    /// <summary>The Status page warns while recording is behind and no lighter step will come: only the user can help then.</summary>
    public static bool Warn(bool behind, bool willStep) => behind && !willStep;

    /// <summary>
    /// Whether a step that builds the pipeline again, which starts the replay empty, is taken now: never during a
    /// recording or while a clip is written; while the replay may hold a game played only once a clip was saved since, so
    /// the minutes the player may still save are never thrown away (a user saved 2 s after the step and got a 2 s clip);
    /// unless the whole replay is repeats of held pictures (<see cref="NothingToKeep"/>): nothing is thrown away then.
    /// </summary>
    public static bool RebuildNow(bool recording, bool saving, bool gameInReplay, bool savedSince, bool nothingToKeep = false) =>
        !recording && !saving && (nothingToKeep || !gameInReplay || savedSince);

    /// <summary>
    /// Over this share of the frames lost for as long as the replay is long, the replay holds nothing worth keeping (a user's
    /// AV1 at 1440p120 lost 95 % for 22 minutes while its lighter step waited for a save).
    /// </summary>
    public const double NothingToKeep = 0.9;

    /// <summary>
    /// The video settings recorded with at <paramref name="relief"/> (the same object until <see cref="Fps60"/>), for a screen
    /// <paramref name="native"/> tall (Native's height: a smaller screen keeps its own size).
    /// </summary>
    public static VideoSettings Video(VideoSettings chosen, int relief, int native = int.MaxValue) => relief < Fps60 ? chosen : chosen with
    {
        Fps = Math.Min(chosen.Fps, relief >= HalfRate ? 30 : 60),
        Resolution = relief >= P1080 && ResolutionOptions.Height(chosen.Resolution, native) > 1080 ? OutputResolution.P1080 : chosen.Resolution,
        Quality = relief >= LighterQuality && chosen.Auto ? SmartSetup.Lighter(chosen.Quality) : chosen.Quality,
    };
}

/// <summary>
/// Whether pictures still reach the replay (a recorder's watchdog: no packets for a while, start again):
/// libobs counts each encoded picture an output takes (obs_output_get_total_frames), and none for <see cref="StopAfter"/>
/// while it runs means the encoder or the video stopped (NVIDIA's encoder frozen at REALTIME with hardware scheduling and a
/// full graphics card memory, as Sunshine's notes say): every clip would hold one picture over the sound going on.
/// </summary>
public sealed class PictureWatch
{
    public static readonly TimeSpan StopAfter = TimeSpan.FromSeconds(10);

    long? _count;
    DateTime _since, _lastLook;

    /// <summary>
    /// Takes a look at the count of <paramref name="pictures"/> (null: no replay to watch); true while none came for
    /// <see cref="StopAfter"/> (a count that starts again is a new output's: pictures coming). A look that comes over
    /// <see cref="StopAfter"/> after the last one (the PC asleep, the tick held up) is timed anew: nothing was watched.
    /// </summary>
    public bool Stopped(DateTime now, long? pictures)
    {
        bool gap = now - _lastLook > StopAfter;
        _lastLook = now;
        if (pictures != _count || gap)
        {
            (_count, _since) = (pictures, now);
            return false;
        }
        return pictures != null && now - _since >= StopAfter;
    }

    /// <summary>Watched anew from the next look: the pipeline was built again.</summary>
    public void Reset() => _count = null;
}
