using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Kairos.App;
using WinKeys = System.Windows.Forms.Keys;

namespace Kairos.Ui;

/// <summary>
/// A read-only box that records the next key combination pressed while it has focus, the mouse's middle or side
/// button (with keys held too), or a pad's buttons held together. Any works: Kairos takes no key from another app
/// (<see cref="App.HotkeyWatcher"/>).
/// </summary>
public sealed class HotkeyBox : TextBox
{
    /// <summary>True when a hotkey box gets focus (keys pressed now are being typed), false when it loses it.</summary>
    public static event Action<bool>? TypingChanged;

    /// <summary>The pads, read only while a box has focus (30 looks a second).</summary>
    static readonly PadReader Pads = new();
    readonly System.Windows.Threading.DispatcherTimer _padLooks = new() { Interval = TimeSpan.FromMilliseconds(33) };
    PadCapture? _padCapture;

    public static readonly DependencyProperty HotkeyProperty = DependencyProperty.Register(
        nameof(Hotkey), typeof(string), typeof(HotkeyBox),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((HotkeyBox)d).Refresh()));

    public string Hotkey
    {
        get => (string)GetValue(HotkeyProperty);
        set => SetValue(HotkeyProperty, value);
    }

    public HotkeyBox()
    {
        IsReadOnly = true;
        IsReadOnlyCaretVisible = false;
        FlowDirection = FlowDirection.LeftToRight;
        HorizontalContentAlignment = HorizontalAlignment.Center;
        Cursor = Cursors.Hand;
        Loaded += (_, _) => Refresh();
        _padLooks.Tick += (_, _) => LookAtPads();
        Refresh();
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        ShowPrompt();
        _padCapture = new PadCapture(Pads.Look(Environment.TickCount));
        _padLooks.Start();
        TypingChanged?.Invoke(true);
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        _padLooks.Stop();
        _padCapture = null;
        Refresh();
        TypingChanged?.Invoke(false);
    }

    /// <summary>A pad combo, once its buttons held together are let go: that combo, and the box lets go.</summary>
    void LookAtPads()
    {
        uint combo = _padCapture?.Look(Pads.Look(Environment.TickCount)) ?? 0;
        if (combo == 0)
            return;
        Hotkey = HotkeyParser.FormatPad(combo);
        Keyboard.ClearFocus();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        e.Handled = true;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.Back or Key.Delete)
        {
            Hotkey = "";
            Keyboard.ClearFocus();
            return;
        }
        if (key == Key.Escape)
        {
            Keyboard.ClearFocus();
            return;
        }
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift
            or Key.LWin or Key.RWin or Key.Tab)
            return;

        Take((WinKeys)KeyInterop.VirtualKeyFromKey(key));
    }

    /// <summary>The middle or a side mouse button pressed while the box has focus: that button (the left one only focuses).</summary>
    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        var button = e.ChangedButton switch
        {
            MouseButton.Middle => WinKeys.MButton,
            MouseButton.XButton1 => WinKeys.XButton1,
            MouseButton.XButton2 => WinKeys.XButton2,
            _ => WinKeys.None,
        };
        if (button == WinKeys.None || !IsKeyboardFocused)
        {
            base.OnPreviewMouseDown(e);
            return;
        }
        e.Handled = true;
        Take(button);
    }

    /// <summary>Keeps <paramref name="key"/> with the modifiers held now, and lets the box go.</summary>
    void Take(WinKeys key)
    {
        var mods = Keyboard.Modifiers;
        var h = new App.Hotkey(key, mods.HasFlag(ModifierKeys.Control), mods.HasFlag(ModifierKeys.Alt), mods.HasFlag(ModifierKeys.Shift),
            mods.HasFlag(ModifierKeys.Windows));
        string formatted = HotkeyParser.Format(h);
        if (!HotkeyParser.TryParse(formatted, out _))
            return;
        Hotkey = formatted;
        Keyboard.ClearFocus();
    }

    void Refresh()
    {
        if (IsKeyboardFocused)
            return;
        FlowDirection = FlowDirection.LeftToRight;
        Text = string.IsNullOrEmpty(Hotkey) ? App.Text.Get("hotkeys.none") : Hotkey;
    }

    /// <summary>The box waiting for a press: the prompt in the language's own direction (keys are always left to right).</summary>
    internal void ShowPrompt()
    {
        FlowDirection = App.Text.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        Text = App.Text.Get("hotkeys.press");
    }
}

/// <summary>A hotkey as key caps, one per key ("Alt+F8": Alt, then F8), always left to right; collapsed when there is none.</summary>
public sealed class KeyCaps : StackPanel
{
    public static readonly DependencyProperty KeysProperty = DependencyProperty.Register(nameof(Keys), typeof(string), typeof(KeyCaps),
        new PropertyMetadata(null, (d, _) => ((KeyCaps)d).Build()));

    public string? Keys
    {
        get => (string?)GetValue(KeysProperty);
        set => SetValue(KeysProperty, value);
    }

    /// <summary>KeyCap, or KeyCapOnButton inside a button (the keys can come first: a template binds them early).</summary>
    public string CapStyle
    {
        get => _capStyle;
        set
        {
            _capStyle = value;
            Build();
        }
    }
    string _capStyle = "KeyCap";

    public KeyCaps()
    {
        Orientation = Orientation.Horizontal;
        FlowDirection = FlowDirection.LeftToRight;
        Visibility = Visibility.Collapsed;
    }

    /// <summary>
    /// The width the caps took, with their margin, the last time they showed (0 with no key): a row that hides them needs it to
    /// know what showing them would cost.
    /// </summary>
    public double ShownWidth { get; private set; }

    protected override Size MeasureOverride(Size constraint)
    {
        var size = base.MeasureOverride(constraint);
        ShownWidth = size.Width + Margin.Left + Margin.Right;
        return size;
    }

    void Build()
    {
        if (string.IsNullOrEmpty(Keys))
            ShownWidth = 0;
        Children.Clear();
        foreach (string key in (Keys ?? "").Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) // key names never hold a '+' (HotkeyParser.Format)
        {
            var cap = new Border
            {
                Child = new TextBlock { Text = key, FontSize = 11, FontWeight = FontWeights.SemiBold },
                Margin = new Thickness(Children.Count == 0 ? 0 : 3, 0, 0, 0),
            };
            cap.SetResourceReference(StyleProperty, CapStyle);
            Children.Add(cap);
        }
        Show();
    }

    // Only the visibility: the caps themselves are not made again when a row hides them (they would be made before their button holds them).
    void Show() => Visibility = Children.Count > 0 && !GetHidden(this) ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>A row of buttons that is short of room hides its caps (set on the row, read here by every cap inside it).</summary>
    public static readonly DependencyProperty HiddenProperty = DependencyProperty.RegisterAttached("Hidden", typeof(bool), typeof(KeyCaps),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits, (d, _) => (d as KeyCaps)?.Show()));

    public static bool GetHidden(DependencyObject d) => (bool)d.GetValue(HiddenProperty);

    public static void SetHidden(DependencyObject d, bool value) => d.SetValue(HiddenProperty, value);
}
