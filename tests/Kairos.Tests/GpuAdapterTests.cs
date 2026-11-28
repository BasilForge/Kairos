using Kairos.Engine;
using static Kairos.Engine.GpuAdapters;

namespace Kairos.Tests;

/// <summary>
/// The card libobs draws on: a laptop with two GPUs (NVIDIA Optimus) drew on its Intel chip, so a game on the NVIDIA card
/// could not share its picture and NVENC copied every frame through memory. Desktops stay on the first adapter.
/// </summary>
public static class GpuAdapterTests
{
    const ulong MiB = 1UL << 20, GiB = 1UL << 30;

    static readonly AdapterInfo Rtx4070Ti = new("NVIDIA GeForce RTX 4070 Ti", 0x1001, 12 * GiB, false);
    static readonly AdapterInfo Uhd770 = new("Intel(R) UHD Graphics 770", 0x1002, 128 * MiB, false);
    static readonly AdapterInfo Uhd620 = new("Intel(R) UHD Graphics 620", 0x2001, 128 * MiB, false);
    static readonly AdapterInfo Rtx3060Laptop = new("NVIDIA GeForce RTX 3060 Laptop GPU", 0x2002, 6 * GiB, false);
    static readonly AdapterInfo Basic = new("Microsoft Basic Render Driver", 0x3001, 0, true);

    [Test]
    public static void A_desktop_stays_on_the_first_card()
    {
        Assert.Equal(0, Pick([Rtx4070Ti, Uhd770, Basic], Rtx4070Ti.Luid, hasBattery: false), "a desktop: the card driving the screen");
        Assert.Equal(0, Pick([Uhd770, Rtx4070Ti, Basic], Rtx4070Ti.Luid, hasBattery: false), "a desktop whose screen is on its chip: no battery, as before");
    }

    [Test]
    public static void A_hybrid_laptop_draws_on_its_graphics_card()
    {
        Assert.Equal(1, Pick([Uhd620, Rtx3060Laptop, Basic], Rtx3060Laptop.Luid, hasBattery: true), "Optimus: the NVIDIA card");
        var mx150 = new AdapterInfo("NVIDIA GeForce MX150", 0x2003, 2 * GiB, false);
        Assert.Equal(1, Pick([Uhd620, mx150], mx150.Luid, hasBattery: true), "2 GiB of its own is a card");
    }

    [Test]
    public static void A_laptop_with_one_card_or_two_big_ones_stays()
    {
        Assert.Equal(0, Pick([Uhd620, Basic], Uhd620.Luid, hasBattery: true), "one chip");
        Assert.Equal(0, Pick([Rtx3060Laptop, Uhd620], Rtx3060Laptop.Luid, hasBattery: true), "Windows put the card first already");
        Assert.Equal(0, Pick([Uhd620, Rtx3060Laptop], null, hasBattery: true), "Windows before 1803 names no high-performance card");
        var bigApu = new AdapterInfo("AMD Radeon(TM) Graphics", 0x2004, 2 * GiB, false);
        Assert.Equal(0, Pick([bigApu, Rtx3060Laptop], Rtx3060Laptop.Luid, hasBattery: true), "a first adapter with memory of its own: left as it is");
        var small = new AdapterInfo("NVIDIA GeForce MX110", 0x2005, 1 * GiB, false);
        Assert.Equal(0, Pick([Uhd620, small], small.Luid, hasBattery: true), "under 2 GiB: no card worth it");
        Assert.Equal(0, Pick([Uhd620, Rtx3060Laptop], 0x9999, hasBattery: true), "a card DXGI does not list");
    }

    [Test]
    public static void A_software_adapter_is_never_picked()
    {
        var odd = Basic with { DedicatedMemory = 4 * GiB };
        Assert.Equal(0, Pick([Uhd620, odd], odd.Luid, hasBattery: true), "Windows's software renderer");
    }

    /// <summary>The real DXGI calls on this PC: read only, no device made, so they work without a screen too.</summary>
    [Test]
    public static void The_adapters_windows_has_are_listed()
    {
        var all = List();
        Assert.True(all.Count > 0, "DXGI lists at least its software adapter");
        Assert.True(HighPerformanceLuid() is not { } luid || all.Any(a => a.Luid == luid), "the high-performance card is one of them");
        Assert.True(IndexOf(all[^1].Luid) == all.Count - 1 && IndexOf(-1) == 0, "an adapter's number, 0 for one not found");
    }
}
