using Kairos.Native;

namespace Kairos.Engine;

/// <summary>
/// libobs's graphics card device, lost when Windows removes it (a driver reset, an error on the card): libobs makes a new
/// one only when a preview window's Present fails (OBS always has one; Kairos has none), so from then on every picture is
/// black and every rebuild fails ("Could not set up video") until Kairos starts again (seen in testing, 2026-10-25).
/// </summary>
public static unsafe class GraphicsDevice
{
    /// <summary>Whether Windows removed libobs's device; never when libobs has not started.</summary>
    public static bool Lost() => RemovedReason() != 0;

    /// <summary>Why Windows removed libobs's device (<see cref="App.LogLines.RemovedReason"/>); 0 when it works or libobs has not started.</summary>
    public static int RemovedReason()
    {
        if (!ObsHost.Started)
            return 0;
        using var step = ObsLog.Step("graphics: is the device lost"); // entering libobs's graphics waits on its graphics thread
        Obs.obs_enter_graphics();
        try
        {
            IntPtr device = Obs.gs_get_device_obj();
            return device == IntPtr.Zero ? 0 : Reason(device);
        }
        finally
        {
            Obs.obs_leave_graphics();
        }
    }

    /// <summary>ID3D11Device::GetDeviceRemovedReason (vtable slot 39) says <paramref name="d3d11Device"/> is gone.</summary>
    public static bool Removed(IntPtr d3d11Device) => Reason(d3d11Device) != 0;

    static int Reason(IntPtr d3d11Device) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, int>)GpuPriority.Vtable(d3d11Device)[39])(d3d11Device);
}
