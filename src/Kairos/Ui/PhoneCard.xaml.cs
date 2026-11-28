using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

namespace Kairos.Ui;

/// <summary>The phone's card: its code, what the phone did, a new code, Close (Esc).</summary>
public partial class PhoneCard : UserControl
{
    public PhoneCard()
    {
        InitializeComponent();
        // While a code shows, the whole window is kept out of screen captures: a code seen in a stream or a clip could be
        // scanned by anyone. Only then: a Kairos window being recorded shows again as soon as it goes.
        IsVisibleChanged += (_, e) =>
        {
            bool shown = e.NewValue is true;
            if (Window.GetWindow(this) is { } window && new WindowInteropHelper(window).Handle is var hwnd && hwnd != IntPtr.Zero) // a render has no window shown
                App.ScreenCapture.Exclude(hwnd, shown);
            if (shown)
                Dispatcher.BeginInvoke(() => CloseButton.Focus(), System.Windows.Threading.DispatcherPriority.Input);
        };
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape && (DataContext switch { ShareViewModel s => s.ClosePhoneCommand, PhoneBatchViewModel b => b.ClosePhoneCommand, _ => null }) is { } close)
        {
            close.Execute(null);
            e.Handled = true;
        }
    }
}
