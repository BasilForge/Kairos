using System.Globalization;

namespace Kairos.Engine.Gpu;

/// <summary>One step of a look on the card, with its values (what <see cref="PictureRenderer"/> gives its shader).</summary>
public abstract record LookStep;
public sealed record EqStep(float Brightness, float Contrast, float Saturation) : LookStep;
public sealed record BalanceStep(float[] Shadows, float[] Midtones, float[] Highlights) : LookStep;
public sealed record CurveStep(float[] Table) : LookStep;
public sealed record UnsharpStep(float Amount) : LookStep;
public sealed record GrainStep(float Strength) : LookStep;

/// <summary>
/// A colour look's FFmpeg text read as steps. The text stays the only description of a look, so the preview on the card and the
/// export cannot drift apart by someone changing one and not the other. A filter it does not know: null, and that look runs on the processor.
/// </summary>
public static class GpuLook
{
    public static IReadOnlyList<LookStep>? Parse(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return [];
        var steps = new List<LookStep>();
        foreach (string filter in SplitOutsideQuotes(text, ','))
        {
            int eq = filter.IndexOf('=');
            string name = eq < 0 ? filter : filter[..eq], args = eq < 0 ? "" : filter[(eq + 1)..];
            LookStep? step = name switch
            {
                "eq" => Equaliser(Values(args)),
                "colorbalance" => Balance(Values(args)),
                "hue" => new EqStep(0, 1, Get(Values(args), "s", 1)),
                "curves" => Curve(args),
                "unsharp" => args.Split(':') is { Length: >= 3 } u ? new UnsharpStep(Number(u[2])) : null,
                "noise" => new GrainStep(Get(Values(args), "alls", 0) / 255f),
                _ => null,
            };
            if (step == null)
                return null;
            steps.Add(step);
        }
        return steps;
    }

    static EqStep Equaliser(Dictionary<string, string> v) => new(Get(v, "brightness", 0), Get(v, "contrast", 1), Get(v, "saturation", 1));

    static BalanceStep Balance(Dictionary<string, string> v)
    {
        float[] Band(char band) => [Get(v, "r" + band, 0), Get(v, "g" + band, 0), Get(v, "b" + band, 0)];
        return new BalanceStep(Band('s'), Band('m'), Band('h'));
    }

    static CurveStep? Curve(string args)
    {
        const string all = "all=";
        if (!args.StartsWith(all, StringComparison.Ordinal))
            return null;
        var points = args[all.Length..].Trim('\'').Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('/')).Select(p => (X: (double)Number(p[0]), Y: (double)Number(p[1]))).ToArray();
        return points.Length < 2 ? null : new CurveStep(SplineTable(points));
    }

    /// <summary>A natural cubic spline through the points, as 256 values (FFmpeg's curves), each within 0..1.</summary>
    internal static float[] SplineTable(IReadOnlyList<(double X, double Y)> p)
    {
        int n = p.Count;
        var second = new double[n];
        var c = new double[n];
        var d = new double[n];
        for (int i = 1; i < n - 1; i++)
        {
            double h0 = p[i].X - p[i - 1].X, h1 = p[i + 1].X - p[i].X;
            double m = 2 * (h0 + h1) - h0 * c[i - 1];
            c[i] = h1 / m;
            d[i] = (6 * ((p[i + 1].Y - p[i].Y) / h1 - (p[i].Y - p[i - 1].Y) / h0) - h0 * d[i - 1]) / m;
        }
        for (int i = n - 2; i > 0; i--)
            second[i] = d[i] - c[i] * second[i + 1];
        var table = new float[256];
        for (int t = 0; t < 256; t++)
        {
            double x = t / 255.0;
            if (x <= p[0].X)
            {
                table[t] = (float)Math.Clamp(p[0].Y, 0, 1);
                continue;
            }
            if (x >= p[n - 1].X)
            {
                table[t] = (float)Math.Clamp(p[n - 1].Y, 0, 1);
                continue;
            }
            int k = 0;
            while (x > p[k + 1].X)
                k++;
            double h = p[k + 1].X - p[k].X, a = (p[k + 1].X - x) / h, b = (x - p[k].X) / h;
            double y = a * p[k].Y + b * p[k + 1].Y + ((a * a * a - a) * second[k] + (b * b * b - b) * second[k + 1]) * h * h / 6;
            table[t] = (float)Math.Clamp(y, 0, 1);
        }
        return table;
    }

    static Dictionary<string, string> Values(string args)
    {
        var values = new Dictionary<string, string>();
        foreach (string pair in args.Split(':'))
        {
            int eq = pair.IndexOf('=');
            if (eq > 0)
                values[pair[..eq]] = pair[(eq + 1)..];
        }
        return values;
    }

    static float Get(Dictionary<string, string> v, string key, float fallback) => v.TryGetValue(key, out string? text) ? Number(text) : fallback;

    static float Number(string text) => float.Parse(text, CultureInfo.InvariantCulture);

    static IEnumerable<string> SplitOutsideQuotes(string text, char by)
    {
        int start = 0;
        bool quoted = false;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\'')
                quoted = !quoted;
            else if (text[i] == by && !quoted)
            {
                yield return text[start..i];
                start = i + 1;
            }
        }
        yield return text[start..];
    }
}
