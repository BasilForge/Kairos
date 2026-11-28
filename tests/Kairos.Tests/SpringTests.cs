using Kairos.Ui;

namespace Kairos.Tests;

/// <summary>The motion's springs: at most a tiny overshoot, and they settle, at any frame rate.</summary>
public static class SpringTests
{
    [Test]
    public static void Settles_on_its_target_with_a_tiny_overshoot_at_most()
    {
        foreach (double fps in new[] { 30.0, 60, 144, 280 })
        {
            double last = 0, peak = 0;
            var spring = new Spring(v => last = v);
            spring.Jump(0);
            spring.To(100);
            spring.Stiffness = 240;
            bool settled = false;
            int frames = 0;
            while (!settled && frames++ < 2000)
            {
                settled = spring.Step(1 / fps);
                peak = Math.Max(peak, last);
            }
            Assert.True(settled, $"it settles at {fps} fps");
            Assert.Equal(100.0, last, $"it ends on its target at {fps} fps");
            Assert.True(peak <= 103, $"a tiny overshoot at most at {fps} fps: {peak}");
            Assert.True(frames / fps < 1.2, $"it is over quickly at {fps} fps: {frames / fps} s");
        }
    }

    /// <summary>
    /// The window's stiffest springs (the page's rise, the side bar's piece, the player's opening, the scroll) on frames as
    /// slow as a motion takes them (0.1 s: a busy PC, a desktop nobody sees): they settle where they should, never thrown off.
    /// </summary>
    [Test]
    public static void Stiff_springs_settle_even_on_slow_frames()
    {
        foreach (var (stiffness, damping) in new[] { (1400.0, 75.0), (1280, 68), (610, 48), (540, 45), (520, 46), (240, 29) })
            foreach (double fps in new[] { 10.0, 24, 60, 280 })
            {
                double last = 0, peak = 0;
                var spring = new Spring(v => last = v, stiffness, damping);
                spring.Jump(0);
                spring.To(100);
                bool settled = false;
                int frames = 0;
                while (!settled && frames++ < 2000)
                {
                    settled = spring.Step(1 / fps);
                    peak = Math.Max(peak, Math.Abs(last));
                }
                string what = $"{stiffness}/{damping} at {fps} fps";
                Assert.True(settled && frames / fps < 1.5, $"{what}: it settles quickly ({frames / fps:F2} s)");
                Assert.True(peak <= 103, $"{what}: never thrown past its target ({peak})");
            }
    }

    [Test]
    public static void Jump_is_there_at_once()
    {
        double last = -1;
        var spring = new Spring(v => last = v);
        spring.Jump(7);
        Assert.Equal(7.0, last, "applied");
        Assert.Equal(7.0, spring.Target, "and that is where it stays");
    }
}
