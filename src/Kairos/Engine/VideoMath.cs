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

    /// <summary>The monitor with <paramref name="id"/>, else the primary, else the first.</summary>
    public static MonitorInfo? PickMonitor(IReadOnlyList<MonitorInfo> monitors, string? id) =>
        monitors.FirstOrDefault(m => m.Id == id)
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
