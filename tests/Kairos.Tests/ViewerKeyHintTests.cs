namespace Kairos.Tests;

/// <summary>The player's tooltips name each button's key, read from the player's own keys (2026-11-14).</summary>
public static class ViewerKeyHintTests
{
    [Test]
    public static void Each_player_key_is_named_as_on_the_keyboard()
    {
        Assert.Equal("S", Ui.Edit.VideoViewer.KeyHint("Share"), "share");
        Assert.Equal("E", Ui.Edit.VideoViewer.KeyHint("Edit"), "edit");
        Assert.Equal("F", Ui.Edit.VideoViewer.KeyHint("Full"), "full screen");
        Assert.Equal("Space", Ui.Edit.VideoViewer.KeyHint("PlayPause"), "play: the space bar before K");
        Assert.Equal("M", Ui.Edit.VideoViewer.KeyHint("Mute"), "mute");
        Assert.Equal("Del", Ui.Edit.VideoViewer.KeyHint("Delete"), "delete");
        Assert.Equal("Ctrl+D", Ui.Edit.VideoViewer.KeyHint("Keep"), "keep");
        Assert.Equal("PgUp", Ui.Edit.VideoViewer.KeyHint("Previous"), "previous");
        Assert.Equal("PgDn", Ui.Edit.VideoViewer.KeyHint("Next"), "next");
        Assert.Equal("Esc", Ui.Edit.VideoViewer.KeyHint("Close"), "close");
        Assert.True(Ui.Edit.VideoViewer.KeyHint("Nothing") == null, "no key: no hint");
    }

    [Test]
    public static void A_tooltip_with_its_key_still_tells_a_screen_reader_what_the_button_does() => TestKit.OnSta(() =>
    {
        var viewer = ViewerFullBarTests.Opened();
        Assert.Equal(App.Text.Get("clips.keepTip"), System.Windows.Automation.AutomationProperties.GetHelpText(viewer.KeepButton),
            "the star's help text, which a panel tooltip no longer gives (2026-11-14)");
        Assert.Equal(App.Text.Get("clips.share"), System.Windows.Automation.AutomationProperties.GetHelpText(viewer.ShareButton), "share");
    });

    [Test]
    public static void Moving_the_volume_keeps_the_mute_tooltip() => TestKit.OnSta(() =>
    {
        var viewer = ViewerFullBarTests.Opened();
        var tip = viewer.MuteButton.ToolTip;
        viewer.VolumeBar.Value = Math.Max(0.1, viewer.VolumeBar.Value - 0.05); // still heard: the same label
        Assert.True(ReferenceEquals(tip, viewer.MuteButton.ToolTip), "not built again at every step of the slider (2026-11-14)");
    });
}
