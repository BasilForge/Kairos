#Requires -Version 7
# Dot-sourced by the capture tests: Start-ParkedPlayer plays an FFmpeg test source in an ffplay window (D3D11) parked
# off-screen, never activated, with no taskbar button and no sound; it stays a normal visible window, which window and
# game capture find. Someone may game on this PC: nothing shows or takes focus.
Add-Type @"
using System; using System.Runtime.InteropServices;
public static class ParkedWindow {
  [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint f);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
  delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
  [ComImport, Guid("56FDF342-FD6D-11d0-958A-006097C9A090"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface ITaskbarList { void HrInit(); void AddTab(IntPtr h); void DeleteTab(IntPtr h); void ActivateTab(IntPtr h); void SetActiveAlt(IntPtr h); }
  [ComImport, Guid("56FDF344-FD6D-11d0-958A-006097C9A090")] class TaskbarList { }

  // The process's visible top-level window, or zero.
  public static IntPtr Find(uint pid) {
    IntPtr found = IntPtr.Zero;
    EnumWindows((h, l) => {
      uint p; GetWindowThreadProcessId(h, out p);
      if (p == pid && IsWindowVisible(h) && GetWindow(h, 4) == IntPtr.Zero) { found = h; return false; }
      return true;
    }, IntPtr.Zero);
    return found;
  }

  // Off-screen, at the bottom, not activated, its taskbar button removed.
  public static void Park(IntPtr h) {
    SetWindowPos(h, new IntPtr(1), -7000, -7000, 0, 0, 0x1 | 0x10); // NOSIZE NOACTIVATE
    var list = (ITaskbarList)new TaskbarList();
    list.HrInit();
    list.DeleteTab(h);
  }
}
"@

# Starts ffplay (or a renamed copy, -Exe) showing -Source in a window titled -Title, parks it; returns the process, or
# $null when no window showed.
function Start-ParkedPlayer([string]$Title, [string]$Source = 'testsrc2=size=640x360:rate=30', [string]$Exe = (Get-Command ffplay).Source) {
    $psi = [System.Diagnostics.ProcessStartInfo]::new($Exe)
    foreach ($a in @('-hide_banner', '-loglevel', 'quiet', '-an', '-noborder', '-left', '-7000', '-top', '-7000',
                     '-window_title', $Title, '-f', 'lavfi', '-i', $Source)) { $psi.ArgumentList.Add($a) }
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.Environment['SDL_RENDER_DRIVER'] = 'direct3d11'
    $psi.Environment['SDL_AUDIO_DRIVER'] = 'dummy'
    $psi.Environment['SDL_WINDOW_ACTIVATE_WHEN_SHOWN'] = '0'
    $player = [System.Diagnostics.Process]::Start($psi)
    try { $player.PriorityClass = 'BelowNormal' } catch { }
    $window = [IntPtr]::Zero
    for ($i = 0; $i -lt 200 -and $window -eq [IntPtr]::Zero; $i++) {
        Start-Sleep -Milliseconds 25
        $window = [ParkedWindow]::Find([uint32]$player.Id)
    }
    if ($window -eq [IntPtr]::Zero) {
        if (-not $player.HasExited) { $player.Kill($true) }
        return $null
    }
    [ParkedWindow]::Park($window)
    return $player
}

# A "game" that refuses the hook, as League of Legends did on a user's PC: a window (class Static, in pwsh.exe) whose thread
# never reads its messages, so the hook never loads. Off-screen, owned (no taskbar button), never activated, no ghost window.
function Start-RefusingGame([string]$Title) {
    $child = @"
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class Refuser {
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateWindowExW(uint ex, string cls, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
  [DllImport("user32.dll")] static extern void DisableProcessWindowsGhosting();
  [DllImport("kernel32.dll")] static extern void Sleep(uint ms);
  public static void Run(string title) {
    DisableProcessWindowsGhosting();
    IntPtr owner = CreateWindowExW(0, "Static", "", 0x80000000, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
    CreateWindowExW(0x08000000, "Static", title, 0x90000000, -7000, -7000, 640, 360, owner, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
    Sleep(0xFFFFFFFF); // no message is ever read
  }
}
'@
[Refuser]::Run('$Title')
"@
    $psi = [System.Diagnostics.ProcessStartInfo]::new((Get-Command pwsh).Source)
    foreach ($a in @('-NoProfile', '-NonInteractive', '-EncodedCommand', [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($child)))) { $psi.ArgumentList.Add($a) }
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $game = [System.Diagnostics.Process]::Start($psi)
    try { $game.PriorityClass = 'BelowNormal' } catch { }
    Start-Sleep -Seconds 5 # its window is up
    return $game
}

# A "game" with a 10-bit swap chain (R10G10B10A2, as Unreal games and in-game HDR use): a Direct3D 11 window that presents
# and reads its messages, so it takes the hook. Off-screen, owned, never activated, no sound. -Format 10: a 16-bit scRGB
# swap chain showing eight colour bars, as in-game HDR scRGB (Cyberpunk 2077) gives.
function Start-TenBitGame([string]$Title, [int]$Format = 24) {
    $child = @"
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class TenBit {
  [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr h; public uint m; public IntPtr w; public IntPtr l; public uint t; public int x; public int y; }
  [StructLayout(LayoutKind.Sequential)] struct Desc { public uint W, H, RateN, RateD, Format, Scan, Scale, Count, Quality, Usage, Buffers; public IntPtr Window; public int Windowed; public uint Effect, Flags; }
  [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int PresentFn(IntPtr self, uint sync, uint flags);
  [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetBufferFn(IntPtr self, uint buffer, ref Guid riid, out IntPtr surface);
  [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void UpdateFn(IntPtr self, IntPtr dst, uint sub, IntPtr box, IntPtr data, uint rowPitch, uint depthPitch);
  static T Slot<T>(IntPtr com, int i) => Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(com), i * IntPtr.Size));
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateWindowExW(uint ex, string cls, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
  [DllImport("user32.dll")] static extern bool PeekMessageW(out MSG m, IntPtr h, uint a, uint b, uint remove);
  [DllImport("user32.dll")] static extern IntPtr DispatchMessageW(ref MSG m);
  [DllImport("d3d11.dll")] static extern int D3D11CreateDeviceAndSwapChain(IntPtr adapter, int type, IntPtr soft, uint flags, IntPtr levels, uint count, uint sdk, ref Desc desc, out IntPtr swap, out IntPtr device, out int level, out IntPtr context);
  public static void Run(string title) {
    IntPtr owner = CreateWindowExW(0, "Static", "", 0x80000000, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
    IntPtr window = CreateWindowExW(0x08000000, "Static", title, 0x90000000, -7000, -7000, 640, 360, owner, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
    var d = new Desc { W = 640, H = 360, RateN = 60, RateD = 1, Format = $Format, Count = 1, Usage = 0x20, Buffers = 2, Window = window, Windowed = 1, Effect = 4 };
    IntPtr swap, device, context; int level;
    int hr = D3D11CreateDeviceAndSwapChain(IntPtr.Zero, 1, IntPtr.Zero, 0, IntPtr.Zero, 0, 7, ref d, out swap, out device, out level, out context);
    if (hr < 0) throw new Exception("swap chain " + hr.ToString("X"));
    var present = Slot<PresentFn>(swap, 8);
    UpdateFn update = null;
    GetBufferFn getBuffer = Slot<GetBufferFn>(swap, 9);
    GCHandle bars = default;
    Guid texture = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c"); // ID3D11Texture2D
    if (d.Format == 10) {
      // scRGB: 1.0 is 80 nits, 3.75 OBS's 300-nit SDR white
      float[][] colours = { new[] { 3.75f, 3.75f, 3.75f }, new[] { 3.75f, 3.75f, 0f }, new[] { 0f, 3.75f, 3.75f }, new[] { 0f, 3.75f, 0f },
                            new[] { 3.75f, 0f, 3.75f }, new[] { 3.75f, 0f, 0f }, new[] { 0f, 0f, 3.75f }, new[] { 1f, 1f, 1f } };
      var px = new short[640 * 360 * 4];
      for (int i = 0; i < 640 * 360; i++) {
        var c = colours[i % 640 / 80];
        for (int k = 0; k < 4; k++) px[i * 4 + k] = BitConverter.HalfToInt16Bits((Half)(k < 3 ? c[k] : 1f));
      }
      bars = GCHandle.Alloc(px, GCHandleType.Pinned);
      update = Slot<UpdateFn>(context, 48); // ID3D11DeviceContext::UpdateSubresource
    }
    MSG m;
    while (true) {
      while (PeekMessageW(out m, IntPtr.Zero, 0, 0, 1)) DispatchMessageW(ref m);
      IntPtr back;
      if (update != null && getBuffer(swap, 0, ref texture, out back) >= 0) {
        update(context, back, 0, IntPtr.Zero, bars.AddrOfPinnedObject(), 640 * 8, 0);
        Marshal.Release(back);
      }
      present(swap, 1, 0);
      System.Threading.Thread.Sleep(15);
    }
  }
}
'@
[TenBit]::Run('$Title')
"@
    $psi = [System.Diagnostics.ProcessStartInfo]::new((Get-Command pwsh).Source)
    foreach ($a in @('-NoProfile', '-NonInteractive', '-EncodedCommand', [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($child)))) { $psi.ArgumentList.Add($a) }
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $game = [System.Diagnostics.Process]::Start($psi)
    try { $game.PriorityClass = 'BelowNormal' } catch { }
    Start-Sleep -Seconds 5 # its window is up
    return $game
}
