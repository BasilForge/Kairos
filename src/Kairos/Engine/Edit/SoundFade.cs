namespace Kairos.Engine.Edit;

/// <summary>
/// How loud a fading sound is at a moment: one formula for the preview's mix, the preview's own clip sound and the saved
/// clip's <c>afade</c>. Linear, as afade's default curve is.
/// </summary>
public static class SoundFade
{
    /// <summary>The shortest fade, at each end of every added sound (a trimmed edge does not click).</summary>
    public const double Floor = 0.005;

    /// <summary>A sound's fades as they are kept: neither under nothing, together never longer than the sound (the fade out takes what the fade in leaves).</summary>
    public static (double In, double Out) Within(double length, double fadeIn, double fadeOut)
    {
        double rise = Math.Clamp(fadeIn, 0, Math.Max(0, length));
        return (rise, Math.Clamp(fadeOut, 0, Math.Max(0, length - rise)));
    }

    /// <summary>A sound's fades as they are used: never under the floor, never longer together than the sound (the fade out gives way first).</summary>
    public static (double In, double Out) Fit(double length, double fadeIn, double fadeOut)
    {
        double floor = Math.Min(Floor, Math.Max(0, length) / 2);
        double rise = Math.Clamp(fadeIn, floor, Math.Max(floor, length - floor));
        return (rise, Math.Clamp(fadeOut, floor, Math.Max(floor, length - rise)));
    }

    /// <summary>An added sound's gain (0..1) at <paramref name="at"/>, playing from <paramref name="start"/> to <paramref name="end"/>.</summary>
    public static double Gain(double at, double start, double end, double fadeIn, double fadeOut)
    {
        if (end <= start)
            return 0;
        var (rise, fall) = Fit(end - start, fadeIn, fadeOut);
        return Math.Clamp(Math.Min((at - start) / rise, (end - at) / fall), 0, 1);
    }

    /// <summary>The whole edit's gain (0..1) at an edit time: no fade is no change at all (the edit's ends are not eased by themselves).</summary>
    public static double Whole(double at, double length, double fadeIn, double fadeOut)
    {
        double rise = Math.Clamp(fadeIn, 0, Math.Max(0, length)), fall = Math.Clamp(fadeOut, 0, Math.Max(0, length - rise));
        double gain = 1;
        if (rise > 0)
            gain = Math.Min(gain, at / rise);
        if (fall > 0)
            gain = Math.Min(gain, (length - at) / fall);
        return Math.Clamp(gain, 0, 1);
    }
}
