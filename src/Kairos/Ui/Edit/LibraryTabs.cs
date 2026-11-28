namespace Kairos.Ui.Edit;

/// <summary>A tab of Advanced's library: one kind of thing to put on the edit.</summary>
public enum LibraryTab { Media, Sound, Text, Captions, Stickers, Effects, Transitions, Colour, Draw }

/// <summary>The library's tabs: which an edit has, each one's icon and the key of its name.</summary>
public static class LibraryTabs
{
    static readonly LibraryTab[] Clip = Enum.GetValues<LibraryTab>();

    // A screenshot has no time: nothing to cut between, no sound, nothing said.
    static readonly LibraryTab[] Picture = [LibraryTab.Text, LibraryTab.Stickers, LibraryTab.Colour, LibraryTab.Draw];

    public static IReadOnlyList<LibraryTab> For(bool picture) => picture ? Picture : Clip;

    public static string Icon(LibraryTab tab) => tab switch
    {
        LibraryTab.Media => "film-strip",
        LibraryTab.Sound => "music-notes",
        LibraryTab.Text => "text-t",
        LibraryTab.Captions => "closed-captioning",
        LibraryTab.Stickers => "smiley",
        LibraryTab.Effects => "sparkle",
        LibraryTab.Transitions => "intersect-three",
        LibraryTab.Colour => "palette",
        _ => "pen-nib",
    };

    /// <summary>The key of the tab's name: Simple's tile of the same thing where it has one.</summary>
    public static string WordKey(LibraryTab tab) => tab switch
    {
        LibraryTab.Media or LibraryTab.Stickers or LibraryTab.Effects => "editor.lib." + tab.ToString().ToLowerInvariant(),
        LibraryTab.Colour => "editor.tile.colors",
        _ => "editor.tile." + tab.ToString().ToLowerInvariant(),
    };

    /// <summary>The key of the line under the pane's title: how the tab is used.</summary>
    public static string HintKey(LibraryTab tab) => tab == LibraryTab.Captions ? "editor.captionsTip" : "editor.lib." + tab.ToString().ToLowerInvariant() + ".hint";
}
