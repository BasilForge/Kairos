using System.Text;
using System.Windows;

namespace Kairos.Engine.Edit;

/// <summary>
/// An item's pose over time as FFmpeg expression text: the saved clip computes, picture by picture, what
/// <see cref="EditItem.PoseAt"/> computes for the preview, from the same keys and the same formulas. Nothing here is
/// sent to the graph while it runs: the text alone says where the item is at every moment.
/// </summary>
public static class PoseExpr
{
    static string N(double value) => Eases.Number(value);

    /// <summary>A number that may follow an operator (a negative one in brackets).</summary>
    static string P(double value) => value < 0 ? $"({N(value)})" : N(value);

    static bool Keyed(EditItem item, KeyProp prop) => item.Keys.Any(k => k.Prop == prop);

    /// <summary>A coming in or going out that fades the text (a typed one shows its letters whole).</summary>
    public static bool Fades(TextMotion motion) => motion is not (TextMotion.None or TextMotion.Type);

    /// <summary>
    /// The item is placed, sized, turned and faded by the graph (its picture is drawn once, about its middle): it has keys,
    /// or a coming or going the older chain does not know. Anything else keeps the chain it always had.
    /// </summary>
    public static bool InGraph(EditItem item) =>
        item.Keys.Count > 0 || item is TextItem { In: TextMotion.Pop or TextMotion.Bounce } or TextItem { Out: TextMotion.Pop or TextMotion.Bounce };

    /// <summary>What of its pose is drawn into its picture: its own size, turn and opacity where no key sets them.</summary>
    public static Pose Baked(EditItem item) => new(0, 0,
        Keyed(item, KeyProp.Scale) ? item.Keys.Where(k => k.Prop == KeyProp.Scale).Max(k => k.A) : item.Scale,
        Keyed(item, KeyProp.Rotation) ? 0 : item.Rotation,
        Keyed(item, KeyProp.Opacity) ? 1 : item.Opacity);

    /// <summary>The middle an item is sized and turned about, as shares of the picture.</summary>
    public static Point Middle(EditItem item)
    {
        switch (item)
        {
            case TextItem text:
                return Centre(text.Box);
            case ImageItem image:
                return Centre(image.Box);
            case VideoItem video:
                return Centre(video.Box);
            case BlurItem blur:
                return Centre(blur.Box);
            case ShapeItem shape:
                return new Point((shape.From.X + shape.To.X) / 2, (shape.From.Y + shape.To.Y) / 2);
            case StrokeItem { AllPoints: var points } when points.Any():
                return new Point((points.Min(p => p.X) + points.Max(p => p.X)) / 2, (points.Min(p => p.Y) + points.Max(p => p.Y)) / 2);
            default:
                return new Point(0.5, 0.5);
        }
        static Point Centre(Rect box) => new(box.X + box.Width / 2, box.Y + box.Height / 2);
    }

    /// <summary>
    /// A property's value by its keys (part 0: <see cref="PoseKey.A"/>, 1: <see cref="PoseKey.B"/>) as an expression of
    /// <paramref name="time"/> (source seconds): one <c>if(lt(t,…),…)</c> for each pair of keys, held before the first and
    /// after the last; the item's own value where the property has no key.
    /// </summary>
    public static string Value(EditItem item, KeyProp prop, int part, string time)
    {
        var keys = item.Keys.Where(k => k.Prop == prop).ToList();
        if (keys.Count == 0)
            return N(prop switch { KeyProp.Scale => item.Scale, KeyProp.Rotation => item.Rotation, KeyProp.Opacity => item.Opacity, _ => 0 });
        double Of(PoseKey key) => part == 0 ? key.A : key.B;
        string value = N(Of(keys[^1]));
        for (int i = keys.Count - 2; i >= 0; i--)
        {
            double from = item.Start + keys[i].At, to = item.Start + keys[i + 1].At;
            if (to - from < 1e-6)
                continue; // two keys at one moment (a draft made by hand): the later one's value from there on
            string along = Eases.Expr(keys[i].Ease, $"clip(({time}-{N(from)})/{N(to - from)},0,1)");
            string between = Of(keys[i]) == Of(keys[i + 1]) ? N(Of(keys[i])) : $"{N(Of(keys[i]))}+{P(Of(keys[i + 1]) - Of(keys[i]))}*{along}";
            value = $"if(lt({time},{N(to)}),{between},{value})";
        }
        return value;
    }

