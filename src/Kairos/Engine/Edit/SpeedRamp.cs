using System.Globalization;

namespace Kairos.Engine.Edit;

/// <summary>
/// A part whose speed eases from <paramref name="Before"/> to its own <paramref name="Speed"/> over its first
/// <paramref name="RampIn"/> seconds of the edit, and from <paramref name="Speed"/> to <paramref name="After"/> over its last
/// <paramref name="RampOut"/> (a speed straight in edit time), <paramref name="Length"/> source seconds long. Positions are
/// seconds into the part: source (<c>x</c>) or edit (<c>t</c>).
/// </summary>
public sealed record SpeedRamp(double Before, double Speed, double After, double RampIn, double RampOut, double Length)
{
    /// <summary>How long a ramp takes in the edit, at most.</summary>
    public const double Seconds = 0.5;

    /// <summary>The source seconds each ramp takes (the mean of its two speeds over its time).</summary>
    double In => RampIn * (Before + Speed) / 2;

    double Out => RampOut * (Speed + After) / 2;

    /// <summary>Where the ramp out starts, in source seconds into the part.</summary>
    double OutStart => Length - Out;

    /// <summary>How long the part plays in the edit.</summary>
    public double OutputLength => RampIn + RampOut + (Length - In - Out) / Speed;

    /// <summary>Edit seconds into the part when source second <paramref name="x"/> into it plays (straight past its ends).</summary>
    public double OutputAt(double x)
    {
        if (x <= 0)
            return x / (RampIn > 0 ? Before : Speed);
        if (x < In)
            return Solve(Before, Speed, RampIn, x);
        if (x <= OutStart)
            return RampIn + (x - In) / Speed;
        double mid = RampIn + (OutStart - In) / Speed;
        if (x < Length)
            return mid + Solve(Speed, After, RampOut, x - OutStart);
        return OutputLength + (x - Length) / (RampOut > 0 ? After : Speed);
    }

    /// <summary>The source second into the part that plays at edit second <paramref name="t"/> into it.</summary>
    public double SourceAt(double t)
    {
        if (t <= 0)
            return t * (RampIn > 0 ? Before : Speed);
        if (t < RampIn)
            return Before * t + (Speed - Before) * t * t / (2 * RampIn);
        double mid = OutputLength - RampOut;
        if (t <= mid)
            return In + (t - RampIn) * Speed;
        if (t < OutputLength)
        {
            double u = t - mid;
            return OutStart + Speed * u + (After - Speed) * u * u / (2 * RampOut);
        }
        return Length + (t - OutputLength) * (RampOut > 0 ? After : Speed);
    }

    /// <summary>How fast the part plays at source second <paramref name="x"/> into it.</summary>
    public double RateAt(double x)
    {
        if (x < In)
            return Before + (Speed - Before) * OutputAt(x) / RampIn;
        if (x <= OutStart || RampOut <= 0)
            return Speed;
        double u = OutputAt(Math.Min(x, Length)) - (OutputLength - RampOut);
        return Speed + (After - Speed) * u / RampOut;
    }

    /// <summary>The edit seconds a ramp takes to cover x source seconds: k t² + a t = x, speed going from a to b in r.</summary>
    static double Solve(double a, double b, double r, double x)
    {
        double k = (b - a) / (2 * r);
        return Math.Abs(k) < 1e-12 ? x / a : (-a + Math.Sqrt(Math.Max(0, a * a + 4 * k * x))) / (2 * k);
    }

    /// <summary>The same curve as an FFmpeg expression for setpts: edit seconds from X, the source seconds into the part.</summary>
    public string SetPts(string x)
    {
        string Ease(double a, double b, double r, string at)
        {
            double k = (b - a) / (2 * r);
            return Math.Abs(k) < 1e-12 ? $"({at})/{N(a)}" : $"(sqrt(max(0,{N(a * a)}+{N(4 * k)}*({at})))-{N(a)})/{N(2 * k)}";
        }
        string middle = $"{N(RampIn)}+(({x})-{N(In)})/{N(Speed)}";
        string end = RampOut > 0 ? $"{N(RampIn + (OutStart - In) / Speed)}+{Ease(Speed, After, RampOut, $"({x})-{N(OutStart)}")}" : middle;
        string start = RampIn > 0 ? Ease(Before, Speed, RampIn, x) : middle;
        return $"if(lt({x},{N(In)}),{start},if(lt({x},{N(OutStart)}),{middle},{end}))";
    }

