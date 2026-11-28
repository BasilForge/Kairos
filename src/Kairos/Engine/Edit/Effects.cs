using System.Globalization;
using System.Text;
using System.Windows;

namespace Kairos.Engine.Edit;

/// <summary>What an effect does to the clip's picture while it lasts.</summary>
public enum EffectKind { Shake, Flash, ZoomPunch, Glitch, RgbSplit, Vignette, MotionBlur, OldFilm, Glow, Vhs }

/// <summary>
/// One effect on one picture, for the graphics card's preview: what moves is already worked out for the picture's moment.
/// </summary>
/// <param name="A">A flash's added light (0..1); red's shift to the right, of the width (a split, a glitch, a tape).</param>
/// <param name="B">Blue's shift; a motion blur's source moment (a jump in time starts its trail again).</param>
public sealed record EffectStep(EffectKind Kind, double Strength, double A = 0, double B = 0);

/// <summary>
/// Each effect described once, for its three readers: the saved clip's filter text (what moves is an expression of the
/// source's time, or timed commands), a single picture's filter text (the same with that moment's numbers, for the
/// preview without a graphics card) and the numbers themselves (for the graphics card's preview). Everything that moves
/// is a function of the source's time alone, so every run and every reader gets the same picture.
/// </summary>
public static class Effects
{
    public const double MaxStrength = 2, MinSpeed = 0.25, MaxSpeed = 4;

    /// <summary>A shake goes this far from its place (of the picture's side) at full strength.</summary>
    const double ShakeReach = 0.012;

    /// <summary>A zoom punch goes this much closer at full strength.</summary>
    const double PunchDepth = 0.35;

    /// <summary>A flash adds this much light at its start, at full strength (1: all of it).</summary>
    const double FlashLevel = 0.8;

    /// <summary>How far red and blue go apart (of the width) at full strength: a split, a glitch's widest jump, a tape's.</summary>
    const double SplitShift = 0.006, GlitchShift = 0.03, VhsShift = 0.004;

    /// <summary>A glitch holds each jump for a twelfth of a second at speed 1, and is calm for this share of them.</summary>
    const double GlitchSteps = 12, GlitchCalm = 0.45;

    /// <summary>A shake comes in and goes out over this long, so the picture does not jump at its ends.</summary>
    const double EdgeSeconds = 0.12;

    /// <summary>It moves the area the picture shows (as a part's zoom does) and has no filter of its own.</summary>
    public static bool Moves(EffectKind kind) => kind is EffectKind.Shake or EffectKind.ZoomPunch;

    /// <summary>The effects that are seen (their tracks' eyes open), the bottom track's first: the order they apply in.</summary>
    public static IReadOnlyList<EffectItem> Shown(EditProject p) => p.Items.Any(i => i is EffectItem)
        ? [.. Tracks.InDrawOrder(p).OfType<EffectItem>().Where(e => e.End > e.Start && Tracks.Shown(p, e))]
        : [];

    /// <summary>Those on at a source moment.</summary>
    public static IReadOnlyList<EffectItem> At(EditProject p, double source) => [.. Shown(p).Where(e => In(e, source))];

    static bool In(EffectItem e, double source) => source >= e.Start && source <= e.End;

    static double Strength(EffectItem e) => Math.Clamp(e.Strength, 0, MaxStrength);

    static double Speed(EffectItem e) => Math.Clamp(e.Speed, MinSpeed, MaxSpeed);

    /// <summary>How far through it a moment is, 0..1.</summary>
    static double Along(EffectItem e, double source) => Math.Clamp((source - e.Start) / (e.End - e.Start), 0, 1);

    /// <summary>0 at its ends, 1 from <see cref="EdgeSeconds"/> inside them.</summary>
    static double Edge(EffectItem e, double source)
    {
        double ramp = Math.Min(EdgeSeconds, (e.End - e.Start) / 2);
        return ramp <= 0 ? 1 : Math.Clamp(Math.Min(source - e.Start, e.End - source) / ramp, 0, 1);
    }

