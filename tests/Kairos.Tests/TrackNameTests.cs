using System.Diagnostics;
using Kairos.App;
using Kairos.Engine.Audio;
using Kairos.Settings;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

public static class TrackNameTests
{
    [Test]
    public static void A_track_keeps_the_name_it_is_given_and_goes_back_when_emptied()
    {
        string label = "test-track-" + Guid.NewGuid().ToString("N");
        Assert.True(TrackNames.Shown(label) == null, "its own name first");
        TrackNames.Set(label, "  Friends  ");
        Assert.Equal("Friends", TrackNames.Shown(label), "the new name");
        TrackNames.Reload();
        Assert.Equal("Friends", TrackNames.Shown(label), "still there next time");
        TrackNames.Set(label, "");
        Assert.True(TrackNames.Shown(label) == null, "emptied: its own again");
    }

    [Test]
    public static void Discord_and_Spotify_show_their_marks()
    {
        Assert.True(TrackLogos.For("Discord") != null && TrackLogos.For("Spotify") != null, "both");
        Assert.True(TrackLogos.For("Game") == null, "others keep their icon");
    }

    /// <summary>An added app's track shows its program's own icon, the program found by the track's Audio row (owner 2026-11-20).</summary>
    [Test]
    public static void An_app_track_finds_its_program_by_its_Audio_row()
    {
        string running = Process.GetCurrentProcess().ProcessName;
        AudioSource[] rows = [new() { Id = "app:x", Kind = AudioSourceKind.App, Target = running, Label = "Its Shown Name" }];
        Assert.True(TrackLogos.Mark(TrackRole.App, "Its Shown Name", rows) is System.Windows.Media.Imaging.BitmapSource, "by the row's label: its program's icon");
        Assert.True(TrackLogos.Mark(TrackRole.App, "Its Shown Name", []) == null, "no such row, no such program: its icon instead");
        Assert.True(TrackLogos.Mark(TrackRole.Game, "Game", rows) == null, "the game keeps its icon");
        Assert.True(TrackLogos.Mark(TrackRole.Discord, "Discord", []) == TrackLogos.For("Discord")!.Mark, "Discord: its drawn logo");
        Assert.True(TrackLogos.ProgramFile(@"a\b") == null && TrackLogos.ProgramFile(" ") == null, "a name that is no program's");
        Assert.True(TrackLogos.Mark(TrackRole.App, "Its Shown Na", rows) != null, "the name cut to its 12 bytes in the file still finds its row");
        Assert.True(TrackLogos.Mark(TrackRole.App, "Its", rows) == null, "a short name is no cut one");
        AudioSource[] arabic = [new() { Id = "app:y", Kind = AudioSourceKind.App, Target = running, Label = "متصفح بريف" }];
        string cut = Kairos.Engine.Audio.Mp4TrackNames.Cut("متصفح بريف", 12);
        Assert.True(cut.Length < "متصفح بريف".Length && TrackLogos.Mark(TrackRole.App, cut, arabic) != null, "an Arabic name cut at a whole letter finds its row");
        AudioSource[] device = [new() { Id = "out:music", Kind = AudioSourceKind.Output, Target = running, Label = "Music (GoXLR)" }];
        Assert.True(TrackLogos.Mark(TrackRole.App, "Music (GoXLR)", device) == null, "a device's track keeps its icon");
    }

    /// <summary>The shared track is several rows' sound (it is only made past five rows): no one app's mark.</summary>
    [Test]
    public static void The_shared_track_keeps_its_icon()
    {
        AudioSource[] rows = [new() { Id = "app:x", Kind = AudioSourceKind.App, Target = Process.GetCurrentProcess().ProcessName, Label = "Its Shown Name" }];
        Assert.True(TrackLogos.Mark(TrackRole.Shared, "Shared", rows) == null, "its icon, whatever rows there are now");
    }

    [Test]
    public static void A_dragged_number_moves_within_its_slider()
    {
        Assert.Near(0.5, DragValue.Moved(0, 60, -1, 1), 1e-9, "a quarter of the way per sixty pixels on -1..1");
        Assert.Near(1, DragValue.Moved(0.9, 500, -1, 1), 1e-9, "no further than its end");
        Assert.Near(-1, DragValue.Moved(-0.9, -500, -1, 1), 1e-9, "both ways");
    }

    [Test]
    public static void A_box_with_a_made_up_size_ends_the_walk()
    {
        // A box of "the 64-bit size that follows" (1), and that size the largest there is, in a 32-byte file.
        var bytes = new byte[32];
        bytes[3] = 1;
        "free"u8.CopyTo(bytes.AsSpan(4));
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(8), long.MaxValue);
        using var file = new MemoryStream(bytes);
        Assert.Equal(0, Mp4TrackNames.Boxes(file, 0, file.Length).Count(), "not a box: nothing, never a throw");
    }
}
