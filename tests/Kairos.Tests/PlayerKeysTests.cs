using System.Windows.Input;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

/// <summary>The Library player's keys: YouTube's J, K and L, digits to a tenth of the clip, Home and End, and the old ones as before.</summary>
public static class PlayerKeysTests
{
    static string? For(Key key, ModifierKeys modifiers = ModifierKeys.None) => VideoViewer.KeyFor(key, modifiers);

    [Test]
    public static void Youtube_keys_map_to_their_actions()
    {
        Assert.Equal("Back10", For(Key.J), "J: ten seconds back");
        Assert.Equal("PlayPause", For(Key.K), "K: play or pause");
        Assert.Equal("Forward10", For(Key.L), "L: ten seconds on");
        Assert.Equal("0", For(Key.D0), "0: the start");
        Assert.Equal("5", For(Key.D5), "5: the middle");
        Assert.Equal("9", For(Key.NumPad9), "the number pad's digits too");
        Assert.Equal("0", For(Key.NumPad0), "and its 0");
        Assert.Equal("Start", For(Key.Home), "Home: the start");
        Assert.Equal("End", For(Key.End), "End: the last picture");
        Assert.Equal("Edit", For(Key.E), "E: the editor");
        Assert.Equal("Share", For(Key.S), "S: share");
        Assert.Equal("Delete", For(Key.Delete), "Delete: the Recycle Bin, as the button");
        Assert.Equal("Keep", For(Key.D, ModifierKeys.Control), "Ctrl+D: keep it");
    }

    [Test]
    public static void The_keys_from_before_do_what_they_did()
    {
        Assert.Equal("PlayPause", For(Key.Space), "Space");
        Assert.Equal("Close", For(Key.Escape), "Esc");
        Assert.Equal("Full", For(Key.F), "F");
        Assert.Equal("Mute", For(Key.M), "M");
        Assert.Equal("Louder", For(Key.Up), "Up");
        Assert.Equal("Quieter", For(Key.Down), "Down");
        Assert.Equal("Previous", For(Key.PageUp), "PageUp");
        Assert.Equal("Next", For(Key.PageDown), "PageDown");
        Assert.Equal("FrameBack", For(Key.OemComma), "comma");
        Assert.Equal("FrameNext", For(Key.OemPeriod), "period");
        Assert.Equal("Back", For(Key.Left), "Left: five seconds back");
        Assert.Equal("Forward", For(Key.Right), "Right: five seconds on");
        Assert.Equal("Tab", For(Key.Tab), "Tab shows the bar");
        Assert.Equal("Tab", For(Key.Tab, ModifierKeys.Shift), "and Shift+Tab");
    }

    [Test]
    public static void Other_combinations_do_nothing()
    {
        Assert.Equal(null, For(Key.M, ModifierKeys.Control), "Ctrl+M");
        Assert.Equal(null, For(Key.Left, ModifierKeys.Control), "Ctrl+arrows are left free (the marks come later)");
        Assert.Equal(null, For(Key.D5, ModifierKeys.Shift), "Shift+5 is a sign, not a digit");
        Assert.Equal(null, For(Key.D), "D alone");
        Assert.Equal(null, For(Key.Q), "a letter with no use");
    }
}