    /// <summary>How far a shake has the picture off its place at a source moment, of its width and of its height.</summary>
    public static (double X, double Y) ShakeAt(EffectItem e, double source)
    {
        if (e.Kind != EffectKind.Shake || !In(e, source))
            return (0, 0);
        double reach = ShakeReach * Strength(e) * Edge(e, source), turn = (source - e.Start) * Speed(e) * Math.Tau;
        // Two waves each way that never line up: it reads as a hand's shake, and is the same on every run.
        return (reach * (Math.Sin(7.3 * turn) + 0.6 * Math.Sin(12.1 * turn + 1.7)) / 1.6,
            reach * (Math.Sin(8.9 * turn + 0.9) + 0.6 * Math.Sin(13.7 * turn + 2.3)) / 1.6);
    }

    /// <summary>
    /// The area of the picture a shake or a zoom punch shows at a source moment (0..1 of what is under it; the whole of it
    /// for the other kinds and outside its time): a shake's is a little inside the picture and off its middle by
    /// <see cref="ShakeAt"/>, a punch's goes in fast over its first fifth and eases back out.
    /// </summary>
    public static Rect ZoomAt(EffectItem e, double source)
    {
        if (!In(e, source))
            return VideoZoom.Full;
        if (e.Kind == EffectKind.Shake)
        {
            double margin = ShakeReach * Strength(e) * Edge(e, source);
            var (x, y) = ShakeAt(e, source);
            return new Rect(margin + x, margin + y, 1 - 2 * margin, 1 - 2 * margin);
        }
        if (e.Kind != EffectKind.ZoomPunch)
            return VideoZoom.Full;
        double size = 1 / (1 + PunchDepth * Strength(e) * Punch(Along(e, source)));
        return new Rect((1 - size) / 2, (1 - size) / 2, size, size);
    }

    /// <summary>A punch's way: all the way in by a fifth of its time, then smoothly back.</summary>
    static double Punch(double along)
    {
        const double peak = 0.2;
        if (along < peak)
            return 1 - Math.Pow(1 - along / peak, 2);
        double back = (along - peak) / (1 - peak);
        return 1 - back * back * (3 - 2 * back);
    }

    /// <summary>How much light a flash adds at a source moment (0..1 of the whole range): most at its start, none by its end.</summary>
    public static double FlashAt(EffectItem e, double source) => e.Kind == EffectKind.Flash && In(e, source)
        ? Math.Min(1, FlashLevel * Strength(e) * Math.Pow(1 - Along(e, source), 2))
        : 0;

    /// <summary>
    /// How far red and blue are moved to the right at a source moment, of the picture's width: steady for a colour split
    /// and a tape, a jump held for a step at a time for a glitch.
    /// </summary>
    public static (double R, double B) ShiftAt(EffectItem e, double source)
    {
        if (!In(e, source))
            return (0, 0);
        return e.Kind switch
        {
            EffectKind.RgbSplit => (SplitShift * Strength(e), -SplitShift * Strength(e)),
            EffectKind.Vhs => (VhsShift * Strength(e), -VhsShift * Strength(e)),
            EffectKind.Glitch => GlitchStep(e, (int)Math.Floor((source - e.Start) * GlitchSteps * Speed(e))),
            _ => (0, 0),
        };
    }

    /// <summary>A glitch's jump in one of its steps: often none, else some way left or right, by the step's number alone.</summary>
    static (double R, double B) GlitchStep(EffectItem e, int step)
    {
        double roll = Roll(step);
        if (roll < GlitchCalm)
            return (0, 0);
        double reach = GlitchShift * Strength(e) * (roll - GlitchCalm) / (1 - GlitchCalm) * (Roll(step + 7919) < 0.5 ? -1 : 1);
        return (reach, -reach * 0.7);
    }

    /// <summary>A number 0..1 that looks random and is always the same for the same <paramref name="n"/>.</summary>
    static double Roll(int n)
    {
        unchecked
        {
            uint x = (uint)n * 2654435761u;
            x ^= x >> 15;
            x *= 2246822519u;
            x ^= x >> 13;
            return (x & 0xFFFFFF) / (double)0x1000000;
        }
    }

    // What does not move, by strength alone: the filter text and the graphics card's steps both read these.

