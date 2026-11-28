using Kairos.Engine.Replay;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

/// <summary>Part files a save or a recording left when Kairos was ended mid-write are found (and nothing else is).</summary>
public static class LeftoverNamesTests
{
    const string Hex = "0123456789abcdef0123456789abcdef";

    [Test]
    public static void An_edits_part_files_are_found_its_gif_step_too()
    {
        Assert.True(EditJobs.Leftover.IsMatch($".Game 2026.{Hex}.edit.mp4"), "the save's part");
        Assert.True(EditJobs.Leftover.IsMatch($".Game 2026.{Hex}.edit.mp4.{Hex}.part"), "the exporter's own part");
        Assert.True(EditJobs.Leftover.IsMatch($".Game 2026.{Hex}.edit.mp4.final.gif.{Hex}.part"), "the GIF step's part (review 2026-11-14)");
        Assert.True(EditJobs.Leftover.IsMatch($".Game 2026.{Hex}.edit.mp4.final.gif"), "the GIF step's file");
        Assert.True(!EditJobs.Leftover.IsMatch("Game 2026.mp4") && !EditJobs.Leftover.IsMatch($"Game 2026.{Hex}.edit.mp4"), "a clip is never one");
    }

    [Test]
    public static void A_clips_and_a_recordings_faststart_part_files_are_found()
    {
        Assert.True(RingMuxer.LeftoverName().IsMatch($"Game 2026.mp4.{Hex}.part"), "a clip's part");
        Assert.True(RingMuxer.LeftoverName().IsMatch($"Recording 2026.mp4.faststart.{Hex}.part"), "a recording's faststart copy (review 2026-11-14)");
        Assert.True(!RingMuxer.LeftoverName().IsMatch("Game 2026.mp4") && !RingMuxer.LeftoverName().IsMatch($".hidden.mp4.{Hex}.part"),
            "a clip, or another writer's hidden part, is never one");
    }
}
