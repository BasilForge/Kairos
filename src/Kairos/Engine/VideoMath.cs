using Kairos.Settings;

namespace Kairos.Engine;

public static class VideoMath
{
    /// <summary>Output size for a target height, keeping aspect, even dimensions, never upscaling.</summary>
    public static (int W, int H) OutputSize(int baseW, int baseH, OutputResolution resolution)
    {
        int targetH = ResolutionOptions.Height(resolution, baseH);
        if (targetH >= baseH)
            return (baseW, baseH);

        int w = (int)Math.Round(baseW * (double)targetH / baseH);
        return (w & ~1, targetH & ~1);
    }

    /// <summary>The monitor with <paramref name="id"/> (any case, as <see cref="App.Displays.Pick"/> reads it), else the primary, else the first.</summary>
    public static MonitorInfo? PickMonitor(IReadOnlyList<MonitorInfo> monitors, string? id) =>
        monitors.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase))
        ?? monitors.FirstOrDefault(m => m.Primary)
        ?? monitors.FirstOrDefault();

    /// <summary>
    /// Where a full-screen game is drawn on the canvas: in its screen's shape, as large as the canvas holds, centred; the
    /// whole canvas when the two shapes differ by under 1 % (a 4:3 game its screen stretches stays stretched).
    /// </summary>
    public static (float X, float Y, float W, float H) FitBox(int canvasW, int canvasH, int screenW, int screenH)
    {
        if (screenW <= 0 || screenH <= 0)
            return (0, 0, canvasW, canvasH);
        double scale = Math.Min((double)canvasW / screenW, (double)canvasH / screenH);
        double w = screenW * scale, h = screenH * scale;
        return w >= canvasW * 0.99 && h >= canvasH * 0.99 ? (0, 0, canvasW, canvasH)
            : ((float)((canvasW - w) / 2), (float)((canvasH - h) / 2), (float)w, (float)h);
    }

    /// <summary>
    /// The size a screen's <paramref name="w"/>x<paramref name="h"/> picture is recorded at: in the shape the screen shows
    /// it. A screen that stretches a picture of another shape onto its panel (<paramref name="panelW"/>x<paramref name="panelH"/>,
    /// a 4:3 "stretched resolution" on a 16:9 panel) shows it in the panel's shape: as wide as that at the picture's height
    /// (even). As it is when the screen keeps its shape (bars on it), the panel is unknown, the shapes are under 1 % apart,
    /// or one is portrait and the other landscape (a panel read unturned).
    /// </summary>
    public static (int W, int H) ShownSize(int w, int h, int panelW, int panelH, bool keepsShape)
    {
        if (keepsShape || w <= 0 || h <= 0 || panelW <= 0 || panelH <= 0)
            return (w, h);
        double panel = (double)panelW / panelH, picture = (double)w / h;
        if (Math.Abs(panel / picture - 1) < 0.01 || panel > 1 != picture > 1)
            return (w, h);
        return ((int)Math.Round(h * panel / 2) * 2, h);
    }

    /// <summary>
    /// Whether a screen's <paramref name="w"/>x<paramref name="h"/> picture, which the screen shows as
    /// <paramref name="shown"/> (<see cref="ShownSize"/>), is stretched onto the canvas: only while the screen stretches it
    /// and to the canvas's shape. Any other picture is fitted with bars, as before.
    /// </summary>
    public static bool StretchesOnto(int w, int h, (int W, int H) shown, int canvasW, int canvasH) =>
        shown != (w, h) && FitBox(canvasW, canvasH, shown.W, shown.H) == (0f, 0f, canvasW, canvasH);

    /// <summary>
    /// The scale filter of a scene item showing a <paramref name="srcW"/>x<paramref name="srcH"/> picture in its bounds
    /// (<paramref name="boundsType"/>, an <see cref="Native.ObsConst"/> Bounds* value): Bicubic while it is drawn over 1 %
    /// larger on either side (a smaller game or window: sharper than bilinear), Area while it is drawn over 1 % smaller on
    /// both (the screen on a canvas at the output size: the pass the canvas-to-output scaling took before), none otherwise
    /// (a filter costs libobs a pass of its own).
    /// </summary>
    public static int ScaleFilter(int srcW, int srcH, float boundsW, float boundsH, int boundsType)
    {
        if (srcW <= 0 || srcH <= 0)
            return Native.ObsConst.ScaleDisable;
        double x = boundsW / srcW, y = boundsH / srcH;
        (x, y) = boundsType switch
        {
            Native.ObsConst.BoundsStretch => (x, y),
            Native.ObsConst.BoundsScaleInner => (Math.Min(x, y), Math.Min(x, y)),
            Native.ObsConst.BoundsScaleOuter => (Math.Max(x, y), Math.Max(x, y)),
            _ => (1, 1), // no bounds: drawn at its own size
        };
        return x > 1.01 || y > 1.01 ? Native.ObsConst.ScaleBicubic
            : x < 0.99 && y < 0.99 ? Native.ObsConst.ScaleArea
            : Native.ObsConst.ScaleDisable;
    }
}
