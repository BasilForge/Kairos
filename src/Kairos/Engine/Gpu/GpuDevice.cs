using System.Runtime.InteropServices;
using FFmpeg.AutoGen;
using Kairos.Engine.Share;
using Vortice.Direct3D11;
using D3D11Device = Vortice.Direct3D11.ID3D11Device;
using ID3D11Texture2D = Vortice.Direct3D11.ID3D11Texture2D;
using ID3D11DeviceContext = Vortice.Direct3D11.ID3D11DeviceContext;

namespace Kairos.Engine.Gpu;

/// <summary>
/// The Direct3D 11 device the preview draws on: on the card that draws the window (found through Direct3D 9Ex, which WPF shows
/// shared pictures through), and the card its video is decoded on too, so nothing goes through memory. One at a time, shared by
/// count: <see cref="KeepIdle"/> after the last <see cref="Dispose"/> it frees it all, so a closed player leaves nothing behind
/// for long, and the next clip opened meanwhile finds it ready.
/// </summary>
public sealed unsafe class GpuDevice : IDisposable
{
    static readonly object Gate = new();
    static GpuDevice? _current;
    int _uses;
    Timer? _idle;

    /// <summary>
    /// How long the device stays after its last user lets go: making it again (Direct3D 9Ex and 11, the decoders' device, the
    /// shaders) held the window's thread about 120 ms each time a clip was opened (measured 2026-11-08). The pictures it worked
    /// on go at once (hundreds of MB of the card's memory at 1440p).
    /// </summary>
    internal static TimeSpan KeepIdle = TimeSpan.FromSeconds(60);

    /// <summary>Forces the processor's way (the render harness, whose pictures cannot hold a shared surface; a user's environment switch).</summary>
    internal static bool Disabled = Environment.GetEnvironmentVariable("KAIROS_GPU_PREVIEW") == "0";

    readonly IntPtr _d3d9, _device9;
    AVBufferRef* _ffmpegDevice;

    public D3D11Device Device { get; }
    public ID3D11DeviceContext Context { get; }
    public PictureRenderer Renderer { get; }

    /// <summary>What decoders take as their device.</summary>
    internal AVBufferRef* FfmpegDevice => _ffmpegDevice;

    /// <summary>A reference to the device; null when the card cannot do this (the caller stays on the processor's way). Give it back with Dispose.</summary>
    public static GpuDevice? Acquire()
    {
        if (Disabled)
            return null;
        lock (Gate)
        {
            if (_current != null && _current.Lost)
                _current = null; // whoever still holds it sees it lost and goes the other way
            try
            {
                _current ??= new GpuDevice();
                _current._uses++;
                return _current;
            }
            catch (Exception e) when (e is COMException or SharpGen.Runtime.SharpGenException or DllNotFoundException or EntryPointNotFoundException or ShareException or InvalidOperationException)
            {
                ObsLog.Warn("gpu preview: not available: " + e.GetType().Name);
                _current = null;
                return null;
            }
        }
    }

    /// <summary>Its users now (tests: a reader that failed to open gave its use back).</summary>
    internal int Uses
    {
        get
        {
            lock (Gate)
                return _uses;
        }
    }

    /// <summary>One more user of the device (a reader on its own thread); give it back with Dispose. Throws once the device is gone.</summary>
    internal void AddUse()
    {
        lock (Gate)
        {
            if (_disposed)
                throw new InvalidOperationException("The graphics device has closed.");
            _uses++;
        }
    }

    /// <summary>The card reset or went away.</summary>
    public bool Lost
    {
        get
        {
            try
            {
                return Device.DeviceRemovedReason.Failure;
            }
            catch (SharpGen.Runtime.SharpGenException)
            {
                return true;
            }
        }
    }