    /// <summary>
    /// The item's opacity keys as a <c>sendcmd</c> filter that sets <paramref name="target"/>'s <c>aa</c> on every picture
    /// (no filter takes an expression for a layer's opacity): one interval for each pair of keys, <c>TI</c> being how far
    /// through it the picture is. No comma is written: one would end the command.
    /// </summary>
    public static string Sendcmd(EditItem item, string target)
    {
        var keys = item.Keys.Where(k => k.Prop == KeyProp.Opacity).ToList();
        var spans = new List<string>();
        void Span(double from, double to, string value)
        {
            if (to - from > 1e-6)
                spans.Add($"{N(from)}-{N(to)} [expr] {target} aa {value}");
        }
        Span(0, item.Start + keys[0].At, N(keys[0].A));
        for (int i = 0; i + 1 < keys.Count; i++)
            Span(item.Start + keys[i].At, item.Start + keys[i + 1].At,
                keys[i].A == keys[i + 1].A ? N(keys[i].A) : $"{N(keys[i].A)}+{P(keys[i + 1].A - keys[i].A)}*{Eases.Expr(keys[i].Ease, "TI")}");
        Span(item.Start + keys[^1].At, Math.Max(item.End, item.Start + keys[^1].At) + 1, N(keys[^1].A));
        return $"sendcmd=c='{string.Join(";", spans)}'";
    }

    /// <summary>How far in a text has come (0..1) and how far out it has gone, as expressions of <paramref name="time"/>.</summary>
    static (string Coming, string Going) Along(TextItem text, string time)
    {
        double arrive = text.MotionSpan(text.In), leave = text.MotionSpan(text.Out);
        return ($"clip(({time}-{N(text.Start)})/{N(arrive)},0,1)", $"clip(({time}-{N(text.End - leave)})/{N(leave)},0,1)");
    }

    /// <summary>
    /// How far the item is from its place (part 0: right, as a share of the width; 1: down, of the height) as an expression
    /// of <paramref name="time"/>: its keys and a text's coming and going; null when it never leaves its place.
    /// </summary>
    public static string? Offset(EditItem item, int part, string time)
    {
        var sum = new StringBuilder();
        if (Keyed(item, KeyProp.Position))
            sum.Append('(').Append(Value(item, KeyProp.Position, part, time)).Append(')');
        if (item is TextItem text && text.MotionSpan(TextMotion.Fade) > 0)
        {
            var (coming, going) = Along(text, time);
            string travel = N(TextItem.MotionTravel);
            sum.Append((part, text.In) switch
            {
                (0, TextMotion.Side) or (1, TextMotion.Rise) => $"+{travel}*(1-{coming})",
                (1, TextMotion.Bounce) => $"-{travel}*(1-{coming})*abs(cos(2.5*PI*{coming}))",
                _ => "",
            });
            sum.Append((part, text.Out) switch
            {
                (0, TextMotion.Side) or (1, TextMotion.Rise) => $"-{travel}*{going}",
                (1, TextMotion.Bounce) => $"+{travel}*{going}*{going}",
                _ => "",
            });
        }
        return sum.Length == 0 ? null : sum.ToString();
    }

