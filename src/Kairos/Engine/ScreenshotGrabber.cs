using System.Runtime.InteropServices;
using Kairos.Native;

namespace Kairos.Engine;

/// <summary>
/// Copies the canvas (what the clips show), or one capture alone, off the GPU, as OBS Studio's own screenshot does: one frame renders it into
/// a texture and stages it, the next maps the copy. It runs on libobs's graphics thread through a tick callback, so the
/// caller gets a task and never waits on the GPU, and the game loses no more than one small copy.
/// </summary>
public static class ScreenshotGrabber
{
    static readonly object Gate = new();
    static readonly ObsTickCallback Tick = OnTick; // held here for as long as libobs may call it
    static Job? _job;

    sealed class Job(int width, int height, int canvasWidth, int canvasHeight)
    {
        public int Width = width, Height = height, CanvasWidth = canvasWidth, CanvasHeight = canvasHeight;
        public readonly TaskCompletionSource<ScreenshotFrame?> Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public IntPtr TexRender, Stage;
        public int Ticks;
        /// <summary>A capture drawn alone (<see cref="GrabSource"/>), held until the grab ends, and whether it was made to show for it.</summary>
        public IntPtr Source;
        public bool Warmed;
    }

    /// <summary>The ticks a capture made to show gives before it is drawn (its first frames), and the most it is waited for.</summary>
    const int WarmTicks = 3, MaxTicks = 30;

    /// <summary>The grab under way is a small look (the screen watch's, a frame or two), not a screenshot.</summary>
    public static bool BusyWithLook
    {
        get
        {
            lock (Gate)
                return _job is { Width: > 0 and <= ScreenCheck.Width };
        }
    }

    /// <summary>A grab is under way (another press now would be ignored).</summary>
    public static bool Busy
    {
        get
        {
            lock (Gate)
                return _job != null;
        }
    }

    /// <summary>
    /// The next frame of the canvas at <paramref name="width"/> × <paramref name="height"/>, or null when libobs is not
    /// running, another grab is under way, or it took longer than <paramref name="timeout"/>. With the canvas's own size
    /// (<paramref name="canvasWidth"/> × <paramref name="canvasHeight"/>) the whole canvas is scaled down into it.
    /// </summary>
    public static Task<ScreenshotFrame?> Grab(int width, int height, TimeSpan timeout, int canvasWidth = 0, int canvasHeight = 0)
    {
        if (!ObsHost.Started || width <= 0 || height <= 0)
            return Task.FromResult<ScreenshotFrame?>(null);
        Job job;
        lock (Gate)
        {
            if (_job != null)
                return Task.FromResult<ScreenshotFrame?>(null);
            _job = job = new Job(width, height, canvasWidth > 0 ? canvasWidth : width, canvasHeight > 0 ? canvasHeight : height);
        }
        Obs.obs_add_tick_callback(Tick, IntPtr.Zero);
        _ = GiveUpAfter(job, timeout);
        return job.Done.Task;
    }

    /// <summary>
    /// The next frame of <paramref name="source"/> alone (no camera, no 9:16 band), at its own size or scaled down to
    /// <paramref name="width"/> × <paramref name="height"/>, or null as <see cref="Grab"/>. A source the scene does not show
    /// now (nothing records) is made to show until it gives a picture, only when <paramref name="mayWarm"/> (a screen or a
    /// window capture, never a game's).
    /// </summary>
    public static Task<ScreenshotFrame?> GrabSource(IntPtr source, bool mayWarm, TimeSpan timeout, int width = 0, int height = 0)
    {
        if (!ObsHost.Started || source == IntPtr.Zero)
            return Task.FromResult<ScreenshotFrame?>(null);
        Job job;
        lock (Gate)
        {
            if (_job != null)
                return Task.FromResult<ScreenshotFrame?>(null);
            _job = job = new Job(width, height, 0, 0);
        }
        job.Source = Obs.obs_source_get_ref(source); // a rebuild may let the pipeline's reference go meanwhile
        bool showing = job.Source != IntPtr.Zero && Obs.obs_source_showing(job.Source);
        if (job.Source == IntPtr.Zero || !showing && !mayWarm)
        {
            Finish(job, null);
            return job.Done.Task;
        }
        if (!showing)
        {
            Obs.obs_source_inc_showing(job.Source);
            job.Warmed = true;
        }
        Obs.obs_add_tick_callback(Tick, IntPtr.Zero);
        _ = GiveUpAfter(job, timeout);
        return job.Done.Task;
    }

    static async Task GiveUpAfter(Job job, TimeSpan timeout)
    {
        if (await Task.WhenAny(job.Done.Task, Task.Delay(timeout)) == job.Done.Task)
            return;
        ObsLog.Warn("screenshot: no frame in time");
        if (ObsHost.Started)
            Obs.obs_remove_tick_callback(Tick, IntPtr.Zero); // waits for a tick in progress to end
        Finish(job, null);
    }

    static void OnTick(IntPtr param, float seconds)
    {
        Job? job;
        lock (Gate)
            job = _job;
        if (job == null)
            return;
        ScreenshotFrame? frame = null;
        bool finished;
        Obs.obs_enter_graphics();
        try
        {
            int tick = job.Ticks++;
            if (job.Stage == IntPtr.Zero)
                finished = Ready(job, tick) ? !Render(job) : tick >= MaxTicks;
            else
            {
                frame = Read(job);
                finished = true;
            }
        }
        catch (Exception e)
        {
            ObsLog.Warn($"screenshot: {e.Message}");
            finished = true;
        }
        finally
        {
            Obs.obs_leave_graphics();
        }
        if (finished)
        {
            Obs.obs_remove_tick_callback(Tick, IntPtr.Zero);
            Finish(job, frame);
        }
    }

