using Kairos.Engine;

namespace Kairos.Tests;

public static class BufferBudgetTests
{
    const long GB = 1L << 30;

    [Test]
    public static void Huge_4k_buffer_on_16_gb_is_capped_at_a_quarter_of_ram()
    {
        Assert.Equal(4096, BufferBudget.CapMb(estimateMb: 16000, physicalBytes: 16 * GB), "cap");
    }

    [Test]
    public static void Normal_buffer_on_32_gb_keeps_estimate_plus_headroom()
    {
        Assert.Equal(2746, BufferBudget.CapMb(estimateMb: 2146, physicalBytes: 32 * GB), "cap");
    }

    [Test]
    public static void Tiny_ram_still_allows_512_mb()
    {
        Assert.Equal(512, BufferBudget.CapMb(estimateMb: 2146, physicalBytes: 2 * GB), "cap");
    }

    [Test]
    public static void Unknown_ram_uses_estimate()
    {
        Assert.Equal(2746, BufferBudget.CapMb(estimateMb: 2146, physicalBytes: 0), "cap");
    }

    [Test]
    public static void The_replay_in_ram_takes_at_most_half_the_free_memory()
    {
        Assert.Equal(2746, BufferBudget.CapMb(2146, 32 * GB, freeBytes: 20 * GB), "plenty free: the length chosen, as before");
        Assert.Equal(1024, BufferBudget.CapMb(2146, 32 * GB, freeBytes: 2 * GB), "2 GB free: 1 GB (the oldest seconds go sooner)");
        Assert.Equal(64, BufferBudget.CapMb(2146, 32 * GB, freeBytes: GB / 16), "almost none free: still a short replay");
        Assert.Equal(2746, BufferBudget.CapMb(2146, 32 * GB, freeBytes: 0), "free memory unknown: as before");
        Assert.True(BufferBudget.FreeMemoryBytes > 0 && BufferBudget.FreeMemoryBytes <= BufferBudget.PhysicalMemoryBytes, "read from Windows");
    }
}