    /// <summary>A shift in whole pixels of a picture that wide (the filter takes no more than 255).</summary>
    internal static int ShiftPixels(double share, int width) => Math.Clamp((int)Math.Round(share * width), -255, 255);

    /// <summary>How far the corners darken (the angle FFmpeg's vignette takes): by its strength, an old film's a steady one.</summary>
    internal static double VignetteAngle(EffectKind kind, double strength) => kind == EffectKind.OldFilm ? 0.5 : 0.35 + 0.4 * strength;

    /// <summary>How many pictures a motion blur mixes: the newest strongest, each one before it a step weaker.</summary>
    internal static int BlurFrames(double strength) => Math.Clamp((int)Math.Round(1 + 2 * strength), 2, 6);

    /// <summary>Grain, in levels of 255 from the darkest to the lightest speck: an old film's, a tape's.</summary>
    internal static int Noise(EffectKind kind, double strength) => Math.Clamp((int)Math.Round((kind == EffectKind.Vhs ? 10 : 8) * strength), 1, 40);

    /// <summary>An old film's brown tint as a colour matrix (red's, green's and blue's rows), mixed in by its strength.</summary>
    internal static double[] Sepia(double strength)
    {
        double mix = Math.Min(1, 0.8 * strength);
        double[] brown = [0.393, 0.769, 0.189, 0.349, 0.686, 0.168, 0.272, 0.534, 0.131];
        return [.. brown.Select((value, i) => Math.Round((i % 4 == 0 ? 1 - mix : 0) + value * mix, 6))];
    }

    /// <summary>A glow's soft copy: how soft (a Gaussian's sigma in pixels of a picture that high) and how much of it is screened on.</summary>
    internal static double GlowSigma(int height) => Math.Max(2, 0.014 * height);

    internal static double GlowOpacity(double strength) => Math.Min(1, 0.5 * strength);

    /// <summary>A tape's dark lines on a picture that high: one every so many rows, so many rows thick, and how dark.</summary>
    internal static (int Rows, int Thick) Lines(int height)
    {
        int rows = Math.Max(3, (int)Math.Round(height / 135.0));
        return (rows, Math.Max(1, rows / 3));
    }

    internal static double LineShade(double strength) => Math.Min(0.6, 0.3 * strength);