    /// <summary>
    /// The canvas once libobs has drawn it (not in the frame an output starts in: libobs clears its frame then, and ticks
    /// run before the draw, so drawn it reads black); a capture once it has a size, and when made to show, after its first frames.
    /// </summary>
    static bool Ready(Job job, int tick)
    {
        if (job.Source == IntPtr.Zero)
            return Obs.obs_get_main_texture() != IntPtr.Zero;
        int w = (int)Obs.obs_source_get_width(job.Source), h = (int)Obs.obs_source_get_height(job.Source);
        if (w == 0 || h == 0 || job.Warmed && tick < WarmTicks)
            return false;
        (job.CanvasWidth, job.CanvasHeight) = (w, h);
        if (job.Width <= 0 || job.Height <= 0)
            (job.Width, job.Height) = (w, h); // its own size; else scaled down into the size asked
        return true;
    }

    /// <summary>Draws the canvas (or the capture alone) into a texture of its size and starts the copy to memory.</summary>
    static bool Render(Job job)
    {
        job.TexRender = Obs.gs_texrender_create(ObsConst.GsBgra, ObsConst.GsZsNone);
        job.Stage = Obs.gs_stagesurface_create((uint)job.Width, (uint)job.Height, ObsConst.GsBgra);
        return job.TexRender != IntPtr.Zero && job.Stage != IntPtr.Zero
            && DrawInto(job.TexRender, job.Stage, job.Width, job.Height, job.CanvasWidth, job.CanvasHeight, job.Source);
    }

    static ScreenshotFrame? Read(Job job)
    {
        var bytes = new byte[job.Width * 4 * job.Height];
        return CopyStaged(job.Stage, job.Width, job.Height, bytes) ? new ScreenshotFrame(bytes, job.Width, job.Height) : null;
    }

    /// <summary>
    /// Draws the canvas (or <paramref name="source"/> alone) scaled from its own size into <paramref name="texRender"/>
    /// at <paramref name="width"/> × <paramref name="height"/> and starts its copy into <paramref name="stage"/> when
    /// there is one (inside obs_enter_graphics). The screenshot and the Status page's live picture both draw this way.
    /// </summary>
    internal static bool DrawInto(IntPtr texRender, IntPtr stage, int width, int height, int canvasWidth, int canvasHeight, IntPtr source = default)
    {
        if (!Obs.gs_texrender_begin(texRender, (uint)width, (uint)height))
            return false;
        var clear = new Vec4();
        Obs.gs_clear(ObsConst.GsClearColor, ref clear, 0, 0);
        Obs.gs_ortho(0, canvasWidth, 0, canvasHeight, -100, 100);
        Obs.gs_blend_state_push();
        Obs.gs_blend_function(ObsConst.GsBlendOne, ObsConst.GsBlendZero);
        if (source != IntPtr.Zero)
            Obs.obs_source_video_render(source);
        else
            Obs.obs_render_main_texture();
        Obs.gs_blend_state_pop();
        Obs.gs_texrender_end(texRender);
        if (stage != IntPtr.Zero)
            Obs.gs_stage_texture(stage, Obs.gs_texrender_get_texture(texRender));
        return true;
    }

    /// <summary>A staged copy into <paramref name="into"/>: at once when its rows are the picture's, else row by row (the GPU's can be wider).</summary>
    internal static bool CopyStaged(IntPtr stage, int width, int height, byte[] into)
    {
        if (!Obs.gs_stagesurface_map(stage, out IntPtr data, out uint linesize))
            return false;
        try
        {
            int row = width * 4;
            if (linesize == row)
                Marshal.Copy(data, into, 0, row * height);
            else
                for (int y = 0; y < height; y++)
                    Marshal.Copy(data + y * (int)linesize, into, y * row, row);
            return true;
        }
        finally
        {
            Obs.gs_stagesurface_unmap(stage);
        }
    }

    /// <summary>Destroys a texture and its copy surface (either may be none; inside obs_enter_graphics).</summary>
    internal static void Free(IntPtr texRender, IntPtr stage)
    {
        if (stage != IntPtr.Zero)
            Obs.gs_stagesurface_destroy(stage);
        if (texRender != IntPtr.Zero)
            Obs.gs_texrender_destroy(texRender);
    }

    /// <summary>Frees the GPU objects and answers the caller, once, whoever gets here first.</summary>
    static void Finish(Job job, ScreenshotFrame? frame)
    {
        lock (Gate)
        {
            if (_job != job)
                return;
            _job = null;
        }
        if ((job.TexRender != IntPtr.Zero || job.Stage != IntPtr.Zero) && ObsHost.Started)
        {
            Obs.obs_enter_graphics();
            Free(job.TexRender, job.Stage);
            Obs.obs_leave_graphics();
        }
        if (job.Source != IntPtr.Zero && ObsHost.Started)
        {
            if (job.Warmed)
                Obs.obs_source_dec_showing(job.Source); // let go again: nothing records
            Obs.obs_source_release(job.Source);
        }
        job.Done.TrySetResult(frame);
    }
}
