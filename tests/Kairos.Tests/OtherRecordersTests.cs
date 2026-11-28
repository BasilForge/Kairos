using Kairos.App;

namespace Kairos.Tests;

/// <summary>Another recorder beside Kairos: what counts as one, and that each is told once.</summary>
public static class OtherRecordersTests
{
    [Test]
    public static void Background_recording_needs_capture_and_history_on()
    {
        Assert.True(OtherRecorders.BackgroundRecording(1, 1), "captures and \"Record what happened\" on");
        Assert.True(OtherRecorders.BackgroundRecording(null, 1), "captures never touched: Windows's default, on");
        Assert.True(!OtherRecorders.BackgroundRecording(0, 1), "captures off: nothing records");
        Assert.True(!OtherRecorders.BackgroundRecording(1, 0) && !OtherRecorders.BackgroundRecording(1, null), "\"Record what happened\" off or never set");
    }

    [Test]
    public static void Obs_and_kairos_never_count()
    {
        foreach (string exe in new[] { "obs64", "OBS32", "Kairos", ProcessList.SelfName, "chrome", "Discord" })
            Assert.True(OtherRecorders.FromEncoder(exe, null, "Some app") == null, $"{exe}: no background recorder");
        Assert.True(OtherRecorders.FromEncoder("svchost", Path.Combine(Environment.SystemDirectory, "svchost.exe"), "Microsoft® Windows® Operating System") == null,
            "Windows's other parts (casting a screen)");
        Assert.Equal(("steam", "Steam"), OtherRecorders.FromEncoder("steam", @"C:\Program Files (x86)\Steam\steam.exe", "Steam"), "Steam's own recording counts");
    }

    [Test]
    public static void Nvidia_processes_are_named_nvidia_app()
    {
        Assert.Equal(("nvidia", "NVIDIA app"), OtherRecorders.FromEncoder("nvcontainer", @"C:\Program Files\NVIDIA Corporation\NvContainer\nvcontainer.exe", "NVIDIA Container"), "Instant Replay's process");
        Assert.Equal(("nvidia", "NVIDIA app"), OtherRecorders.FromEncoder("NVIDIA Share", null, null), "the overlay's");
        Assert.Equal(("gamebar", "Xbox Game Bar"), OtherRecorders.FromEncoder("bcastdvr", Path.Combine(Environment.SystemDirectory, "bcastdvr.exe"), null), "Windows's background recording on an NVIDIA card");
        Assert.Equal(("clipper", "Clip Studio"), OtherRecorders.FromEncoder("Clipper", @"C:\Apps\Clipper\Clipper.exe", " Clip Studio "), "any other: its product name");
        Assert.Equal(("recorder", "Recorder"), OtherRecorders.FromEncoder("Recorder", null, null), "no product name: its file's");
    }

    [Test]
    public static void Known_recorders_keep_their_key_on_the_encoder()
    {
        // The process list tells "moments" or "medal"; the encoder look must give the same key, or the tip shows twice.
        Assert.Equal(("moments", "SteelSeries Moments"), OtherRecorders.FromEncoder("SteelSeriesCaptureSvc", @"C:\Program Files\SteelSeries\GG\SteelSeriesCaptureSvc.exe", "SteelSeries GG"), "Moments's service");
        Assert.Equal(("medal", "Medal"), OtherRecorders.FromEncoder("MedalEncoder", @"C:\Apps\Medal\MedalEncoder.exe", " Medal "), "Medal's encoder");
        Assert.Equal(("medal", "Medal"), OtherRecorders.FromEncoder("medal", null, null), "Medal itself, any case");
    }

    [Test]
    public static void Each_recorder_is_told_once()
    {
        (string, string)[] running = [("gamebar", "Xbox Game Bar"), ("moments", "SteelSeries Moments")];
        Assert.Equal(("gamebar", "Xbox Game Bar"), OtherRecorders.FirstUntold(running, new HashSet<string>()), "the first found");
        Assert.Equal(("moments", "SteelSeries Moments"), OtherRecorders.FirstUntold(running, new HashSet<string> { "gamebar" }), "one told: the next");
        Assert.True(OtherRecorders.FirstUntold(running, new HashSet<string> { "gamebar", "moments" }) == null, "all told: none");

        // Kept in hardware.json, and for new hardware too (a driver update would tell again otherwise).
        string path = Path.Combine(Path.GetTempPath(), "kairos-tests", Guid.NewGuid().ToString("N"), "hardware.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var state = HardwareState.Load(path, "pc|581.57");
        state.RecordersTold.Add("moments");
        state.Save(path);
        Assert.True(HardwareState.Load(path, "pc|591.10").RecordersTold.SequenceEqual(["moments"]), "a new driver keeps the told list");
    }

    [Test]
    public static void This_pcs_recorders_are_read_or_none()
    {
        // Read only: the registry values, a process snapshot and NVIDIA's counters (none without an NVIDIA driver).
        var found = OtherRecorders.Find(new HashSet<string>(), nvidia: true);
        Assert.True(found == null || found.Value.Key.Length > 0 && found.Value.Name.Length > 0, $"a named recorder or none: {found}");
    }
}
