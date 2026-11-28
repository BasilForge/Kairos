using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Kairos.Engine.Gpu;

/// <summary>
/// The engine's live picture shared on the card (<see cref="PreviewShare"/>), opened on this device: each picture the
/// engine hands over (key 1) is copied into a picture of this device's own and handed back (key 0), never waited for.
/// </summary>
public sealed unsafe class SharedPicture : IDisposable
{
    readonly GpuDevice _gpu;
    readonly ID3D11Texture2D _shared;
    readonly IDXGIKeyedMutex _mutex;

    public int Width { get; }
    public int Height { get; }

    SharedPicture(GpuDevice gpu, ID3D11Texture2D shared, int width, int height)
    {
        _gpu = gpu;
        _shared = shared;
        try
        {
            _mutex = shared.QueryInterface<IDXGIKeyedMutex>();
        }
        catch
        {
            shared.Dispose();
            throw;
        }
        (Width, Height) = (width, height);
    }

    /// <summary>Opens the engine's texture (throws as Direct3D does: another card, a handle gone).</summary>
    public static SharedPicture Open(GpuDevice gpu, int width, int height, uint handle) =>
        new(gpu, gpu.Device.OpenSharedResource<ID3D11Texture2D>((IntPtr)handle), width, height);

    /// <summary>A new picture copied into <paramref name="into"/> (of this size); false when the engine has none new.</summary>
    public bool TakeInto(FrameTexture into)
    {
        if (AcquireSync(1) != 0)
            return false;
        try
        {
            _gpu.Context.CopyResource(into.Texture, _shared);
        }
        finally
        {
            _mutex.ReleaseSync(0);
        }
        return true;
    }

    /// <summary>
    /// IDXGIKeyedMutex::AcquireSync with no wait, as it answers: 0 when taken, WAIT_TIMEOUT (0x102, a success code) while
    /// the engine still draws (Vortice's own returns nothing and throws only on errors, so the two look alike there).
    /// </summary>
    int AcquireSync(ulong key)
    {
        // IUnknown (3), IDXGIObject (4), IDXGIDeviceSubObject (1), then AcquireSync and ReleaseSync.
        return ((delegate* unmanaged[Stdcall]<IntPtr, ulong, uint, int>)GpuPriority.Vtable(_mutex.NativePointer)[8])(_mutex.NativePointer, key, 0);
    }

    public void Dispose()
    {
        _mutex.Dispose();
        _shared.Dispose();
    }
}