    /// <summary>
    /// The effect as filter text, one chain from the picture to the picture; null for the kinds that move the zoomed
    /// area instead (<see cref="Moves"/>) and for one with no strength or no time. Without <paramref name="at"/>: for the
    /// saved clip, on while <paramref name="enable"/> holds (by default its own time) and moving by the source's clock.
    /// With it: for one picture at that source moment, always on, the moving values as numbers.
    /// </summary>
    public static string? Filter(EffectItem e, int width, int height, string? enable = null, double? at = null)
    {
        double strength = Strength(e);
        if (Moves(e.Kind) || strength <= 0 || e.End <= e.Start)
            return null;
        string on = at == null ? $":enable='{enable ?? $"between(t,{N(e.Start)},{N(e.End)})"}'" : "";
        string id = "fx" + e.Id.ToString("N"); // labels and names of its own, whatever else is in the graph
        string Split((double R, double B) shift, string name = "rgbashift") => $"{name}=rh={ShiftPixels(shift.R, width)}:bh={ShiftPixels(shift.B, width)}{on}";
        string Vignette() => $"vignette=angle={N(VignetteAngle(e.Kind, strength))}{on}";
        string Grain() => $"noise=alls={Noise(e.Kind, strength)}:allf=t{on}";
        switch (e.Kind)
        {
            case EffectKind.Flash:
                string level = at is { } moment ? N(FlashAt(e, moment))
                    : $"'min(1,{N(FlashLevel * strength)}*pow(1-clip((t-{N(e.Start)})/{N(e.End - e.Start)},0,1),2))'";
                return $"eq=brightness={level}:eval=frame{on}";
            case EffectKind.RgbSplit:
                return Split(ShiftAt(e, e.Start));
            case EffectKind.Glitch:
                if (at is { } now)
                    return Split(ShiftAt(e, now));
                // The filter's shifts take no expression: each step's are sent as it is entered (so a jump back in time is right too).
                var steps = new StringBuilder();
                double step = 1 / (GlitchSteps * Speed(e));
                for (int k = 0; k <= (int)Math.Ceiling((e.End - e.Start) / step); k++)
                {
                    var (red, blue) = GlitchStep(e, k);
                    steps.Append(CultureInfo.InvariantCulture, $"{N(e.Start + k * step)}-{N(e.Start + (k + 1) * step)} rgbashift@{id} rh {ShiftPixels(red, width)},rgbashift@{id} bh {ShiftPixels(blue, width)};");
                }
                return $"sendcmd=c='{steps}'," + Split((0, 0), $"rgbashift@{id}");
            case EffectKind.Vignette:
                return Vignette();
            case EffectKind.MotionBlur:
                int frames = BlurFrames(strength);
                string mix = $"tmix=frames={frames}:weights='{string.Join(" ", Enumerable.Range(1, frames))}'";
                // tmix holds pictures back (switched off it still does: the whole clip would come late and lose its last
                // pictures), so in the saved clip it runs beside the picture and is laid over it only in its time.
                // shortcut: it mixes every picture of the clip, not only its own seconds; a trim before it could make overlay
                // hold pictures back, so try that on a long clip (memory and speed) before changing it.
                return at != null ? mix : $"split[{id}a][{id}b];[{id}b]{mix}[{id}c];[{id}a][{id}c]overlay=format=auto:eof_action=pass{on}";
            case EffectKind.OldFilm:
                // Grain first, so the brown tint colours it too.
                var m = Sepia(strength).Select(N).ToArray();
                return $"{Grain()},colorchannelmixer={m[0]}:{m[1]}:{m[2]}:0:{m[3]}:{m[4]}:{m[5]}:0:{m[6]}:{m[7]}:{m[8]}{on},{Vignette()}";
            case EffectKind.Glow:
                // The picture screened with a soft copy of itself, in RGB (screening colour planes would tint it).
                return $"format=gbrp,split[{id}a][{id}b];[{id}b]gblur=sigma={N(GlowSigma(height))}{on}[{id}c];"
                    + $"[{id}a][{id}c]blend=all_mode=screen:all_opacity={N(GlowOpacity(strength))}{on}";
            case EffectKind.Vhs:
                // Colours apart, tape noise, and a dark line every few rows (the grid's upright lines are kept off the picture).
                var (rows, thick) = Lines(height);
                return $"{Split(ShiftAt(e, e.Start))},{Grain()},drawgrid=x=-{thick}:y=0:w=iw+{2 * thick}:h={rows}:t={thick}:c=black@{N(LineShade(strength))}{on}";
            default:
                return null;
        }
    }

    /// <summary>
    /// The effects on at a source moment as steps for the graphics card, bottom track first, what moves already worked out
    /// for that moment. Those that move the zoomed area are not steps (the picture's area carries them).
    /// </summary>
    public static IReadOnlyList<EffectStep> Steps(EditProject p, double source)
    {
        var on = At(p, source);
        if (on.Count == 0)
            return [];
        var steps = new List<EffectStep>();
        foreach (var e in on)
        {
            double strength = Strength(e);
            if (Moves(e.Kind) || strength <= 0)
                continue;
            var (red, blue) = ShiftAt(e, source);
            steps.Add(e.Kind switch
            {
                EffectKind.Flash => new EffectStep(e.Kind, strength, FlashAt(e, source)),
                EffectKind.MotionBlur => new EffectStep(e.Kind, strength, B: source),
                _ => new EffectStep(e.Kind, strength, red, blue),
            });
        }
        return steps;
    }

    /// <summary>
    /// The effects on at a source moment as one filter for a single picture (null: none), bottom track first: what the
    /// preview without a graphics card runs on each picture, after its look and its blurred boxes.
    /// </summary>
    public static string? StillFilter(EditProject p, double source, int width, int height)
    {
        var texts = At(p, source).Select(e => Filter(e, width, height, at: source)).Where(text => text != null).ToList();
        return texts.Count == 0 ? null : string.Join(",", texts);
    }

    static string N(double value) => Math.Round(value, 6).ToString("0.######", CultureInfo.InvariantCulture);
}
