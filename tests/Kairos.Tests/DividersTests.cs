using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

/// <summary>
/// Advanced's drag dividers (spec C): their limits, the way a drag and the arrows move an edge in both reading directions, and
/// the sizes kept in editor.json beside the look.
/// </summary>
public static class DividersTests
{
    [Test]
    public static void The_panel_width_keeps_the_pictures_room()
    {
        Assert.Equal(300.0, Dividers.PanelWidth(300, 1600), "300 at 1600: as wanted");
        Assert.Equal(520.0, Dividers.PanelWidth(600, 1600), "600 at 1600: the most, 520");
        Assert.Equal(464.0, Dividers.PanelWidth(500, 1024), "500 at 1024: the picture keeps its 560");
        Assert.Equal(260.0, Dividers.PanelWidth(100, 1600), "100: the least, 260");
        Assert.Equal(260.0, Dividers.PanelWidth(300, 600), "a tiny host: never below 260");
    }

    [Test]
    public static void The_timeline_height_keeps_the_pictures_room()
    {
        Assert.Equal(300.0, Dividers.TimelineHeight(300, 900, 52), "300 at 900: as wanted");
        Assert.Equal(628.0, Dividers.TimelineHeight(800, 900, 52), "800 at 900: the picture keeps its 220 under the top bar");
        Assert.Equal(332.0, Dividers.TimelineHeight(500, 600, 48), "500 at 600: 600 less the 48 top bar and the 220");
        Assert.Equal(200.0, Dividers.TimelineHeight(100, 900, 52), "100: the least, 200");
        Assert.Equal(200.0, Dividers.TimelineHeight(300, 300, 52), "a tiny host: never below 200");
    }

    /// <summary>
    /// The panel's edge follows the pointer both ways, in English and in Arabic, where the host mirrors and the panel sits on the
    /// left: a drag's change is in the divider's own coordinates, as a Thumb reports it, and the panel grows toward the picture.
    /// </summary>
    [Test]
    public static void A_dragged_edge_follows_the_pointer_in_both_reading_directions() => TestKit.OnSta(() =>
    {
        foreach (var flow in new[] { FlowDirection.LeftToRight, FlowDirection.RightToLeft })
            foreach (double move in new[] { -50.0, 50.0 })
            {
                var (screen, host, divider) = Host(flow);
                double edge = Edge(divider, screen);
                var press = new Point(edge, 300);
                double change = screen.TranslatePoint(press + new Vector(move, 0), divider).X - screen.TranslatePoint(press, divider).X;
                double width = Dividers.Moved(360, change);
                host.ColumnDefinitions[3].Width = new GridLength(width);
                Layout(screen);
                string at = $"{flow}, the pointer {move:+0;-0}: ";
                Assert.Near(edge + move, Edge(divider, screen), 0.01, at + "the edge goes with it");
                bool towardPicture = flow == FlowDirection.LeftToRight ? move < 0 : move > 0;
                Assert.Near(towardPicture ? 410 : 310, width, 0.01, at + (towardPicture ? "toward the picture, the panel grows" : "away from it, it shrinks"));
            }
    });

