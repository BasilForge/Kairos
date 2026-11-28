using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Kairos.App;
using Kairos.Ui.Pages;

namespace Kairos.Ui;

public partial class MainWindow : Window
{
    readonly SettingsViewModel _vm;
    readonly ClipsViewModel _clips;
    readonly ShareViewModel _share;
    /// <summary>The Library's chosen files on their way to the phone.</summary>
    readonly PhoneBatchViewModel _phone;
    readonly ConnectionsViewModel _accounts;
    /// <summary>Each page made when first shown and kept: making and laying one out again held the first frames of every switch (measured 2026-11-08).</summary>
    readonly Dictionary<string, Lazy<FrameworkElement>> _pages;
    string? _current;

    /// <param name="shareHost">Replaces the real FFmpeg/clipboard/browser link (used by --render).</param>
    /// <param name="accountsHost">Replaces the site sign-ins in Kairos's browser profile (used by --render).</param>
    public MainWindow(SettingsViewModel vm, IShareHost? shareHost = null, IAccountsHost? accountsHost = null)
    {
        _vm = vm;
        _clips = new ClipsViewModel(() => _vm.EffectiveFolder, () => _vm.HkSave, () => _vm.HkScreenshot);
        shareHost ??= new WpfShareHost(_vm.RememberShare, () => _vm.EffectiveFolder);
        _share = new ShareViewModel(shareHost, () => _vm.SharePrefs);
        _phone = new PhoneBatchViewModel(shareHost);
        _clips.Copies = new PlayableCopies(shareHost);
        _accounts = new ConnectionsViewModel(accountsHost ?? new WpfAccountsHost(this));
        SettingsApp.StartupTrace?.Invoke("window models");
        InitializeComponent();
        SettingsApp.StartupTrace?.Invoke("window xaml");
        DataContext = vm;
        LibraryBar.DataContext = _clips; // the Library's chosen clips
        PhoneLayer.DataContext = _phone;
        ShareLine.DataContext = _share; // a post going on with its panel closed
        // All sizes in one .ico, so Windows picks the right one for the taskbar, Alt+Tab and the title.
        Icon = NewAppIcon();
        SettingsApp.StartupTrace?.Invoke("window icon");
        // The Status page's load line and preview run only while it can be seen: not minimised, nor under the player.
        IsVisibleChanged += (_, _) => NoteShown();
        foreach (var layer in new FrameworkElement[] { PictureLayer, VideoLayer, EditorLayer })
            layer.IsVisibleChanged += (_, _) => NoteShown();
        System.ComponentModel.PropertyChangedEventHandler lastChanged = (_, e) =>
        {
            if (e.PropertyName is nameof(SettingsViewModel.LastClipPath) or null)
                OnLastClip(_vm.LastClipPath);
            if (e.PropertyName is nameof(SettingsViewModel.LastShotPath) or null)
                OnLastShot(_vm.LastShotPath);
        };
        _vm.PropertyChanged += lastChanged;
        _share.PropertyChanged += (_, _) =>
        {
            if (_share.IsOpen)
                GC.KeepAlive(ShareLayer); // built now if the window has not been idle yet
            ShareHost.Visibility = _share.IsOpen ? Visibility.Visible : Visibility.Collapsed;
        };
        // The share panel's XAML is the costliest piece of the window: it is built once the window is up and idle, so the
        // window appears sooner and the panel is ready before anyone opens it.
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => GC.KeepAlive(ShareLayer));
        _clips.ShareRequested += clip => _share.Open(clip.Path, clip.Thumbnail);
        _clips.PhoneRequested += chosen => _phone.Open([.. chosen.Select(c => c.Path)]);
        Closed += (_, _) => _phone.Close();
        _clips.EditRequested += clip => OpenEditor(clip.Path, clip.IsPicture, Edit.EditorMode.Library);
        _clips.PictureRequested += ShowPicture;
        PictureLayer.ShareRequested += clip => _share.Open(clip.Path, clip.Thumbnail);
        PictureLayer.ShowRequested += clip => _clips.ShowCommand.Execute(clip);
        PictureLayer.DeleteRequested += clip => _clips.DeleteCommand.Execute(clip);
        PictureLayer.Neighbor = _clips.NextPicture;
        // Videos play in Kairos's own player (with Edit)
        // ... growing out of the card it was opened from (by mouse or keys)
        _clips.VideoRequested += clip => VideoLayer.Show(clip, _current == "clips" ? (ClipsHost.Content as ClipsPage)?.PictureOf(clip) : null);
        VideoLayer.Neighbor = _clips.NextVideo;
        VideoLayer.FullScreenChanged += full =>
        {
            if (full ? _full.Take(FullHolder.Player) : _full.Release(FullHolder.Player))
                ApplyFull(full);
        };
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        VideoLayer.ShareRequested += clip => _share.Open(clip.Path, clip.Thumbnail);
        VideoLayer.ShowRequested += clip => _clips.ShowCommand.Execute(clip);
        VideoLayer.DeleteRequested += clip => _clips.DeleteCommand.Execute(clip);
        VideoLayer.KeepRequested += _clips.ToggleKeep;
        VideoLayer.SavePicture = (clip, seconds) => SavePicture(clip, seconds);
        // Kairos's players share one loudness (kept only when a clip is let go changed: nothing runs while it plays).
        VideoLayer.StartVolume = () => (_vm.SharePrefs.PreviewVolume, _vm.SharePrefs.PreviewMuted);
        VideoLayer.VolumeChosen += RememberVolume;
        Closed += (_, _) =>
        {
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
            VideoLayer.Hide();
            _clips.Watch(false);
            if (!_gaveWay) // the window in the new language shares the view model: its Gaming page is its own
                _vm.GamingPageShown(false);
        };
        VideoLayer.EditRequested += clip =>
        {
            Edit.EditorView? opened = null;
            try
            {
                opened = OpenEditor(clip.Path, isPicture: false, Edit.EditorMode.Library);
            }
            finally
            {
                // From the full-screen player the window stays full for the editor; one that did not open (a clip it cannot
                // read, or an error on the way) lets the window go.
                if (opened == null && _full.Release(FullHolder.Player))
                    ApplyFull(false);
            }
        };
        PictureLayer.EditRequested += picture => OpenEditor(picture.Path, isPicture: true, Edit.EditorMode.Library);
        // Share: the editor on the shared clip; its saved edit is shared from then on
        _share.EditRequested += path => OpenEditor(path, Engine.ClipOrganizer.IsPicture(path), Edit.EditorMode.Share);
        _jobs = new Edit.EditJobs(RenderEdit, path => App.RecycleBin.Send(path, App.RecycleBin.UserFlags))
        {
            Saved = path => App.CloudFolders.Saved(path, _vm.FreeLocalCopies),
        };
        Closed += (_, _) => _jobs.CancelAll();
        _idleLook.Tick += (_, _) => CloseIfIdle();
        // An update closes this window only when nothing here would be lost.
        _vm.InUse = () => _editor != null || _share.IsOpen || _share.IsBusy || _jobs.Busy || _phone.ShowingPhone;
        // The Status page's Latest card
        Action<string> share = path => ShowShare(path);
        _vm.ShareRequested += share;
        _vm.PictureRequested += ShowPicture;
        // The last clip in Kairos's own player, growing out of the Latest card's picture
        Action<string> video = path => VideoLayer.Show(LibraryItem(path), _current == "status" ? (PageHost.Content as StatusPage)?.LatestPicture : null);
        _vm.VideoRequested += video;
        Closed += (_, _) => _share.Close();
        // The settings outlive the window (another language makes a new one on them): closed, it answers them no more.
        Closed += (_, _) =>
        {
            _vm.PropertyChanged -= lastChanged;
            _vm.ShareRequested -= share;
            _vm.PictureRequested -= ShowPicture;
            _vm.VideoRequested -= video;
            _vm.NavigateRequested -= ShowPage;
        };
        // A key typed into a hotkey box is not run by the engine meanwhile (it listens for keys, it does not reserve them).
        Action<bool> typing = _vm.SetTypingHotkey;
        HotkeyBox.TypingChanged += typing;
        Closed += (_, _) => HotkeyBox.TypingChanged -= typing;
        // Closed with unsaved changes: "save them?" first, never dropped without a word.
        Closing += (_, e) =>
        {
            if (!_answered && _vm.AskBeforeClose())
                e.Cancel = true;
            else if (!Working && !_gaveWay && _editor?.Model is { } edit && !edit.Project.IsUnchanged && (edit.HasDraft || edit.IsJoined))
            {
                // An edit no draft keeps (one still on offer waits for its answer; joined clips are never drafted): Back's
                // question first, as the editor's own Back asks, never lost without a word
                e.Cancel = true;
                edit.CloseCommand.Execute(null);
            }
            else if (Working || ShareSites.HasWindows)
            {
                // A post or an edit's save still going (or a site window left open): the window goes, they finish, then
                // it closes (an edit's save was cancelled with the window, nothing written: review 2026-11-14).
                _editor?.Model.DropEmptyTexts(chosenToo: true); // an empty new text is no edit to come back to
                _editor?.Model.FlushDraft(); // a voice-over still recording lands in the draft
                e.Cancel = true;
                _closeWhenIdle = true;
                // Its phone codes go with the window the user closed (posts and saves carry on)
                _phone.Close();
                _share.Close();
                Hide();
                _idleLook.Start(); // an edit's save says nothing when it ends: looked at twice a second
            }
            else
            {
                _editor?.Model.DropEmptyTexts(chosenToo: true); // an empty new text is no edit to come back to
                _editor?.Model.FlushDraft(); // a voice-over still recording and the last second of edits, not drafted yet
                // Out of full screen for whichever layer holds it: the place remembered next is the window's own, not the screen's.
                VideoLayer.LeaveFull(); // the player's own pieces with it
                if (_full.Release(_full.Holder))
                    ApplyFull(false);
                ShrinkFromEditor(); // and the window's own size, not the editor's
            }
        };
        _share.PropertyChanged += (_, _) =>
        {
            if (_closeWhenIdle)
                Dispatcher.BeginInvoke(CloseIfIdle); // after the share's own step, never in the middle of it
        };
        Action windowsChanged = () => Dispatcher.BeginInvoke(CloseIfIdle);
        ShareSites.WindowsChanged += windowsChanged;
        Closed += (_, _) => ShareSites.WindowsChanged -= windowsChanged;
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true)
                _closeWhenIdle = _answered = false; // shown again: closing it asks and waits as the first time
        };
        Action<bool> close = save =>
        {
            _answered = true;
            Hide(); // gone at once, while the engine is told
            try
            {
                if (save)
                    _vm.SaveBeforeClose();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Not saved (the file held, the disk full): the window comes back with its changes, never left hidden.
                Engine.ObsLog.Warn($"settings: not saved as the window closed: {e.Message}");
                _answered = false;
                Show();
                return;
            }
            Close();
        };
        _vm.CloseAnswered += close;
        Closed += (_, _) => _vm.CloseAnswered -= close;
        _vm.SetTypingHotkey(false); // nothing left over from a window that closed while typing
        Title = Text.Get("app");
        // Drawn once from Fraunces (Kai + italic ro) and Aref Ruqaa (كا + slanted يرو), six times the size shown.
        // The light letters take the theme's text, the rose ones its accent as text, as the ring beside them does.
        void DrawWordmark()
        {
            if (CheckAccess()) // a window of a thread that has gone is skipped
                Wordmark.Source = WordmarkArt.Load(Text.IsArabic, Settings.ThemeColors.Rgb("TextPrimary"), Settings.ThemeColors.AccentText);
        }
        DrawWordmark();
        Settings.ThemeColors.Changed += DrawWordmark;
        Closed += (_, _) => Settings.ThemeColors.Changed -= DrawWordmark;
        Wordmark.Height = Text.IsArabic ? 28 : 22;
        FlowDirection = Text.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        // A narrow window keeps the side bar's icons (Root, not the window: the -min pictures show it too).
        foreach (var item in Nav.Children.OfType<RadioButton>())
        {
            item.ToolTip = item.Content;
            ToolTipService.SetIsEnabled(item, false);
        }
        Root.SizeChanged += (_, e) => FitSideBar(e.NewSize.Width);
        SettingsApp.StartupTrace?.Invoke("window wiring");

        _pages = new()
        {
            ["status"] = new(() => new StatusPage()),
            ["clips"] = new(() => new ClipsPage { DataContext = _clips }),
            ["capture"] = new(() => new CapturePage()),
            ["looks"] = new(() => new LooksPage()),
            ["quality"] = new(() => new QualityPage()),
            ["audio"] = new(() => new AudioPage()),
            ["hotkeys"] = new(() => new HotkeysPage()),
            ["voice"] = new(() => new SmartSavePage()),
            ["connections"] = new(() => new ConnectionsPage { DataContext = _accounts }),
            ["general"] = new(() => new GeneralPage()),
            ["donate"] = new(() => new DonatePage()),
        };

        foreach (var (button, page) in new (RadioButton, string)[]
                 {
                     (NavStatus, "status"), (NavClips, "clips"), (NavCapture, "capture"), (NavLooks, "looks"), (NavQuality, "quality"),
                     (NavAudio, "audio"), (NavHotkeys, "hotkeys"), (NavVoice, "voice"), (NavConnections, "connections"), (NavGeneral, "general"),
                     (NavDonate, "donate"),
                 })
        {
            button.Checked += (_, _) => ShowPage(page);
            System.Windows.Automation.AutomationProperties.SetName(button, button.Content as string ?? page);
        }
        NavLooks.Click += (_, _) => _vm.GamingView = GamingView.Hub; // pressed again on a feature's page: back to the hub
        ShowPage("status");
        SettingsApp.StartupTrace?.Invoke("window status page");
        vm.NavigateRequested += ShowPage;
        // Each page made and laid out once while the window is idle, one per idle moment: the first press of a page
        // then no longer stops its motion for 20-95 ms while it is built (measured on a 279 Hz screen).
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, WarmNextPage);
    }

    void WarmNextPage()
    {
        if (!IsLoaded)
            return;
        if (_pages.FirstOrDefault(p => !p.Value.IsValueCreated) is not { Value: { } next })
        {
            // Every menu is made in code: the first one made Fluent's menu, item and line styles and its text on its press
            // (measured 2026-11-27). Made here once at idle instead; never opened, nothing shown.
            new ContextMenu { Items = { new MenuItem { Header = Text.Get("audio.addNone") }, new Separator() } }
                .Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return;
        }
        var page = next.Value;
        page.DataContext ??= DataContext; // as the page host would give it: its bindings are made now, not on the press
        // The window's own room (a finite height: the Library's list makes only the cards that fit).
        var room = new Size(Math.Max(1, Scroller.ActualWidth), Math.Max(1, Scroller.ActualHeight));
        page.Measure(room);
        page.Arrange(new Rect(room));
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, WarmNextPage);
    }

    ShareOverlay? _shareLayer;

    /// <summary>The share panel, built on first use (see the constructor).</summary>
    ShareOverlay ShareLayer
    {
        get
        {
            if (_shareLayer == null)
            {
                _shareLayer = new ShareOverlay { DataContext = _share };
                _share.CopySizeAsked += _shareLayer.ShowCopySizes;
                ShareHost.Content = _shareLayer;
            }
            return _shareLayer;
        }
    }

    /// <summary>The share panel's emoji picker, out of its popup (for --render share-emoji).</summary>
    internal FrameworkElement TakeEmojiPicker() => ShareLayer.TakeEmojiPicker();

    /// <summary>Copy's sizes, placed under its tile (for --render share-copysizes).</summary>
    internal System.Windows.Controls.ContextMenu CopySizes() => ShareLayer.CopySizes();

    void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    void OnMaximize(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    void OnClose(object sender, RoutedEventArgs e) => Close();

    (Placement Place, double Caption, Thickness Resize, double MinWidth, double MinHeight)? _beforeFull;

    /// <summary>Who holds full screen: the player.</summary>
    readonly FullScreenOwner _full = new();

    /// <summary>False for the render harness: the holder still changes, the window never goes full or grows (its pictures are of the page).</summary>
    internal bool FullScreenAllowed = true;

    /// <summary>Maximized before full screen, which it left while not in use: maximized again once it is next activated.</summary>
    bool _maximizeWhenActive;

    void ApplyFull(bool full)
    {
        if (FullScreenAllowed)
            SetFullScreen(full);
    }

    /// <summary>
    /// The player fills this window's screen, over the taskbar too; then the window goes back as it was. Nothing of a
    /// window stays: no round corners or edge (the desktop showed in the corners), no top strip that drags it, no border that
    /// resizes it, no window buttons over the picture.
    /// </summary>
    void SetFullScreen(bool full)
    {
        var chrome = System.Windows.Shell.WindowChrome.GetWindowChrome(this);
        IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (full)
        {
            var place = new Placement { Length = System.Runtime.InteropServices.Marshal.SizeOf<Placement>() };
            GetWindowPlacement(hwnd, ref place);
            _beforeFull = (place, chrome.CaptionHeight, chrome.ResizeBorderThickness, MinWidth, MinHeight);
            var screen = System.Windows.Forms.Screen.FromHandle(hwnd);
            MinWidth = MinHeight = 0; // a small scaled screen: the whole of it, and not more
            chrome.CaptionHeight = 0;
            chrome.ResizeBorderThickness = new Thickness(0);
            WindowButtons.Visibility = Visibility.Collapsed;
            ShowWindowEdge(false);
            HoldPages(true);
            // Place, size and state in one step (set one by one, the window showed moved but not yet grown, the owner
            // 2026-11-11). shortcut: workspace = screen less the taskbar's offset on this screen; check a top/left taskbar.
            var (b, work) = (screen.Bounds, screen.WorkingArea);
            int dx = work.Left - b.Left, dy = work.Top - b.Top;
            var fill = place with { Flags = 0, Show = 1 /* SW_SHOWNORMAL */, Normal = new PlaceRect(b.Left - dx, b.Top - dy, b.Right - dx, b.Bottom - dy) };
            SetWindowPlacement(hwnd, ref fill);
            Topmost = IsActive;
        }
        else if (_beforeFull is { } before)
        {
            _beforeFull = null;
            Topmost = false;
            chrome.CaptionHeight = before.Caption;
            chrome.ResizeBorderThickness = before.Resize;
            WindowButtons.Visibility = Visibility.Visible;
            ShowWindowEdge(true);
            (MinWidth, MinHeight) = (before.MinWidth, before.MinHeight);
            // Its place, size and state in one step; Windows keeps it on a screen if its old one is gone. Hidden, minimized or
            // behind another window, it is put back without being shown or brought forward (maximized once next activated).
            (int show, _maximizeWhenActive) = FullScreenOwner.ShowOnLeave(before.Place.Show, IsVisible, WindowState is WindowState.Minimized, IsActive);
            var back = before.Place with { Flags = 0, Show = show };
            SetWindowPlacement(hwnd, ref back);
            HoldPages(false);
        }
    }

    /// <summary>
    /// The pages under the full-screen player or the editor keep their size: laid out again for the bigger window (the Library's
    /// cards and all), they held the window's thread as it grew and as it went back. <paramref name="moved"/>: how far the
    /// window's corner went from them as it grew, so they stay where they were on the screen while the editor fades in over them.
    /// </summary>
    void HoldPages(bool hold, Vector moved = default)
    {
        foreach (var behind in new FrameworkElement[] { SideBar, Body })
            if (hold)
            {
                (behind.Width, behind.Height, behind.HorizontalAlignment, behind.VerticalAlignment) =
                    (behind.ActualWidth, behind.ActualHeight, HorizontalAlignment.Left, VerticalAlignment.Top);
                behind.RenderTransform = new System.Windows.Media.TranslateTransform(moved.X, moved.Y);
            }
            else
                foreach (var held in new[] { WidthProperty, HeightProperty, HorizontalAlignmentProperty, VerticalAlignmentProperty, RenderTransformProperty })
                    behind.ClearValue(held);
    }

    /// <summary>The window's own place while the editor is open (<see cref="GrowForEditor"/>: grown, or left as it was when already as big).</summary>
    Placement? _beforeEditor;

    /// <summary>
    /// The editor's window (<see cref="EditorWindow"/>): grown around its middle and kept on its screen; maximized, or already as
    /// big, it stays. From the full-screen player it goes there in one step, never back to its own size on the way: false then,
    /// as what is under the editor does not stand still. Null when it grows a moment later (<paramref name="grew"/> runs then):
    /// the editor is first laid out, unseen, at the size it will have, and the window grows under a still of itself
    /// (<see cref="CoverForGrowing"/>). Grown first and bare, the screen showed the page jumped to the window's new corner and
    /// then nothing at all for the 70 ms that layout took (owner, 2026-11-21: "small flickers").
    /// </summary>
    bool? GrowForEditor(Action grew)
    {
        if (!FullScreenAllowed)
            return true;
        IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        var own = new Placement { Length = System.Runtime.InteropServices.Marshal.SizeOf<Placement>() };
        GetWindowPlacement(hwnd, ref own);
        bool fromFull = _full.Holder == FullHolder.Player && _beforeFull != null;
        if (fromFull)
            own = _beforeFull!.Value.Place; // its own place under the player's full screen
        _beforeEditor = own;
        var grown = own;
        if (own.Show == 1 /* SW_SHOWNORMAL */)
        {
            // shortcut: workspace = screen less the taskbar's offset on this screen, as SetFullScreen; check a top/left taskbar.
            var screen = System.Windows.Forms.Screen.FromHandle(hwnd);
            var (b, w) = (screen.Bounds, screen.WorkingArea);
            int dx = w.Left - b.Left, dy = w.Top - b.Top;
            var (width, height) = EditorWindow.Pixels(System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleX);
            grown = own with { Flags = 0, Normal = EditorWindow.Grow(own.Normal, new PlaceRect(w.Left - dx, w.Top - dy, w.Right - dx, w.Bottom - dy), width, height) };
        }
        if (fromFull)
        {
            _beforeFull = _beforeFull!.Value with { Place = grown }; // leaving full screen lands on the editor's size
            _full.Release(FullHolder.Player);
            SetFullScreen(false);
            HoldPages(true); // let go with full screen, at the window's own size still: held again under the editor
            return false;
        }
        if (grown.Normal != own.Normal)
        {
            var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
            HoldPages(true);
            (EditorLayer.Width, EditorLayer.Height, EditorLayer.HorizontalAlignment, EditorLayer.VerticalAlignment) =
                (Root.ActualWidth + (grown.Normal.Right - grown.Normal.Left - (own.Normal.Right - own.Normal.Left)) / dpi.DpiScaleX,
                Root.ActualHeight + (grown.Normal.Bottom - grown.Normal.Top - (own.Normal.Bottom - own.Normal.Top)) / dpi.DpiScaleY,
                HorizontalAlignment.Left, VerticalAlignment.Top);
            var opened = _editor;
            // The pages start at the window's left (its right in a right-to-left language) and top: as far as that corner goes.
            int across = FlowDirection == FlowDirection.RightToLeft ? grown.Normal.Right - own.Normal.Right : own.Normal.Left - grown.Normal.Left;
            var moved = new Vector(across / dpi.DpiScaleX, (own.Normal.Top - grown.Normal.Top) / dpi.DpiScaleY);
            GetWindowRect(hwnd, out var was);
            var cover = CoverForGrowing(hwnd, new PlaceRect(was.Left + grown.Normal.Left - own.Normal.Left, was.Top + grown.Normal.Top - own.Normal.Top,
                was.Right + grown.Normal.Right - own.Normal.Right, was.Bottom + grown.Normal.Bottom - own.Normal.Bottom));
            bool big = false, shown = false;
            void Grow()
            {
                big = true;
                HoldPages(true, moved);
                SetWindowPlacement(hwnd, ref grown);
                FillEditorLayer();
            }
            // The window as it is, grown, with the still off it; nothing but the still goes when the editor closed meanwhile.
            void Show()
            {
                if (shown)
                    return;
                shown = true;
                bool open = _editor == opened && _beforeEditor != null;
                if (open && !big)
                    Grow();
                cover?.Close();
                if (open)
                    grew();
            }
            if (cover == null)
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, Show); // once the editor is laid out
                return null;
            }
            // The still is drawn in the pass that lays the editor out. Three frames on it is on the screen, and the window
            // grows under it; three more and the window has drawn at its new size (its first frame there may come late). In
            // any case it goes after half a second: a still left over the window would look like a window that stopped.
            cover.ContentRendered += (_, _) => AfterFrames(3, () =>
            {
                if (shown || _editor != opened || _beforeEditor == null)
                {
                    Show();
                    return;
                }
                Grow();
                AfterFrames(3, Show);
            });
            var late = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            late.Tick += (_, _) =>
            {
                late.Stop();
                Show();
            };
            late.Start();
            cover.Show();
            return null;
        }
        return true;
    }


    /// <summary>The editor's layer as big as the window again (<see cref="GrowForEditor"/> gave it the grown window's size ahead).</summary>
    void FillEditorLayer()
    {
        foreach (var held in new[] { WidthProperty, HeightProperty, HorizontalAlignmentProperty, VerticalAlignmentProperty })
            EditorLayer.ClearValue(held);
    }

    /// <summary>The window's own size and place again after the editor; hidden, minimized or behind a game, never brought forward.</summary>
    void ShrinkFromEditor()
    {
        if (_beforeEditor is not { } own)
            return;
        _beforeEditor = null;
        FillEditorLayer();
        (int show, _maximizeWhenActive) = FullScreenOwner.ShowOnLeave(own.Show, IsVisible, WindowState is WindowState.Minimized, IsActive);
        var back = own with { Flags = 0, Show = show };
        SetWindowPlacement(new System.Windows.Interop.WindowInteropHelper(this).Handle, ref back);
        HoldPages(false);
        // The side bar fits the width the window ends at: a size made while the editor was open, then given back unchanged (a
        // window restored down under it, left behind a game), raises no SizeChanged of its own.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => FitSideBar(Root.ActualWidth));
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    internal record struct PlaceRect(int Left, int Top, int Right, int Bottom);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    internal record struct Placement(int Length, int Flags, int Show, int MinX, int MinY, int MaxX, int MaxY, PlaceRect Normal);

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetWindowPlacement(IntPtr window, ref Placement place);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetWindowPlacement(IntPtr window, ref Placement place);

    // Over the taskbar only while it is the window in use: Alt+Tab reaches everything else.
    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        NoteShown(); // back from behind a game
        if (_beforeFull != null)
            Topmost = true;
        if (_maximizeWhenActive && _beforeFull == null)
        {
            _maximizeWhenActive = false;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                if (_beforeFull == null)
                    WindowState = WindowState.Maximized;
            });
        }
    }

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        Dispatcher.BeginInvoke(DispatcherPriority.Background, NoteShown); // once the window that came forward is in front: a game?
        if (_beforeFull == null)
            return;
        Topmost = false;
        // Leaving "on top" puts a window above all the normal ones: back under the one that just came forward.
        IntPtr front = GetForegroundWindow(), own = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (front != IntPtr.Zero && front != own && (GetWindowLong(front, -20 /* GWL_EXSTYLE */) & 0x8 /* WS_EX_TOPMOST */) == 0)
            SetWindowPos(own, front, 0, 0, 0, 0, 0x13 /* SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE */);
    }

    void OnDisplayChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(FitScreens);

    protected override void OnDpiChanged(System.Windows.DpiScale oldDpi, System.Windows.DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        FitScreens();
    }

    /// <summary>
    /// The screens or their scale changed under full screen: the window fits none of them any more, and has no edge to take hold
    /// of. The player leaves full screen.
    /// </summary>
    void FitScreens()
    {
        if (_full.OnScreensChanged() == ScreensChanged.Leave)
            VideoLayer.LeaveFull();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int GetWindowLong(IntPtr window, int index);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

    void NoteShown()
    {
        // A window that gave way to the same one in another language says nothing more: hiding as it closed, it told the
        // view model the window was gone, and the new one's Status page lost its picture and figures (the owner, 2026-11-11).
        // A game in front on its screen covers it too: the live preview and the figures stop rather than run behind the game.
        // shortcut: seen again when the window is used, shown or changed; one left uncovered when the game closes, but not
        // used, waits for that (a click), when a later look should come from the game watcher's own change.
        if (!_gaveWay)
            _vm.WindowShown = IsVisible && WindowState != WindowState.Minimized
                && !PictureLayer.IsVisible && !VideoLayer.IsVisible && !EditorLayer.IsVisible
                && (IsActive || !global::Kairos.App.GameWatcher.GameCovers(new System.Windows.Interop.WindowInteropHelper(this).Handle));
    }

    bool _gaveWay;

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        bool max = WindowState == WindowState.Maximized;
        NoteShown();
        // A maximized custom-chrome window extends past the screen by the resize border; pad it back in.
        Root.Margin = max ? new Thickness(7) : new Thickness(0);
        MaxButton.Content = max ? "copy" : "square";
    }

    // Any touch of the mouse or the keyboard: a variable-refresh screen at its full rate before the answer is drawn.
    protected override void OnPreviewMouseMove(System.Windows.Input.MouseEventArgs e)
    {
        RefreshDriver.Touch();
        base.OnPreviewMouseMove(e);
    }

    protected override void OnPreviewMouseDown(System.Windows.Input.MouseButtonEventArgs e)
    {
        RefreshDriver.Touch();
        base.OnPreviewMouseDown(e);
    }

    protected override void OnPreviewMouseWheel(System.Windows.Input.MouseWheelEventArgs e)
    {
        RefreshDriver.Touch();
        base.OnPreviewMouseWheel(e);
    }

    protected override void OnPreviewKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        RefreshDriver.Touch();
        base.OnPreviewKeyDown(e);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        WindowFrame.UseDark(hwnd, !Settings.ThemeColors.Current.IsLight); // before its first frame; WindowFrame keeps it after
        // Its first appearance takes the loading screen's place at once: no Windows open animation (zoom and fade, about
        // 0.2 s more before it reads as open). Minimise, restore and close keep Windows's own.
        int still = 1;
        DwmSetWindowAttribute(hwnd, 3 /* DWMWA_TRANSITIONS_FORCEDISABLED */, ref still, sizeof(int));
        ContentRendered += AnimatedAgain;
        void AnimatedAgain(object? sender, EventArgs e)
        {
            ContentRendered -= AnimatedAgain;
            int animated = 0;
            DwmSetWindowAttribute(hwnd, 3, ref animated, sizeof(int));
        }
        ShowWindowEdge(true);
        void EdgeAgain()
        {
            if (CheckAccess() && _beforeFull == null) // full screen has no edge
                ShowWindowEdge(true);
        }
        Settings.ThemeColors.Changed += EdgeAgain;
        Closed += (_, _) => Settings.ThemeColors.Changed -= EdgeAgain;
        System.Windows.Interop.HwndSource.FromHwnd(hwnd)?.AddHook(SnapHook);
        LocationChanged += (_, _) => _maxOnScreen = null;
        MaxButton.LayoutUpdated += (_, _) => _maxOnScreen = null; // a resize, a new scale, the window buttons back after full screen
    }

    const int WmNcHitTest = 0x84, WmNcMouseMove = 0xA0, WmNcLButtonDown = 0xA1, WmNcLButtonUp = 0xA2, WmNcLButtonDblClk = 0xA3,
        WmNcMouseLeave = 0x2A2, HtMaxButton = 9;

    /// <summary>
    /// Windows 11 offers its Snap layouts over the maximize button only when the window says the mouse is on one; the
    /// button's hover, press and click then come as non-client messages, so they are drawn (its Tag) and run here.
    /// </summary>
    IntPtr SnapHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        bool onMax = wParam.ToInt64() == HtMaxButton;
        switch (msg)
        {
            case WmNcHitTest when OverMax(lParam):
                handled = true;
                return HtMaxButton;
            case WmNcMouseMove:
                if (!onMax)
                    MaxButton.Tag = null;
                else if (MaxButton.Tag == null)
                {
                    MaxButton.Tag = "hot";
                    TrackLeave(hwnd); // once per visit: Windows then sends the leave
                }
                break;
            case WmNcMouseLeave:
                MaxButton.Tag = null;
                break;
            case WmNcLButtonDown or WmNcLButtonDblClk when onMax:
                MaxButton.Tag = "down";
                handled = true;
                break;
            case WmNcLButtonUp when onMax:
                bool click = MaxButton.Tag as string == "down";
                MaxButton.Tag = "hot";
                if (click)
                    OnMaximize(MaxButton, new RoutedEventArgs());
                handled = true;
                break;
        }
        return IntPtr.Zero;
    }

    /// <summary>The maximize button on the screen (pixels), worked out once and again after the window moves or resizes.</summary>
    Rect? _maxOnScreen;

    bool OverMax(IntPtr lParam)
    {
        if (!MaxButton.IsVisible)
            return false; // full screen: no window buttons
        // Asked on every mouse move over the window: a rectangle kept, not a walk up the visual tree each time.
        _maxOnScreen ??= new Rect(MaxButton.PointToScreen(new Point()), MaxButton.PointToScreen(new Point(MaxButton.ActualWidth, MaxButton.ActualHeight)));
        long l = lParam.ToInt64();
        return _maxOnScreen.Value.Contains(new Point((short)(l & 0xFFFF), (short)((l >> 16) & 0xFFFF)));
    }

    static void TrackLeave(IntPtr hwnd)
    {
        var track = new TRACKMOUSEEVENT { cbSize = TrackSize, dwFlags = 0x2 | 0x10 /* TME_LEAVE | TME_NONCLIENT */, hwndTrack = hwnd };
        TrackMouseEvent(ref track);
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct TRACKMOUSEEVENT { public int cbSize; public uint dwFlags; public IntPtr hwndTrack; public uint dwHoverTime; }

    static readonly int TrackSize = System.Runtime.InteropServices.Marshal.SizeOf<TRACKMOUSEEVENT>();

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT track);

    /// <summary>Below this width the side bar shows icons only, names in tooltips (Windows' NavigationView does the same at 1008).</summary>
    const double CompactBelow = 1000;

    internal static bool IsCompact(double width) => width < CompactBelow;

    public static readonly DependencyProperty CompactSideBarProperty = DependencyProperty.RegisterAttached("CompactSideBar", typeof(bool), typeof(MainWindow),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    public static bool GetCompactSideBar(DependencyObject d) => (bool)d.GetValue(CompactSideBarProperty);

    public static void SetCompactSideBar(DependencyObject d, bool value) => d.SetValue(CompactSideBarProperty, value);

    /// <summary>The side bar for this window width: full, or icons only (only when the width crosses the line).</summary>
    void FitSideBar(double width)
    {
        bool compact = IsCompact(width);
        // Under the full-screen player or the editor it stays as it was (HoldPages); back, it fits the window again (ShrinkFromEditor).
        if (compact == GetCompactSideBar(SideBar) || _beforeFull != null || _beforeEditor != null)
            return;
        SideColumn.Width = new GridLength(compact ? 80 : 220); // 80: a 36 px round item with 12 + 10 px around it
        SetCompactSideBar(SideBar, compact);
        Wordmark.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        Brand.HorizontalAlignment = compact ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        Brand.Margin = compact ? new Thickness(0, 16, 0, 10) : new Thickness(20, 16, 0, 10);
        foreach (var child in Nav.Children)
            if (child is TextBlock heading)
                heading.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            else if (child is RadioButton item)
                ToolTipService.SetIsEnabled(item, compact);
    }

    void ShowWindowEdge(bool show)
    {
        IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        int corners = show ? 2 /* DWMWCP_ROUND */ : 1 /* DWMWCP_DONOTROUND */;
        uint stroke = Settings.ThemeColors.Rgb("Stroke"); // Kairos's #4E4241, or the theme's edge
        int border = show ? (int)((stroke & 0xFF) << 16 | (stroke & 0xFF00) | stroke >> 16) /* a COLORREF is BGR */ : unchecked((int)0xFFFFFFFE) /* DWMWA_COLOR_NONE */;
        DwmSetWindowAttribute(hwnd, 33 /* WINDOW_CORNER_PREFERENCE */, ref corners, sizeof(int));
        DwmSetWindowAttribute(hwnd, 34 /* BORDER_COLOR */, ref border, sizeof(int));
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    /// <summary>Opens the share panel for a clip (the tray's "Share last clip" lands here), on the Clips page.</summary>
    public ShareViewModel ShowShare(string clipPath)
    {
        VideoLayer.Hide(); // from the tray, over a clip still playing
        ShowPage("clips");
        var item = _clips.Items.FirstOrDefault(c => string.Equals(c.Path, clipPath, StringComparison.OrdinalIgnoreCase));
        _share.Open(clipPath, item?.Thumbnail);
        if (_share.Thumbnail == null && string.Equals(_share.ClipPath, clipPath, StringComparison.OrdinalIgnoreCase)) // not a post still going for another clip
            ShellThumbnail.Request(clipPath, image => Dispatcher.BeginInvoke(() => _share.Thumbnail ??= image));
        return _share;
    }

    /// <summary>Shows a screenshot in the window's own viewer.</summary>
    public void ShowPicture(ClipItem picture) => PictureLayer.Show(picture);

    Edit.EditorView? _editor;

    /// <summary>
    /// Opens the editor on a clip or screenshot (also for --render editor-*). A clip it cannot read (FFmpeg or the file
    /// missing) does not open; nothing else changes.
    /// </summary>
    /// <param name="captions">What Auto captions use (the render harness passes a stand-in).</param>
    /// <param name="mic">What records a voice-over (the render harness passes a stand-in).</param>
    public Edit.EditorView? OpenEditor(string path, bool isPicture, Edit.EditorMode mode, Edit.ICaptionMaker? captions = null, Engine.Audio.IMicRecorder? mic = null)
    {
        Engine.Edit.EditProject start;
        double aspect;
        int audioStreams = 0, sourceWidth = 0;
        double sourceFps = 0;
        Engine.Audio.TrackLayout? layout = null;
        // A clip's first picture comes from the editor's own reader a moment later: one read here held the window ~150 ms.
        System.Windows.Media.Imaging.BitmapSource? still = null;
        try
        {
            if (isPicture)
            {
                still = PictureClipboard.TryLoad(path);
                if (still == null)
                    return null;
                aspect = still.PixelWidth / (double)Math.Max(1, still.PixelHeight);
                start = Engine.Edit.EditProject.For(path, 0);
            }
            else
            {
                var info = Engine.Share.ClipTranscoder.Probe(path);
                aspect = info.Width / (double)Math.Max(1, info.Height);
                sourceWidth = info.Width;
                sourceFps = info.Fps;
                audioStreams = info.AudioStreams;
                layout = Engine.Audio.TrackLayout.Of(info);
                // The moments the recorder marked in it are its markers (a draft gone on with brings its own instead).
                start = Engine.Edit.EditProject.For(path, info.Duration).WithMarks(new Kairos.App.ClipMarks(Kairos.App.ClipMarks.DefaultPath).For(path));
                if (Engine.CursorTrail.Read(path, info.Duration) is { } pointer) // where the pointer was: a zoom can follow it
                    start = start with { Pointer = new Engine.Edit.PointerTrail(pointer, aspect) };
            }
        }
        catch (Exception e) when (e is Engine.Share.ShareException or IOException or InvalidOperationException)
        {
            return null;
        }
        // Auto captions run Whisper in a hidden Kairos process of their own (Kairos.exe --captions).
        captions ??= new Edit.CaptionMaker(Engine.Captions.CaptionModel.Default, Engine.Captions.CaptionModel.DefaultArabic, Engine.Captions.CaptionRuntime.Default,
            Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Kairos.exe"), () => Text.Language);
        // A voice-over records from the microphone the Audio page has. The measuring harness (never heard) has no recorder: its
        // walk presses every button, and must never open a microphone.
        mic ??= Edit.PlayerSession.Muted ? null : new Engine.Audio.MicRecorder(() => _vm.VoiceOverMic);
        Edit.EditorViewModel.CleanWorkFolder(_vm.EffectiveFolder); // one editor at a time: what is there was left behind
        string camera = Engine.ClipLibrary.CameraOf(path);
        var vm = new Edit.EditorViewModel(start, isPicture, mode, aspect, audioStreams, captions, layout, sourceWidth, sourceFps,
            !isPicture && File.Exists(camera) ? camera : null, pictureWidth: still?.PixelWidth ?? 0, mic: mic);
        // The look it was last left in; a picture render (--render, maybe on the real data folder) never writes it.
        vm.EditorLayout = Edit.EditorLookMemory.Load();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Edit.EditorViewModel.EditorLayout) && !Spring.Immediate)
                Edit.EditorLookMemory.Save(vm.EditorLayout);
        };
        vm.LookForDraft(); // an edit of this clip left unsaved: the editor asks whether to go on with it
        var view = new Edit.EditorView(vm);
        view.SetPicture(still);
        view.SavePicture = (clip, seconds) => SavePicture(clip, seconds, vm.OriginalSource);
        view.ListenAt(_vm.SharePrefs.PreviewVolume, _vm.SharePrefs.PreviewMuted); // as loud as the players were left
        view.VolumeChosen += RememberVolume;
        vm.ClipsRoot = _vm.EffectiveFolder;
        vm.Closed += CloseEditor;
        view.SaveChosen += replace => SaveFromEditor(view, vm, replace, mode);
        _editor = view;
        EditorLayer.Content = view;
        EditorLayer.Visibility = Visibility.Visible;
        // A window bigger than the normal one, not full screen (owner, 2026-11-15); from the full-screen player straight to it.
        // The whole editor fades in, about 150 ms (no FullScreenMotion), over the page it came from, which keeps its place on
        // the screen: its dark canvas shown first was "a black screen" (owner, 2026-11-21). From the full-screen player only
        // its content fades, over its canvas: the window under it is on its way out of full screen. A picture render jumps
        // (Spring.Immediate).
        void FadeIn(UIElement? fading)
        {
            if (fading == null)
                return;
            var fade = new Spring(v => fading.Opacity = v, 1500, 77) { Cached = fading }; // a picture fading, not the whole editor drawn each frame
            fade.Jump(0);
            fade.To(1);
        }
        view.Opacity = 0; // unseen until the window has grown (the still's window, shown, draws this one too)
        if (GrowForEditor(() => FadeIn(view)) is { } inPlace)
        {
            view.Opacity = 1;
            FadeIn(inPlace ? view : view.Content as UIElement);
        }
        return view;
    }

    void RememberVolume(double volume, bool muted)
    {
        var copy = _vm.SharePrefs.Copy();
        (copy.PreviewVolume, copy.PreviewMuted) = (volume, muted);
        _vm.RememberShare(copy);
    }

    readonly Edit.EditJobs _jobs;

    /// <summary>The process is ending (the window's dispatcher has stopped): stops saves and waits briefly for them to remove their part files.</summary>
    public void FinishEdits() => _jobs.CancelAndWait(TimeSpan.FromSeconds(5));

    /// <summary>Writes an edit to <paramref name="part"/> (on a background thread; WPF drawing goes to this window's thread).</summary>
    string RenderEdit(Engine.Edit.EditProject p, string part, IProgress<double> progress, CancellationToken ct)
    {
        if (Engine.ClipOrganizer.IsPicture(p.Source))
            return Dispatcher.Invoke(() => Edit.PictureComposer.Save(p.Source, p, part));
        var info = Engine.Share.ClipTranscoder.Probe(p.Source);
        var export = p.Export;
        // A trim alone that starts on a key frame is copied in the clip's own format (never from a joined working file).
        if (Engine.Edit.ExportRules.CopiesAsItIs(export, info.VideoCodec) && p.PlainTrim is { } trim && !Engine.Edit.ClipJoiner.IsWorkFile(p.Source)
            && Engine.Share.ClipCutter.StartsOnKeyFrame(p.Source, trim.Start, info.Fps))
            return Engine.Share.ClipCutter.Cut(p.Source, part, trim.Start, trim.End, progress, ct, allTracks: true).Path;
        string overlays = Path.Combine(Engine.TempFolder.Default, "edit-" + Guid.NewGuid().ToString("N"));
        try
        {
            // Only the end the page asked for (a GIF keeps at most its last 20 s), cut before it is written.
            double last = export?.LastSeconds ?? 0;
            if (export is { IsGif: true })
                last = last > 0 ? Math.Min(last, Engine.Edit.ExportRules.GifSeconds) : Engine.Edit.ExportRules.GifSeconds;
            var edit = last > 0 ? p.KeepLast(last) : p;
            // Each drawn item as a small transparent picture (FFmpeg lays it over in its place and time), one at a time on
            // the window's thread so the window keeps answering between them.
            // A 9:16 edit is made on its frame (1080 wide, more when the page asks for more): items, zoom and size are of it.
            // Else on the clip's picture as it is turned: a quarter turn swaps its width and height.
            var (frameW, frameH) = edit.Frame == null ? edit.OutputSize(info.Width, info.Height)
                : Engine.Edit.FrameLayout.Size(Math.Max(Engine.Share.SharePlanner.VerticalWidth, export?.Height ?? 0));
            var pngs = new Dictionary<Guid, Engine.Edit.Overlay>();
            // An added sound or a voice-over take heard in the edit, as the videos and pictures below: never saved without it
            if (edit.Items.OfType<Engine.Edit.SoundItem>().Any(s => s.Level > 0 && Engine.Edit.Tracks.Heard(edit, s) && !File.Exists(Engine.Edit.KairosSounds.Resolve(s.File))))
                throw new FileNotFoundException("A sound was moved or deleted.");
            foreach (var item in edit.Items.Where(i => i is not Engine.Edit.BlurItem and not Engine.Edit.SoundItem and not Engine.Edit.EffectItem && edit.Visible(i).Any() && Engine.Edit.Tracks.Shown(edit, i)))
            {
                ct.ThrowIfCancellationRequested();
                if (item is Engine.Edit.VideoItem overVideo)
                {
                    if (!File.Exists(overVideo.File))
                        throw new FileNotFoundException("A video over the video was moved or deleted."); // never saved without it
                    if (Dispatcher.Invoke(() => Edit.ItemRenderer.Played(item, frameW, frameH, overlays)) is { } masked)
                        pngs[item.Id] = masked; // its mask's shape, when it has one
                    continue; // FFmpeg reads its file itself: no picture of it is drawn
                }
                if (item is Engine.Edit.ImageItem { File: var picture } && !File.Exists(Engine.Edit.Stickers.Resolve(picture)))
                    throw new FileNotFoundException("A picture over the video was moved or deleted."); // never saved without it
                pngs[item.Id] = Dispatcher.Invoke(() => Edit.ItemRenderer.Played(item, frameW, frameH, overlays)) // FFmpeg plays a GIF itself (its mask's shape with it)
                    ?? (item is Engine.Edit.TextItem words && Edit.ItemRenderer.HasStates(words)
                        ? Dispatcher.Invoke(() => Edit.ItemRenderer.RenderStates(words, frameW, frameH, overlays)) // one picture per word said or letter typed
                        : Dispatcher.Invoke(() => Edit.ItemRenderer.RenderPng(item, frameW, frameH, overlays)));
            }
            var graph = Engine.Edit.EditGraph.Build(edit, frameW, frameH, info.Fps, info.AudioStreams, pngs,
                Engine.Audio.TrackLayout.Of(info));
            Engine.Edit.SizeTarget? size = null;
            if (export is { MaxMb: > 0, IsGif: false })
            {
                // Written to the size in one pass, at what a share copy of the asked picture would get: a smaller picture
                // or fewer frames only where the size needs them, and only the mix.
                // Turned by a quarter, a size asked for is the picture's short side (EditGraph.WithOutput): planned lying down, the same pixels.
                var (ownW, ownH) = edit.Turned.Quarter ? (Math.Max(info.Width, info.Height), Math.Min(info.Width, info.Height)) : (info.Width, info.Height);
                int height = export.Height > 0 ? export.Height : ownH;
                var shaped = info with { Height = height, Width = (int)Math.Round(ownW * (double)height / ownH / 2) * 2, Fps = export.Fps > 0 ? export.Fps : info.Fps };
                var share = Engine.Share.SharePlanner.CopyPlan(export.MaxMb, shaped, 0, edit.OutputDuration);
                graph = graph.WithOutput(share.Height < shaped.Height ? share.Height : export.Height, share.Fps < shaped.Fps - 0.5 ? share.Fps : export.Fps).MixOnly();
                long audio = share.AudioBitrate > 0 ? share.AudioBitrate : Engine.Share.SharePlanner.AudioBitrateOf(info);
                size = new(share.VideoBitrate, audio > 0 ? audio : 192_000, Engine.Share.SharePlanner.CopySpec(export.MaxMb).MaxBytes);
            }
            else if (export is { Height: > 0 } or { Fps: > 0 })
                graph = graph.WithOutput(export.Height, export.Fps);
            string? format = export is { IsGif: false } ? export.Format : export is { IsGif: true } ? "h264" : null;
            if (edit.Turned.Quarter) // the clip's height is now the picture's width: H.264 or not by its longer side
                format ??= Engine.Edit.EditExporter.DefaultFormat(info.VideoCodec, Math.Max(info.Width, info.Height));
            var codec = (format ?? Engine.Edit.EditExporter.DefaultFormat(info.VideoCodec, info.Width)) switch { "av1" => Settings.VideoCodec.Av1, "hevc" => Settings.VideoCodec.Hevc, _ => Settings.VideoCodec.H264 };
            // As recorded, the recorder's own plan (as an edit was always written); a quality the page chose, a step down from it.
            var quality = export?.Quality ?? Engine.Edit.ExportQuality.AsRecorded;
            var plan = Engine.Edit.ExportRules.Plan(quality, codec, _vm.Quality, frameW, frameH, (int)Math.Round(info.Fps), _vm.CustomCq, _vm.CustomMbps);
            if (size != null)
                size = Engine.Edit.ExportRules.Within(size, quality, plan); // a size too: the smaller of the two
            size = Engine.Edit.ExportRules.WithRate(export, size, 192_000); // Custom: its rate (the sound as an export always had it)
            Engine.ObsLog.Info($"editor: saved, tracks in {info.AudioStreams}, out {graph.AudioStreams.Count}, sound {(graph.Audio.Contains("amix") ? "mixed again" : "as it was")}");
            bool gif = export is { IsGif: true };
            var first = gif ? new Progress<double>(v => progress.Report(v * 0.7)) : progress;
            string written = Engine.Edit.EditExporter.Export(edit.Source, part, graph, plan, first, ct, format, size).Path;
            if (!gif)
                return written;
            // The edit's end first, then the GIF made from it.
            var rest = new Progress<double>(v => progress.Report(0.7 + v * 0.3));
            try
            {
                return Engine.Share.GifMaker.Make(written, written + ".final" + export!.Extension, 0, Engine.Share.ClipTranscoder.Probe(written).Duration, rest, ct).Path;
            }
            finally
            {
                Engine.Share.ClipTranscoder.TryDelete(written);
            }
        }
        finally
        {
            try
            {
                if (Directory.Exists(overlays))
                    Directory.Delete(overlays, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // left for the next clean-up: a refusal here must not turn a saved edit into a failure
            }
        }
    }

    /// <summary>
    /// Saves the edit as the user chose (a new copy, or in place of the original) while the editor stays up with its
    /// progress; once it is written the editor goes by itself, back to where it was opened: the Library (which shows the
    /// new clip), or the share panel, which shares the saved clip from then on. A cancel or a failure goes back to editing.
    /// </summary>
    void SaveFromEditor(Edit.EditorView view, Edit.EditorViewModel vm, bool replace, Edit.EditorMode mode)
    {
        var project = vm.IsPicture ? vm.Project : vm.Project with { Export = vm.ExportChoice };
        view.Suspend(); // the preview lets go of the clip (replacing it needs that)
        replace &= !vm.IsJoined; // the source is a working file: there is no one original to replace
        var job = _jobs.Start(project, replace, releaseSource: () =>
        {
            VideoLayer.Hide();
            PictureLayer.Hide();
            _share.Release();
        });
        vm.BeginSaving(replace, job.Cancel);
        job.ProgressChanged += vm.ReportSaving;
        job.Completed += saved =>
        {
            vm.FinishSaving();
            _clips.RefreshSoon(live: true); // the new clip shows as new
            void Leave()
            {
                if (_editor != view)
                    return;
                CloseEditor();
                if (mode == Edit.EditorMode.Share)
                    _share.UseSaved(saved, vm.OriginalSource);
                else
                {
                    VideoLayer.Hide();
                    PictureLayer.Hide();
                    ShowPage("clips");
                }
            }
            if (mode == Edit.EditorMode.Share || vm.IsPicture)
            {
                // A moment for the full ring and its check, then back where the editor came from (nothing to press).
                var back = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
                back.Tick += (_, _) =>
                {
                    back.Stop();
                    Leave();
                };
                back.Start();
                return;
            }
            vm.NextChosen += what =>
            {
                if (what == "folder")
                {
                    App.ShellPaths.OpenFolder(System.IO.Path.GetDirectoryName(saved)!);
                    return;
                }
                Leave();
                if (what == "share")
                    _share.Open(saved, null);
            };
            vm.AskNext();
        };
        job.Failed += why =>
        {
            view.Resume();
            if (why.Length == 0)
                vm.EndSaving(); // cancelled: back to editing
            else
                vm.FailSaving(why);
        };
    }

    /// <summary>Closes the editor at once (the --perf harness; the user leaves it with Back).</summary>
    internal void CloseEditorNow() => CloseEditor();

    /// <summary>What a press opened over the area being walked goes (the measuring harness).</summary>
    internal void CloseOverWalk()
    {
        if (_editor != null)
            CloseEditor();
        _share.Close();
    }

    /// <summary>The editor while it is open (the measuring harness).</summary>
    internal Edit.EditorView? EditorNow => _editor;

    /// <summary>Closes the editor.</summary>
    void CloseEditor()
    {
        _editor?.Close();
        _editor?.Model.DeleteWorkFiles();
        _editor = null;
        EditorLayer.Content = null;
        _vm.RefreshCaptionModel(); // the editor may have downloaded it
        EditorLayer.Visibility = Visibility.Collapsed;
        ShrinkFromEditor(); // the normal window again, on the page it came from
    }

    /// <summary>
    /// The player's or the editor's picture at <paramref name="seconds"/> of <paramref name="clip"/> saved as a screenshot (off
    /// the window's thread); the Library shows it as new. False when it could not be saved.
    /// </summary>
    async Task<bool> SavePicture(string clip, double seconds, string? nameFrom = null)
    {
        string root = _vm.EffectiveFolder;
        bool perApp = _vm.PerAppFolders;
        try
        {
            string path = await Task.Run(() => Engine.ScreenshotWriter.FromClip(clip, seconds, root, perApp, DateTime.Now, nameFrom));
            Engine.ObsLog.Info("picture saved from a clip");
            _clips.RefreshSoon(live: true);
            return true;
        }
        catch (Exception e) when (e is Engine.Share.ShareException or IOException or UnauthorizedAccessException or System.Runtime.InteropServices.ExternalException)
        {
            Engine.ObsLog.Warn($"picture from a clip not saved: {e.GetType().Name}");
            return false;
        }
    }

    /// <summary>A clip in Kairos's own player (also for --render video-viewer).</summary>
    public void ShowVideo(ClipItem video) => VideoLayer.Show(video);

    /// <summary>Shows the screenshot at <paramref name="path"/>, as its Library card when it is listed.</summary>
    public void ShowPicture(string path) => PictureLayer.Show(LibraryItem(path));

    /// <summary>The Library's card for a clip or picture, or one made for it when the page has not listed it yet.</summary>
    ClipItem LibraryItem(string path)
    {
        var known = _clips.Items.FirstOrDefault(c => string.Equals(c.Path, path, StringComparison.OrdinalIgnoreCase));
        if (known != null)
            return known;
        var file = new FileInfo(path);
        return new ClipItem
        {
            Path = path, Name = Path.GetFileNameWithoutExtension(path), App = Engine.ClipLibrary.GroupOf(_vm.EffectiveFolder, path),
            Time = file.Exists ? file.LastWriteTime : DateTime.Now, Size = file.Exists ? file.Length : 0,
            Kind = Engine.ClipLibrary.KindOf(path) ?? Engine.ClipKind.Video,
            IsKept = _clips.IsKept(path),
            // The Status page's latest card: its picture shows at once while the clip or screenshot opens.
            Thumbnail = string.Equals(path, _vm.LastClipPath, StringComparison.OrdinalIgnoreCase) ? _vm.LastClipThumbnail
                : string.Equals(path, _vm.LastShotPath, StringComparison.OrdinalIgnoreCase) ? _vm.LastShotThumbnail : null,
        };
    }

    /// <summary>Kairos's mark, made anew for each window (the sign-in and site windows use it too): an icon's decoder belongs to the thread that made it, and those windows open on others.</summary>
    public static System.Windows.Media.ImageSource NewAppIcon() =>
        System.Windows.Media.Imaging.BitmapFrame.Create(new MemoryStream(AppIconArt.Ico()),
            System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);

    string? _lastClip;

    /// <summary>
    /// A clip or recording was saved (or the last one deleted) while the Clips page is open: it shows at once, marked
    /// new. Only what changed on disk is added (the scan takes a few milliseconds).
    /// </summary>
    void OnLastClip(string? path)
    {
        if (string.Equals(path, _lastClip, StringComparison.OrdinalIgnoreCase))
            return;
        bool first = _lastClip == null;
        _lastClip = path;
        if (!first && _current == "clips")
            _clips.RefreshSoon(live: true);
    }

    string? _lastShot;

    /// <summary>A screenshot taken while the Clips page is open shows at once, like a clip.</summary>
    void OnLastShot(string? path)
    {
        if (string.Equals(path, _lastShot, StringComparison.OrdinalIgnoreCase))
            return;
        // Unlike clips, the engine reports none until one is taken, so any new one is news.
        _lastShot = path;
        if (path != null && _current == "clips")
            _clips.RefreshSoon(live: true);
    }

    /// <summary>The Library's view model (the render harness chooses cards with it).</summary>
    internal ClipsViewModel Library => _clips;

    /// <summary>The chosen files' card to the phone as it looks in <paramref name="state"/>, with no server (for --render).</summary>
    internal void ShowPhoneForRender(string state) => _phone.ShowForRender(state);

    Spring? _pageRise;
    bool _pageFades;
    readonly System.Windows.Media.TranslateTransform _pageMove = new();

    public void ShowPage(string page)
    {
        if (_current == page)
            return;
        _current = page;
        _vm.OnStatusPage = page == "status";
        _vm.GamingPageShown(page == "looks"); // a game's achievements open only while this page shows
        bool clips = page == "clips";
        if (clips)
        {
            GpuVideo.WarmUp(); // a clip is likely opened next
            Edit.EditorView.WarmUp(); // or edited
        }
        var content = _pages[page].Value;
        // What a kept page lists is fetched again each time it shows; the Library looks off the window's thread, and watches
        // its folder only while it shows.
        if (clips)
            _clips.RefreshSoon(); // only adds or drops what changed on disk
        else if (page == "connections")
            _ = _accounts.Refresh();
        _clips.Watch(clips);
        // The Clips page stays laid out in its own host: coming back shows the same cards at once.
        PageColumn.MaxWidth = page == "status" ? 1180 : 860; // settings stay a readable width
        if (clips)
            ClipsHost.Content ??= content;
        else
            PageHost.Content = content;
        Scroller.Visibility = clips ? Visibility.Collapsed : Visibility.Visible;
        ClipsHost.Visibility = clips ? Visibility.Visible : Visibility.Collapsed;
        LibraryBarLayer.Visibility = ClipsHost.Visibility; // the chosen clips' bar floats over the Library only
        if (clips)
            PageHost.Content = null;
        else
            Scroller.ScrollToTop(); // the Library keeps its own place
        // A short rise: the page comes in with the rose piece, instead of snapping into place.
        _pageFades = !clips;
        _pageRise ??= new Spring(v =>
        {
            PageColumn.Opacity = _pageFades ? 0.5 + 0.5 * Math.Clamp(v, 0, 1) : 1; // readable from the first frame
            _pageMove.Y = (1 - v) * 8;
        }, 1400, 75);
        (clips ? PageColumn : (FrameworkElement)ClipsHost).RenderTransform = null;
        (clips ? ClipsHost : (FrameworkElement)PageColumn).RenderTransform = _pageMove;
        _pageRise.Jump(0);
        // A settings page moves as a picture of itself; not the Library: its picture would hold every card (and it does not fade).
        _pageRise.Cached = clips ? null : PageColumn;
        _pageRise.To(1);
        foreach (var child in Nav.Children.OfType<RadioButton>())
            if (child.Name.Equals("Nav" + page, StringComparison.OrdinalIgnoreCase))
                child.IsChecked = true;
    }

    /// <summary>The unsaved question was answered (or is not to be asked): the window closes without asking again.</summary>
    bool _answered;

    /// <summary>A share still preparing or posting, or an edit still being saved: closing the window would cancel it.</summary>
    internal bool Working => _share.IsBusy || _jobs.Busy;

    /// <summary>
    /// Gives way to the same window in another language: nothing is asked (the view model and the changes waiting for Save
    /// go to the new window). Hidden at once; a share or an edit still under way finishes first (closing cancels it).
    /// </summary>
    public void CloseForSwap()
    {
        _answered = true;
        _gaveWay = true;
        if (!Working)
        {
            Close();
            return;
        }
        Hide();
        var wait = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        wait.Tick += (_, _) =>
        {
            if (Working)
                return;
            wait.Stop();
            Close();
        };
        wait.Start();
    }

    /// <summary>Closed while a post was going: hidden until it ends (and every site window has closed), then closed for real.</summary>
    bool _closeWhenIdle;

    void CloseIfIdle()
    {
        if (!_closeWhenIdle)
            _idleLook.Stop(); // shown again meanwhile
        else if (!IsVisible && !Working && !ShareSites.HasWindows)
        {
            _idleLook.Stop();
            _closeWhenIdle = false;
            Close();
        }
    }

    /// <summary>The window hidden while a save finishes: whether it can close now, twice a second (<see cref="CloseIfIdle"/>).</summary>
    readonly System.Windows.Threading.DispatcherTimer _idleLook = new() { Interval = TimeSpan.FromMilliseconds(500) };
}
