using System.Windows;
using Kairos.Settings;
using TextElement = System.Windows.Documents.TextElement;

namespace Kairos.Ui;

/// <summary>
/// A part that sits on a video (a bar floating over the picture, the room round the editor's picture): Kairos's own dark
/// colours in every theme, its accent the theme's OnVideoAccent, so its words and marks read on the near black a clip is
/// judged on (light picks would put black words and a dark grey accent there). In Kairos's look nothing changes.
/// </summary>
public static class OnVideo
{
    public static readonly DependencyProperty AreaProperty = DependencyProperty.RegisterAttached("Area", typeof(bool), typeof(OnVideo),
        new PropertyMetadata(false, (d, e) =>
        {
            if (d is FrameworkElement area)
                Wear(area, (bool)e.NewValue);
        }));

    public static bool GetArea(DependencyObject d) => (bool)d.GetValue(AreaProperty);
    public static void SetArea(DependencyObject d, bool value) => d.SetValue(AreaProperty, value);

    static ThemePalette? _made;

    /// <summary>Fluent's own dark brushes, for its controls in an area (the editor's frame-shape box) while the app's are light.</summary>
    static readonly Uri FluentDark = new("pack://application:,,,/PresentationFramework.Fluent;component/Resources/Theme/Dark.xaml");

    /// <summary>The one dictionary every area of this thread merges (a dictionary belongs to its thread).</summary>
    [ThreadStatic] static Island? _island;

    static OnVideo() => ThemeColors.Changed += () => _island?.Follow(ThemeColors.Current); // the thread that changed the theme

    /// <summary>Kairos's palette with <paramref name="accent"/> for its accent (Kairos's rose gives Kairos's palette itself).</summary>
    internal static ThemePalette PaletteFor(uint accent)
    {
        accent &= 0xFFFFFF;
        if (_made is { } made && (made["Accent"] & 0xFFFFFF) == accent)
            return made;
        var seed = ThemePalette.KairosSeed;
        var keep = seed.Overrides.Where(o => !o.Key.Contains("Accent")).ToDictionary(o => o.Key, o => o.Value);
        return _made = ThemePalette.From(seed with { Accent = accent, Overrides = keep });
    }

    /// <summary>An area's words wear the video's TextPrimary from here: never set TextElement.Foreground on an area itself.</summary>
    static void Wear(FrameworkElement area, bool on)
    {
        var island = _island ??= new Island();
        island.Follow(ThemeColors.Current); // another thread's change reaches this one's dictionary as an area comes
        var merged = area.Resources.MergedDictionaries;
        if (!on)
        {
            merged.Remove(island.Shared);
            area.ClearValue(TextElement.ForegroundProperty);
            return;
        }
        if (!merged.Contains(island.Shared))
            merged.Add(island.Shared);
        // Words with no colour of their own inherit the page's, looked up outside the island: the video's text instead
        area.SetResourceReference(TextElement.ForegroundProperty, "TextPrimary");
    }

    /// <summary>
    /// A thread's shared dictionary: empty when the theme's colours already are the video's (Kairos: the page's own colours
    /// serve), else the video's brushes, made once per on-video accent, over Fluent's dark in a light theme, loaded once.
    /// </summary>
    sealed class Island
    {
        public readonly ResourceDictionary Shared = new();
        ResourceDictionary? _dark, _brushes;
        ThemePalette? _for;

        public void Follow(ThemePalette current)
        {
            if (ReferenceEquals(_for, current))
                return;
            _for = current;
            var palette = PaletteFor(current["OnVideoAccent"]);
            var want = new List<ResourceDictionary>();
            if (!palette.Keys.All(k => current.Keys.Contains(k) && current[k] == palette[k]))
            {
                if (current.IsLight)
                    want.Add(_dark ??= new ResourceDictionary { Source = FluentDark });
                if (_brushes?["Accent"] is not System.Windows.Media.SolidColorBrush { Color: var was }
                    || ThemeAccent.Argb(palette["Accent"]).Color != was)
                {
                    _brushes = new ResourceDictionary();
                    foreach (string key in palette.Keys)
                        _brushes[key] = ThemeAccent.Argb(palette[key]);
                }
                want.Add(_brushes); // after Fluent's: the video's own keys win
            }
            if (Shared.MergedDictionaries.SequenceEqual(want))
                return; // a drag in the picker that keeps the on-video accent changes nothing here
            Shared.MergedDictionaries.Clear();
            foreach (var dictionary in want)
                Shared.MergedDictionaries.Add(dictionary);
        }
    }
}