    /// <summary>A focused divider's arrows move its edge the way they point, in Arabic too; the other two arrows are not its own.</summary>
    [Test]
    public static void Arrows_move_a_focused_divider_the_way_they_point() => TestKit.OnSta(() =>
    {
        foreach (var flow in new[] { FlowDirection.LeftToRight, FlowDirection.RightToLeft })
        {
            bool rtl = flow == FlowDirection.RightToLeft;
            foreach (var (key, visual) in new[] { (Key.Left, -Dividers.Step), (Key.Right, Dividers.Step) })
            {
                var (screen, host, divider) = Host(flow);
                double edge = Edge(divider, screen);
                host.ColumnDefinitions[3].Width = new GridLength(Dividers.Moved(360, Dividers.KeyMove(key, sideways: true, rtl)!.Value));
                Layout(screen);
                Assert.Near(edge + visual, Edge(divider, screen), 0.01, $"{flow}, {key}: the panel's edge {Dividers.Step} that way");
            }
            Assert.True(Dividers.KeyMove(Key.Up, sideways: true, rtl) is null && Dividers.KeyMove(Key.Down, sideways: true, rtl) is null,
                flow + ": up and down are not the panel's");
            Assert.Equal(316.0, Dividers.Moved(300, Dividers.KeyMove(Key.Up, sideways: false, rtl)!.Value), flow + ": Up raises the timeline's edge, it grows");
            Assert.Equal(284.0, Dividers.Moved(300, Dividers.KeyMove(Key.Down, sideways: false, rtl)!.Value), flow + ": Down lowers it");
            Assert.True(Dividers.KeyMove(Key.Left, sideways: false, rtl) is null && Dividers.KeyMove(Key.Right, sideways: false, rtl) is null,
                flow + ": left and right are not the timeline's");
        }
    });

    [Test]
    public static void The_sizes_are_kept_beside_the_look_and_an_old_file_has_none()
    {
        string file = Path.Combine(Path.GetTempPath(), $"kairos-dividers-{Guid.NewGuid():N}.json");
        (double?, double?) none = (null, null);
        try
        {
            Assert.Equal(none, EditorLookMemory.LoadSizes(file), "no file: the level's own sizes");
            EditorLookMemory.SaveSizes(300, 250, file);
            EditorLookMemory.Save(EditorLook.Advanced, file);
            Assert.Equal("""{"Look":"Advanced","PropertiesWidth":300,"TimelineHeight":250}""", File.ReadAllText(file), "the file");
            Assert.Equal(EditorLook.Advanced, EditorLookMemory.Load(file), "the look");
            Assert.Equal(((double?)300, (double?)250), EditorLookMemory.LoadSizes(file), "and the sizes, kept by the look's save");
            EditorLookMemory.SaveSizes(null, 410, file);
            Assert.Equal(EditorLook.Advanced, EditorLookMemory.Load(file), "a save of the sizes keeps the look");
            Assert.Equal(((double?)null, (double?)410), EditorLookMemory.LoadSizes(file), "a double-click's: back to the default");
            File.WriteAllText(file, """{"Look":"Advanced"}""");
            Assert.Equal(EditorLook.Advanced, EditorLookMemory.Load(file), "an old file: its look");
            Assert.Equal(none, EditorLookMemory.LoadSizes(file), "and no sizes");
            File.WriteAllText(file, "{ not json");
            Assert.Equal(none, EditorLookMemory.LoadSizes(file), "damaged: none");
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <summary>
    /// The editor's host as EditorView lays Advanced out, on a screen that runs left to right: the tools' rail, a picture's (empty)
    /// layers list, the picture, then the panel in column 3 with its divider across its leading edge.
    /// </summary>
    static (Grid Screen, Grid Host, Thumb Divider) Host(FlowDirection flow)
    {
        var host = new Grid { FlowDirection = flow };
        host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
        host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0) });
        host.ColumnDefinitions.Add(new ColumnDefinition());
        host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(360) });
        var divider = new Thumb { Width = 8, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-4, 0, 0, 0) };
        Grid.SetColumn(divider, 3);
        host.Children.Add(divider);
        var screen = new Grid { FlowDirection = FlowDirection.LeftToRight };
        screen.Children.Add(host);
        Layout(screen);
        return (screen, host, divider);
    }

    static void Layout(UIElement screen)
    {
        screen.Measure(new Size(1600, 900));
        screen.Arrange(new Rect(0, 0, 1600, 900));
        screen.UpdateLayout(); // a column's new width: the host is laid out again under the same screen
    }

    /// <summary>The divider's middle, where the panel's edge is, on the screen.</summary>
    static double Edge(Thumb divider, UIElement screen) => divider.TranslatePoint(new Point(4, 0), screen).X;
}
