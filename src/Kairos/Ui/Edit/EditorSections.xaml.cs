using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Kairos.Ui.Edit;

/// <summary>The inspector's section templates. Their boxes' events go to the editor they show in.</summary>
public partial class EditorSections : ResourceDictionary
{
    public EditorSections() => InitializeComponent();

    /// <summary>The editor a section's box is in. A box being made has no parents yet: its template's host has.</summary>
    static EditorView? Host(object? sender)
    {
        for (var at = sender as DependencyObject; at != null; at = VisualTreeHelper.GetParent(at) ?? (at as FrameworkElement)?.TemplatedParent)
            if (at is EditorView view)
                return view;
        return null;
    }

    void OnWordsLostFocus(object sender, RoutedEventArgs e) => Host(sender)?.OnWordsLostFocus(sender, e);

    void OnTrackNameReady(object? sender, EventArgs e) => Host(sender)?.OnTrackNameReady(sender, e);

    void OnTrackNameKey(object sender, KeyEventArgs e) => Host(sender)?.OnTrackNameKey(sender, e);
}
