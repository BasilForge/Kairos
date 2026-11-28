using System.Windows;
using System.Windows.Controls;
using System.Windows.Shapes;
using Kairos.App;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Kairos.Ui;

/// <summary>
/// A site page's popup (a "Continue with Google" sign-in) in a Kairos window instead of the browser's own: locked like the
/// site window (<see cref="ShareSites.Lock"/>), kept out of screen captures, titled with the page's real address, with a
/// line on top for Kairos's hint when Google refuses the sign-in. It closes with the window it came from.
/// </summary>
public sealed class SitePopup : Window
{
    readonly TextBlock _hint = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    readonly Border _bar;

    public WebView2 Web { get; } = new();

    /// <summary>On screen (opened from a window on screen), or off screen with it.</summary>
    public bool OnScreen { get; }

    /// <param name="size">The size the page asked for, if any.</param>
    public SitePopup(bool onScreen, Size? size, Window? owner)
    {
        OnScreen = onScreen;
        SetResourceReference(BackgroundProperty, "Bg");
        SetResourceReference(ForegroundProperty, "TextPrimary");
        SetResourceReference(FontFamilyProperty, "UiFont");
        FontSize = 13;
        UseLayoutRounding = true;
        Icon = MainWindow.NewAppIcon();
        Title = Text.Get("app");
        FlowDirection = Text.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        Web.FlowDirection = FlowDirection.LeftToRight; // the page lays itself out
        (Width, Height) = SizeFor(size);

        var dot = new Ellipse { Width = 9, Height = 9, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        dot.SetResourceReference(Shape.FillProperty, "Warning");
        _bar = new Border
        {
            Padding = new Thickness(18, 10, 18, 10),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Visibility = Visibility.Collapsed,
            Child = new DockPanel { Children = { dot, _hint } },
        };
        _bar.SetResourceReference(Border.BackgroundProperty, "NavBg");
        _bar.SetResourceReference(Border.BorderBrushProperty, "Stroke");
        DockPanel.SetDock(_bar, Dock.Top);
        Content = new DockPanel { Children = { _bar, Web } };

        if (owner is { IsVisible: true })
            Owner = owner;
        if (onScreen)
        {
            WindowStartupLocation = Owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
            ShowInTaskbar = true;
            ShowActivated = ForegroundApp.IsKairos(); // never over a game being played
        }
        else
            WindowPlacement.OffScreen(this);
        SourceInitialized += (_, _) => ShareSiteWindow.DarkAndPrivate(this);
    }

    /// <summary>The size a page asks for, kept to a sensible window (a sign-in fits 520×680).</summary>
    internal static (double Width, double Height) SizeFor(Size? asked) =>
        asked is { } s && s.Width > 0 && s.Height > 0 ? (Math.Clamp(s.Width, 420, 1000), Math.Clamp(s.Height, 520, 900)) : (520, 680);

    /// <summary>Kairos's line over the page (<paramref name="key"/> a text key).</summary>
    internal void ShowHint(string key)
    {
        _hint.Text = Text.Get(key);
        _bar.Visibility = Visibility.Visible;
    }

    /// <summary>The page is in: the title follows its address, it can close itself, and Google's refusal gets the hint.</summary>
    internal void Opened(CoreWebView2 core)
    {
        core.SourceChanged += (_, _) =>
            Title = Uri.TryCreate(core.Source, UriKind.Absolute, out var uri) && uri.Host.Length > 0 ? $"{Text.Get("app")} – {uri.Host}" : Text.Get("app");
        core.WindowCloseRequested += (_, _) => Close();
        SiteHints.WatchGoogle(core, () => ShowHint("share.site.googleBlocked"));
    }
}
