using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Kairos.Ui;

namespace Kairos.Tests;

/// <summary>A Library card's pieces made only when they show: hovered, chosen, renamed, being prepared.</summary>
public static class LibraryCardPiecesTests
{
    static IEnumerable<T> Under<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T found)
                yield return found;
            foreach (var deeper in Under<T>(child))
                yield return deeper;
        }
    }

    [Test]
    public static void A_cards_pieces_are_made_when_they_show() => TestKit.OnSta(() =>
    {
        if (Application.Current == null)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add((ResourceDictionary)Application.LoadComponent(new Uri("/Kairos;component/Ui/Theme.xaml", UriKind.Relative)));
        }
        var page = new Kairos.Ui.Pages.ClipsPage();
        var template = (DataTemplate)page.FindResource("ClipCard");
        var clip = new ClipItem
        {
            Path = @"C:\kairos-test\Valorant\Valorant 2026-10-01 12-00-00.mp4", Name = "Valorant 2026-10-01 12-00-00", App = "Valorant",
            Time = new DateTime(2026, 10, 1, 12, 0, 0), Size = 80_000_000,
        };
        var card = new ContentPresenter { Content = clip, ContentTemplate = template, Width = 260 };
        var window = WindowPlacement.OffScreen(new Window { Width = 400, Height = 400, Content = new UserControl { Content = card } });
        window.Show();
        try
        {
            card.UpdateLayout();
            ContentControl Slot(string name) => (ContentControl)template.FindName(name, card);
            var none = page.FindResource("NoPiece");
            foreach (string slot in new[] { "ShareSlot", "ActionsSlot", "RenameSlot", "PrepareSlot" })
            {
                Assert.True(ReferenceEquals(none, Slot(slot).ContentTemplate), $"{slot}: nothing made until it shows");
                Assert.Equal(0, Under<FrameworkElement>(Slot(slot)).Count(e => e is Button or TextBox or TextBlock), $"{slot}: shows nothing");
            }
            Assert.True(!Under<TextBlock>(card).Any(t => t.Text.Contains("ClipItem", StringComparison.Ordinal)), "no slot shows its clip's name as text");

            // Hovered or focused: the share button and the four actions (the camera one only with a camera file).
            foreach (var trigger in template.Triggers.OfType<Trigger>().Where(t => t.SourceName == "Card"))
            {
                var setters = trigger.Setters.OfType<Setter>().ToList();
                Assert.True(setters.Any(s => s.TargetName == "ShareSlot" && ReferenceEquals(s.Value, page.FindResource("CardShare"))), $"{trigger.Property.Name}: the share button");
                Assert.True(setters.Any(s => s.TargetName == "ActionsSlot" && ReferenceEquals(s.Value, page.FindResource("CardActions"))), $"{trigger.Property.Name}: the actions");
            }
            Slot("ShareSlot").ContentTemplate = (DataTemplate)page.FindResource("CardShare");
            Slot("ActionsSlot").ContentTemplate = (DataTemplate)page.FindResource("CardActions");
            card.UpdateLayout();
            Assert.Equal(2, Under<Button>(Slot("ShareSlot")).Count(), "share and edit made when hovered (edit: 2026-11-14)");
            Assert.Equal(4, Under<Button>(Slot("ActionsSlot")).Count(), "keep, camera, show and delete made when hovered");
            Assert.Equal(3, Under<Button>(Slot("ActionsSlot")).Count(b => b.IsVisible), "the camera one hidden without a camera file");

            // Set here by hand (a real pointer sets them through the trigger): given back to the card's own rules.
            Slot("ShareSlot").ClearValue(ContentControl.ContentTemplateProperty);
            Slot("ActionsSlot").ClearValue(ContentControl.ContentTemplateProperty);
            // Renamed: the box over the title, the actions out of its way.
            clip.IsRenaming = true;
            card.UpdateLayout();
            var box = Under<TextBox>(Slot("RenameSlot")).SingleOrDefault();
            Assert.True(box is { IsVisible: true } && box.DataContext == clip, "the rename box made and shown, on its clip");
            Assert.Equal(0, Under<Button>(Slot("ActionsSlot")).Count(), "no actions while renaming");
            clip.IsRenaming = false;
            card.UpdateLayout();
            Assert.Equal(0, Under<TextBox>(Slot("RenameSlot")).Count(), "the box gone with the renaming");

            // Being prepared for a drag: the ring.
            clip.Preparing = true;
            card.UpdateLayout();
            Assert.Equal(1, Under<ProgressRing>(Slot("PrepareSlot")).Count(), "the progress ring made while it is prepared");
        }
        finally
        {
            window.Close();
        }
    });
}