    GpuDevice()
    {
        ClipTranscoder.RequireLoaded();
        try
        {
            Marshal.ThrowExceptionForHR(Direct3DCreate9Ex(32, out _d3d9));
            void** d3d9 = *(void***)_d3d9;
            long luid = 0;
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, uint, long*, int>)d3d9[21])(_d3d9, 0, &luid));
            int index = GpuAdapters.IndexOf(luid);
            AVBufferRef* created = null;
            ClipTranscoder.Check(ffmpeg.av_hwdevice_ctx_create(&created, AVHWDeviceType.AV_HWDEVICE_TYPE_D3D11VA, index.ToString(), null, 0), "Opening the graphics card");
            _ffmpegDevice = created;
            IntPtr pointer = *(IntPtr*)((AVHWDeviceContext*)created->data)->hwctx;
            Marshal.AddRef(pointer);
            Device = new D3D11Device(pointer);
            Context = Device.ImmediateContext;
            var window = GetDesktopWindow();
            var parameters = new PresentParameters { Width = 1, Height = 1, Count = 1, SwapEffect = 1, Window = window, Windowed = 1 };
            IntPtr device9;
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, uint, int, IntPtr, uint, PresentParameters*, void*, IntPtr*, int>)d3d9[20])(
                _d3d9, 0, 1, window, HardwareVertices | Multithreaded | KeepFloats, &parameters, null, &device9));
            _device9 = device9;
            Renderer = new PictureRenderer(this);
        }
        catch
        {
            Free(); // what was made before the step that failed (Acquire tries again at every open: never one leaked each time)
            throw;
        }
    }

    const uint HardwareVertices = 0x40, Multithreaded = 0x4, KeepFloats = 0x2;

    public void Dispose()
    {
        lock (Gate)
        {
            if (--_uses > 0 || _disposed)
                return;
            Renderer.Trim();
            if (_current == this)
            {
                (_idle ??= new Timer(_ => ReleaseIfIdle())).Change(KeepIdle, Timeout.InfiniteTimeSpan);
                return;
            }
        }
        ReleaseIfIdle(); // lost or replaced: nobody takes it again
    }

    /// <summary>Frees it all when nobody took it again meanwhile.</summary>
    void ReleaseIfIdle()
    {
        lock (Gate)
        {
            if (_uses > 0 || _disposed)
                return;
            if (_current == this)
                _current = null;
            _disposed = true;
        }
        _idle?.Dispose();
        Free();
    }

    /// <summary>Lets go of what it holds; a constructor that failed partway holds only some of it.</summary>
    void Free()
    {
        Renderer?.Dispose();
        Context?.Dispose();
        Device?.Dispose();
        AVBufferRef* device = _ffmpegDevice;
        ffmpeg.av_buffer_unref(&device); // nothing when null
        _ffmpegDevice = null;
        if (_device9 != IntPtr.Zero)
            Marshal.Release(_device9);
        if (_d3d9 != IntPtr.Zero)
            Marshal.Release(_d3d9);
    }

    bool _disposed;

    /// <summary>A surface WPF can show and Direct3D 11 can draw on; 32-bit colour, no copy between them.</summary>
    internal (IntPtr Surface, ID3D11Texture2D Texture) CreateSharedSurface(int width, int height)
    {
        void** device = *(void***)_device9;
        IntPtr surface, share = IntPtr.Zero;
        Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, int, int, uint, int, IntPtr*, IntPtr*, int>)device[CreateRenderTarget])(
            _device9, (uint)width, (uint)height, FormatBgra, 0, 0, 0, &surface, &share));
        return (surface, Device.OpenSharedResource<ID3D11Texture2D>(share));
    }

    const int CreateRenderTarget = 28, FormatBgra = 21;

    [StructLayout(LayoutKind.Sequential)]
    struct PresentParameters
    {
        public uint Width, Height;
        public int Format;
        public uint Count;
        public int Multisample;
        public uint MultisampleQuality;
        public int SwapEffect;
        public IntPtr Window;
        public int Windowed, AutoDepth, DepthFormat;
        public uint Flags, Refresh, Interval;
    }

    [DllImport("d3d9.dll")]
    static extern int Direct3DCreate9Ex(uint version, out IntPtr d3d);

    [DllImport("user32.dll")]
    static extern IntPtr GetDesktopWindow();
}
