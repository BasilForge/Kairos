using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Kairos.Engine.Edit;

namespace Kairos.Ui.Edit;

/// <summary>
/// The editor page over the window. Keys (Space, S, Delete, arrows, Esc, Ctrl+Z, Ctrl+Y) go to the view model unless a
/// text box is being typed in. The window fills the preview and the timeline.
/// </summary>
public partial class EditorView : UserControl
{
    static int _warmed;

    /// <summary>
    /// Compiles the editor's code on a thread of its own when the Library shows (a clip may be edited next): the first open
    /// compiled it on the window's thread, 141 of its 246 ms where a later open took 59 (measured 2026-11-28). Once a run.
    /// </summary>
    internal static void WarmUp()
    {
        if (Interlocked.Exchange(ref _warmed, 1) == 1)
            return;
        new Thread(() =>
        {
            try
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                int methods = CompileAhead();
                Engine.ObsLog.Info($"editor warm-up: {methods} methods in {clock.ElapsedMilliseconds} ms");
            }
            catch (Exception e)
            {
                Engine.ObsLog.Warn("editor warm-up: " + e.GetType().Name); // the rest is compiled when first needed, as before
            }
        }) { IsBackground = true, Priority = ThreadPriority.Lowest, Name = "Kairos editor warm-up" }.Start();
    }

    /// <summary>
    /// Compiles every method of the editor's own types (Kairos.Ui.Edit, Kairos.Engine.Edit); how many. Generic ones are left:
    /// what they are compiled for is known only when called.
    /// </summary>
    internal static int CompileAhead()
    {
        int methods = 0;
        const System.Reflection.BindingFlags all = System.Reflection.BindingFlags.DeclaredOnly | System.Reflection.BindingFlags.Public
            | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static;
        foreach (var type in typeof(EditorView).Assembly.GetTypes())
        {
            if (type.Namespace is not ("Kairos.Ui.Edit" or "Kairos.Engine.Edit") || type.ContainsGenericParameters)
                continue;
            foreach (var method in type.GetMethods(all).Cast<System.Reflection.MethodBase>().Concat(type.GetConstructors(all)))
                if (!method.IsAbstract && !method.ContainsGenericParameters && method.GetMethodBody() != null)
                {
                    System.Runtime.CompilerServices.RuntimeHelpers.PrepareMethod(method.MethodHandle);
                    methods++;
                }
        }
        return methods;
    }

    public EditorView(EditorViewModel vm)
    {
        InitializeComponent();
        BackdropBrush.Visual = PreviewImage; // the blurred background is the picture itself, whichever way it is drawn
        DataContext = vm;
        Model = vm;
        _canvas = new EditCanvas(vm);
        // Over the picture and the room around it inside the picture area's margins (a press in the margin band does not reach it).
        PreviewArea.Children.Add(_canvas);
        // One timeline for both looks (a picture's is its layers list): its panel's row decides its height.
        _timeline = new EditTimeline(vm);
        TimelineHost.Content = _timeline;
        _timeline.TrackNamePressed += () => Dispatcher.BeginInvoke(FocusTrackName, DispatcherPriority.Loaded);
        _timeline.TrackRenameAsked += OnTrackRenameAsked;
        vm.RowsChanged += _timeline.InvalidateVisual;
        // About 250 ms, most of it in the first 150, settling close enough that no end jump shows; a picture render jumps (Spring.Immediate).
        _look = new Spring(ShowLookMotion, 500, 44) { Tolerance = 0.002 };
        PreviewArea.RenderTransform = _glideAt;
        _look.Jump(1);
        vm.LookChanging += () => _pictureWas = PictureBox();
        _sheet = new Reveal(Sheet, rise: 10);
        _overlay = new Reveal(PlayOverlay, rise: 6, tabbable: true);
        // Host column 3: Advanced's panel, or Simple's sheet opening and shutting in about 150 ms (never below 0: a GridLength cannot be).
        _column = new Spring(v => Host.ColumnDefinitions[3].Width = new GridLength(Math.Max(0, v)), 1500, 78) { Tolerance = Spring.InPixels };
        MakeTiles();
        ApplyLook();
        // The library's pane over the picture shuts on a press anywhere but on it or its rail.
        PreviewMouseDown += (_, e) =>
        {
            if (_library is { FlyoutOpen: true } && !(e.OriginalSource is Visual at && (at.IsDescendantOf(LibraryFlyout) || at.IsDescendantOf(LibraryCard))))
                _library.CloseFlyout();
        };
        SizeChanged += (_, _) => ApplyLook();
        ShowKeyTips();
        _playback = new EditorPlayback(vm, SetPicture, ShowPlaying);
        _playback.StillRead += OnStillRead;
        ShowMuted(false);
        StartVideo();
        vm.SaveAsked += AskSave;
        vm.PickAsked += kind => OpenPicker(kind);
        EndStepsOnRelease(this, vm.EndAmend);
        vm.PropertyChanged += OnCaptionsChanged;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(EditorViewModel.AskingRecaption) && vm.AskingRecaption)
                Dispatcher.BeginInvoke(() => KeepCaptionsButton.Focus(), DispatcherPriority.Input);
        };
        _noteTimer.Tick += (_, _) =>
        {
            _noteTimer.Stop();
            Model.DismissCaptionsNote();
        };
        _thumbTimer.Tick += (_, _) =>
        {
            _thumbTimer.Stop();
            MakeThumbs();
        };
        Loaded += (_, _) =>
        {
            Focus();
            Kairos.Settings.ThemeColors.Changed += OnThemeChanged;
            ShowKind(); // a theme chosen while it was away
        };
        Unloaded += (_, _) => Kairos.Settings.ThemeColors.Changed -= OnThemeChanged;
        PreviewHost.SizeChanged += (_, _) => ShowZoom();
        FrameHost.SizeChanged += (_, _) => ApplyFrame();
        // Simple's play bar over the picture: the mouse on the picture wakes it, and it keeps to the picture's own bottom.
        PictureRoom.PreviewMouseMove += OnPictureMouseMove;
        PictureRoom.MouseLeave += (_, _) => WakeOverlay();
        PlayOverlay.IsKeyboardFocusWithinChanged += (_, _) => WakeOverlay();
        _overlayIdle.Tick += (_, _) => OnOverlayStill();
        PictureFrame.SizeChanged += (_, _) => PlaceOverlay();
        PreviewArea.SizeChanged += (_, _) => PlaceOverlay();
        ShowSections();
        ShowTabs();
        PanelTabs.SizeChanged += (_, _) => ShowTabWords(); // the panel's width, or the strip just shown
        ShowKind();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(EditorViewModel.EditorLayout))
            {
                ApplyLook();
                StartLookMotion(); // the picture glides to its new place, the panels fade in
            }
            if (e.PropertyName is nameof(EditorViewModel.PageSections))
                ShowSections();
            if (e.PropertyName is nameof(EditorViewModel.PageTabs) or nameof(EditorViewModel.Tab))
                ShowTabs();
            if (e.PropertyName is nameof(EditorViewModel.SelectedItem) or nameof(EditorViewModel.EditMode))
                WakeOverlay(); // the play bar never covers what is chosen on the picture or drawn there
            if (e.PropertyName is nameof(EditorViewModel.SimpleTool))
                SheetScroller.ScrollToTop(); // another tile's sheet opens at its top
            if (e.PropertyName is nameof(EditorViewModel.SimpleTool) or nameof(EditorViewModel.SheetSections))
                ShowSheet();
            if (e.PropertyName is nameof(EditorViewModel.ShowingShortcuts) && vm.ShowingShortcuts)
            {
                FillShortcuts(KeysLeft, EditorShortcuts.Left);
                FillShortcuts(KeysRight, EditorShortcuts.Right);
            }
            if (e.PropertyName is nameof(EditorViewModel.Page))
                ShowKind();
            if (e.PropertyName is nameof(EditorViewModel.Takes) && _library?.Pane(LibraryTab.Sound) is LibraryPane sounds)
                sounds.Update(LibraryPanes.Tiles(Model, LibraryTab.Sound)); // a new take shows under Recorded
            if (e.PropertyName is nameof(EditorViewModel.Project))
            {
                ApplyFrame();
                ShowParts();
            }
            if (e.PropertyName is nameof(EditorViewModel.SelectedParts) or nameof(EditorViewModel.SimpleTool))
                ShowParts(); // the header's hint follows the step
            if (e.PropertyName is nameof(EditorViewModel.PlayheadOutput) or nameof(EditorViewModel.Project))
                ShowTime();
            if (e.PropertyName is nameof(EditorViewModel.PlayheadOutput) or nameof(EditorViewModel.Project) or nameof(EditorViewModel.EditMode))
                ShowZoom();
            if (e.PropertyName is nameof(EditorViewModel.IsClipPage) or nameof(EditorViewModel.IsPartPage) or nameof(EditorViewModel.LibraryTab) or nameof(EditorViewModel.EditorLayout)
                && LooksShow && _thumbSource != null)
                _thumbTimer.Start();
        };
        ShowTime();
        ShowParts();
    }

    public EditorViewModel Model { get; }

    /// <summary>The shortcuts sheet's column as it opens: each group's heading, then a line per shortcut this look has, with its key caps.</summary>
    void FillShortcuts(StackPanel column, IReadOnlyList<ShortcutGroup> groups)
    {
        column.Children.Clear();
        foreach (var group in groups.Select(g => g with { Lines = [.. g.Lines.Where(Model.Lists)] }).Where(g => g.Lines.Count > 0))
        {
            var heading = new TextBlock
            {
                Text = App.Text.Get(group.Title),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 8, 0, 2),
            };
            heading.SetResourceReference(TextBlock.ForegroundProperty, "AccentText"); // follows a theme chosen while the sheet is open
            column.Children.Add(heading);
            foreach (var line in group.Lines)
            {
                var row = new DockPanel { Height = 22 }; // 18 lines a column fit a 1024×600 screen
                var keys = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, FlowDirection = FlowDirection.LeftToRight };
                foreach (string key in line.Keys)
                    keys.Children.Add(new Border
                    {
                        Style = (Style)FindResource("KeyCap"),
                        Child = new TextBlock { Text = key.StartsWith("t:", StringComparison.Ordinal) ? App.Text.Get(key[2..]) : key, FontSize = 11, FontWeight = FontWeights.SemiBold },
                    });
                DockPanel.SetDock(keys, Dock.Right);
                row.Children.Add(keys);
                row.Children.Add(new TextBlock { Text = App.Text.Get(line.Label), FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
                var underline = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = row };
                underline.SetResourceReference(Border.BorderBrushProperty, "Stroke");
                column.Children.Add(underline);
            }
        }
    }

    void OnShortcutsBackdrop(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource == ShortcutsSheet)
            Model.CloseShortcutsCommand.Execute(null);
    }

    void OnShortcutsCard(object sender, MouseButtonEventArgs e) => e.Handled = true;

    EditorPlayback _playback;

    // ---------------------------------------------------------------- How loud the preview is heard

    bool _muted;
    (double Volume, bool Muted) _openedVolume = (1, false);

    /// <summary>The loudness was changed here (0..1, muted): told as the editor closes, kept for Kairos's players.</summary>
    public event Action<double, bool>? VolumeChosen;

    /// <summary>The loudness Kairos's players were last left at.</summary>
    public void ListenAt(double volume, bool muted)
    {
        _openedVolume = (volume, muted);
        VolumeBar.Value = volume;
        ShowMuted(muted);
    }

    void ShowMuted(bool muted)
    {
        _muted = muted;
        bool silent = muted || VolumeBar.Value <= 0;
        _playback.Listening = silent ? 0 : VolumeBar.Value;
        MuteButton.Content = silent ? "speaker-slash" : "speaker-high";
        string label = App.Text.Get(silent ? "viewer.unmute" : "viewer.mute");
        MuteButton.ToolTip = label;
        System.Windows.Automation.AutomationProperties.SetName(MuteButton, label);
    }

    void OnVolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_playback == null) // the page is still being read
            return;
        ShowMuted(_muted && e.NewValue <= 0);
    }

    void OnMute(object sender, RoutedEventArgs e)
    {
        if (VolumeBar.Value <= 0)
            VolumeBar.Value = 0.5; // nothing to unmute to: the slider itself stands at nothing
        else
            ShowMuted(!_muted);
    }

    /// <summary>The preview (the measuring harness watches its still pictures).</summary>
    internal EditorPlayback Playback => _playback;

    /// <summary>Saving: the preview stops and lets go of the clip (a replace needs that).</summary>
    public void Suspend()
    {
        _playback.Dispose(); // the picture stays on show: it holds no file
        _cameraBand?.Dispose();
        _cameraBand = null;
        OverVideo.Clear();
        ShowPlaying(false); // stopped mid-play: Resume brings a paused preview
    }

    /// <summary>The picture on the graphics card; null: the processor's way (a screenshot, or a card that cannot).</summary>
    GpuVideo? _video;
    bool _zoomToolShown;

    void StartVideo()
    {
        if (Model.IsPicture || _video != null)
            return;
        _video = GpuVideo.Create(PreviewImage, PreviewHost, Model.Aspect);
        if (_video == null)
            return;
        ClearZoom();
        _video.Lost += OnVideoLost;
        _playback.UseVideo(_video);
        Model.CardMixes = true;
    }

    void StopVideo()
    {
        _video?.Dispose();
        _video = null;
    }

    /// <summary>The card reset: the edit carries on the processor's way.</summary>
    void OnVideoLost()
    {
        Model.CardMixes = false; // blended items show as Normal on the canvas from here
        _playback.UseVideo(null);
        StopVideo();
        _zoomShown = (VideoZoom.Full, Size.Empty);
        ShowZoom();
    }

    /// <summary>Whatever asks something over the page goes, answered the safe way (the harness presses every button in turn).</summary>
    internal void CloseQuestions()
    {
        PickerHost.Content = null;
        SaveChoice.Visibility = Visibility.Collapsed;
        foreach (var (asking, answer) in new (bool, System.Windows.Input.ICommand)[]
                 {
                     (Model.ShowingShortcuts, Model.CloseShortcutsCommand), (Model.AskingDiscard, Model.KeepEditingCommand), (Model.AskingReset, Model.CancelResetCommand),
                     (Model.AskingRecaption, Model.KeepCaptionsCommand), (Model.ShowingIntro, Model.NotNowCommand),
                 })
            if (asking)
                answer.Execute(null);
    }

    internal bool OnCard => _video != null;
    internal System.Windows.Media.ImageSource? PictureSource => PreviewImage.Source;
    internal Image Picture => PreviewImage;
    internal string PictureOnScreen => $"{PreviewImage.ActualWidth:F0}x{PreviewImage.ActualHeight:F0} in {PreviewHost.ActualWidth:F0}x{PreviewHost.ActualHeight:F0}";

    /// <summary>What a driver reset does (tests).</summary>
    internal void CardLostForTest() => OnVideoLost();

    void ClearZoom()
    {
        PreviewImage.RenderTransform = null;
        PreviewImage.Clip = null;
    }

    /// <summary>Back to editing: the preview comes back at the playhead.</summary>
    public void Resume()
    {
        _playback = new EditorPlayback(Model, SetPicture, ShowPlaying) { Listening = _muted ? 0 : VolumeBar.Value };
        _playback.StillRead += OnStillRead;
        if (_video != null)
            _playback.UseVideo(_video);
        else
            StartVideo();
        ApplyFrame();
    }

    /// <summary>Save was answered: a new copy (false) or in place of the original (true).</summary>
    public event Action<bool>? SaveChosen;

    void OnFrameBack(object sender, RoutedEventArgs e) => Model.KeyCommand("FrameBack");

    void OnFrameNext(object sender, RoutedEventArgs e) => Model.KeyCommand("FrameNext");

    internal void OnTrackNameKey(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Escape)
            Focus(); // the name is kept when the box lets go
    }

    /// <summary>The words box let go: empty texts no longer chosen go (a chosen one may still get its words).</summary>
    internal void OnWordsLostFocus(object sender, RoutedEventArgs e) => Model.DropEmptyTexts();

    /// <summary>The track page's name box, once that page is first made (its template).</summary>
    TextBox? _trackNameBox;

    internal void OnTrackNameReady(object? sender, EventArgs e) => _trackNameBox = (TextBox)sender!;

    /// <summary>
    /// Each section's host, made the first time it shows and kept (its template is applied once). Advanced's properties panel
    /// and Simple's sheet share them (one look shows at a time), so a section's boxes are never made twice.
    /// </summary>
    readonly Dictionary<string, ContentControl> _sections = [];

    /// <summary>The page and tab the panel's body shows: another opens at its top.</summary>
    (InspectorPage, InspectorTab) _panelAt;

    /// <summary>The inspector shows the sections of what is chosen, of its tab (a box: its position and size first).</summary>
    void ShowSections()
    {
        if (!Model.IsAdvanced)
            return;
        Fill(Sections, Model.PageSections);
        if (_panelAt != (Model.Page, Model.Tab))
        {
            _panelAt = (Model.Page, Model.Tab);
            PanelScroller.ScrollToTop();
        }
    }

    /// <summary>The tabs the strip holds, in order: made again only when the page's tabs change.</summary>
    IReadOnlyList<InspectorTab> _tabsShown = [];

    /// <summary>Advanced's tab strip: a tab for each of the page's (no tabs: no strip), the page's tab chosen; pressing one chooses it.</summary>
    void ShowTabs()
    {
        var tabs = Model.PageTabs;
        if (!tabs.SequenceEqual(_tabsShown))
        {
            _tabsShown = tabs;
            PanelTabs.Children.Clear();
            foreach (var tab in tabs)
            {
                string word = App.Text.Get(TabWord(tab));
                var button = new RadioButton { Style = (Style)FindResource("PanelTab"), Tag = TabIcon(tab), ToolTip = word };
                System.Windows.Automation.AutomationProperties.SetName(button, word);
                button.Checked += (_, _) => Model.Tab = tab;
                PanelTabs.Children.Add(button);
            }
            ShowTabWords();
        }
        TabStrip.Visibility = Shown(tabs.Count > 0);
        for (int i = 0; i < tabs.Count; i++)
            ((RadioButton)PanelTabs.Children[i]).IsChecked = tabs[i] == Model.Tab;
    }

    /// <summary>
    /// The tabs' words while the panel has 300 DIPs and they all fit beside their icons (a longer language's may not), else their
    /// icons alone: never a cut word (their tooltips and names keep the words).
    /// </summary>
    void ShowTabWords()
    {
        var tabs = PanelTabs.Children.OfType<RadioButton>().ToList();
        foreach (var tab in tabs)
        {
            tab.Content = System.Windows.Automation.AutomationProperties.GetName(tab);
            tab.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        }
        if (!EditorLayout.TabWords(PropertiesPanel.ActualWidth) || tabs.Sum(t => t.DesiredSize.Width) > PanelTabs.ActualWidth)
            foreach (var tab in tabs)
                tab.Content = null;
    }

    internal static string TabIcon(InspectorTab tab) => tab switch
    {
        InspectorTab.Speed => "gauge",
        InspectorTab.Colour => "palette",
        InspectorTab.Sound => "speaker-high",
        InspectorTab.Zoom => "magnifying-glass-plus",
        InspectorTab.Words => "text-t",
        InspectorTab.Motion => "sparkle",
        _ => "arrows-out-cardinal",
    };

    /// <summary>A tab's word (the text's words tab is named Text).</summary>
    internal static string TabWord(InspectorTab tab) => "editor.tab." + (tab == InspectorTab.Words ? "text" : tab.ToString().ToLowerInvariant());

    /// <summary>A stack shows these sections, in this order: a host the other look's stack holds is taken from it.</summary>
    void Fill(SectionStack stack, IReadOnlyList<string> keys)
    {
        var hosts = keys.Select(Section).ToList();
        if (stack.Children.Cast<UIElement>().SequenceEqual(hosts))
            return;
        stack.Children.Clear();
        foreach (var host in hosts)
        {
            (host.Parent as Panel)?.Children.Remove(host);
            stack.Children.Add(host);
        }
    }

    ContentControl Section(string key)
    {
        if (!_sections.TryGetValue(key, out var section))
            _sections[key] = section = new ContentControl { Style = (Style)FindResource("InspectorPage"), ContentTemplate = (DataTemplate)FindResource(key) };
        return section;
    }

    /// <summary>A double press on a track's name: its name box, ready to type.</summary>
    internal void FocusTrackName()
    {
        UpdateLayout(); // the track page just shown: made now, if it never showed before
        _trackNameBox?.Focus();
        _trackNameBox?.SelectAll();
    }

    // ---------------------------------------------------------------- a track's name

    /// <summary>The track being named (none: the box is away, or Escape left the name as it was).</summary>
    Guid _renaming;

    /// <summary>A double press on a track's name: a box over it holds the name, all of it chosen, ready to type over.</summary>
    void OnTrackRenameAsked(Guid track, string name, Rect room)
    {
        // The name's room in the box's own parent, whichever way that one reads.
        var parent = (UIElement)TrackRenameBox.Parent;
        Point a = _timeline.TranslatePoint(room.TopLeft, parent), b = _timeline.TranslatePoint(room.TopRight, parent);
        _renaming = track;
        TrackRenameBox.Margin = new Thickness(Math.Min(a.X, b.X) - 5, a.Y + 3, 0, 0);
        (TrackRenameBox.Width, TrackRenameBox.Height) = (Math.Max(64, room.Width + 5), Math.Max(20, room.Height - 6));
        TrackRenameBox.Text = name;
        TrackRenameBox.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(() =>
        {
            TrackRenameBox.Focus();
            TrackRenameBox.SelectAll();
        }, DispatcherPriority.Loaded);
    }

    void OnTrackRenameKey(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape))
            return;
        if (e.Key == Key.Escape)
            _renaming = default; // the name stays as it was
        e.Handled = true;
        _timeline.Focus(); // the box loses the keyboard: OnTrackRenameDone
    }

    void OnTrackRenameDone(object sender, RoutedEventArgs e)
    {
        TrackRenameBox.Visibility = Visibility.Collapsed;
        if (_renaming != default)
            Model.RenameTrack(_renaming, TrackRenameBox.Text);
        _renaming = default;
    }

    // ---------------------------------------------------------------- Advanced's library

    EditorLibrary? _library;

    /// <summary>Advanced's library (tests, the mouse walk); null until Advanced first shows.</summary>
    internal EditorLibrary? Library => _library;

    /// <summary>
    /// Advanced's library, made the first time Advanced shows: its rail, and a pane for each tab (<see cref="LibraryPanes"/>).
    /// </summary>
    void MakeLibrary()
    {
        _library = new EditorLibrary(Model, LibraryFlyout);
        LibraryCard.Child = _library;
        foreach (var tab in LibraryTabs.For(Model.IsPicture))
            _library.SetPane(tab, LibraryPanes.For(Model, tab));
    }

    /// <summary>A menu under or over <paramref name="under"/>, each item opening its picker (a sound's takes a sound file, or a video's sound alone).</summary>
    ContextMenu PickMenu(FrameworkElement under, System.Windows.Controls.Primitives.PlacementMode at, params (string Key, PickKind Kind)[] items)
    {
        var menu = new ContextMenu { PlacementTarget = under, Placement = at };
        // The editor's direction when it opens: Simple's menu is made with its tiles, before the editor is in its (Arabic) window.
        menu.SetBinding(FlowDirectionProperty, new System.Windows.Data.Binding(nameof(FlowDirection)) { Source = this });
        foreach (var (key, kind) in items)
            menu.Items.Add(new MenuItem { Header = App.Text.Get(key), Command = Model.PickCommand, CommandParameter = kind });
        return menu;
    }

    /// <summary>Simple's Add media tile (a clip's row only), and its menu over it: Add clip or Add sound (owner 2026-11-20).</summary>
    internal Button? AddMediaTile { get; private set; }

    /// <inheritdoc cref="AddMediaTile"/>
    internal ContextMenu? AddMediaMenu { get; private set; }

    /// <param name="start">Where the picker opens (a render's sample folder); null: where it was last left.</param>
    internal MediaPicker OpenPicker(PickKind kind, string? start = null)
    {
        var picker = new MediaPicker(kind, Model.ClipsRoot, start);
        picker.Finished += async files =>
        {
            PickerHost.Content = null;
            if (kind == PickKind.Sound)
                Model.AddSounds(files);
            else if (kind == PickKind.Image)
                Model.AddImages(files);
            else if (kind == PickKind.Over)
                Model.AddOverVideos(files);
            else
                await Model.AddVideosAsync(files);
        };
        PickerHost.Content = picker;
        return picker;
    }

    /// <summary>The export page (the render harness).</summary>
    internal void ShowExport() => AskSave();

    void AskSave()
    {
        if (Model.IsSaving)
            return;
        Model.PrepareExport();
        ExportFields.Visibility = Model.IsPicture ? Visibility.Collapsed : Visibility.Visible;
        SaveChoice.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(() => NewCopyButton.Focus(), DispatcherPriority.Input);
    }

    void Choose(bool replace)
    {
        SaveChoice.Visibility = Visibility.Collapsed;
        SaveChosen?.Invoke(replace);
    }

    void OnNewCopy(object sender, RoutedEventArgs e) => Choose(replace: Model.ExportChoice.Replace);

    void OnSaveCancel(object sender, RoutedEventArgs e) => SaveChoice.Visibility = Visibility.Collapsed;

    void OnSaveChoiceBackdrop(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource == SaveChoice)
            SaveChoice.Visibility = Visibility.Collapsed;
    }

    void OnSaveChoiceCard(object sender, MouseButtonEventArgs e) => e.Handled = true;

    readonly DispatcherTimer _noteTimer = new() { Interval = TimeSpan.FromSeconds(5) };

    /// <summary>How auto captions went shows in the button's place for a moment (or until clicked).</summary>
    void OnCaptionsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(EditorViewModel.HasCaptionsNote))
            return;
        _noteTimer.Stop();
        if (Model.HasCaptionsNote)
            _noteTimer.Start();
    }

    void OnCaptionsNote(object sender, MouseButtonEventArgs e) => Model.DismissCaptionsNote();

    // ---------------------------------------------------------------- the look tiles' pictures

    readonly DispatcherTimer _thumbTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    byte[]? _thumbSource;
    int _thumbRun;

    /// <summary>A new still: the look tiles show it through each look (soon after, while they are on screen).</summary>
    /// <summary>The looks' small pictures are in sight: on the clip's or the parts' page, or on the library's Colour tab.</summary>
    bool LooksShow => Model.IsClipPage || Model.IsPartPage || Model.IsAdvanced && Model.LibraryTab is LibraryTab.Colour or LibraryTab.Effects;

    void OnStillRead(byte[] small)
    {
        _thumbSource = small;
        if (LooksShow)
        {
            _thumbTimer.Stop();
            _thumbTimer.Start();
        }
    }

    async void MakeThumbs()
    {
        if (_thumbSource is not { } small)
            return;
        int run = ++_thumbRun;
        if (Model.IsAdvanced && Model.LibraryTab == LibraryTab.Effects && _library?.Pane(LibraryTab.Effects) is LibraryPane effects)
        {
            // The effects' tiles show the picture at the playhead through each effect: new tiles in the pane it has, so a search stays.
            var pictures = await LookThumbs.Effects(small);
            if (run == _thumbRun)
                effects.Update(LibraryPanes.EffectTiles(Model, pictures));
            return;
        }
        var looks = Model.Looks;
        var made = await LookThumbs.Make(small, looks.Select(l => l.Look).ToList());
        if (run != _thumbRun)
            return; // a newer still came meanwhile
        for (int i = 0; i < looks.Count && i < made.Count; i++)
        {
            looks[i].Thumb = made[i];
            Model.PartLooks[i].Thumb = made[i]; // the same looks, on the parts' page
        }
        _library?.SetPane(LibraryTab.Colour, LibraryPanes.For(Model, LibraryTab.Colour)); // and on the library's tiles
    }

    public void Close()
    {
        if ((VolumeBar.Value, _muted) != _openedVolume)
            VolumeChosen?.Invoke(VolumeBar.Value, _muted);
        _noteTimer.Stop();
        _thumbTimer.Stop();
        _thumbRun++;
        Model.CancelCaptions();
        Model.FlushDraft(); // the microphone is let go too: a take in progress lands and is drafted
        _playback.Dispose();
        _cameraBand?.Dispose();
        _cameraBand = null;
        ImageCache.Clear();
        OverVideo.Clear();
        StopVideo();
    }

    readonly EditCanvas _canvas;
    readonly EditTimeline _timeline;
    readonly Spring _look, _column;

    // ---------------------------------------------------------------- The look switch's motion

    /// <summary>
    /// A look switch never goes dark (the whole editor used to fade in from the canvas colour: the owner saw a black flash,
    /// 2026-11-20). The picture stays on screen and glides from where it was to its new place, growing or shrinking, while the
    /// panels around it fade in. Only transforms and opacity move (no layout per frame); a picture render lands at once.
    /// </summary>
    Rect _pictureWas = Rect.Empty;
    (double Scale, Vector Offset) _glide = (1, default);
    readonly MatrixTransform _glideAt = new(); // the picture's glide: its matrix changes, the transform stays (no new arrange each frame)

    /// <summary>The picture's box in the host as it shows now (a glide under way included); empty while it is not shown.</summary>
    internal Rect PictureBox() => PreviewHost.IsVisible && PreviewHost.ActualWidth > 0
        ? PreviewHost.TransformToVisual(Host).TransformBounds(new Rect(PreviewHost.RenderSize)) : Rect.Empty;

    /// <summary>The new look laid out: the picture starts where it was and the panels from nothing, then both move to rest.</summary>
    void StartLookMotion()
    {
        _glideAt.Matrix = Matrix.Identity; // its own new place first
        Host.UpdateLayout();
        var now = PictureBox();
        _glide = (1, default);
        if (!_pictureWas.IsEmpty && !now.IsEmpty)
        {
            // In the area's own space (a move inside the host, the same reading direction): where the picture is and where it was.
            var area = PreviewArea.TransformToVisual(Host).Transform(new Point());
            double scale = _pictureWas.Width / now.Width;
            _glide = (scale, (_pictureWas.TopLeft - area) - scale * (now.TopLeft - area));
        }
        _look.Jump(0);
        _look.To(1);
    }

    /// <summary>The switch's progress: the panels' opacity, and what is left of the picture's glide.</summary>
    void ShowLookMotion(double progress)
    {
        foreach (var panel in new UIElement[] { PropertiesPanel, LibraryCard, TileRow, TimelinePanel })
            panel.Opacity = progress;
        double left = 1 - progress, scale = 1 + (_glide.Scale - 1) * left;
        _glideAt.Matrix = left <= 0 ? Matrix.Identity : new Matrix(scale, 0, 0, scale, _glide.Offset.X * left, _glide.Offset.Y * left);
    }

    /// <summary>
    /// Lays the host out for the look and the size level: its rows and columns, where the timeline and properties panels sit,
    /// the timeline's shape, and the pieces only one look has. The picture, the canvas and the timeline keep their parents.
    /// </summary>
    void ApplyLook()
    {
        bool advanced = Model.IsAdvanced;
        if (advanced && _library == null)
            MakeLibrary();
        var level = EditorLayout.Level(ActualWidth, ActualHeight);
        var sizes = EditorLayout.Sizes(Model.EditorLayout, level);
        var cells = EditorLayout.Host(Model.EditorLayout, sizes, Model.IsPicture, Model.SimpleTool != null);
        Host.RowDefinitions[0].Height = new GridLength(cells.TopBar);
        Host.RowDefinitions[2].Height = new GridLength(cells.SimpleTransport);
        Host.RowDefinitions[3].Height = new GridLength(cells.ToolRow);
        ApplyDividers(); // row 4 and columns 0, 1 and 3
        Grid.SetRow(TimelinePanel, cells.TimelineRow);
        Grid.SetColumn(TimelinePanel, cells.TimelineColumn);
        Grid.SetColumnSpan(TimelinePanel, cells.TimelineColumns);
        Grid.SetRowSpan(PropertiesPanel, cells.PropertiesRows);
        TimelinePanel.Visibility = Shown(cells.Timeline);
        // Advanced's cards are a gap apart, each with the gap before it and over it; those beside the picture stand on the timeline
        // card's own gap, or (a picture: no timeline under them) keep off the window's bottom themselves.
        double gap = EditorLayout.Gap, under = cells.TimelineRow == 1 ? gap : 0;
        var beside = advanced ? new Thickness(gap, gap, 0, under) : new Thickness(0);
        LibraryCard.Margin = PictureCard.Margin = PictureRoom.Margin = beside;
        PropertiesPanel.Margin = new Thickness(gap, gap, gap, under);
        LibraryFlyout.Margin = new Thickness(gap * 2, gap * 2, 0, under + gap);
        LibraryCard.Visibility = PictureCard.Visibility = Shown(advanced);
        // By reference, so a theme chosen while the editor is open reaches them.
        if (advanced)
            PictureRoom.Background = Brushes.Transparent; // the card shows behind it
        else
            PictureRoom.SetResourceReference(Panel.BackgroundProperty, "Player");
        PictureCorners.SetResourceReference(RoundCorners.FillProperty, advanced ? "Hero" : "Player");
        // Simple's timeline is a card under the tiles; Advanced's the card under its three, or a picture's list beside the picture.
        TimelinePanel.SetResourceReference(Border.BackgroundProperty, advanced ? "Panel" : "TimelineCard");
        TimelinePanel.CornerRadius = new CornerRadius(advanced ? EditorLayout.CardRadius : 16);
        TimelineCorners.Visibility = Shown(advanced);
        // The Small size's card keeps its parts and two whole rows of chips: a narrower gap under it.
        TimelinePanel.Margin = !advanced ? new Thickness(16, 0, 16, level == SizeLevel.Small ? 7 : 16)
            : cells.TimelineRow == 1 ? beside : new Thickness(gap);
        // Simple cuts and deletes with its tiles: the scissors and the bin are Advanced's timeline tools.
        TimelineTools.Visibility = Shown(advanced);
        TransportStrip.Visibility = Shown(cells.Transport);
        TransportStrip.Height = sizes.Transport;
        SimpleHeader.Visibility = Shown(!advanced);
        PlaceTransport(Model.EditorLayout);
        PlaceTimelineTools(Model.EditorLayout);
        SimpleTransport.Visibility = Shown(cells.SimpleTransport > 0);
        TileRow.Visibility = Shown(!advanced);
        // A picture has no card under its tiles: they keep off the window's bottom edge as the card does (16, less at Small).
        TileRow.VerticalAlignment = Model.IsPicture ? VerticalAlignment.Bottom : VerticalAlignment.Center;
        TileRow.Margin = new Thickness(0, 0, 0, Model.IsPicture ? Math.Min(16, sizes.ToolRow - sizes.TileH) : 0);
        foreach (var tile in TileRow.Children.OfType<System.Windows.Controls.Primitives.ButtonBase>())
        {
            tile.MinWidth = sizes.TileW; // a longer word (Arabic, German) widens its tile rather than run past its edges
            tile.Height = sizes.TileH;
            tile.Content = sizes.TileWords ? System.Windows.Automation.AutomationProperties.GetName(tile) : null; // the Small size: icons only
        }
        // The card keeps its width while its column springs (clipped, it slides in rather than squeezing its sections every frame).
        // Advanced has no sheet (its width 0): the card keeps Simple's.
        if (!advanced)
            SheetCard.Width = sizes.SheetWidth - SheetCard.Margin.Left - SheetCard.Margin.Right;
        _timeline.Shape = cells.Shape;
        if (advanced)
            _timeline.HeadWidth = sizes.LayersList;
        LayersHeading.Visibility = Shown(advanced);
        // Over the ruler's row; a list without a ruler: the heading in a band of its own above it. Simple's lane keeps off the card's edges.
        bool namesOnly = cells.Shape == TimelineShape.NamesOnly;
        LayersHeading.Margin = new Thickness(12, namesOnly ? 6 : 0, 0, 0);
        TimelineHost.Margin = advanced ? new Thickness(0, namesOnly ? 30 : 0, 0, 0) : new Thickness(14, 0, 14, 0);
        // The top bar at the Small size: the look switch, Back and the main button show their icons only (Back and the main
        // button name themselves in a tooltip), so the title and a draft's question keep room beside the window's buttons.
        bool iconsOnly = level == SizeLevel.Small;
        foreach (var side in new[] { SimpleSide, AdvancedSide })
            side.Content = iconsOnly ? null : System.Windows.Automation.AutomationProperties.GetName(side);
        foreach (var (button, icon, word) in new[] { (BackButton, BackIcon, BackWord), (PrimaryButton, PrimaryIcon, PrimaryWord) })
        {
            word.Visibility = Shown(!iconsOnly);
            icon.Margin = iconsOnly ? new Thickness(0) : new Thickness(0, 0, 8, 0);
            button.ToolTip = iconsOnly ? word.Text : null;
        }
        PrimaryButton.MinWidth = iconsOnly ? 0 : 104;
        PropertiesPanel.Visibility = Shown(advanced);
        FrameBar.Visibility = Shown(advanced && Model.CanShape);
        PictureCorners.Radius = advanced ? 6 : 16;
        // Advanced's card: the frame's bar over the picture and, for a clip, the play row under it.
        PreviewTransport.Visibility = Shown(advanced && Model.HasTimeline);
        PreviewArea.Margin = advanced ? new Thickness(16, Model.CanShape ? 44 : 16, 16, Model.HasTimeline ? EditorLayout.PlayRow : 16) : new Thickness(16);
        ShowSections();
        ShowSheet();
    }

    static Visibility Shown(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>
    /// The play bar: Simple's over the picture (its time after the buttons), or the row at the bottom of Advanced's picture card;
    /// a picture's stays in the timeline's strip, whose panel is shut, so its buttons are never Tab stops nobody sees.
    /// </summary>
    void PlaceTransport(EditorLook look)
    {
        bool simple = look == EditorLook.Simple, floats = simple && Model.HasTimeline;
        MoveTo(PlayBar, floats ? OverlayHost : Model.HasTimeline ? PreviewTransport : TransportGrid);
        if (!floats)
            _overlay.Show(false);
        int at = simple ? 3 : 0;
        if (PlayBar.Children.IndexOf(TimeBlock) != at)
        {
            PlayBar.Children.Remove(TimeBlock);
            PlayBar.Children.Insert(at, TimeBlock);
        }
        TimeBlock.Margin = simple ? new Thickness(12, 0, 6, 0) : new Thickness(0, 0, 12, 0);
        PlaceOverlay();
    }

    /// <summary>
    /// The captions' progress and the timeline's tools: the end of Simple's card header (its zoom; split and delete are tiles
    /// there), or of Advanced's strip with split and delete too (column 2 in both).
    /// </summary>
    void PlaceTimelineTools(EditorLook look) => MoveTo(ToolRow, look == EditorLook.Simple ? SimpleHeader : TransportGrid);

    /// <summary>Takes a piece from its panel into another. Only the play bar and the timeline's tools ever move: never the picture or the timeline.</summary>
    static void MoveTo(FrameworkElement piece, Panel target)
    {
        if (piece.Parent == target)
            return;
        ((Panel)piece.Parent).Children.Remove(piece);
        target.Children.Add(piece);
    }

    // ---------------------------------------------------------------- Simple's play bar over the picture

    /// <summary>
    /// Simple's play bar floats over the picture's bottom as the clip viewer's bar does: there while the mouse is on the picture
    /// (or Tab brings the keyboard into it), gone when the mouse leaves or rests while the clip plays, and while something on the
    /// picture is chosen or a tool draws on it, so it never covers what is being worked on.
    /// </summary>
    readonly Reveal _overlay;
    static readonly TimeSpan OverlayStillAfter = TimeSpan.FromSeconds(2.5);
    readonly DispatcherTimer _overlayIdle = new() { Interval = OverlayStillAfter };
    Point _overlayMouse;
    bool _playingNow;

    void OnPictureMouseMove(object sender, MouseEventArgs e)
    {
        var at = e.GetPosition(this);
        if (at == _overlayMouse)
            return; // layout changes bring moves of their own: only a real one wakes it
        _overlayMouse = at;
        WakeOverlay();
    }

    /// <summary>
    /// Whether Simple's play bar over the picture shows: a clip's only; always while Tab has the keyboard in it (what has the focus
    /// is never hidden), else while the mouse is on the picture with nothing on it chosen and no tool drawing on it (Transitions
    /// draws nothing there).
    /// </summary>
    /// <param name="chosen">The chosen items drawn on the picture (a sound is not).</param>
    internal static bool PlayBarShows(bool simple, bool timeline, bool keys, bool mouseOnPicture, int chosen, EditMode mode) =>
        simple && timeline && (keys || mouseOnPicture && chosen == 0 && mode is EditMode.None or EditMode.Transitions);

    void WakeOverlay()
    {
        bool keys = PlayOverlay.IsKeyboardFocusWithin && _focusFromKeyboard; // a click's focus keeps nothing up
        bool show = Model.IsSimple && PlayBarShows(true, Model.HasTimeline, keys, PictureRoom.IsMouseOver, Model.SelectedItems.Count(i => i is not SoundItem), Model.EditMode);
        _overlay.Show(show);
        _overlayIdle.Stop(); // counted again from this move
        if (show && !keys && _playingNow)
            _overlayIdle.Start();
    }

    /// <summary>The mouse has rested on the playing picture: the bar goes until it moves again (never from under the mouse).</summary>
    void OnOverlayStill()
    {
        _overlayIdle.Stop();
        if (!PlayOverlay.IsMouseOver)
            _overlay.Show(false);
    }

    /// <summary>
    /// The bar on the picture's own bottom, 16 DIPs in (the picture is centred in its area, whose shape is not the picture's); on a
    /// picture narrower than the whole bar (9:16) its time goes first, the ruler's playhead showing it too, then the volume's bar, and its buttons always
    /// stay (at the Small size they reach a little past a 9:16 picture's sides). In Advanced's strip the time always shows.
    /// </summary>
    void PlaceOverlay()
    {
        PlayOverlay.Margin = new Thickness(0, 0, 0, Math.Max(0, (PreviewArea.ActualHeight - PictureFrame.ActualHeight) / 2) + 16);
        TimeBlock.Visibility = VolumeBar.Visibility = Visibility.Visible;
        if (PlayBar.Parent != OverlayHost)
            return;
        bool Fits()
        {
            PlayOverlay.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return PlayOverlay.DesiredSize.Width <= PictureFrame.ActualWidth - 24;
        }
        TimeBlock.Visibility = Shown(Fits());
        VolumeBar.Visibility = Shown(TimeBlock.Visibility == Visibility.Visible || Fits()); // its button stays: a press mutes
    }

    /// <summary>The bar in view whatever the mouse does (a render of the page); a picture and Advanced have none over the picture.</summary>
    internal void ShowPlayBarForPicture()
    {
        if (Model.IsSimple && Model.HasTimeline)
            _overlay.Show(true);
    }

    // ---------------------------------------------------------------- Advanced's drag dividers

    /// <summary>Advanced's panel width and timeline height as last dragged (null: the size level's own): wishes, held inside their limits at every layout pass.</summary>
    (double? PanelWidth, double? TimelineHeight) _wished = EditorLookMemory.LoadSizes();

    /// <summary>The library card's width as last dragged, a wish like the others.</summary>
    double? _wishedLibrary = EditorLookMemory.LibraryWidth();

    /// <summary>A drag that has moved its divider (its end keeps the size), and a double-click's press (it moves nothing more).</summary>
    bool _dividerMoved, _dividerReset;

    /// <summary>
    /// Host columns 0, 1 and 3 and row 4: in Advanced the library, the properties card and a clip's timeline card at their wished
    /// sizes, inside the limits this size leaves the picture (a picture's layers list takes its share of the width), each with the
    /// gap that parts it from the next, and their dividers; Simple's own cells, its sheet's column springing open or shut when
    /// only the sheet changed (<paramref name="spring"/>), at once when the layout does.
    /// </summary>
    void ApplyDividers(bool spring = false)
    {
        var sizes = EditorLayout.Sizes(Model.EditorLayout, EditorLayout.Level(ActualWidth, ActualHeight));
        var cells = EditorLayout.Host(Model.EditorLayout, sizes, Model.IsPicture, Model.SimpleTool != null);
        bool advanced = Model.IsAdvanced, timeline = advanced && !Model.IsPicture;
        double gap = advanced ? EditorLayout.Gap : 0, list = cells.ListColumn > 0 ? cells.ListColumn + gap : 0;
        double library = advanced ? EditorLayout.LibraryWidth(sizes, ActualWidth, list, _wishedLibrary) : 0;
        bool beside = library > sizes.LibraryRail;
        Host.ColumnDefinitions[0].Width = new GridLength(advanced ? library + gap : 0);
        Host.ColumnDefinitions[1].Width = new GridLength(list);
        _library?.Lay(sizes.LibraryRail, words: sizes.LibraryRail >= 76, beside);
        double column = advanced ? Dividers.PanelWidth(_wished.PanelWidth ?? cells.PropertiesColumn, ActualWidth - library - list - 4 * gap) + 2 * gap : cells.PropertiesColumn;
        if (!spring || advanced)
            _column.Jump(column); // also stops a sheet's spring a look switch overtakes
        else if (column != _column.Target)
            _column.To(column);
        Host.RowDefinitions[4].Height = new GridLength(timeline
            ? Dividers.TimelineHeight(_wished.TimelineHeight ?? cells.TimelinePanel, ActualHeight, cells.TopBar) + 2 * gap : cells.TimelinePanel);
        PanelDivider.Visibility = Shown(advanced);
        LibraryDivider.Visibility = Shown(advanced && beside);
        TimelineDivider.Visibility = Shown(timeline);
    }

    /// <summary>A drag: the pointer's move in the divider's own coordinates (mirrored in Arabic, as the host is), so the edge follows it.</summary>
    void OnDividerDrag(object sender, System.Windows.Controls.Primitives.DragDeltaEventArgs e)
    {
        if (_dividerReset)
            return;
        _dividerMoved = true;
        MoveDivider(sender, sender == TimelineDivider ? e.VerticalChange : e.HorizontalChange);
    }

    void OnDividerDropped(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        if (_dividerMoved)
            KeepDivider(sender);
        _dividerMoved = _dividerReset = false;
        Focus(); // the editor's keys again: the arrows step the playhead, not this divider
    }

    /// <summary>An arrow while the divider has the focus (reached with Tab, KeepsArrows): its edge 16 DIPs the way the arrow points.</summary>
    void OnDividerKey(object sender, KeyEventArgs e)
    {
        if (Dividers.KeyMove(e.Key, sideways: sender != TimelineDivider, FlowDirection == FlowDirection.RightToLeft) is not { } change)
            return;
        MoveDivider(sender, change);
        KeepDivider(sender);
        e.Handled = true;
    }

    /// <summary>A double-click: the size level's own size again, remembered as none.</summary>
    void OnDividerReset(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
            return; // a right double-click starts no drag, so nothing would end the reset's press
        _dividerReset = true;
        _dividerMoved = false;
        if (sender == PanelDivider)
            _wished.PanelWidth = null;
        else if (sender == LibraryDivider)
            EditorLookMemory.SaveLibraryWidth(_wishedLibrary = null);
        else
            _wished.TimelineHeight = null;
        EditorLookMemory.SaveSizes(_wished.PanelWidth, _wished.TimelineHeight);
        ApplyDividers();
    }

    /// <summary>
    /// The divider's card from the size it shows (its cell less its gaps), where the divider is, moved by <paramref name="change"/>:
    /// the library grows the way the properties card and the timeline shrink.
    /// </summary>
    void MoveDivider(object divider, double change)
    {
        if (divider == PanelDivider)
            _wished.PanelWidth = Dividers.Moved(Host.ColumnDefinitions[3].ActualWidth - 2 * EditorLayout.Gap, change);
        else if (divider == LibraryDivider)
            _wishedLibrary = Host.ColumnDefinitions[0].ActualWidth - EditorLayout.Gap + change;
        else
            _wished.TimelineHeight = Dividers.Moved(Host.RowDefinitions[4].ActualHeight - 2 * EditorLayout.Gap, change);
        ApplyDividers();
    }

    /// <summary>The moved divider's size as it shows (a drag past a limit is no wish for more), saved; the others keep their wishes.</summary>
    void KeepDivider(object divider)
    {
        if (divider == PanelDivider)
            _wished.PanelWidth = Host.ColumnDefinitions[3].Width.Value - 2 * EditorLayout.Gap;
        else if (divider == LibraryDivider)
            EditorLookMemory.SaveLibraryWidth(_wishedLibrary = Host.ColumnDefinitions[0].Width.Value - EditorLayout.Gap);
        else
            _wished.TimelineHeight = Host.RowDefinitions[4].Height.Value - 2 * EditorLayout.Gap;
        EditorLookMemory.SaveSizes(_wished.PanelWidth, _wished.TimelineHeight);
    }

    // ---------------------------------------------------------------- Simple's tiles and sheet

    readonly Reveal _sheet;
    readonly List<RadioButton> _tiles = [];

    static string TileWord(SimpleTool tool) => "editor.tile." + tool.ToString().ToLowerInvariant();

    internal static string TileIcon(SimpleTool tool) => tool switch
    {
        SimpleTool.Trim => "scissors",
        SimpleTool.Speed => "gauge",
        SimpleTool.Text => "text-t",
        SimpleTool.Captions => "closed-captioning",
        SimpleTool.Zoom => "magnifying-glass-plus",
        SimpleTool.Frame => "device-mobile",
        SimpleTool.Colors => "palette",
        SimpleTool.Blur => "drop-half",
        SimpleTool.Sound => "speaker-high",
        SimpleTool.Transitions => "intersect-three",
        SimpleTool.Crop => "crop",
        SimpleTool.Draw => "pen-nib",
        _ => "shapes",
    };

    /// <summary>Cut's tooltip: the cut with its key, then the keys that bring a part's start or end to the playhead.</summary>
    internal static StackPanel CutTip()
    {
        var tip = new StackPanel();
        tip.Children.Add((UIElement)KeyTip.Make(App.Text.Get("keys.split"), "S"));
        var trim = (FrameworkElement)KeyTip.Make(App.Text.Get("keys.trim"), "Q / W");
        trim.Margin = new Thickness(0, 4, 0, 0);
        tip.Children.Add(trim);
        return tip;
    }

    /// <summary>The key that opens a tile (EditorViewModel.ToolKey), shown in its tooltip.</summary>
    static string? TileKey(SimpleTool tool) => tool switch
    {
        SimpleTool.Text => "T", SimpleTool.Blur => "B", SimpleTool.Zoom => "Z", SimpleTool.Crop => "C", SimpleTool.Draw => "P", SimpleTool.Shapes => "U", _ => null,
    };

    /// <summary>
    /// Simple's tiles, made once: each its icon and word (its name), its key in the tooltip; a clip's row ends with Add media, then
    /// Delete, each after a line. Cut and Delete act at once: buttons, never shown chosen (Delete dims while it has nothing to
    /// take: nothing chosen, or every part, as one always stays); every other tile opens its sheet and shows it open.
    /// </summary>
    void MakeTiles()
    {
        Border Line()
        {
            var line = new Border { Width = 1, Margin = new Thickness(6, 12, 6, 12) };
            line.SetResourceReference(Border.BackgroundProperty, "FieldFill");
            return line;
        }
        foreach (var tool in SimpleSheet.Tiles(Model.IsPicture))
        {
            string word = App.Text.Get(TileWord(tool));
            // The tooltip is also the name at the Small size, where the tile shows its icon alone.
            System.Windows.Controls.Primitives.ButtonBase tile = tool == SimpleTool.Trim
                ? new Button { ToolTip = CutTip() }
                : new RadioButton { GroupName = "SimpleTile", ToolTip = KeyTip.Make(word, TileKey(tool)) };
            tile.Style = (Style)FindResource("SimpleTile");
            tile.Tag = TileIcon(tool);
            tile.Command = Model.OpenToolCommand;
            tile.CommandParameter = tool;
            System.Windows.Automation.AutomationProperties.SetName(tile, word);
            if (tile is RadioButton opens)
                _tiles.Add(opens);
            TileRow.Children.Add(tile);
        }
        if (Model.IsPicture)
            return;
        TileRow.Children.Add(Line());
        string addMedia = App.Text.Get("editor.addMedia");
        var add = AddMediaTile = new Button { Style = (Style)FindResource("AddTile"), Tag = "plus", ToolTip = addMedia };
        System.Windows.Automation.AutomationProperties.SetName(add, addMedia);
        // Over the tile (the row is at the window's foot). Not the tile's ContextMenu: a right-click would leave it at the mouse.
        var menu = AddMediaMenu = PickMenu(add, System.Windows.Controls.Primitives.PlacementMode.Top, ("editor.addClip", PickKind.Video), ("picker.addSound", PickKind.Sound));
        add.Click += (_, _) => menu.IsOpen = true;
        TileRow.Children.Add(add);
        TileRow.Children.Add(Line());
        string delete = App.Text.Get("editor.delete");
        var bin = new Button { Style = (Style)FindResource("SimpleTile"), Tag = "trash", Command = Model.DeleteCommand, ToolTip = KeyTip.Make(delete, "Delete") };
        ToolTipService.SetShowOnDisabled(bin, true); // dimmed, it still says what it does
        System.Windows.Automation.AutomationProperties.SetName(bin, delete);
        TileRow.Children.Add(bin);
    }

    /// <summary>
    /// Simple's sheet: the open tile's sections (or what the tile does while it has nothing to show), its title and links; its
    /// tile chosen; its column beside the picture springing open or shut (the cell gives it its height).
    /// </summary>
    void ShowSheet()
    {
        var tool = Model.SimpleTool;
        foreach (var tile in _tiles)
            tile.IsChecked = Equals(tile.CommandParameter, tool);
        _sheet.Show(tool != null);
        if (tool == null && Model.IsAdvanced)
            Sheet.Visibility = Visibility.Hidden; // the switch to Advanced: no sheet fading out squeezed over its panels
        if (!Model.IsAdvanced)
            ApplyDividers(spring: true);
        if (tool is not { } open)
            return;
        Fill(SheetStack, Model.SheetSections);
        // A line, shape, image or several kinds have no tile: the sheet is named after what is chosen.
        SheetTitle.Text = (open == SimpleTool.Item ? Model.PageTitle : App.Text.Get(TileWord(open))).ToUpperInvariant();
        string? hint = SimpleSheet.Hint(open, Model.Page, Model.EditMode);
        SheetHint.Text = hint == null ? "" : App.Text.Get(hint);
        SheetHint.Visibility = Shown(hint != null);
        AdvancedLink.Visibility = Shown(open == SimpleTool.Item);
        WholeClipLink.Visibility = Shown(open == SimpleTool.Speed && Model.Page == InspectorPage.Part);
    }

    void OnCloseSheet(object sender, RoutedEventArgs e) => Model.CloseSheet();

    /// <summary>Speed on a part: the whole clip's speed instead (the part is let go).</summary>
    void OnWholeClip(object sender, RoutedEventArgs e) => Model.ClearChoice();

    /// <summary>Simple's card header: how many parts the clip has, how long the edit runs, and what to press next.</summary>
    void ShowParts()
    {
        PartsCount.Text = App.Text.Count("editor.simple.parts", Model.Project.Kept.Count);
        PartsLength.Text = Ui.TimeText.Clock(Model.Project.OutputDuration);
        PartsHint.Text = App.Text.Get(SimpleSheet.HintKey(Model.SelectedParts.Count > 0, Model.SimpleTool));
    }

    /// <summary>
    /// The properties header's tile: the kind's colour, its icon in it on a 34 % tint (as its timeline bar is); the accent is read
    /// each time (the theme may have changed it).
    /// </summary>
    void OnThemeChanged()
    {
        if (!CheckAccess()) // a view of a thread that has gone is skipped
            return;
        ShowKind();
        if (_library?.Pane(LibraryTab.Text) is LibraryPane text)
            text.Update(LibraryPanes.Tiles(Model, LibraryTab.Text)); // its samples are pictures on the window's colour
    }

    void ShowKind()
    {
        var kind = PageColour(Model.Page, Model.SelectedItems.FirstOrDefault(), ThemeAccent.Brush(Kairos.Settings.ThemeColors.AccentText).Color);
        KindIcon.Foreground = new SolidColorBrush(kind);
        KindTile.Background = new SolidColorBrush(Color.FromArgb(0x57, kind.R, kind.G, kind.B));
    }

    /// <summary>
    /// What the properties are about in the kind palette: the first chosen item's kind; with nothing chosen, a clip's own track,
    /// or the kind a Draw, Shapes or Blur mode makes; the facts page, about nothing chosen, the <paramref name="accent"/>; else the video's blue.
    /// </summary>
    internal static Color PageColour(InspectorPage page, EditItem? first, Color accent) => first != null ? EditTimeline.KindColour(first) : page switch
    {
        InspectorPage.Facts => accent,
        InspectorPage.Track => EditTimeline.SoundColour,
        InspectorPage.Line => EditTimeline.LineColour,
        InspectorPage.Shape => EditTimeline.VioletColour,
        InspectorPage.Blur => EditTimeline.BlurColour,
        _ => EditTimeline.VideoColour,
    };

    /// <summary>Each icon button that has a key: what it does, then its key cap.</summary>
    void ShowKeyTips()
    {
        foreach (var (button, label, key) in new (FrameworkElement, string, string)[]
                 {
                     (UndoButton, "editor.undo", "Ctrl+Z"), (RedoButton, "editor.redo", "Ctrl+Y"), (ShortcutsButton, "editor.shortcuts", "?"),
                     (FrameBackButton, "editor.frameBack", ","), (PlayButton, "keys.playPause", "Space"), (FrameNextButton, "editor.frameNext", "."),
                     (SelectTool, "keys.select", "V"), (SplitButton, "editor.split", "S"), (TrimStartButton, "editor.trimStart", "Q"),
                     (TrimEndButton, "editor.trimEnd", "W"), (DeleteButton, "editor.delete", "Delete"), (MarkerButton, "editor.marker.add", "M"),
                 })
            button.ToolTip = KeyTip.Make(App.Text.Get(label), key);
    }

    public void SetPicture(BitmapSource? picture)
    {
        if (_video?.Held == null)
            PreviewImage.Source = picture; // on the card too, until it has its first picture
    }

    (Rect Zoom, Size Host) _zoomShown = (VideoZoom.Full, Size.Empty);

    /// <summary>
    /// A zoomed part shows its area: the picture is scaled and clipped (no pixel work), under the item canvas, so texts and
    /// drawings stay put as in the export. The Zoom tool shows the whole picture to draw on.
    /// </summary>
    void ShowZoom()
    {
        ShowFrameZoom();
        if (_video != null)
        {
            // On the card a zoom is drawn from the clip's own pixels; the Zoom tool shows the whole picture to draw on.
            if (_zoomToolShown != Model.IsZoomMode)
            {
                _zoomToolShown = Model.IsZoomMode;
                _video.Redraw();
            }
            return;
        }
        var p = Model.Project;
        var zoom = p.Frame != null || Model.IsZoomMode || !p.HasZoom || p.ToSource(Model.PlayheadOutput) is not { } source ? VideoZoom.Full : p.ZoomAt(source);
        var host = PreviewHost.RenderSize;
        if (_zoomShown == (zoom, host))
            return;
        _zoomShown = (zoom, host);
        if (zoom == VideoZoom.Full)
        {
            PreviewImage.RenderTransform = null;
            PreviewImage.Clip = null;
            return;
        }
        // The image is the picture's own size, centred in the host: its area in its own coordinates.
        var picture = EditGeometry.PictureRect(host, Model.Aspect);
        var area = new Rect(zoom.X * picture.Width, zoom.Y * picture.Height, zoom.Width * picture.Width, zoom.Height * picture.Height);
        double sx = picture.Width / area.Width, sy = picture.Height / area.Height;
        PreviewImage.Clip = new RectangleGeometry(area);
        PreviewImage.RenderTransform = new MatrixTransform(sx, 0, 0, sy, -area.X * sx, -area.Y * sy);
    }

    (Rect Zoom, Size Frame) _frameZoomShown = (VideoZoom.Full, Size.Empty);

    /// <summary>
    /// A 9:16 edit zooms into its frame (camera band and blurred background too, as the export does): the frame's content is
    /// scaled, set only when the area changes (on the card that is a little softer than its own zoom).
    /// </summary>
    void ShowFrameZoom()
    {
        var p = Model.Project;
        var zoom = p.Frame == null || Model.IsZoomMode || !p.HasZoom || p.ToSource(Model.PlayheadOutput) is not { } source ? VideoZoom.Full : p.ZoomAt(source);
        var size = FrameHost.RenderSize;
        if (_frameZoomShown == (zoom, size))
            return;
        _frameZoomShown = (zoom, size);
        double sx = 1 / Math.Max(0.01, zoom.Width), sy = 1 / Math.Max(0.01, zoom.Height);
        FrameContent.RenderTransform = zoom == VideoZoom.Full ? null : new MatrixTransform(sx, 0, 0, sy, -zoom.X * size.Width * sx, -zoom.Y * size.Height * sy);
    }

    CameraBand? _cameraBand;

    /// <summary>
    /// Lays the clip's picture into the frame: the whole frame (its own shape), a window of it (crop), the whole of it in the
    /// middle over its blurred copy, or a window under the camera's band. The picture keeps its own shape, so the card and the
    /// processor draw it as always; only where it sits changes.
    /// </summary>
    void ApplyFrame()
    {
        if (_video != null && _video.Aspect != Model.Aspect)
            _video.Aspect = Model.Aspect; // the clip was turned by a quarter: the card's surface takes its shape
        var frame = Model.Project.Frame;
        double w = FrameHost.ActualWidth, h = FrameHost.ActualHeight;
        Backdrop.Visibility = frame is { Kind: FrameKind.Blur } ? Visibility.Visible : Visibility.Collapsed;
        bool camera = frame is { Kind: FrameKind.Camera, Camera: not null };
        CameraPicture.Visibility = camera ? Visibility.Visible : Visibility.Collapsed;
        if (camera && _cameraBand == null)
            _cameraBand = new CameraBand(Model, picture => CameraPicture.Source = picture);
        else if (!camera && _cameraBand != null)
        {
            _cameraBand.Dispose();
            _cameraBand = null;
            CameraPicture.Source = null;
        }
        if (frame == null || w <= 0 || h <= 0)
        {
            PreviewHost.HorizontalAlignment = HorizontalAlignment.Stretch;
            PreviewHost.VerticalAlignment = VerticalAlignment.Stretch;
            PreviewHost.Width = PreviewHost.Height = double.NaN;
            PreviewHost.Margin = new Thickness(0);
        }
        else
        {
            var place = FramePlace(frame, Model.Aspect, new Size(w, h));
            PreviewHost.HorizontalAlignment = HorizontalAlignment.Left;
            PreviewHost.VerticalAlignment = VerticalAlignment.Top;
            PreviewHost.Width = place.Width;
            PreviewHost.Height = place.Height;
            PreviewHost.Margin = new Thickness(place.X, place.Y, 0, 0);
            CameraPicture.Height = h * FrameLayout.CameraShare;
        }
        ShowZoom();
    }

    /// <summary>Where the clip's whole picture goes (in frame pixels) so its window lands on its box.</summary>
    internal static Rect FramePlace(FrameLayout frame, double sourceAspect, Size size)
    {
        var (box, window) = (frame.GameBox(sourceAspect), frame.SourceWindow(sourceAspect));
        double width = box.Width * size.Width / window.Width, height = box.Height * size.Height / window.Height;
        return new Rect(box.X * size.Width - window.X * width, box.Y * size.Height - window.Y * height, width, height);
    }

    public void ShowPlaying(bool playing)
    {
        _playingNow = playing;
        WakeOverlay(); // playing, a resting mouse lets the bar go
        PlayIcon.Kind = playing ? "pause" : "play";
        System.Windows.Automation.AutomationProperties.SetName(PlayButton, App.Text.Get(playing ? "viewer.pause" : "viewer.play"));
    }

    void ShowTime()
    {
        TimeNow.Text = Ui.TimeText.Clock(Model.PlayheadOutput, tenths: true);
        TimeText.Text = Ui.TimeText.Clock(Model.Project.OutputDuration, tenths: true);
    }

    void OnPlay(object sender, RoutedEventArgs e) => Model.KeyCommand("Space");

    /// <summary>The focus came from the keyboard (Tab), not a click: a focused tile then keeps its arrows.</summary>
    bool _focusFromKeyboard;

    protected override void OnPreviewGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnPreviewGotKeyboardFocus(e);
        _focusFromKeyboard = Mouse.LeftButton != MouseButtonState.Pressed && Mouse.RightButton != MouseButtonState.Pressed;
    }

    /// <summary>
    /// Arrows stay with the focused control (they move the playhead otherwise): a slider always, and a tile, button or
    /// list reached with the keyboard, so Tab and the arrows can walk through them, and a divider reached so, to move it.
    /// </summary>
    internal static bool KeepsArrows(object? focused, bool fromKeyboard) =>
        focused is Slider || (fromKeyboard && focused is System.Windows.Controls.Primitives.ButtonBase or ComboBox or ListBoxItem or System.Windows.Controls.Primitives.Thumb);

    protected override void OnPreviewKeyUp(KeyEventArgs e)
    {
        base.OnPreviewKeyUp(e);
        if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down)
            Model.KeyReleased();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (PickerHost.Content != null)
        {
            // Choosing what to add: nothing reaches the edit under it. The picker answers its own keys (Esc leaves its address
            // bar first); Esc closes it only when the keys are not in it.
            if (e.Key == Key.Escape && !(PickerHost.Content is MediaPicker { IsKeyboardFocusWithin: true }))
            {
                PickerHost.Content = null;
                e.Handled = true;
            }
            return;
        }
        if (e.Key == Key.Escape && Keyboard.FocusedElement is TextBox field && (Sheet.IsAncestorOf(field) || Sections.IsAncestorOf(field)))
        {
            Focus(); // out of a section's box (the words, a track's name), as Enter does: the next Esc closes the sheet
            e.Handled = true;
            return;
        }
        if (Keyboard.FocusedElement is TextBox)
            return; // typing a text, or its words in the inspector
        if (Model.AskingDiscard)
        {
            if (e.Key == Key.Escape)
            {
                Model.KeepEditingCommand.Execute(null);
                e.Handled = true;
            }
            return;
        }
        if (Model.AskingReset)
        {
            if (e.Key == Key.Escape)
            {
                Model.CancelResetCommand.Execute(null); // keeping the edits is the safe answer
                e.Handled = true;
            }
            return;
        }
        if (Model.AskingRecaption)
        {
            if (e.Key == Key.Escape)
            {
                Model.KeepCaptionsCommand.Execute(null); // keeping them is the safe answer
                e.Handled = true;
            }
            return;
        }
        if (Model.ShowingIntro)
        {
            if (e.Key == Key.Escape)
            {
                Model.NotNowCommand.Execute(null);
                e.Handled = true;
            }
            return;
        }
        if (SaveChoice.Visibility == Visibility.Visible)
        {
            if (e.Key == Key.Escape)
            {
                SaveChoice.Visibility = Visibility.Collapsed;
                e.Handled = true;
            }
            return;
        }
        var pressed = e.Key == Key.System ? e.SystemKey : e.Key; // Alt+key comes as a system key
        bool slider = KeepsArrows(Keyboard.FocusedElement, _focusFromKeyboard); // a focused slider (or tile reached by Tab) keeps its arrows
        string? key = KeyName(Keyboard.Modifiers, pressed, slider);
        // With the shortcuts sheet open, only closing it.
        if (Model.ShowingShortcuts && key is not ("Escape" or "?"))
            return;
        if (key != null && Model.KeyCommand(key, e.IsRepeat))
            e.Handled = true;
    }

    /// <summary>
    /// Letting go (a mouse button, a slider's thumb, an arrow key on a slider) ends the change in progress, so two drags are two
    /// steps to undo. Before the press's own handlers: a button that starts a change on release (a new text) still merges its typing.
    /// </summary>
    internal static void EndStepsOnRelease(UIElement root, Action end)
    {
        root.AddHandler(System.Windows.Controls.Primitives.Thumb.DragCompletedEvent, new System.Windows.Controls.Primitives.DragCompletedEventHandler((_, _) => end()), true);
        root.AddHandler(PreviewMouseUpEvent, new MouseButtonEventHandler((_, e) =>
        {
            // A click into the words keeps a new text and its typing one step; the timeline ends its own once its drop is made.
            if (!InTextBox(e.OriginalSource as DependencyObject) && e.OriginalSource is not EditTimeline)
                end();
        }), true);
        root.AddHandler(PreviewKeyUpEvent, new KeyEventHandler((_, e) =>
        {
            if (e.OriginalSource is Slider)
                end();
        }), true);
    }

    static bool InTextBox(DependencyObject? from)
    {
        for (var at = from; at != null; at = at is Visual ? VisualTreeHelper.GetParent(at) : LogicalTreeHelper.GetParent(at))
            if (at is System.Windows.Controls.Primitives.TextBoxBase)
                return true;
        return false;
    }

    /// <summary>The name <see cref="EditorViewModel.KeyCommand"/> knows a key by (null: not one of the editor's).</summary>
    /// <param name="slider">A focused slider (or tile reached by Tab) keeps its arrows.</param>
    internal static string? KeyName(ModifierKeys modifiers, Key pressed, bool slider) => (modifiers, pressed) switch
    {
        (ModifierKeys.None, Key.Space) => "Space",
        (ModifierKeys.None, Key.S) => "S",
        (ModifierKeys.None, Key.M) => "M",
        (ModifierKeys.Control, Key.B) => "Ctrl+B",
        (ModifierKeys.None, Key.Q) => "Q",
        (ModifierKeys.None, Key.W) => "W",
        (ModifierKeys.None, Key.Delete or Key.Back) => "Delete",
        (ModifierKeys.Control, Key.Z) => "Ctrl+Z",
        (ModifierKeys.Control, Key.Y) => "Ctrl+Y",
        (ModifierKeys.Control | ModifierKeys.Shift, Key.Z) => "Ctrl+Shift+Z",
        (ModifierKeys.Control, Key.S) => "Ctrl+S",
        (ModifierKeys.None, Key.J) => "J",
        (ModifierKeys.None, Key.K) => "K",
        (ModifierKeys.None, Key.L) => "L",
        (ModifierKeys.None, Key.V or Key.T or Key.U or Key.P or Key.B or Key.C or Key.Z) => pressed.ToString(), // the tools
        (ModifierKeys.Control, Key.A) => "Ctrl+A",
        (ModifierKeys.Control, Key.C) => "Ctrl+C",
        (ModifierKeys.Control, Key.V) => "Ctrl+V",
        (ModifierKeys.Control, Key.D) => "Ctrl+D",
        (ModifierKeys.None, Key.Enter) => "Enter",
        (ModifierKeys.None, Key.Left) when !slider => "Left",
        (ModifierKeys.None, Key.Right) when !slider => "Right",
        (ModifierKeys.Shift, Key.Left) when !slider => "Shift+Left",
        (ModifierKeys.Shift, Key.Right) when !slider => "Shift+Right",
        (ModifierKeys.Alt, Key.Left) => "Alt+Left",
        (ModifierKeys.Alt, Key.Right) => "Alt+Right",
        (ModifierKeys.Alt | ModifierKeys.Shift, Key.Left) => "Alt+Shift+Left",
        (ModifierKeys.Alt | ModifierKeys.Shift, Key.Right) => "Alt+Shift+Right",
        (ModifierKeys.None, Key.Up) when !slider => "Up",
        (ModifierKeys.None, Key.Down) when !slider => "Down",
        (ModifierKeys.None, Key.OemComma) when !slider => "FrameBack",
        (ModifierKeys.None, Key.OemPeriod) when !slider => "FrameNext",
        (ModifierKeys.None, Key.Home) => "Home",
        (ModifierKeys.None, Key.End) => "End",
        (ModifierKeys.Control, Key.OemPlus or Key.Add) => "Ctrl+Plus",
        (ModifierKeys.Control, Key.OemMinus or Key.Subtract) => "Ctrl+Minus",
        (ModifierKeys.None, Key.Oem5 or Key.OemBackslash) => "Backslash",
        (ModifierKeys.Shift, Key.OemQuestion) or (ModifierKeys.None, Key.F1) => "?",
        (ModifierKeys.None, Key.Escape) => "Escape",
        (ModifierKeys.Control, Key.Tab) => "NextTab",
        (ModifierKeys.Control | ModifierKeys.Shift, Key.Tab) => "PrevTab",
        _ => null,
    };

    /// <summary>Saves the picture at a second of a clip as a screenshot (the window does it); false when it could not.</summary>
    public Func<string, double, Task<bool>>? SavePicture;

    /// <summary>The clip's own picture at the playhead (as recorded, before the edit's looks and drawings); a check for a moment once saved.</summary>
    void OnPicture(object sender, RoutedEventArgs e)
    {
        if (SavePicture != null && Model.Project.ToSource(Model.PlayheadOutput) is { } source)
            VideoViewer.ShowSaving(PictureButton, icon => PictureButton.Content = icon, SavePicture(Model.Project.Source, source));
    }
}
