namespace Kairos.Engine;

/// <summary>What <see cref="ScreenWatch"/> needs from the engine (all called on the engine's thread).</summary>
/// <param name="Gone">The pipeline was built again or the engine stops: this watch ends (the new pipeline has its own).</param>
/// <param name="Lookable">The screen is the picture now (no game gives one) and the canvas has settled: a look counts.</param>
/// <param name="IsBlack">A few small looks at the canvas (<see cref="ScreenCheck"/>): the way's name for the log, and
/// quiet (a picture is not logged).</param>
/// <param name="Wgc">The screen is copied with Windows Graphics Capture now (else Automatic, DXGI).</param>
/// <param name="UseWgc">Copies the screen the other way, at once, with no rebuild (the replay carries on).</param>
/// <param name="Keep">The way that shows the screen, kept for this run (later builds start with it).</param>
public sealed record ScreenWatchHooks(Func<bool> Gone, Func<bool> Lookable, Func<string, bool, Task<bool>> IsBlack, Func<bool> Wgc,
    Action<bool> UseWgc, Action<bool> Keep, Func<TimeSpan, Task> Delay, Action<string> Info, Action<string> Warn);

/// <summary>
/// The screen's picture for as long as a pipeline records it, not only once: a few seconds after the build, then every
/// <see cref="Every"/>, one small look while the screen is the picture. Black copies the screen the other way and then this
/// way afresh: a copy left black without an error comes back new (seen in testing, 2026-11-13: the screen copy stayed black
/// after a settings change rebuilt the pipeline, while a new copy in another process showed the screen; before, some PCs
/// with two graphics cards copied black from the start). The way that shows is kept for this run. Black both ways (a
/// screen switched off or asleep, a black film, a game's loading screen) changes nothing and is looked at less often.
/// </summary>
public static class ScreenWatch
{
    public static readonly TimeSpan First = TimeSpan.FromSeconds(6), Every = TimeSpan.FromSeconds(10),
        Settle = TimeSpan.FromMilliseconds(2500), MaxWait = TimeSpan.FromMinutes(5);

    static string Name(bool wgc) => wgc ? "Windows Graphics Capture" : "Automatic";

    public static async Task Run(ScreenWatchHooks h)
    {
        var wait = First;
        bool first = true;
        while (true)
        {
            await h.Delay(wait);
            if (h.Gone())
                return;
            if (!h.Lookable())
            {
                wait = Every; // a game gives the picture, or nothing records: the canvas says nothing about the screen
                continue;
            }
            bool wgc = h.Wgc();
            string way = Name(wgc);
            // Only a black first look after the build (a PC whose copy is black from the start) keeps the other way for
            // later builds: a black stretch met later (a film's fade, a loading screen) switches this build alone
            // (review 2026-11-14: one fade could leave a 280 Hz screen copied 280 times a second for the whole run).
            bool firstLook = first;
            if (!await h.IsBlack(way, !first))
            {
                first = false;
                wait = Every;
                continue;
            }
            first = false;
            if (h.Gone())
                return;
            h.Warn($"screen capture: the picture is black with {way}: {Name(!wgc)}, then {way} afresh");
            h.UseWgc(!wgc);
            await h.Delay(Settle);
            if (h.Gone())
                return;
            bool otherShows = !await h.IsBlack(Name(!wgc), false);
            if (h.Gone())
                return;
            h.UseWgc(wgc); // a new copy this way: a stuck one is let go
            await h.Delay(Settle);
            if (h.Gone())
                return;
            if (!await h.IsBlack(way + " again", false))
            {
                h.Info($"screen capture: {way} shows the screen again: kept");
                h.Keep(wgc);
                wait = Every;
                continue;
            }
            if (h.Gone())
                return;
            if (otherShows)
            {
                h.UseWgc(!wgc);
                if (firstLook)
                    h.Keep(!wgc);
                h.Info(firstLook
                    ? $"screen capture: {Name(!wgc)} shows the screen: kept for this run (Automatic tried again at the next start)"
                    : $"screen capture: {Name(!wgc)} shows the screen: kept until the next build");
                wait = Every;
                continue;
            }
            h.Info("screen capture: black either way (the screen off or asleep?): left as it was");
            wait = wait < Every ? Every : TimeSpan.FromTicks(Math.Min(wait.Ticks * 2, MaxWait.Ticks));
        }
    }
}