    /// <summary>
    /// What its picture, drawn at <paramref name="drawn"/> times its size, is sized by at a moment, as an expression of
    /// <paramref name="time"/>: its keys or own size, and a Pop's growing and shrinking; null when it stays as drawn.
    /// </summary>
    public static string? Factor(EditItem item, double drawn, string time)
    {
        var product = new List<string>();
        if (Keyed(item, KeyProp.Scale))
            product.Add($"({Value(item, KeyProp.Scale, 0, time)})/{N(drawn)}");
        else if (Math.Abs(item.Scale - drawn) > 1e-9)
            product.Add(N(item.Scale / drawn));
        if (item is TextItem text && text.MotionSpan(TextMotion.Fade) > 0)
        {
            var (coming, going) = Along(text, time);
            if (text.In == TextMotion.Pop)
                product.Add($"({N(TextItem.PopFrom)}+{N(1 - TextItem.PopFrom)}*{coming})");
            if (text.Out == TextMotion.Pop)
                product.Add($"(1-{N(1 - TextItem.PopFrom)}*{going})");
        }
        return product.Count == 0 ? null : string.Join("*", product);
    }

    /// <summary>The degrees it is turned at a moment, where its picture is not already drawn so; null when it is.</summary>
    public static string? Turn(EditItem item, bool drawn, string time) =>
        Keyed(item, KeyProp.Rotation) ? Value(item, KeyProp.Rotation, 0, time) : !drawn && item.Rotation != 0 ? N(item.Rotation) : null;

    /// <summary>
    /// The filters that follow the item's picture in its own chain, each with a leading comma: its opacity, a text's fades,
    /// its turn (in a see-through square that holds it at any angle) and its size, picture by picture.
    /// </summary>
    /// <param name="n">A number of its own in the graph (the opacity filter is named by it).</param>
    /// <param name="drawn">Its picture has its own size, turn and opacity drawn in (<see cref="Baked"/>); an animated GIF has none.</param>
    /// <param name="drawnScale">The size its picture was drawn at.</param>
    public static string Filters(EditItem item, int n, bool drawn, double drawnScale)
    {
        var chain = new StringBuilder();
        if (Keyed(item, KeyProp.Opacity))
            chain.Append($",{Sendcmd(item, $"colorchannelmixer@p{n}")},colorchannelmixer@p{n}=aa=1");
        else if (!drawn && item.Opacity != 1)
            chain.Append($",colorchannelmixer=aa={N(item.Opacity)}");
        if (item is TextItem text && text.MotionSpan(TextMotion.Fade) > 0)
        {
            // As the preview: a bounce is whole after a third of its way, the rest fade all the way in.
            if (Fades(text.In))
                chain.Append($",fade=t=in:st={N(text.Start)}:d={N(text.MotionSpan(text.In) / (text.In == TextMotion.Bounce ? 3 : 1))}:alpha=1");
            if (Fades(text.Out))
                chain.Append($",fade=t=out:st={N(text.End - text.MotionSpan(text.Out))}:d={N(text.MotionSpan(text.Out))}:alpha=1");
        }
        if (Turn(item, drawn, "t") is { } degrees)
            chain.Append($",rotate=a='({degrees})*PI/180':ow='hypot(iw,ih)':oh=ow:c=black@0");
        // Bilinear: the default (bicubic) overshoots at a see-through layer's edges, a bright rim inside a faded item.
        if (Factor(item, drawn ? drawnScale : 1, "t") is { } factor)
            chain.Append($",scale=w='max(2,iw*{factor})':h='max(2,ih*{factor})':eval=frame:flags=bilinear");
        return chain.ToString();
    }

    /// <summary>Where the overlay's left (part 0) or top (1) goes: its middle at <paramref name="middle"/> pixels, off by its offset.</summary>
    public static string Place(EditItem item, int part, double middle, int side)
    {
        string size = part == 0 ? "overlay_w" : "overlay_h";
        return Offset(item, part, "t") is { } offset ? $"{N(middle)}+{side}*({offset})-{size}/2" : $"{N(middle)}-{size}/2";
    }
}