    /// <summary>How much of the edit each sound step inside a ramp takes, at most.</summary>
    public const double TempoStep = 0.1;

    /// <summary>
    /// Source seconds each step's tempo also reads before and after its own stretch, and then leaves out: atempo loses a
    /// little at the start and the end of what it is given, so each step's own sound comes whole from the middle.
    /// </summary>
    public const double StepOverlap = 0.1;

    /// <summary>
    /// The part's sound as steps of one speed each, source seconds into the part: the ramps in steps of about
    /// <see cref="TempoStep"/> of the edit (each at the mean speed of its stretch of the curve, so each lasts exactly as its
    /// pictures), the rest at the part's speed. FFmpeg's atempo drops sound whenever its tempo is changed while it runs, so
    /// each step is a tempo of its own.
    /// </summary>
    public IReadOnlyList<(double From, double To, double Rate)> Steps()
    {
        var steps = new List<(double From, double To, double Rate)>();
        void Ease(double start, double length)
        {
            int count = Math.Max(1, (int)Math.Ceiling(length / TempoStep - 1e-9));
            for (int j = 0; j < count; j++)
            {
                double a = start + length * j / count, b = start + length * (j + 1) / count, xa = SourceAt(a), xb = SourceAt(b);
                steps.Add((xa, xb, (xb - xa) / (b - a)));
            }
        }
        if (RampIn > 0)
            Ease(0, RampIn);
        if (OutStart - In > 1e-9)
            steps.Add((In, OutStart, Speed));
        if (RampOut > 0)
            Ease(OutputLength - RampOut, RampOut);
        return steps;
    }

    /// <summary>
    /// Part <paramref name="part"/>'s ramp between the parts beside it, or null when it has none: only a part marked to ramp
    /// that plays forward eases, and only across a plain cut (no transition) to a forward part at another speed (a still or
    /// backwards one counts as its own speed). At a cut between two marked parts only the later eases in, so no cut eases
    /// twice and the speed never jumps. Each ramp takes <see cref="Seconds"/>, less in a short part (its ramps never take
    /// more than 80 % of it).
    /// </summary>
    public static SpeedRamp? For(ClipSpan part, ClipSpan? before, ClipSpan? after)
    {
        if (!part.Ramp || !Forward(part))
            return null;
        double v = part.Speed;
        bool rampIn = before != null && Forward(before) && before.Transition == TransitionKind.None && Math.Abs(before.Speed - v) > 1e-9;
        bool rampOut = after != null && Forward(after) && part.Transition == TransitionKind.None && Math.Abs(after.Speed - v) > 1e-9
            && !after.Ramp; // a marked part after it eases in itself
        if (!rampIn && !rampOut)
            return null;
        double a = rampIn ? before!.Speed : v, b = rampOut ? after!.Speed : v;
        double longest = Math.Min(Seconds, 0.4 * part.Length / v);
        double r1 = rampIn ? longest : 0, r2 = rampOut ? longest : 0;
        double used = r1 * (a + v) / 2 + r2 * (v + b) / 2;
        if (used > 0.8 * part.Length)
        {
            double scale = 0.8 * part.Length / used;
            (r1, r2) = (r1 * scale, r2 * scale);
        }
        return new SpeedRamp(a, v, b, r1, r2, part.Length);
    }

    static bool Forward(ClipSpan k) => k.Hold == 0 && !k.Reversed;

    static string N(double value) => Math.Round(value, 6).ToString("0.######", CultureInfo.InvariantCulture);
}
