using Kairos.Ui.Edit;

namespace Kairos.Tests;

/// <summary>The editor's three size levels (spec §7, §11.4): picked by the smaller test, each look's room per level, and the picture always the biggest thing.</summary>
public static class EditorSizeTests
{
    [Test]
    public static void The_size_level_follows_the_smaller_test()
    {
        Assert.Equal(SizeLevel.Full, EditorLayout.Level(1920, 1080), "1920x1080");
        Assert.Equal(SizeLevel.Full, EditorLayout.Level(1600, 900), "1600x900: Full from its threshold");
        Assert.Equal(SizeLevel.Compact, EditorLayout.Level(2560, 800), "2560x800: wide but short");
        Assert.Equal(SizeLevel.Compact, EditorLayout.Level(1280, 720), "1280x720: Compact from its threshold");
        Assert.Equal(SizeLevel.Small, EditorLayout.Level(1279, 900), "1279x900: one DIP too narrow");
        Assert.Equal(SizeLevel.Small, EditorLayout.Level(1097, 617), "1920x1080 at 175 %");
        Assert.Equal(SizeLevel.Small, EditorLayout.Level(1024, 600), "1024x600: the floor");
    }

    [Test]
    public static void Each_look_has_its_sizes_per_level()
    {
        // The properties panel takes the full height at every level (spec A.1), the layers' names column only what names need (B.1).
        foreach (var (level, topBar, properties, layers, timeline, transport, library, rail) in new[]
        {
            // Four cards (owner, 2026-11-21): the library 404 and 340 wide, at Small its rail alone; the properties 348, 300, 280;
            // the timeline card 322, 280, 240 high with its tool strip.
            (SizeLevel.Full, 52.0, 348.0, 220.0, 278.0, 44.0, 404.0, 76.0),
            (SizeLevel.Compact, 52.0, 300.0, 190.0, 236.0, 44.0, 340.0, 76.0),
            (SizeLevel.Small, 48.0, 280.0, 190.0, 200.0, 40.0, 0.0, 56.0),
        })
        {
            var s = EditorLayout.Sizes(EditorLook.Advanced, level);
            string at = "Advanced " + level + ": ";
            Assert.Equal(topBar, s.TopBar, at + "top bar");
            Assert.Equal(properties, s.Properties, at + "properties");
            Assert.Equal(layers, s.LayersList, at + "layers list");
            Assert.Equal(timeline, s.Timeline, at + "timeline");
            Assert.Equal(transport, s.Transport, at + "transport");
            Assert.Equal(library, s.Library, at + "the library card");
            Assert.Equal(rail, s.LibraryRail, at + "the library's rail");
        }

        foreach (var (level, topBar, toolRow, tileW, tileH, words, timeline, sheet) in new[]
        {
            // The sheet docks beside the picture (spec D.1): 440, 380, 300 wide.
            (SizeLevel.Full, 60.0, 90.0, 84.0, 70.0, true, 214.0, 440.0),
            (SizeLevel.Compact, 60.0, 82.0, 72.0, 62.0, true, 190.0, 380.0),
            (SizeLevel.Small, 52.0, 64.0, 56.0, 52.0, false, 170.0, 300.0),
        })
        {
            var s = EditorLayout.Sizes(EditorLook.Simple, level);
            string at = "Simple " + level + ": ";
            Assert.Equal(topBar, s.TopBar, at + "top bar");
            Assert.Equal(0.0, s.Transport, at + "no transport row: the play bar floats over the picture (owner, 2026-11-20)");
            Assert.Equal(0.0, s.Library + s.LibraryRail, at + "no library: its tools are tiles");
            Assert.Equal(toolRow, s.ToolRow, at + "tool row");
            Assert.Equal(tileW, s.TileW, at + "tile width");
            Assert.Equal(tileH, s.TileH, at + "tile height");
            Assert.Equal(words, s.TileWords, at + "tile words");
            Assert.Equal(timeline, s.Timeline, at + "timeline");
            Assert.Equal(sheet, s.SheetWidth, at + "sheet width");
            Assert.Equal(0.0, s.Properties, at + "no properties panel");
        }
    }

