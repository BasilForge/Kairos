using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Kairos.App;
using Kairos.Settings;

namespace Kairos.Ui;

/// <summary>
/// The Theme card's two colour squares, as Discord's profile theme: each painted with its colour (every colour and a plus while
/// none is picked, a dashed plus for a second not added) and opening its picker under it.
/// </summary>
public partial class ThemeSquare : UserControl
{
    public static readonly DependencyProperty FirstProperty = DependencyProperty.Register(nameof(First), typeof(string), typeof(ThemeSquare),
        new PropertyMetadata(null, (d, _) => ((ThemeSquare)d).Paint()));

    public static readonly DependencyProperty SecondProperty = DependencyProperty.Register(nameof(Second), typeof(string), typeof(ThemeSquare),
        new PropertyMetadata(null, (d, _) => ((ThemeSquare)d).Paint()));

    public ThemeSquare()
    {
        InitializeComponent();
        Paint();
    }

    /// <summary>The first colour, "#RRGGBB" (Kairos's brown in Kairos's look).</summary>
    public string? First
    {
        get => (string?)GetValue(FirstProperty);
        set => SetValue(FirstProperty, value);
    }

    /// <summary>The second colour, or null: none, the circle offers to add one.</summary>
    public string? Second
    {
        get => (string?)GetValue(SecondProperty);
        set => SetValue(SecondProperty, value);
    }

    void Paint()
    {
        uint first = ThemeChoice.TryHex(First, out uint rgb) ? rgb : ThemePalette.KairosSeed.Base;
        bool two = ThemeChoice.TryHex(Second, out uint second);
        FirstDot.Background = ThemeAccent.Brush(first);
        SecondFill.Background = two ? ThemeAccent.Brush(second) : null;
        SecondDot.Visibility = two ? Visibility.Visible : Visibility.Collapsed;
        AddSecond.Visibility = two ? Visibility.Collapsed : Visibility.Visible;
        string name = Text.Get(two ? "general.themeSecond" : "general.themeAddSecond");
        AutomationProperties.SetName(SecondCircle, name);
        SecondCircle.ToolTip = name;
    }

    void OnFirst(object sender, RoutedEventArgs e) => Open(FirstPopup);

    void OnSecond(object sender, RoutedEventArgs e) => Open(SecondPopup);

    /// <summary>Opened from the keyboard, the keyboard goes in with it; the mouse leaves the focus where it was.</summary>
    void Open(Popup popup)
    {
        popup.IsOpen = true;
        if (InputManager.Current.MostRecentInputDevice is KeyboardDevice)
            Dispatcher.BeginInvoke(() => WayIn((FrameworkElement)popup.Child)?.Focus(), DispatcherPriority.Input); // once it is laid out
    }

    /// <summary>Where the keyboard goes in a square's pop-up: the picker's first control that takes it (its hex field).</summary>
    internal static UIElement? WayIn(FrameworkElement content) =>
        Pages.ClipsPage.First<UIElement>(content, e => e is { Focusable: true, IsEnabled: true, IsVisible: true });

    /// <summary>Esc shuts an open pop-up and gives the keyboard back to its circle.</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var open = FirstPopup.IsOpen ? FirstPopup : SecondPopup.IsOpen ? SecondPopup : null;
        if (e.Key != Key.Escape || open == null)
            return;
        open.IsOpen = false;
        open.PlacementTarget.Focus();
        e.Handled = true;
    }

    /// <summary>A circle's picker out of its pop-up, to be drawn on its own (--render general theme-first|theme-second).</summary>
    internal (FrameworkElement Picker, FrameworkElement Circle) TakePicker(bool second)
    {
        var popup = second ? SecondPopup : FirstPopup;
        var picker = (FrameworkElement)popup.Child;
        popup.Child = null;
        return (picker, second ? SecondCircle : FirstCircle);
    }
}
