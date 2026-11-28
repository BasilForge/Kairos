using System.Globalization;

namespace Kairos.Engine.Edit;

/// <summary>What of an item a key sets.</summary>
public enum KeyProp { Position, Scale, Rotation, Opacity }

/// <summary>How a value goes from a key to the next.</summary>
public enum Ease { Linear, Smooth, EaseIn, EaseOut }

/// <summary>
/// A value an item has at a moment; between two keys of one property the value goes from the first to the second by the
/// first's <see cref="Ease"/>, and it holds before the first and after the last.
/// </summary>
/// <param name="At">Seconds after the item's start.</param>
/// <param name="A">Position: how far right of its place (a share of the picture's width); Scale: the factor; Rotation: degrees clockwise; Opacity: 0..1.</param>
/// <param name="B">Position only: how far below its place (a share of the picture's height).</param>
/// <remarks>Named so because <c>Key</c> is a keyboard key in every file of the interface.</remarks>
public sealed record PoseKey(double At, KeyProp Prop, double A, double B = 0, Ease Ease = Ease.Smooth)
{
    /// <summary>Two keys of one property closer than this are one moment (half a picture at 60 a second).</summary>
    public const double Near = 1.0 / 120;
}

/// <summary>Where an item is at a moment: off its place, sized and turned about its middle, and how much of it shows.</summary>
public readonly record struct Pose(double Dx, double Dy, double Scale, double Rotation, double Opacity)
{
    public static readonly Pose Rest = new(0, 0, 1, 0, 1);

    /// <summary>In its place, at its size, upright and whole (to a billionth: times are doubles).</summary>
    public bool IsRest => Math.Abs(Dx) < 1e-9 && Math.Abs(Dy) < 1e-9 && Math.Abs(Scale - 1) < 1e-9 && Math.Abs(Rotation) < 1e-9 && Math.Abs(Opacity - 1) < 1e-9;
}

/// <summary>The eases, once as numbers (the preview) and once as FFmpeg expression text (the saved clip): the same formula.</summary>
public static class Eases
{
    /// <summary>How far along the value is when <paramref name="u"/> (0..1) of the time between two keys has gone.</summary>
    public static double At(Ease ease, double u)
    {
        u = Math.Clamp(u, 0, 1);
        return ease switch
        {
            Ease.Smooth => u * u * (3 - 2 * u),
            Ease.EaseIn => u * u,
            Ease.EaseOut => 1 - (1 - u) * (1 - u),
            _ => u,
        };
    }

    /// <summary>The same as an expression of <paramref name="u"/>, which must already lie in 0..1.</summary>
    public static string Expr(Ease ease, string u) => ease switch
    {
        Ease.Smooth => $"({u})*({u})*(3-2*({u}))",
        Ease.EaseIn => $"({u})*({u})",
        Ease.EaseOut => $"(1-(1-({u}))*(1-({u})))",
        _ => $"({u})",
    };

    /// <summary>A number as expression text.</summary>
    public static string Number(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);
}