    [Test]
    public static void The_picture_stays_the_biggest_thing_at_every_level()
    {
        var thresholds = new[] { (SizeLevel.Full, 1600.0, 900.0), (SizeLevel.Compact, 1280.0, 720.0), (SizeLevel.Small, 1024.0, 600.0) };
        foreach (var look in new[] { EditorLook.Advanced, EditorLook.Simple })
            foreach (var (level, tw, th) in thresholds)
            {
                Assert.Equal(level, EditorLayout.Level(tw, th), level + " starts at " + tw + "x" + th);
                var s = EditorLayout.Sizes(look, level);
                foreach (var (w, h) in new[] { (tw, th), (1920.0, 1080.0) })
                {
                    string at = look + " " + level + " at " + w + "x" + h + ": ";
                    if (look == EditorLook.Advanced)
                    {
                        // The cards' gaps: over the three cards, over the timeline card and under it; before each card and after the last.
                        double pictureH = h - s.TopBar - s.Transport - s.Timeline - 3 * EditorLayout.Gap;
                        double pictureW = w - EditorLayout.LibraryWidth(s, w, 0) - s.Properties - 4 * EditorLayout.Gap;
                        Assert.True(pictureH >= s.Timeline, at + "the picture (" + pictureH + " high) is at least the timeline (" + s.Timeline + ")");
                        Assert.True(pictureW >= Dividers.MinPicture && pictureW > s.Properties, at + "the picture's card (" + pictureW + " wide) is wider than the properties card");
                    }
                    else
                    {
                        double pictureH = h - s.TopBar - s.ToolRow - s.Timeline;
                        Assert.True(pictureH >= s.Timeline, at + "the picture (" + pictureH + " high) is at least the timeline (" + s.Timeline + ")");
                        Assert.True(w - s.SheetWidth > s.SheetWidth, at + "beside the open sheet the picture is still the wider (" + (w - s.SheetWidth) + ")");
                    }
                }
            }

        var small = EditorLayout.Sizes(EditorLook.Advanced, SizeLevel.Small);
        Assert.Equal(656.0, 1024 - small.LibraryRail - small.Properties - 4 * EditorLayout.Gap, "1024x600 Advanced: the picture's card is 656 wide, between the library's rail and the properties");
        Assert.Equal(288.0, 600 - small.TopBar - small.Transport - small.Timeline - 3 * EditorLayout.Gap, "and 288 high, over a 240 timeline card");
    }

    /// <summary>One host grid for both looks (spec §6.1, §6.6): the panels move between its cells, never to another parent.</summary>
    [Test]
    public static void The_host_puts_each_looks_panels_in_their_cells()
    {
        var full = EditorLayout.Sizes(EditorLook.Advanced, SizeLevel.Full);
        var clip = EditorLayout.Host(EditorLook.Advanced, full, picture: false, sheetOpen: false);
        Assert.Equal(new HostCells(52, 0, 0, 322, 0, 348, 4, 4, 1, TimelineShape.Layers, true, true, 0), clip,
            "Advanced at Full: the properties beside the picture, the timeline card (its tool strip, then the layers) under all three cards");

        foreach (var (level, panel) in new[] { (SizeLevel.Compact, 280.0), (SizeLevel.Small, 240.0) })
        {
            var below = EditorLayout.Host(EditorLook.Advanced, EditorLayout.Sizes(EditorLook.Advanced, level), picture: false, sheetOpen: false);
            Assert.Equal((4, 0, 4, 1), (below.TimelineRow, below.TimelineColumn, below.TimelineColumns, below.PropertiesRows), level + ": the same");
            Assert.Equal(panel, below.TimelinePanel, level + ": its tool strip and its layers");
        }

        var picture = EditorLayout.Host(EditorLook.Advanced, full, picture: true, sheetOpen: false);
        Assert.Equal(new HostCells(52, 0, 0, 0, 220, 348, 1, 1, 1, TimelineShape.NamesOnly, false, true), picture,
            "a picture in Advanced: its layers list beside the picture, no time, no tool strip, no timeline row");

        // Advanced has no sheet: an open one (a switch on its way) changes nothing.
        foreach (var level in Enum.GetValues<SizeLevel>())
            foreach (bool isPicture in new[] { false, true })
            {
                var s = EditorLayout.Sizes(EditorLook.Advanced, level);
                Assert.Equal(EditorLayout.Host(EditorLook.Advanced, s, isPicture, sheetOpen: false), EditorLayout.Host(EditorLook.Advanced, s, isPicture, sheetOpen: true),
                    $"Advanced {level}{(isPicture ? ", a picture" : "")}: the same with a sheet open");
            }

        var simple = EditorLayout.Sizes(EditorLook.Simple, SizeLevel.Full);
        Assert.Equal(new HostCells(60, 0, 90, 214, 0, 0, 4, 3, 1, TimelineShape.Simple, false, true), EditorLayout.Host(EditorLook.Simple, simple, picture: false, sheetOpen: false),
            "Simple: one column, a row for its tiles, then its timeline (its play bar floats over the picture)");
        Assert.Equal(new HostCells(60, 0, 90, 0, 0, 0, 4, 3, 1, TimelineShape.Simple, false, false), EditorLayout.Host(EditorLook.Simple, simple, picture: true, sheetOpen: false),
            "a picture in Simple: its tiles, no transport and no timeline");

        // Simple's open sheet docks in column 3 beside the picture (spec D.1), a picture's too; shut, the column is gone.
        foreach (var (level, sheet) in new[] { (SizeLevel.Full, 440.0), (SizeLevel.Compact, 380.0), (SizeLevel.Small, 300.0) })
            foreach (bool isPicture in new[] { false, true })
            {
                var s = EditorLayout.Sizes(EditorLook.Simple, level);
                var shut = EditorLayout.Host(EditorLook.Simple, s, isPicture, sheetOpen: false);
                var open = EditorLayout.Host(EditorLook.Simple, s, isPicture, sheetOpen: true);
                string at = $"Simple {level}{(isPicture ? ", a picture" : "")}: ";
                Assert.Equal(0.0, shut.PropertiesColumn, at + "no sheet, no column");
                Assert.Equal(sheet, open.PropertiesColumn, at + "the open sheet's column");
                Assert.Equal(shut with { PropertiesColumn = sheet }, open, at + "the sheet changes nothing else");
            }
    }
}
